using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace DSTranslator
{
    class Retranslator
    {
        static readonly Regex Parameter = new Regex(@"\{[^{}]*\}");
        readonly Dictionary<string, string> exact = new Dictionary<string, string>();
        readonly List<(string Head, string Tail, Lazy<Regex> Pattern, string[] Names, string To)> templates =
            new List<(string, string, Lazy<Regex>, string[], string)>();

        public void Add(string from, string to)
        {
            if (string.IsNullOrEmpty(from) || string.IsNullOrEmpty(to) || exact.ContainsKey(from)) return;
            exact[from] = to;
            var names = Parameter.Matches(from).Cast<Match>().Select(m => m.Value).ToArray();
            if (names.Length == 0 || names.Length > 3) return;
            var literals = Parameter.Split(from);
            if (literals.Sum(part => part.Count(char.IsLetter)) < 3) return;
            var pattern = "^" + string.Join("(.+?)", literals.Select(Regex.Escape)) + "$";
            templates.Add((literals[0], literals[literals.Length - 1],
                new Lazy<Regex>(() => new Regex(pattern, RegexOptions.Singleline)), names, to));
        }

        public string Translate(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            if (exact.TryGetValue(text, out var found)) return found;
            foreach (var (head, tail, pattern, names, to) in templates)
            {
                if (!text.StartsWith(head, StringComparison.Ordinal) || !text.EndsWith(tail, StringComparison.Ordinal)) continue;
                var match = pattern.Value.Match(text);
                if (!match.Success) continue;
                return Parameter.Replace(to, p =>
                {
                    int at = Array.IndexOf(names, p.Value);
                    return at < 0 ? p.Value : match.Groups[at + 1].Value;
                });
            }
            return text;
        }
    }
}
