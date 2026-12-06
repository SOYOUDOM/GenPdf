using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AIAPdfEngine.Kernel.Colors;

namespace AIAPdfEngine.Html;

public sealed class CssDeclaration
{
    public string Property = "";
    public string Value = "";
    public bool Important;
}

public sealed class CssRule
{
    public CssSelector Selector = null!;
    public List<CssDeclaration> Declarations = new();
    public int Order;
}

public sealed class CssPageRule
{
    public string? Pseudo; // first, left, right
    public List<CssDeclaration> Declarations = new();
    public Dictionary<string, List<CssDeclaration>> MarginBoxes = new(); // top-center, bottom-right ...
}

public sealed class CssStyleSheet
{
    public List<CssRule> Rules { get; } = new();
    public List<CssPageRule> PageRules { get; } = new();
    public List<List<CssDeclaration>> FontFaces { get; } = new();
    public List<string> Imports { get; } = new();
}

/// <summary>Parses CSS text (comments, rules, @media print/all, @page with margin boxes, @font-face, @import).</summary>
public static class CssParser
{
    private static int _order;

    public static CssStyleSheet Parse(string css, CssStyleSheet? into = null) => Parse(css, into, "print");

    /// <summary>Parses CSS for a media type ("print" like Chrome's print-to-PDF, "screen" like iText pdfHTML's default).</summary>
    public static CssStyleSheet Parse(string css, CssStyleSheet? into, string medium)
    {
        var sheet = into ?? new CssStyleSheet();
        ParseBlock(StripComments(css), sheet, medium);
        return sheet;
    }

    /// <summary>Whether a media query list (of a @media rule or a media attribute) applies to the medium.</summary>
    internal static bool MediaMatches(string? query, string medium)
    {
        var media = (query ?? "").Trim().ToLowerInvariant();
        if (media.Length == 0 || media.Contains("all")) return true;
        if (media.Contains(medium)) return !media.Contains("not " + medium);
        // queries without a media type ("(min-width: ...)") apply; other types (screen / print / speech) do not
        return !media.Contains("screen") && !media.Contains("print") && !media.Contains("speech");
    }

