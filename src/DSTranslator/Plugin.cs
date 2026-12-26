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
    [BepInPlugin(Id, "DSTranslator", "1.0.0")]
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
            try { InstallTextAnimator(harmony); }
            catch (Exception e) { Log.LogError("TextAnimator: " + e); }
        }

        static void InstallSavedLanguage(Harmony harmony)
        {
            var type = AccessTools.TypeByName("DataController");
            var method = type == null ? null : AccessTools.GetDeclaredMethods(type)
                .Find(m => m.Name == "LoadOptionData");
            if (method == null)
            {
                Warn("DataController.LoadOptionData not found; the saved language will be restored a little later");
                return;
            }
            harmony.Patch(method, prefix: new HarmonyMethod(typeof(Plugin), nameof(EnsureLanguages)),
                postfix: new HarmonyMethod(typeof(Plugin), nameof(RestoreSaved)));
        }

        static void InstallTextAnimator(Harmony harmony)
        {
            var type = AccessTools.TypeByName("Febucci.UI.TextAnimator_TMP");
            var method = type == null ? null : AccessTools.GetDeclaredMethods(type)
                .Find(m => m.Name == "HasChangedText");
            if (method == null)
            {
                Warn("TextAnimator_TMP.HasChangedText not found");
                return;
            }
            harmony.Patch(method, postfix: new HarmonyMethod(typeof(Plugin), nameof(IgnoreOwnChange)));
        }

        // Text Animator re-parses a label whose text differs from what it wrote. Our translated or
        // reshaped text must not count, or the typewriter restarts and the animation tags are lost.
        static void IgnoreOwnChange(Component __instance, string __0, ref bool __result)
        {
            if (!__result) return;
            var tmp = __instance.GetComponent<TMP_Text>();
            if (tmp != null && labels.TryGetValue(tmp.Pointer, out var label)
                && label.Input == __0 && label.Shown == tmp.text) __result = false;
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
                self.Log.LogError("Saved language: " + e);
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
                if (!GameLanguage.RightToLeft) JoinLayer.Clear();
                if (active)
                {
                    data = all[language];
                    requested = true;
                }
                Relabel(previous, language);
                RefreshAll();
                redrawIn = 2; // once the new texts have been laid out
            }
            catch (Exception e) { self.Log.LogError(e.ToString()); }
        }

        static int redrawIn;
        static bool usedRtl;
        static float nextCleanup;

        // Rebuilds the labels after a language change.
        static void Redraw()
        {
            Purge();
            foreach (var label in new List<Label>(labels.Values))
                if (label.Tmp != null && label.Tmp.isActiveAndEnabled) label.Tmp.ForceMeshUpdate(false, true);
            ResetDirection();
            RemoveStale();
        }

        // Not every label gets its text set again after a switch: hidden windows, copies and
        // prefabs can keep the right-to-left flag. Arabic/Hebrew text (the language menu) keeps it.
        static void ResetDirection()
        {
            foreach (var tmp in Resources.FindObjectsOfTypeAll<TMP_Text>())
                if (tmp != null && tmp.isRightToLeftText && !RtlText.HasRtl(tmp.text ?? ""))
                    tmp.isRightToLeftText = false;
        }

        // English needs no extra atlas, so TMP can leave the old Arabic/Hebrew sub mesh on screen.
        // The rtl atlases hold no other characters: under a label without such text it is stale.
        // TMP creates a new one when it is needed again.
        static void RemoveStale()
        {
            foreach (var part in Resources.FindObjectsOfTypeAll<TMP_SubMeshUI>())
            {
                if (part == null || part.fontAsset == null || !part.fontAsset.name.EndsWith(" rtl")) continue;
                var parent = part.transform.parent;
                var owner = parent == null ? null : parent.GetComponent<TMP_Text>();
                if (owner == null) continue;
                bool hidden = owner.gameObject.activeInHierarchy && (!owner.enabled
                    || owner.maxVisibleCharacters == 0
                    || owner.textInfo != null && owner.textInfo.characterCount == 0);
                if (hidden || !RtlText.HasRtl(owner.text)) UnityEngine.Object.Destroy(part.gameObject);
            }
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

        // Not LocalizeAll(true): forcing also runs Localize components the game has switched off,
        // and their leftover terms can overwrite labels (BGM and SE became "Screen Resolution").
        static void Relocalize()
        {
            foreach (var item in Resources.FindObjectsOfTypeAll<I2.Loc.Localize>())
                if (item != null && item.enabled) item.OnLocalize(true);
            // Tell the game's own listeners, as LocalizeAll would.
            var listeners = AccessTools.Property(typeof(I2.Loc.LocalizationManager), "OnLocalizeEvent")?.GetValue(null);
            listeners?.GetType().GetMethod("Invoke", Type.EmptyTypes)?.Invoke(listeners, null);
        }

        static void Apply()
        {
            if (active)
            {
                Relocalize();
                Relabel("English", GameLanguage.Current);
            }
            RefreshAll();
        }

        class Label
        {
            public TMP_Text Tmp;
            public Text Ui;
            public string Input, Original, Shown;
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

        class Layout { public TMP_Text Label; public bool Mirrored; public float Spacing, Lifted; public HorizontalAlignmentOptions Alignment; }
        static readonly Dictionary<IntPtr, Layout> layouts = new Dictionary<IntPtr, Layout>();

        static string Direct(IntPtr id, TMP_Text tmp, string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            try
            {
                bool rtl = RtlText.HasRtl(text);
                var result = text;
                // Already shaped text still needs the right-to-left settings on this label.
                if (rtl && !arranged.Contains(text) && !RtlText.IsShaped(text))
                {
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
                if (!rtl)
                {
                    // A copy of a right-to-left label keeps the flag and would show this text backwards.
                    if (tmp.isRightToLeftText) tmp.isRightToLeftText = false;
                    return;
                }
                layouts[id] = layout = new Layout { Label = tmp, Spacing = tmp.characterSpacing };
            }
            // Only this plugin needs the flag: the game has no right-to-left language of its own.
            tmp.isRightToLeftText = rtl;
            tmp.characterSpacing = rtl ? 0f : layout.Spacing;

            if (rtl) JoinLayer.Track(tmp);
            if (rtl && active && GameLanguage.RightToLeft) Raise(layout, Lift(tmp));
            if (!rtl)
            {
                Unmirror(layout);
                Raise(layout, 0f);
                JoinLayer.Forget(tmp);
                layouts.Remove(id);
            }
        }

        static HorizontalAlignmentOptions Flip(HorizontalAlignmentOptions alignment) =>
            alignment == HorizontalAlignmentOptions.Left ? HorizontalAlignmentOptions.Right
            : alignment == HorizontalAlignmentOptions.Right ? HorizontalAlignmentOptions.Left : alignment;

        static void Unmirror(Layout layout)
        {
            if (!layout.Mirrored) return;
            layout.Label.horizontalAlignment = layout.Alignment;
            layout.Mirrored = false;
        }

        // Moves the text up inside its label without changing the label itself.
        static void Raise(Layout layout, float amount)
        {
            float change = amount - layout.Lifted;
            if (Mathf.Abs(change) < 0.5f) return;
            var margin = layout.Label.margin; // left, top, right, bottom
            margin.y -= change;
            margin.w += change;
            layout.Label.margin = margin;
            layout.Lifted = amount;
        }

        // Arabic letters reach lower than Latin ones and can slip under a frame below a bottom-aligned label.
        // The offset depends only on the label's settings, never on the word, so the text cannot jump.
        static float Lift(TMP_Text tmp)
        {
            if (tmp.verticalAlignment == VerticalAlignmentOptions.Bottom) return tmp.fontSize * 0.25f;
            // A one-line, top-aligned box lower than its font, directly inside a mask: the
            // baseline sits on the mask's edge (character names in the training list).
            if (tmp.verticalAlignment != VerticalAlignmentOptions.Top
                || tmp.rectTransform.rect.height >= tmp.fontSize * 1.1f) return 0f;
            var parent = tmp.transform.parent;
            bool masked = parent != null
                && (parent.GetComponent<Mask>() != null || parent.GetComponent<RectMask2D>() != null);
            return masked ? tmp.fontSize * 0.3f : 0f;
        }

        // Only paragraphs are mirrored. The game's UI itself is not, so a flipped one-line label
        // grows into the slider, button or icon next to it. The line count is known after layout,
        // and I2 may put the old alignment back at any time, so this runs every frame.
        static void Realign()
        {
            bool allowed = active && GameLanguage.RightToLeft;
            foreach (var layout in layouts.Values)
            {
                var tmp = layout.Label;
                if (tmp == null) continue;
                Raise(layout, allowed ? Lift(tmp) : 0f);
                if (!allowed || tmp.textInfo == null || tmp.textInfo.lineCount < 2
                    || tmp.text.Length < 40 && tmp.text.IndexOf('\n') < 0)
                {
                    Unmirror(layout);
                    continue;
                }
                var alignment = tmp.horizontalAlignment;
                if (!layout.Mirrored || alignment != Flip(layout.Alignment)) layout.Alignment = alignment;
                layout.Mirrored = Flip(layout.Alignment) != layout.Alignment;
                if (layout.Mirrored && alignment != Flip(layout.Alignment))
                    tmp.horizontalAlignment = Flip(layout.Alignment);
            }
        }

        static string Process(IntPtr id, TMP_Text tmp, Text ui, string text)
        {
            if (busy) return text;
            if (string.IsNullOrEmpty(text))
            {
                if (tmp != null) JoinLayer.Forget(tmp);
                return text;
            }
            bool readBack = labels.TryGetValue(id, out var old) && old.Shown == text;
            var original = readBack ? old.Original : text;
            var input = readBack ? old.Input : text;
            if (tmp != null) Fonts.Apply(tmp);
            var translated = Handle(original);
            var shown = Direct(id, tmp, translated);
            labels[id] = new Label { Tmp = tmp, Ui = ui, Input = input, Original = original, Shown = shown };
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
                label.Input = null; // a language change or F9: Text Animator has to re-read it
                busy = true;
                try { label.Current = shown; }
                finally { busy = false; }
            }
        }

        public class Watcher : MonoBehaviour
        {
            float next;
            string scene;
            bool joinFailed;
            public Watcher(IntPtr pointer) : base(pointer) { }

            // After the game's scripts and before drawing, so that new labels do not visibly move.
            void LateUpdate() => Realign();

            void Update()
            {
                var keyboard = UnityEngine.InputSystem.Keyboard.current;
                if (keyboard != null && keyboard.f9Key.wasPressedThisFrame)
                {
                    requested = true;
                    Textures.Reload();
                }
                if (keyboard != null && keyboard.f8Key.wasPressedThisFrame)
                    try
                    {
                        var lines = new List<string>();
                        JoinLayer.Report(line =>
                        {
                            self.Log.LogWarning(line);
                            // One entry per line, even when the label text has line breaks.
                            lines.Add(line.ToString().Replace("\r", "").Replace("\n", "\\n"));
                        }, joinFailed);
                        Directory.CreateDirectory(root);
                        var file = Path.Combine(root, "F8_dump.txt");
                        File.WriteAllLines(file, lines);
                        self.Log.LogWarning("F8: saved to " + file);
                    }
                    catch (Exception e) { self.Log.LogError("F8: " + e); }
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
                CheckLanguage();
                if (redrawIn > 0 && --redrawIn == 0)
                    try { Redraw(); }
                    catch (Exception e) { self.Log.LogError("Redraw: " + e); }
                // Labels can be filled or shown again long after the switch, so keep checking.
                if (GameLanguage.RightToLeft) usedRtl = true;
                if (usedRtl && Time.unscaledTime >= nextCleanup)
                {
                    nextCleanup = Time.unscaledTime + 0.25f;
                    try { RemoveStale(); }
                    catch (Exception e) { usedRtl = false; self.Log.LogError("Cleanup: " + e); }
                }
                try { if (!joinFailed) JoinLayer.Update(); }
                catch (Exception e)
                {
                    joinFailed = true;
                    self.Log.LogError("JoinLayer: " + e);
                    // Nothing updates the layers any more, so none may stay on screen.
                    try { JoinLayer.Clear(); }
                    catch (Exception cleanup) { self.Log.LogError("JoinLayer cleanup: " + cleanup); }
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
