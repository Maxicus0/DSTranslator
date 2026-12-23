using System.Collections.Generic;
using System;
using I2.Loc;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;

namespace DSTranslator
{
    static class GameLanguage
    {
        public static readonly List<string> Names = new List<string>();
        public static string Current;
        public static bool RightToLeft => Current != null && RtlText.HasRtl(Current);
        static readonly HashSet<string> own = new HashSet<string>();

        static readonly Dictionary<string, string> native = new Dictionary<string, string>
        {
            { "English", "English" }, { "Korean", "한국어" }, { "Japanese", "日本語" }, { "Chinese", "简体中文" },
            { "Chinese (Taiwan)", "繁體中文" }, { "Spain", "español" }, { "Spanish", "español" },
            { "Portuguese", "Português" }, { "Thai", "ไทย" }
        };

        static readonly Dictionary<string, string> english = new Dictionary<string, string>();
        static bool working;
        static int ready;
        public static bool Added;

        static int Index(LanguageSourceData source, string language)
        {
            for (int i = 0; i < source.mLanguages.Count; i++)
                if (source.mLanguages[i].Name == language) return i;
            return -1;
        }

        static void Set(Il2CppStringArray array, int index, string value)
        {
            if (index < 0 || index >= array.Length) throw new ArgumentOutOfRangeException(nameof(index));
            var slot = IntPtr.Add(array.Pointer, (4 + index) * IntPtr.Size);
            IL2CPP.il2cpp_gc_wbarrier_set_field(array.Pointer, slot, IL2CPP.ManagedStringToIl2Cpp(value));
        }

        public static void Ensure()
        {
            if (working) return;
            working = true;
            try
            {
                LocalizationManager.InitializeIfNeeded();
                var sources = LocalizationManager.Sources;
                if (sources == null || sources.Count == ready) return;
                for (int s = 0; s < sources.Count; s++)
                {
                    var source = sources[s];
                    if (Index(source, "English") < 0 || source.mTerms.Count == 0) continue;
                    var fresh = new List<string>();
                    foreach (var name in Names)
                    {
                        if (Index(source, name) >= 0) continue;
                        source.AddLanguage(name, name == LanguageFolders.Default ? "ru" : "");
                        own.Add(source.Pointer + "|" + name);
                        fresh.Add(name);
                    }
                    if (fresh.Count == 0) continue;
                    for (int t = 0; t < source.mTerms.Count; t++)
                    {
                        var term = source.mTerms[t];
                        if (!native.TryGetValue(term.Term, out var title)) continue;
                        for (int i = 0; i < term.Languages.Length && i < source.mLanguages.Count; i++)
                            if (!Names.Contains(source.mLanguages[i].Name)) Set(term.Languages, i, title);
                    }
                    foreach (var name in fresh)
                    {
                        if (source.ContainsTerm(name)) continue;
                        var names = source.AddTerm(name).Languages;
                        for (int i = 0; i < names.Length; i++) Set(names, i, name);
                    }
                    int en = Index(source, "English");
                    for (int t = 0; t < source.mTerms.Count; t++)
                    {
                        var term = source.mTerms[t];
                        if (Names.Contains(term.Term)) continue;
                        foreach (var name in fresh) Set(term.Languages, Index(source, name), term.Languages[en]);
                    }
                    ready = sources.Count;
                    Added = true;
                }
            }
            finally { working = false; }
        }

        public static bool Ready => ready > 0;

        public static Retranslator Between(string from, string to)
        {
            var map = new Retranslator();
            var sources = LocalizationManager.Sources;
            for (int s = 0; s < sources.Count; s++)
            {
                var source = sources[s];
                int a = Index(source, from), b = Index(source, to);
                if (a < 0 || b < 0) continue;
                for (int t = 0; t < source.mTerms.Count; t++)
                {
                    var term = source.mTerms[t];
                    var languages = term.Languages;
                    if (Names.Contains(term.Term) || languages == null || a >= languages.Length || b >= languages.Length) continue;
                    var old = languages[a];
                    if (string.IsNullOrEmpty(old) && from == "English") english.TryGetValue(term.Term, out old);
                    map.Add(old, languages[b]);
                }
            }
            return map;
        }

        public static IEnumerator<bool> Fill(Translations data, string name)
        {
            var sources = LocalizationManager.Sources;
            for (int s = 0; s < sources.Count; s++)
            {
                var source = sources[s];
                int en = Index(source, "English"), ru = Index(source, name);
                if (en < 0 || ru < 0 || !own.Contains(source.Pointer + "|" + name)) continue;
                int ko = Index(source, "Korean");
                for (int t = 0; t < source.mTerms.Count; t++)
                {
                    var term = source.mTerms[t];
                    var languages = term.Languages;
                    if (Names.Contains(term.Term) || languages == null || en >= languages.Length) continue;
                    var text = languages[en];
                    if (!string.IsNullOrWhiteSpace(text)) english[term.Term] = text;
                    if (english.TryGetValue(term.Term, out text))
                    {
                        data.Add(term.Term, text);
                        Set(languages, ru, data.ForTerm(term.Term, text) ?? text);
                    }
                    else if (ko >= 0 && ko < languages.Length)
                    {
                        var korean = languages[ko];
                        Set(languages, ru, data.ForTerm(term.Term, korean) ?? korean);
                    }
                    yield return true;
                }
            }
        }
    }
}
