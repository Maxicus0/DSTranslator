using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace DSTranslator
{
    class Translations
    {
        static readonly Regex Numbers = new Regex(@"<[^>]*>|\{[^}]*\}|(\d+(?:[.,]\d+)*)");

        readonly string path;
        readonly HashSet<string> dumped = new HashSet<string>();
        readonly Dictionary<string, string> byKey = new Dictionary<string, string>();
        readonly Dictionary<string, string> plain = new Dictionary<string, string>();
        readonly Dictionary<string, string> byText = new Dictionary<string, string>();
        readonly List<string> added = new List<string>();
        readonly Dictionary<string, Template> templates = new Dictionary<string, Template>();
        DateTime stamp;

        public int Pending => added.Count;
        public bool Changed => File.GetLastWriteTimeUtc(path) != stamp;

        public Translations(string file)
        {
            path = file;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            if (!File.Exists(path)) File.WriteAllText(path, "", new UTF8Encoding(false));
            stamp = File.GetLastWriteTimeUtc(path);
            foreach (var line in File.ReadAllText(path, Encoding.UTF8).Split('\n')) Parse(line.TrimEnd('\r'));
        }

        static List<string> Split(string line)
        {
            var parts = new List<string>();
            int start = 0;
            for (int i = 0; i < line.Length && parts.Count < 2; i++)
            {
                if (line[i] == '\\') { i++; continue; }
                if (line[i] != '=') continue;
                parts.Add(Unescape(line.Substring(start, i - start)));
                start = i + 1;
            }
            parts.Add(Unescape(line.Substring(start)));
            return parts;
        }

        static bool Done(string original, string translation) =>
            translation.Length > 0 && translation != original;

        static readonly Regex PresentationForms = new Regex("[\uFB50-\uFD3D\uFDF0-\uFDFC\uFE70-\uFEFC]+");

        static string Compose(string s)
        {
            try
            {
                // Pasted presentation forms and ligatures (e.g. U+FDF2) go back to plain letters,
                // so that they are shaped like any other Arabic text.
                return PresentationForms.Replace(s.Normalize(NormalizationForm.FormC),
                    m => m.Value.Normalize(NormalizationForm.FormKC));
            }
            catch (ArgumentException) { return s; }
        }

        void Parse(string line)
        {
            if (line.Length == 0) return;
            var p = Split(line);
            if (p.Count == 3)
            {
                dumped.Add(p[0]);
                var translation = Compose(p[2]);
                if (!Done(p[1], translation)) return;
                byKey[p[0]] = translation;
                AddText(p[1], translation);
            }
            else if (p.Count == 2)
            {
                var translation = Compose(p[1]);
                if (translation.Length > 0 && p[0] != translation) { plain[p[0]] = translation; AddText(p[0], translation); }
            }
        }

        public string ForTerm(string key, string english)
        {
            if (byKey.TryGetValue(key, out var found) || plain.TryGetValue(key, out found)) return found;
            var result = Translate(english, false);
            return result == english ? null : result;
        }

        public string Translate(string text, bool patterns = true)
        {
            if (byText.TryGetValue(text, out var exact)) return exact;

            var values = new List<string>();
            var template = Numbers.Replace(text, m =>
            {
                if (!m.Groups[1].Success) return m.Value;
                values.Add(m.Value);
                return "{#" + (values.Count - 1) + "}";
            });
            if (!byText.TryGetValue(template, out var found)) return patterns ? Fill(text) : text;
            for (int i = 0; i < values.Count; i++)
                found = found.Replace("{#" + i + "}", values[i]);
            return found;
        }

        static readonly Regex Parameter = new Regex(@"\{\d+(?::[^{}]*)?\}");
        static readonly Regex Tags = new Regex(@"<[^>]*>");

        class Template { public Regex Pattern; public string[] Names; public string Head, Tail, To; }

        void AddText(string original, string translation)
        {
            byText[original] = translation;
            var names = Parameter.Matches(original);
            if (names.Count == 0 || names.Count > 3) return;
            var literals = Parameter.Split(original);
            int letters = 0;
            foreach (var part in literals)
                foreach (var c in Tags.Replace(part, "")) if (char.IsLetter(c)) letters++;
            if (letters < 2) return;
            var group = letters >= 8 ? "(.+?)" : @"([^\s<]*\d[^\s<]*)";
            var pattern = new StringBuilder("^");
            for (int i = 0; i < literals.Length; i++)
            {
                if (i > 0) pattern.Append(group);
                pattern.Append(Regex.Escape(literals[i]));
            }
            var found = new string[names.Count];
            for (int i = 0; i < found.Length; i++) found[i] = names[i].Value;
            templates[original] = new Template
            {
                Pattern = new Regex(pattern.Append('$').ToString(), RegexOptions.Singleline),
                Names = found, Head = literals[0], Tail = literals[literals.Length - 1], To = translation
            };
        }

        string Fill(string text)
        {
            foreach (var t in templates.Values)
            {
                if (!text.StartsWith(t.Head, StringComparison.Ordinal)
                    || !text.EndsWith(t.Tail, StringComparison.Ordinal)) continue;
                var match = t.Pattern.Match(text);
                if (!match.Success) continue;
                return Parameter.Replace(t.To, p =>
                {
                    int at = Array.IndexOf(t.Names, p.Value);
                    return at < 0 ? p.Value : match.Groups[at + 1].Value;
                });
            }
            return text;
        }

        public void Add(string key, string english)
        {
            if (!dumped.Add(key)) return;
            if (plain.ContainsKey(key) || plain.ContainsKey(english)) return;
            var translation = ForTerm(key, english) ?? "";
            added.Add(Escape(key) + "=" + Escape(english) + "=" + Escape(translation));
            if (translation.Length > 0) { byKey[key] = translation; AddText(english, translation); }
        }

        public void Save()
        {
            if (added.Count == 0) return;
            bool edited = Changed;
            var text = new StringBuilder();
            using (var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Read, FileShare.ReadWrite))
                if (file.Length > 0)
                {
                    file.Seek(-1, SeekOrigin.End);
                    if (file.ReadByte() != '\n') text.Append('\n');
                }
            foreach (var line in added) text.Append(line).Append('\n');
            File.AppendAllText(path, text.ToString(), new UTF8Encoding(false));
            added.Clear();
            if (!edited) stamp = File.GetLastWriteTimeUtc(path);
        }

        static string Escape(string s) =>
            s.Replace("\\", "\\\\").Replace("\r", "\\r").Replace("\n", "\\n").Replace("=", "\\=");

        static string Unescape(string s)
        {
            var b = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\\' && i + 1 < s.Length)
                {
                    char n = s[++i];
                    c = n == 'n' ? '\n' : n == 'r' ? '\r' : n;
                }
                b.Append(c);
            }
            return b.ToString();
        }
    }
}
