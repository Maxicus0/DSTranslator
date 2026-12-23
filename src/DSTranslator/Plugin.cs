using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace DSTranslator
{
    [BepInPlugin(Id, "DSTranslator", "0.1.0")]
    public class Plugin : BasePlugin
    {
        const string Id = "local.dstranslator";

        static Plugin self;
        static Translations data;
        static readonly Dictionary<string, Translations> all = new Dictionary<string, Translations>();
        static readonly Queue<string> waiting = new Queue<string>();
        static string working, root;
        static bool busy, active, restored;
        static ConfigEntry<bool> liveReload, translateTextures;
        static DateTime configStamp;
        static string currentLanguage = "";
        static Task<Translations> loading;
        static IEnumerator<bool> filling;
        static bool requested;

        public static void Warn(string message) => self.Log.LogWarning(message);

        public override void Load()
        {
            self = this;
            liveReload = Config.Bind("General", "LiveReload", false,
                "Сразу применять изменения в файлах перевода и текстур (удобно при переводе; без этого - F9)\n" +
                "Apply changes to translation and texture files right away (handy while translating; otherwise press F9)");
            translateTextures = Config.Bind("General", "TranslateTextures", true,
                "Заменять текстуры файлами из Translation\\Texture\\<язык>; F10 - выгрузить текстуры игры\n" +
                "Replace textures with files from Translation\\Texture\\<language>; F10 dumps the game's textures");
            configStamp = File.GetLastWriteTimeUtc(Config.ConfigFilePath);
            root = Path.Combine(Paths.BepInExRootPath, "Translation");
            GameLanguage.Names.AddRange(LanguageFolders.Discover(root,
                name => Warn("Это язык игры, папка пропущена / The game already has this language: " + name)));
            foreach (var name in GameLanguage.Names)
                all[name] = new Translations(LanguageFolders.TextFile(root, name));
            data = all[GameLanguage.Names[0]];
            Textures.Init(Path.Combine(root, "Texture"));
            Fonts.Log = Log;
            AddComponent<Watcher>();
            var harmony = new Harmony(Id);
            harmony.PatchAll(typeof(Plugin));
            try { harmony.PatchAll(typeof(GameFontChanged)); }
            catch (Exception e) { Log.LogError("ApplyFontToText: " + e); }
            try { InstallSavedLanguage(harmony); }
            catch (Exception e) { Log.LogError("LoadOptionData: " + e); }
            try { FontGuard.Install(harmony); }
            catch (Exception e) { Log.LogError("FontGuard: " + e); }
        }

        static void InstallSavedLanguage(Harmony harmony)
        {
            var type = AccessTools.TypeByName("DataController");
            var method = type == null ? null : AccessTools.GetDeclaredMethods(type)
                .Find(m => m.Name == "LoadOptionData");
            if (method == null)
            {
                Warn("DataController.LoadOptionData не найден, язык восстановится чуть позже");
                return;
            }
            harmony.Patch(method, prefix: new HarmonyMethod(typeof(Plugin), nameof(EnsureLanguages)),
                postfix: new HarmonyMethod(typeof(Plugin), nameof(RestoreSaved)));
        }

        static void RestoreSaved()
        {
            if (restored || !GameLanguage.Ready) return;
            try
            {
                var type = AccessTools.TypeByName("GameManager");
                var load = type == null ? null : AccessTools.GetDeclaredMethods(type)
                    .Find(m => m.Name == "LoadOption" && m.IsGenericMethodDefinition && m.GetParameters().Length == 2);
                if (load == null) return;
                var saved = (string)load.MakeGenericMethod(typeof(string))
                    .Invoke(null, new object[] { "language", "" });
                restored = true;
                if (GameLanguage.Names.Contains(saved) && I2.Loc.LocalizationManager.CurrentLanguage != saved)
                    I2.Loc.LocalizationManager.CurrentLanguage = saved;
            }
            catch (Exception e)
            {
                restored = true;
                self.Log.LogError("Сохранённый язык: " + e);
            }
        }

        static string Handle(string text)
        {
            if (busy || !active || string.IsNullOrEmpty(text)) return text;
            try { return data.Translate(text); }
            catch (Exception e)
            {
                self.Log.LogError(e.ToString());
                return text;
            }
        }

        static void EnsureLanguages()
        {
            try { GameLanguage.Ensure(); }
            catch (Exception e) { self.Log.LogError(e.ToString()); }
        }

        static void CheckLanguage()
        {
            try
            {
                EnsureLanguages();
                if (GameLanguage.Added) { GameLanguage.Added = false; requested = true; }
                RestoreSaved();
                var language = I2.Loc.LocalizationManager.CurrentLanguage;
                if (language == currentLanguage) return;
                var previous = currentLanguage;
                currentLanguage = language;
                active = GameLanguage.Names.Contains(language);
                GameLanguage.Current = active ? language : null;
                Textures.SetLanguage(GameLanguage.Current);
                if (active)
                {
                    data = all[language];
                    requested = true;
                }
                Relabel(previous, language);
                RefreshAll();
            }
            catch (Exception e) { self.Log.LogError(e.ToString()); }
        }

        static void Relabel(string from, string to)
        {
            if (string.IsNullOrEmpty(from) || from == to) return;
            Purge();
            var map = GameLanguage.Between(from, to);
            foreach (var label in labels.Values)
                if (label.Current == label.Shown) label.Original = map.Translate(label.Original);
        }

        static IEnumerator<bool> Dump(Translations target)
        {
            var fill = GameLanguage.Fill(target, working);
            while (fill.MoveNext()) yield return true;
            foreach (var item in CodeStrings.All) target.Add(item[0], item[1]);
            if (working == GameLanguage.Current) Apply();
        }

        static void SaveText()
        {
            foreach (var translations in all.Values)
                try { translations.Save(); }
                catch (IOException) { }
                catch (Exception e) { self.Log.LogError(e.ToString()); }
        }

        static void Work()
        {
            try
            {
                if (loading != null)
                {
                    if (!loading.IsCompleted) return;
                    var task = loading;
                    loading = null;
                    var loaded = all[working] = task.GetAwaiter().GetResult();
                    if (working == GameLanguage.Current || GameLanguage.Current == null
                        && working == GameLanguage.Names[0]) data = loaded;
                    filling = Dump(loaded);
                }
                else if (filling != null)
                {
                    var clock = Stopwatch.StartNew();
                    do
                    {
                        if (filling.MoveNext()) continue;
                        filling = null;
                        SaveText();
                        break;
                    }
                    while (clock.ElapsedMilliseconds < 4);
                }
                else if (requested && GameLanguage.Ready)
                {
                    requested = false;
                    waiting.Clear();
                    if (GameLanguage.Current != null) waiting.Enqueue(GameLanguage.Current);
                    foreach (var name in GameLanguage.Names)
                        if (name != GameLanguage.Current) waiting.Enqueue(name);
                }
                else if (waiting.Count > 0)
                {
                    SaveText();
                    working = waiting.Dequeue();
                    var path = LanguageFolders.TextFile(root, working);
                    loading = Task.Run(() => new Translations(path));
                }
            }
            catch (Exception e)
            {
                filling = null;
                self.Log.LogError(e.ToString());
            }
        }

        static void Apply()
        {
            if (active)
            {
                I2.Loc.LocalizationManager.LocalizeAll(true);
                Relabel("English", GameLanguage.Current);
            }
            RefreshAll();
        }

        class Label
        {
            public TMP_Text Tmp;
            public Text Ui;
            public string Original, Shown;
            public bool Alive => Tmp != null || Ui != null;
            public string Current
            {
                get => Tmp != null ? Tmp.text : Ui.text;
                set { if (Tmp != null) Tmp.text = value; else Ui.text = value; }
            }
        }

        static readonly Dictionary<IntPtr, Label> labels = new Dictionary<IntPtr, Label>();
        static int purgeAt = 4000;

        static readonly HashSet<string> arranged = new HashSet<string>();

        class Layout { public bool RightToLeft, Mirrored; public float Spacing; public HorizontalAlignmentOptions Alignment; }
        static readonly Dictionary<IntPtr, Layout> layouts = new Dictionary<IntPtr, Layout>();

        static string Direct(IntPtr id, TMP_Text tmp, string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            try
            {
                bool rtl = RtlText.HasRtl(text);
                var result = text;
                if (rtl && !arranged.Contains(text))
                {
                    if (RtlText.IsShaped(text)) return text;
                    result = RtlText.Arrange(text, tmp == null);
                    if (arranged.Count > 20000) arranged.Clear();
                    arranged.Add(result);
                }
                if (tmp != null) Align(id, tmp, rtl);
                return result;
            }
            catch (Exception e)
            {
                self.Log.LogError(e.ToString());
                return text;
            }
        }

        static void Align(IntPtr id, TMP_Text tmp, bool rtl)
        {
            if (!layouts.TryGetValue(id, out var layout))
            {
                if (!rtl) return;
                layouts[id] = layout = new Layout { RightToLeft = tmp.isRightToLeftText, Spacing = tmp.characterSpacing };
            }
            tmp.isRightToLeftText = rtl || layout.RightToLeft;
            tmp.characterSpacing = rtl ? 0f : layout.Spacing;

            bool mirror = rtl && active && GameLanguage.RightToLeft;
            if (mirror && !layout.Mirrored)
            {
                var alignment = tmp.horizontalAlignment;
                if (alignment == HorizontalAlignmentOptions.Left || alignment == HorizontalAlignmentOptions.Right)
                {
                    layout.Alignment = alignment;
                    layout.Mirrored = true;
                    tmp.horizontalAlignment = alignment == HorizontalAlignmentOptions.Left
                        ? HorizontalAlignmentOptions.Right : HorizontalAlignmentOptions.Left;
                }
            }
            else if (!mirror && layout.Mirrored)
            {
                tmp.horizontalAlignment = layout.Alignment;
                layout.Mirrored = false;
            }
            if (rtl) JoinLayer.Track(tmp);
            if (!rtl) layouts.Remove(id);
        }

        static string Process(IntPtr id, TMP_Text tmp, Text ui, string text)
        {
            if (busy || string.IsNullOrEmpty(text)) return text;
            var original = labels.TryGetValue(id, out var old) && old.Shown == text
                ? old.Original : text;
            if (tmp != null) Fonts.Apply(tmp);
            var translated = Handle(original);
            var shown = Direct(id, tmp, translated);
            labels[id] = new Label { Tmp = tmp, Ui = ui, Original = original, Shown = shown };
            if (labels.Count > purgeAt)
            {
                Purge();
                purgeAt = labels.Count + 4000;
            }
            return shown;
        }

        static void Purge()
        {
            var dead = new List<IntPtr>();
            foreach (var pair in labels)
                if (!pair.Value.Alive) dead.Add(pair.Key);
            foreach (var id in dead) { labels.Remove(id); layouts.Remove(id); }
        }

        static void CheckFiles()
        {
            try
            {
                var stamp = File.GetLastWriteTimeUtc(self.Config.ConfigFilePath);
                if (stamp != configStamp)
                {
                    self.Config.Reload();
                    configStamp = stamp;
                }
                if (loading == null && filling == null && waiting.Count == 0)
                {
                    foreach (var translations in all.Values)
                    {
                        if (translations.Pending > 0) { SaveText(); break; }
                    }
                    foreach (var translations in all.Values)
                        if (liveReload.Value && translations.Changed) requested = true;
                }
            }
            catch (IOException) { }
            catch (Exception e) { self.Log.LogError(e.ToString()); }
        }

        static void RefreshAll()
        {
            Purge();
            foreach (var label in new List<Label>(labels.Values))
            {
                if (label.Current != label.Shown) continue;
                var shown = Direct(label.Tmp != null ? label.Tmp.Pointer : label.Ui.Pointer,
                    label.Tmp, Handle(label.Original));
                if (shown == label.Shown) continue;
                label.Shown = shown;
                busy = true;
                try { label.Current = shown; }
                finally { busy = false; }
            }
        }

        public class Watcher : MonoBehaviour
        {
            float next, nextLanguage;
            string scene;
            bool joinFailed;
            public Watcher(IntPtr pointer) : base(pointer) { }

            void Update()
            {
                var keyboard = UnityEngine.InputSystem.Keyboard.current;
                if (keyboard != null && keyboard.f9Key.wasPressedThisFrame)
                {
                    requested = true;
                    Textures.Reload();
                }
                if (keyboard != null && keyboard.f10Key.wasPressedThisFrame) Textures.DumpLoaded();
                var current = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
                if (current != scene)
                {
                    scene = current;
                    Textures.ScanSoon();
                }
                FontGuard.Frame(current);
                Textures.Frame(translateTextures.Value, liveReload.Value);
                Work();
                try { if (!joinFailed) JoinLayer.Update(); }
                catch (Exception e)
                {
                    joinFailed = true;
                    self.Log.LogError("JoinLayer: " + e);
                }

                if (Time.unscaledTime >= nextLanguage)
                {
                    nextLanguage = Time.unscaledTime + 0.2f;
                    CheckLanguage();
                }
                if (Time.unscaledTime < next) return;
                next = Time.unscaledTime + 1f;
                CheckFiles();
            }
        }

        [HarmonyPatch(typeof(UI_Setting_Language), "GetFallbackLanguageName")]
        [HarmonyPostfix]
        static void LanguageName(string language, ref string __result)
        {
            if (GameLanguage.Names.Contains(language)) __result = language;
        }

        [HarmonyPatch]
        static class GameFontChanged
        {
            static bool Prepare() => Targets().Any();
            static IEnumerable<MethodBase> TargetMethods() => Targets();

            static IEnumerable<MethodBase> Targets()
            {
                var type = AccessTools.TypeByName("NSP.DS.LanguageFontManager");
                return type == null ? Enumerable.Empty<MethodBase>()
                    : AccessTools.GetDeclaredMethods(type).Where(m => m.Name == "ApplyFontToText");
            }

            static void Postfix(TMP_Text __0)
            {
                if (__0 != null) Fonts.Apply(__0);
            }
        }

        [HarmonyPatch(typeof(TMP_Text), nameof(TMP_Text.text), MethodType.Setter)]
        [HarmonyPrefix]
        static void TmpSetter(TMP_Text __instance, ref string value) =>
            value = Process(__instance.Pointer, __instance, null, value);

        [HarmonyPatch(typeof(TMP_Text), nameof(TMP_Text.SetText), new[] { typeof(string), typeof(bool) })]
        [HarmonyPrefix]
        static void TmpSetText(TMP_Text __instance, ref string sourceText) =>
            sourceText = Process(__instance.Pointer, __instance, null, sourceText);

        [HarmonyPatch(typeof(Text), nameof(Text.text), MethodType.Setter)]
        [HarmonyPrefix]
        static void UiSetter(Text __instance, ref string value) =>
            value = Process(__instance.Pointer, null, __instance, value);

        [HarmonyPatch(typeof(TextMeshProUGUI), "OnEnable")]
        [HarmonyPostfix]
        static void TmpUiEnable(TextMeshProUGUI __instance) => Refresh(__instance);

        [HarmonyPatch(typeof(TextMeshPro), "OnEnable")]
        [HarmonyPostfix]
        static void TmpEnable(TextMeshPro __instance) => Refresh(__instance);

        [HarmonyPatch(typeof(Text), "OnEnable")]
        [HarmonyPostfix]
        static void UiEnable(Text __instance)
        {
            var old = __instance.text;
            var result = Process(__instance.Pointer, null, __instance, old);
            if (result == old) return;
            busy = true;
            try { __instance.text = result; }
            finally { busy = false; }
        }

        static void Refresh(TMP_Text label)
        {
            var old = label.text;
            var result = Process(label.Pointer, label, null, old);
            if (result == old) return;
            busy = true;
            try { label.text = result; }
            finally { busy = false; }
        }
    }
}
