using System;
using System.Collections.Generic;
using System.IO;

namespace DSTranslator
{
    static class LanguageFolders
    {
        public const string Default = "Русский", Dump = "Dump";

        static readonly HashSet<string> taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "English", "Korean", "Japanese", "Chinese", "Chinese (Taiwan)", "Spain", "Spanish", "Portuguese",
            "Thai", "한국어", "日本語", "简体中文", "繁體中文", "español", "Português", "ไทย"
        };

        public static string TextFile(string root, string name) =>
            Path.Combine(root, "Text", name, "translation.txt");

        public static List<string> Discover(string root, Action<string> skipped)
        {
            var found = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var kind in new[] { "Text", "Texture" })
            {
                var folder = Path.Combine(root, kind);
                if (!Directory.Exists(folder)) continue;
                foreach (var sub in Directory.GetDirectories(folder))
                {
                    var name = Path.GetFileName(sub);
                    if (name.Equals(Dump, StringComparison.OrdinalIgnoreCase) || name.StartsWith(".")) continue;
                    if (taken.Contains(name)) skipped(name);
                    else found.Add(name);
                }
            }
            if (found.Count == 0) found.Add(Default);
            foreach (var name in found)
            {
                Directory.CreateDirectory(Path.Combine(root, "Text", name));
                Directory.CreateDirectory(Path.Combine(root, "Texture", name));
            }
            return new List<string>(found);
        }
    }
}