    /// <summary>
    /// Removes comments outside strings. An unterminated comment runs to the end of the style sheet (CSS Syntax 3), so a
    /// typo like <c>/* PAGE /</c> drops all the rules after it, exactly as in browsers.
    /// </summary>
    internal static string StripComments(string css)
    {
        if (!css.Contains("/*")) return css;
        var sb = new System.Text.StringBuilder(css.Length);
        for (int i = 0; i < css.Length; i++)
        {
            char c = css[i];
            if (c is '"' or '\'')
            {
                int j = i + 1;
                while (j < css.Length && css[j] != c && css[j] != '\n') j += css[j] == '\\' ? 2 : 1;
                int end = Math.Min(css.Length, j + 1);
                sb.Append(css, i, end - i);
                i = end - 1;
                continue;
            }
            if (c == '/' && i + 1 < css.Length && css[i + 1] == '*')
            {
                int e = css.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (e < 0) break;
                i = e + 1;
                continue;
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static void ParseBlock(string css, CssStyleSheet sheet, string medium)
    {
        int i = 0;
        while (i < css.Length)
        {
            while (i < css.Length && (char.IsWhiteSpace(css[i]) || css[i] == ';' || css[i] == '}')) i++;
            if (i >= css.Length) break;
            if (css[i] == '@')
            {
                int nameEnd = i + 1;
                while (nameEnd < css.Length && (char.IsLetterOrDigit(css[nameEnd]) || css[nameEnd] == '-')) nameEnd++;
                string at = css.Substring(i + 1, nameEnd - i - 1).ToLowerInvariant();
                int brace = IndexOfOutsideQuotes(css, '{', nameEnd), semi = IndexOfOutsideQuotes(css, ';', nameEnd);
                if (semi >= 0 && (brace < 0 || semi < brace))
                {
                    if (at == "import")
                    {
                        var m = Regex.Match(css.Substring(nameEnd, semi - nameEnd), @"(?:url\()?\s*['""]?([^'"")\s]+)['""]?\s*\)?");
                        if (m.Success) sheet.Imports.Add(m.Groups[1].Value);
                    }
                    i = semi + 1;
                    continue;
                }
                if (brace < 0) break;
                int end = MatchingBrace(css, brace);
                string prelude = css.Substring(nameEnd, brace - nameEnd).Trim();
                string body = css.Substring(brace + 1, Math.Max(0, end - brace - 1));
                switch (at)
                {
                    case "media":
                        if (MediaMatches(prelude, medium)) ParseBlock(body, sheet, medium);
                        break;
                    case "page":
                        sheet.PageRules.Add(ParsePage(prelude, body));
                        break;
                    case "font-face":
                        sheet.FontFaces.Add(ParseDeclarations(body));
                        break;
                    case "supports":
                        ParseBlock(body, sheet, medium);
                        break;
                }
                i = end + 1;
                continue;
            }
            int open = IndexOfOutsideQuotes(css, '{', i);
            if (open < 0) break;
            int close = MatchingBrace(css, open);
            string selectorText = css.Substring(i, open - i).Trim();
            var decls = ParseDeclarations(css.Substring(open + 1, Math.Max(0, close - open - 1)));
            foreach (var sel in SplitTopLevel(selectorText, ','))
            {
                var s = CssSelector.Parse(sel.Trim());
                if (s != null) sheet.Rules.Add(new CssRule { Selector = s, Declarations = decls, Order = _order++ });
            }
            i = close + 1;
        }
    }

    private static CssPageRule ParsePage(string prelude, string body)
    {
        var rule = new CssPageRule();
        var m = Regex.Match(prelude, @":(\w+)");
        if (m.Success) rule.Pseudo = m.Groups[1].Value.ToLowerInvariant();
        var plain = new StringBuilder();
        int i = 0;
        while (i < body.Length)
        {
            if (body[i] == '@')
            {
                int nameEnd = i + 1;
                while (nameEnd < body.Length && (char.IsLetterOrDigit(body[nameEnd]) || body[nameEnd] == '-')) nameEnd++;
                int brace = body.IndexOf('{', nameEnd);
                if (brace < 0) break;
                int end = MatchingBrace(body, brace);
                rule.MarginBoxes[body.Substring(i + 1, nameEnd - i - 1).ToLowerInvariant()] = ParseDeclarations(body.Substring(brace + 1, Math.Max(0, end - brace - 1)));
                i = end + 1;
                continue;
            }
            plain.Append(body[i++]);
        }
        rule.Declarations = ParseDeclarations(plain.ToString());
        return rule;
    }

    public static List<CssDeclaration> ParseDeclarations(string text)
    {
        var list = new List<CssDeclaration>();
        foreach (var part in SplitTopLevel(text, ';'))
        {
            int colon = part.IndexOf(':');
            if (colon <= 0) continue;
            var prop = part[..colon].Trim().ToLowerInvariant();
            var val = part[(colon + 1)..].Trim();
            bool important = false;
            var imp = Regex.Match(val, @"!\s*important\s*$", RegexOptions.IgnoreCase);
            if (imp.Success) { important = true; val = val[..imp.Index].Trim(); }
            if (prop.Length > 0 && val.Length > 0) list.Add(new CssDeclaration { Property = prop, Value = val, Important = important });
        }
        return list;
    }

    internal static List<string> SplitTopLevel(string s, char sep)
    {
        var parts = new List<string>();
        int depth = 0, start = 0;
        char quote = '\0';
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (quote != '\0') { if (c == quote && (i == 0 || s[i - 1] != '\\')) quote = '\0'; continue; }
            if (c == '"' || c == '\'') quote = c;
            else if (c == '(' || c == '[') depth++;
            else if (c == ')' || c == ']') depth--;
            else if (c == sep && depth == 0) { parts.Add(s[start..i]); start = i + 1; }
        }
        parts.Add(s[start..]);
        return parts.Where(p => p.Trim().Length > 0).ToList();
    }

    private static int IndexOfOutsideQuotes(string s, char target, int from)
    {
        char quote = '\0';
        for (int i = from; i < s.Length; i++)
        {
            char c = s[i];
            if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
            if (c == '"' || c == '\'') quote = c;
            else if (c == target) return i;
        }
        return -1;
    }

    private static int MatchingBrace(string s, int open)
    {
        int depth = 0;
        char quote = '\0';
        for (int i = open; i < s.Length; i++)
        {
            char c = s[i];
            if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
            if (c == '"' || c == '\'') quote = c;
            else if (c == '{') depth++;
            else if (c == '}' && --depth == 0) return i;
        }
        return s.Length;
    }
}

/// <summary>Selector: compound selectors joined by descendant / child / sibling combinators.</summary>
public sealed class CssSelector
{
    private sealed class Compound
    {
        public string? Tag;
        public string? Id;
        public List<string> Classes = new();
        public List<(string name, string op, string value)> Attrs = new();
        public List<(string name, string arg)> Pseudos = new();
        public char Combinator = ' '; // relation to the previous (left) compound
    }

    private readonly List<Compound> _parts = new();
    public (int a, int b, int c) Specificity { get; private set; }

    public static CssSelector? Parse(string text)
    {
        if (text.Contains("::") || Regex.IsMatch(text, @":(before|after|hover|focus|active|visited|placeholder|selection)\b")) return null;
        var sel = new CssSelector();
        int i = 0;
        char comb = ' ';
        while (i < text.Length)
        {
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i >= text.Length) break;
            if (text[i] == '>' || text[i] == '+' || text[i] == '~') { comb = text[i]; i++; continue; }
            var c = new Compound { Combinator = sel._parts.Count == 0 ? ' ' : comb };
            comb = ' ';
            while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] != '>' && text[i] != '+' && text[i] != '~')
            {
                char ch = text[i];
                if (ch == '*') { i++; continue; }
                if (ch == '#') { c.Id = ReadIdent(text, ref i, 1); continue; }
                if (ch == '.') { c.Classes.Add(ReadIdent(text, ref i, 1)); continue; }
                if (ch == '[')
                {
                    int e = text.IndexOf(']', i);
                    if (e < 0) return null;
                    var m = Regex.Match(text.Substring(i + 1, e - i - 1), @"^\s*([\w-]+)\s*(?:([~|^$*]?=)\s*['""]?(.*?)['""]?)?\s*$");
                    if (!m.Success) return null;
                    c.Attrs.Add((m.Groups[1].Value.ToLowerInvariant(), m.Groups[2].Value, m.Groups[3].Value));
                    i = e + 1;
                    continue;
                }
                if (ch == ':')
                {
                    string name = ReadIdent(text, ref i, 1).ToLowerInvariant();
                    string arg = "";
                    if (i < text.Length && text[i] == '(')
                    {
                        int e = text.IndexOf(')', i);
                        if (e < 0) return null;
                        arg = text.Substring(i + 1, e - i - 1).Trim();
                        i = e + 1;
                    }
                    c.Pseudos.Add((name, arg));
                    continue;
                }
                c.Tag = ReadIdent(text, ref i, 0).ToLowerInvariant();
                if (c.Tag.Length == 0) return null;
            }
            sel._parts.Add(c);
        }
        if (sel._parts.Count == 0) return null;
        int a = 0, b = 0, cc = 0;
        foreach (var p in sel._parts)
        {
            if (p.Id != null) a++;
            b += p.Classes.Count + p.Attrs.Count + p.Pseudos.Count;
            if (p.Tag != null) cc++;
        }
        sel.Specificity = (a, b, cc);
        return sel;
    }

    private static string ReadIdent(string s, ref int i, int skip)
    {
        i += skip;
        int st = i;
        while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '-' || s[i] == '_' || s[i] > 127)) i++;
        return s[st..i];
    }

    public bool Matches(HtmlNode node) => MatchFrom(node, _parts.Count - 1);

    private bool MatchFrom(HtmlNode node, int idx)
    {
        if (!MatchCompound(node, _parts[idx])) return false;
        if (idx == 0) return true;
        char comb = _parts[idx].Combinator;
        switch (comb)
        {
            case '>':
                return node.Parent != null && node.Parent.Tag != "#document" && MatchFrom(node.Parent, idx - 1);
            case '+':
            {
                var prev = PrevElement(node);
                return prev != null && MatchFrom(prev, idx - 1);
            }
            case '~':
                for (var prev = PrevElement(node); prev != null; prev = PrevElement(prev)) if (MatchFrom(prev, idx - 1)) return true;
                return false;
            default:
                for (var p = node.Parent; p != null && p.Tag != "#document"; p = p.Parent) if (MatchFrom(p, idx - 1)) return true;
                return false;
        }
    }

    private static HtmlNode? PrevElement(HtmlNode n)
    {
        if (n.Parent == null) return null;
        HtmlNode? prev = null;
        foreach (var c in n.Parent.Children)
        {
            if (c == n) return prev;
            if (!c.IsText) prev = c;
        }
        return null;
    }

    private static bool MatchCompound(HtmlNode n, Compound c)
    {
        if (n.IsText) return false;
        if (c.Tag != null && c.Tag != n.Tag) return false;
        if (c.Id != null && n.Id != c.Id) return false;
        foreach (var cl in c.Classes) if (!n.Classes.Contains(cl)) return false;
        foreach (var (name, op, value) in c.Attrs)
        {
            var v = n.Attr(name);
            if (v == null) return false;
            bool ok = op switch
            {
                "" => true,
                "=" => v == value,
                "~=" => v.Split(' ').Contains(value),
                "|=" => v == value || v.StartsWith(value + "-"),
                "^=" => v.StartsWith(value),
                "$=" => v.EndsWith(value),
                "*=" => v.Contains(value),
                _ => false
            };
            if (!ok) return false;
        }
        foreach (var (name, arg) in c.Pseudos)
        {
            int idx = n.ElementIndex, count = n.ElementCount;
            bool ok = name switch
            {
                "first-child" => idx == 0,
                "last-child" => idx == count - 1,
                "only-child" => count == 1,
                "nth-child" => NthMatch(arg, idx + 1),
                "nth-last-child" => NthMatch(arg, count - idx),
                "not" => Parse(arg) is { } inner ? !inner.Matches(n) : true,
                "root" => n.Tag == "html",
                "empty" => n.Children.Count == 0,
                "checked" => n.Attr("checked") != null || n.Attr("selected") != null,
                "link" or "any-link" => n.Tag == "a" && n.Attr("href") != null,
                _ => false
            };
            if (!ok) return false;
        }
        return true;
    }

    private static bool NthMatch(string arg, int pos)
    {
        arg = arg.Replace(" ", "").ToLowerInvariant();
        if (arg == "odd") return pos % 2 == 1;
        if (arg == "even") return pos % 2 == 0;
        var m = Regex.Match(arg, @"^([+-]?\d*)n([+-]\d+)?$");
        if (m.Success)
        {
            int a = m.Groups[1].Value is "" or "+" ? 1 : m.Groups[1].Value == "-" ? -1 : int.Parse(m.Groups[1].Value);
            int b = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 0;
            if (a == 0) return pos == b;
            return (pos - b) % a == 0 && (pos - b) / a >= 0;
        }
        return int.TryParse(arg, out var k) && k == pos;
    }
}

