using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine.SceneManagement;

namespace DSTranslator
{
    static class FontGuard
    {
        const string Intro = "IntroScene";
        static bool marked, pending;
        static int intro;
        static int preloaded;
        static int attempted;
        static readonly HashSet<string> keep = new HashSet<string>();
        static Type manager;
        static MethodInfo apply, applyName;

        public static void Install(Harmony harmony)
        {
            manager = AccessTools.TypeByName("NSP.DS.LanguageFontManager");
            apply = Find(manager, "ApplyLanguage", p => p.Length == 1 && p[0].ParameterType.IsEnum);
            applyName = Find(manager, "ApplyLanguage", p => p.Length == 1 && p[0].ParameterType == typeof(string));
            if (apply == null || applyName == null)
            {
                Plugin.Warn("шрифты игры: LanguageFontManager.ApplyLanguage не найден, защита от зависания выключена");
                return;
            }
            harmony.Patch(apply, prefix: new HarmonyMethod(typeof(FontGuard), nameof(BeforeApply)));

            var register = Find(manager, "RegisterFontInTmpManagers", p => p.Length == 1);
            var update = Find(manager, "UpdateTmpGlobalSettings", p => p.Length == 3);
            if (register != null && update != null)
            {
                harmony.Patch(register, postfix: new HarmonyMethod(typeof(FontGuard), nameof(AfterRegister)));
                harmony.Patch(update, postfix: new HarmonyMethod(typeof(Fonts), nameof(Fonts.Share)));
            }

            try
            {
                var collect = Find(manager, "CollectNeededGuids", p => p.Length == 3);
                var scene = AccessTools.TypeByName("IntroScene");
                Type routine = null;
                if (scene != null)
                    foreach (var nested in scene.GetNestedTypes(AccessTools.all))
                        if (nested.Name.Contains("InternalLoadIngameSceneRt")) routine = nested;
                var step = Find(routine, "MoveNext", p => p.Length == 0);
                if (collect == null || step == null)
                {
                    Plugin.Warn("шрифты игры: предзагрузка недоступна (CollectNeededGuids="
                        + (collect != null) + ", MoveNext=" + (step != null) + ")");
                    return;
                }
                harmony.Patch(collect, postfix: new HarmonyMethod(typeof(FontGuard), nameof(AfterCollect)));
                harmony.Patch(step, prefix: new HarmonyMethod(typeof(FontGuard), nameof(BeforeLoadScene)));
            }
            catch (Exception e) { Plugin.Warn("шрифты игры: предзагрузка недоступна: " + e.Message); }
        }

        static MethodInfo Find(Type type, string name, Predicate<ParameterInfo[]> fits) =>
            type == null ? null : AccessTools.GetDeclaredMethods(type)
                .Find(m => m.Name == name && fits(m.GetParameters()));

        public static void Frame(string scene)
        {
            if (scene == Intro)
            {
                intro = SceneManager.GetActiveScene().GetHashCode();
                marked = true;
                return;
            }
            if (!pending) return;
            pending = false;
            try
            {
                var language = I2.Loc.LocalizationManager.CurrentLanguage;
                applyName.Invoke(null, new object[] { language });
            }
            catch (Exception e) { Plugin.Warn("шрифты игры: отложенная смена не удалась: " + e); }
        }

        static void BeforeLoadScene()
        {
            var current = SceneManager.GetActiveScene();
            if (current.name != Intro || attempted == current.GetHashCode()) return;
            attempted = current.GetHashCode();
            try
            {
                Preload();
                preloaded = attempted;
                Fonts.Share();
            }
            catch (Exception e)
            {
                Plugin.Warn("шрифты игры: предзагрузка не удалась: " + e);
            }
        }

        static void Preload()
        {
            var initialize = Find(manager, "Initialize", p => p.Length == 0);
            var getSettings = Find(manager, "GetSettings", p => p.Length == 0);
            var collect = Find(manager, "CollectNeededGuids", p => p.Length == 3);
            var load = Find(manager, "EnsureFontLoaded", p => p.Length == 1);
            initialize?.Invoke(null, null);
            var settings = getSettings.Invoke(null, null);
            var getEntry = Find(settings.GetType(), "GetEntry", p => p.Length == 1 && p[0].ParameterType.IsEnum);
            var all = new HashSet<string>();
            foreach (var language in Enum.GetValues(getEntry.GetParameters()[0].ParameterType))
            {
                var entry = getEntry.Invoke(settings, new[] { language });
                if (entry == null) continue;
                var guids = (Il2CppSystem.Collections.Generic.HashSet<string>)
                    collect.Invoke(null, new[] { settings, entry, language });
                var item = guids.GetEnumerator();
                while (item.MoveNext()) all.Add(item.Current);
            }
            foreach (var guid in all)
            {
                load.Invoke(null, new object[] { guid });
            }
            keep.Clear();
            keep.UnionWith(all);
        }

        static void AfterRegister(TMPro.TMP_FontAsset __0) => Fonts.Remember(__0);

        static void AfterCollect(Il2CppSystem.Collections.Generic.HashSet<string> __result)
        {
            if (__result == null) return;
            foreach (var guid in keep) __result.Add(guid);
        }

        static bool BeforeApply()
        {
            int current = SceneManager.GetActiveScene().GetHashCode();
            if (!marked || current != intro || preloaded == current) return true;
            pending = true;
            return false;
        }
    }
}
