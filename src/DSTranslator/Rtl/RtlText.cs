using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace DSTranslator
{
    static class RtlText
    {
        static readonly Regex Token = new Regex(@"<(/?)([A-Za-z#][^<>=\s/]*)[^<>]*>|\{[^{}]*\}|\\n|\r?\n|[\uD800-\uDBFF][\uDC00-\uDFFF]|[\s\S]");
        static readonly Regex Styles = new Regex(@"^(color|#.*|b|i|u|s|size|alpha|mark|material|font|link|uppercase)$", RegexOptions.IgnoreCase);

        class Style { public string Open, Name; public Style Parent; }
        class Unit { public string Text; public Style Style; public bool Rtl, Ltr, Atom, Break; }

        static readonly Dictionary<char, int> letters = new Dictionary<char, int>();

        static RtlText()
        {
            for (int i = 0; i < ArabicForms.Letters.GetLength(0); i++)
                letters[(char)ArabicForms.Letters[i, 0]] = i;
        }

        public static bool HasRtl(string s)
        {
            foreach (var c in s)
                if (c >= '\u0590' && c <= '\u08FF' || c >= '\uFB1D' && c <= '\uFDFF' || c >= '\uFE70' && c <= '\uFEFC') return true;
            return false;
        }

        public static bool IsShaped(string s)
        {
            foreach (var c in s)
                if (c >= '\uFB50' && c <= '\uFD3D' || c >= '\uFE70' && c <= '\uFEFC') return true;
            return false;
        }

        public static string Arrange(string text, bool visual)
        {
            var result = new StringBuilder(text.Length + 16);
            var open = new List<Style>();
            var line = new List<Unit>();
            foreach (var unit in Parse(text))
            {
                if (!unit.Break) { line.Add(unit); continue; }
                Write(result, open, Order(Shape(line), visual));
                Write(result, open, new List<Unit> { unit });
                line.Clear();
            }
            Write(result, open, Order(Shape(line), visual));
            SetStyle(result, open, null);
            return result.ToString();
        }

        static List<Unit> Parse(string text)
        {
            var closed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var matches = Token.Matches(text);
            foreach (Match m in matches)
                if (m.Groups[1].Value == "/") closed.Add(Name(m));
            var units = new List<Unit>();
            Style style = null;
            foreach (Match m in matches)
            {
                var v = m.Value;
                if (m.Groups[2].Success)
                {
                    var name = Name(m);
                    if (m.Groups[1].Value == "/")
                    {
                        for (var s = style; s != null; s = s.Parent)
                            if (s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) { style = s.Parent; break; }
                        continue;
                    }
                    if (closed.Contains(name) || Styles.IsMatch(name))
                    {
                        style = new Style { Open = v, Name = name, Parent = style };
                        continue;
                    }
                }
                var unit = new Unit { Text = v, Style = style, Atom = v.Length > 1 && !char.IsSurrogate(v[0]) };
                unit.Break = v == "\n" || v == "\r\n" || v == "\\n" || v.StartsWith("<br", StringComparison.OrdinalIgnoreCase);
                if (unit.Atom) unit.Ltr = v[0] == '{';
                else
                {
                    char c = v[0];
                    bool rtlBlock = c >= '\u0590' && c <= '\u08FF';
                    unit.Ltr = char.IsDigit(c) || char.IsLetter(c) && !rtlBlock;
                    unit.Rtl = !unit.Ltr && rtlBlock && (char.IsLetter(c) || c == '\u061F' || c == '\u061B');
                }
                units.Add(unit);
            }
            return units;
        }

        static string Name(Match m) => m.Groups[2].Value.StartsWith("#") ? "color" : m.Groups[2].Value;

        static char Char(Unit u) => u.Atom || u.Text.Length != 1 ? '\0' : u.Text[0];

        static int Joining(char c)
        {
            if (c == '\u0640' || c == '\u200D') return 2;
            if (!letters.TryGetValue(c, out var row)) return 0;
            return ArabicForms.Letters[row, 3] != 0 ? 2 : ArabicForms.Letters[row, 2] != 0 ? 1 : 0;
        }

        static List<Unit> Shape(List<Unit> line)
        {
            var source = line.FindAll(u =>
            {
                char c = Char(u);
                return !(c >= '\u064B' && c <= '\u065F' || c == '\u0670' || c >= '\u0591' && c <= '\u05C7' && c != '\u05BE'
                    || c >= '\u0610' && c <= '\u061A' || c >= '\u06D6' && c <= '\u06ED' && c != '\u06D5'
                    || c == '\u200E' || c == '\u200F');
            });
            var result = new List<Unit>(source.Count);
            bool joined = false;
            for (int i = 0; i < source.Count; i++)
            {
                var unit = source[i];
                char c = Char(unit);
                if (c == '\u200C' || c == '\u200D') { joined = c == '\u200D'; continue; }
                if (!letters.TryGetValue(c, out var row))
                {
                    joined = c == '\u0640';
                    result.Add(unit);
                    continue;
                }
                bool back = joined && Joining(c) != 0;
                char next = i + 1 < source.Count ? Char(source[i + 1]) : '\0';
                int code = 0;
                joined = false;
                if (c == '\u0644')
                    for (int k = 0; k < ArabicForms.LamAlef.GetLength(0); k++)
                        if (ArabicForms.LamAlef[k, 0] == next) code = ArabicForms.LamAlef[k, back ? 2 : 1];
                if (code != 0) i++;
                else
                {
                    joined = Joining(c) == 2 && Joining(next) != 0;
                    code = ArabicForms.Letters[row, back ? (joined ? 4 : 2) : (joined ? 3 : 1)];
                }
                result.Add(new Unit { Text = ((char)code).ToString(), Style = unit.Style, Rtl = true });
            }
            return result;
        }

        static List<Unit> Order(List<Unit> line, bool visual)
        {
            if (!line.Exists(u => u.Rtl))
            {
                foreach (var u in line) u.Ltr = true;
            }
            else
            {
                for (int i = 0; i < line.Count; i++)
                {
                    char c = Char(line[i]);
                    if (c == '%' && i > 0 && char.IsDigit(Char(line[i - 1]))) line[i].Ltr = true;
                    if ((c == '+' || c == '-') && i + 1 < line.Count && char.IsDigit(Char(line[i + 1]))) line[i].Ltr = true;
                }
                ResolveBrackets(line);
                for (int i = 0; i < line.Count; i++)
                {
                    if (line[i].Ltr || line[i].Rtl) continue;
                    int end = i;
                    while (end < line.Count && !line[end].Ltr && !line[end].Rtl) end++;
                    if (i > 0 && line[i - 1].Ltr && end < line.Count && line[end].Ltr)
                        for (int k = i; k < end; k++) line[k].Ltr = true;
                    i = end - 1;
                }
                const string mirror = "()[]{}<>\u00AB\u00BB";
                foreach (var u in line)
                {
                    int at = u.Ltr || Char(u) == '\0' ? -1 : mirror.IndexOf(Char(u));
                    if (at >= 0) u.Text = mirror[at ^ 1].ToString();
                }
            }
            for (int i = 0; i < line.Count; i++)
            {
                if (!line[i].Ltr) continue;
                int end = i;
                while (end < line.Count && line[end].Ltr) end++;
                line.Reverse(i, end - i);
                i = end - 1;
            }
            if (visual) line.Reverse();
            return line;
        }

        // A bracket pair must be resolved as a whole: in "Potion (HP)" both brackets belong to the
        // Latin run, while in "<Arabic> (MAX)" both belong to the right-to-left text and are mirrored.
        static void ResolveBrackets(List<Unit> line)
        {
            var open = new List<int>();
            for (int i = 0; i < line.Count; i++)
            {
                char c = Char(line[i]);
                if (c == '(' || c == '[' || c == '{') { open.Add(i); continue; }
                if (c != ')' && c != ']' && c != '}') continue;
                char partner = c == ')' ? '(' : c == ']' ? '[' : '{';
                int at = open.FindLastIndex(k => Char(line[k]) == partner);
                if (at < 0) continue;
                int start = open[at];
                open.RemoveRange(at, open.Count - at);
                var inside = line.GetRange(start + 1, i - start - 1);
                bool rtl = inside.Exists(u => u.Rtl);
                if (!rtl && !inside.Exists(u => u.Ltr)) continue;
                bool latin = false;
                for (int k = start - 1; k >= 0 && !rtl; k--)
                {
                    if (line[k].Rtl) break;
                    if (char.IsLetter(Char(line[k]))) { latin = true; break; }
                }
                // Marked either way, so that the neutral rule below cannot split the pair.
                if (latin) line[start].Ltr = line[i].Ltr = true;
                else line[start].Rtl = line[i].Rtl = true;
            }
        }

        static void Write(StringBuilder result, List<Style> open, List<Unit> units)
        {
            foreach (var u in units)
            {
                SetStyle(result, open, u.Style);
                result.Append(u.Text);
            }
        }

        static void SetStyle(StringBuilder result, List<Style> open, Style style)
        {
            var wanted = new List<Style>();
            for (var s = style; s != null; s = s.Parent) wanted.Insert(0, s);
            int same = 0;
            while (same < open.Count && same < wanted.Count && open[same] == wanted[same]) same++;
            for (int i = open.Count - 1; i >= same; i--)
            {
                result.Append("</").Append(open[i].Name).Append('>');
                open.RemoveAt(i);
            }
            for (int i = same; i < wanted.Count; i++)
            {
                result.Append(wanted[i].Open);
                open.Add(wanted[i]);
            }
        }
    }
}