/// <summary>CSS value helpers: lengths, colors, keywords.</summary>
public static class CssValues
{
    public const float PxToPt = 0.75f;

    /// <summary>Parses a length into points. % values return NaN and set <paramref name="percent"/>.</summary>
    public static float? Length(string? v, float fontSize, float rootFontSize, out float? percent)
    {
        percent = null;
        if (string.IsNullOrWhiteSpace(v)) return null;
        v = v!.Trim().ToLowerInvariant();
        if (v == "0") return 0;
        var m = Regex.Match(v, @"^([+-]?(?:\d+\.?\d*|\.\d+))(px|pt|pc|in|cm|mm|q|em|rem|ex|ch|%|vw|vh)?$");
        if (!m.Success)
        {
            return v switch
            {
                "thin" => 0.75f, "medium" => 2.25f, "thick" => 3.75f,
                "xx-small" => 7, "x-small" => 7.5f, "small" => 10, "large" => 13.5f, "x-large" => 18, "xx-large" => 24, "xxx-large" => 36,
                _ => null
            };
        }
        float n = float.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        switch (m.Groups[2].Value)
        {
            case "": case "px": return n * PxToPt;
            case "pt": return n;
            case "pc": return n * 12;
            case "in": return n * 72;
            case "cm": return n * 72 / 2.54f;
            case "mm": return n * 72 / 25.4f;
            case "q": return n * 72 / 101.6f;
            case "em": return n * fontSize;
            case "rem": return n * rootFontSize;
            case "ex": case "ch": return n * fontSize * 0.5f;
            case "%": percent = n; return null;
            case "vw": percent = n; return null;
            case "vh": return null;
        }
        return null;
    }

    private static readonly Dictionary<string, string> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["black"] = "000000", ["white"] = "ffffff", ["red"] = "ff0000", ["green"] = "008000", ["blue"] = "0000ff", ["yellow"] = "ffff00",
        ["gray"] = "808080", ["grey"] = "808080", ["silver"] = "c0c0c0", ["maroon"] = "800000", ["purple"] = "800080", ["fuchsia"] = "ff00ff",
        ["magenta"] = "ff00ff", ["lime"] = "00ff00", ["olive"] = "808000", ["navy"] = "000080", ["teal"] = "008080", ["aqua"] = "00ffff",
        ["cyan"] = "00ffff", ["orange"] = "ffa500", ["pink"] = "ffc0cb", ["brown"] = "a52a2a", ["gold"] = "ffd700", ["indigo"] = "4b0082",
        ["violet"] = "ee82ee", ["darkgray"] = "a9a9a9", ["darkgrey"] = "a9a9a9", ["lightgray"] = "d3d3d3", ["lightgrey"] = "d3d3d3",
        ["dimgray"] = "696969", ["gainsboro"] = "dcdcdc", ["whitesmoke"] = "f5f5f5", ["darkred"] = "8b0000", ["darkgreen"] = "006400",
        ["darkblue"] = "00008b", ["lightblue"] = "add8e6", ["lightgreen"] = "90ee90", ["lightyellow"] = "ffffe0", ["skyblue"] = "87ceeb",
        ["steelblue"] = "4682b4", ["royalblue"] = "4169e1", ["dodgerblue"] = "1e90ff", ["crimson"] = "dc143c", ["tomato"] = "ff6347",
        ["coral"] = "ff7f50", ["salmon"] = "fa8072", ["orangered"] = "ff4500", ["darkorange"] = "ff8c00", ["khaki"] = "f0e68c",
        ["beige"] = "f5f5dc", ["ivory"] = "fffff0", ["lavender"] = "e6e6fa", ["plum"] = "dda0dd", ["orchid"] = "da70d6", ["tan"] = "d2b48c",
        ["chocolate"] = "d2691e", ["sienna"] = "a0522d", ["seagreen"] = "2e8b57", ["forestgreen"] = "228b22", ["limegreen"] = "32cd32",
        ["turquoise"] = "40e0d0", ["slategray"] = "708090", ["lightslategray"] = "778899", ["darkslategray"] = "2f4f4f", ["midnightblue"] = "191970",
        ["aliceblue"] = "f0f8ff", ["honeydew"] = "f0fff0", ["mintcream"] = "f5fffa", ["azure"] = "f0ffff", ["snow"] = "fffafa",
        ["linen"] = "faf0e6", ["wheat"] = "f5deb3", ["firebrick"] = "b22222", ["goldenrod"] = "daa520", ["hotpink"] = "ff69b4",
        ["deeppink"] = "ff1493", ["cornflowerblue"] = "6495ed", ["cadetblue"] = "5f9ea0", ["darkcyan"] = "008b8b", ["lightcyan"] = "e0ffff",
        ["mediumseagreen"] = "3cb371", ["darkviolet"] = "9400d3", ["rebeccapurple"] = "663399", ["lightpink"] = "ffb6c1", ["peachpuff"] = "ffdab9",
        ["mistyrose"] = "ffe4e1", ["papayawhip"] = "ffefd5", ["lemonchiffon"] = "fffacd", ["oldlace"] = "fdf5e6", ["seashell"] = "fff5ee",
    };

    /// <summary>Parses a CSS color; returns null for "transparent"/unknown. Alpha is returned separately.</summary>
    public static Color? ParseColor(string? v, out float alpha)
    {
        alpha = 1;
        if (string.IsNullOrWhiteSpace(v)) return null;
        v = v!.Trim().ToLowerInvariant();
        if (v is "transparent" or "none" or "inherit" or "initial" or "currentcolor") { if (v == "transparent") alpha = 0; return null; }
        if (Named.TryGetValue(v, out var hex)) v = "#" + hex;
        if (v.StartsWith('#'))
        {
            var h = v[1..];
            if (h.Length is 3 or 4) h = string.Concat(h.Select(c => $"{c}{c}"));
            if (h.Length == 8) { alpha = Convert.ToInt32(h[6..8], 16) / 255f; h = h[..6]; }
            if (h.Length != 6 || !int.TryParse(h, NumberStyles.HexNumber, null, out var rgb)) return null;
            return new DeviceRgb((rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);
        }
        var m = Regex.Match(v, @"^(rgba?|hsla?)\(([^)]*)\)$");
        if (m.Success)
        {
            var parts = Regex.Split(m.Groups[2].Value.Trim(), @"[\s,/]+").Where(p => p.Length > 0).ToArray();
            if (parts.Length < 3) return null;
            float P(string s, float max) => s.EndsWith('%') ? float.Parse(s[..^1], CultureInfo.InvariantCulture) / 100f * max : float.Parse(s.Replace("deg", ""), CultureInfo.InvariantCulture);
            if (parts.Length >= 4) alpha = NetCompat.Clamp(P(parts[3], 1), 0, 1);
            if (m.Groups[1].Value.StartsWith("rgb")) return new DeviceRgb((int)P(parts[0], 255), (int)P(parts[1], 255), (int)P(parts[2], 255));
            float hh = P(parts[0], 360) / 360f, s2 = P(parts[1], 1), l = P(parts[2], 1);
            float q = l < 0.5f ? l * (1 + s2) : l + s2 - l * s2, p2 = 2 * l - q;
            float Hue(float t) { t = (t % 1 + 1) % 1; return t < 1 / 6f ? p2 + (q - p2) * 6 * t : t < 0.5f ? q : t < 2 / 3f ? p2 + (q - p2) * (2 / 3f - t) * 6 : p2; }
            return new DeviceRgb(Hue(hh + 1 / 3f), Hue(hh), Hue(hh - 1 / 3f));
        }
        return null;
    }

    public static string Unquote(string s)
    {
        s = s.Trim();
        if (s.Length >= 2 && (s[0] == '"' || s[0] == '\'') && s[^1] == s[0]) return s[1..^1];
        return s;
    }

    /// <summary>Splits a value into space separated tokens, keeping functions and quoted strings together.</summary>
    public static List<string> Tokens(string v) => CssParser.SplitTopLevel(v.Replace('\t', ' '), ' ').Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
}
