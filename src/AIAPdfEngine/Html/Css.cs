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
        if (media.Length == 0) return true;
        foreach (var q0 in SplitTopLevel(media, ','))
        {
            var q = q0.Trim();
            bool not = false;
            if (q.StartsWith("not ")) { not = true; q = q[4..].Trim(); }
            else if (q.StartsWith("only ")) q = q[5..].Trim();
            bool ok = true;
            foreach (var part in Regex.Split(q, @"\s+and\s+"))
            {
                var t = part.Trim();
                if (t.Length == 0) continue;
                if (t.StartsWith("(")) ok &= MediaFeature(t.Trim('(', ')').Trim());
                else ok &= t == "all" || t == medium;
            }
            if (ok != not) return true;
        }
        return false;
    }

    /// <summary>Size of the media query viewport in points (HTML conversion: page area or page); 0 = unknown.</summary>
    [ThreadStatic] internal static float MediaWidth, MediaHeight;

    /// <summary>A media feature such as <c>min-width: 600px</c>, evaluated against <see cref="MediaWidth"/> / <see cref="MediaHeight"/>.</summary>
    /// <summary>
    /// pdfHTML's default media device (MediaDeviceDescription.createDefault): type "all", width, height, colour bits and
    /// resolution 0, no orientation. Media features are compared with those values exactly like iText does.
    /// </summary>
    [ThreadStatic] internal static bool MediaITextDevice;

    private static bool MediaFeature(string f)
    {
        int colon = f.IndexOf(':');
        string name = (colon < 0 ? f : f[..colon]).Trim(), value = colon < 0 ? "" : f[(colon + 1)..].Trim();
        if (MediaITextDevice) return ITextMediaFeature(name, value);
        float Len() => CssValues.Length(value, 16 * CssValues.PxToPt, 16 * CssValues.PxToPt, out _) ?? float.NaN;
        bool known = MediaWidth > 0;
        switch (name)
        {
            case "min-width": return !known || MediaWidth >= Len() - 0.01f;
            case "max-width": return !known || MediaWidth <= Len() + 0.01f;
            case "width": return !known || Math.Abs(MediaWidth - Len()) < 0.01f;
            case "min-height": return !known || MediaHeight >= Len() - 0.01f;
            case "max-height": return !known || MediaHeight <= Len() + 0.01f;
            case "height": return !known || Math.Abs(MediaHeight - Len()) < 0.01f;
            case "orientation": return !known || (value == "portrait") == (MediaHeight >= MediaWidth);
            case "min-aspect-ratio": case "max-aspect-ratio": case "aspect-ratio":
            {
                var m = Regex.Match(value, @"^(\d+(?:\.\d+)?)\s*(?:/\s*(\d+(?:\.\d+)?))?$");
                if (!known || !m.Success) return true;
                float ratio = float.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) / (m.Groups[2].Success ? float.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : 1);
                float have = MediaWidth / MediaHeight;
                return name.StartsWith("min") ? have >= ratio - 0.0001f : name.StartsWith("max") ? have <= ratio + 0.0001f : Math.Abs(have - ratio) < 0.0001f;
            }
            case "color": case "min-color": case "grid": return name != "grid" || value == "0";
            case "monochrome": return value == "0";
            case "prefers-color-scheme": return value != "dark";
            case "prefers-reduced-motion": return value == "no-preference" || value.Length == 0;
            case "hover": case "any-hover": return value == "none";
            case "pointer": case "any-pointer": return value == "none";
            case "min-resolution": case "max-resolution": case "resolution": case "-webkit-min-device-pixel-ratio":
            case "min-device-pixel-ratio": case "-webkit-max-device-pixel-ratio": return true;
            default: return false;
        }
    }

    private static bool ITextMediaFeature(string name, string value)
    {
        bool min = name.StartsWith("min-"), max = name.StartsWith("max-");
        if (min || max) name = name[4..];
        float? Num()
        {
            var l = CssValues.Length(value, 12, 12, out _);
            return l ?? (float.TryParse(value.Replace("dpi", "").Replace("dppx", "").Replace("dpcm", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : null);
        }
        switch (name)
        {
            // every device value is 0
            case "color": case "color-index": case "monochrome":
            case "width": case "height": case "resolution":
            {
                var v = Num();
                if (min) return v != null && 0 >= v;
                if (max) return v != null && 0 <= v;
                return name is "color" or "color-index" or "monochrome" && v != null && v == 0;
            }
            case "aspect-ratio": return Regex.IsMatch(value, @"^\d+\s*/\s*\d+$");
            case "grid": return value == "0";
            default: return false;
        }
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
                if (s != null) sheet.Rules.Add(new CssRule { Selector = s, Declarations = decls, Order = System.Threading.Interlocked.Increment(ref _order) });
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
    /// <summary>"before" / "after" for a <c>::before</c> / <c>::after</c> selector, else null.</summary>
    public string? PseudoElement { get; private set; }

    private static readonly Regex PseudoElementSuffix = new(@"::?(before|after)\s*$", RegexOptions.IgnoreCase);

    public static CssSelector? Parse(string text)
    {
        string? pseudo = null;
        var pm = PseudoElementSuffix.Match(text);
        if (pm.Success)
        {
            pseudo = pm.Groups[1].Value.ToLowerInvariant();
            text = text[..pm.Index];
            if (text.Length == 0 || char.IsWhiteSpace(text[^1]) || text[^1] is '>' or '+' or '~') text += "*";
        }
        // other pseudo-elements and interactive states never apply to a printed document
        if (text.Contains("::") || Regex.IsMatch(text, @":(before|after|hover|focus|focus-within|focus-visible|active|visited|placeholder|selection|marker|first-line|first-letter|target)\b")) return null;
        var sel = new CssSelector { PseudoElement = pseudo };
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
                        int depth = 0, e = -1;
                        for (int k = i; k < text.Length; k++)
                        {
                            if (text[k] == '(') depth++;
                            else if (text[k] == ')' && --depth == 0) { e = k; break; }
                        }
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
        if (pseudo != null) cc++;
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

    public bool Matches(HtmlNode node) => MatchFrom(node, _parts.Count - 1) == Match.Yes;

    /// <summary>Result of matching the selector's left part (WebKit/Blink SelectorChecker): besides a plain miss,
    /// "no ancestor can match" and "no previous sibling can match" stop the search early, so descendant chains
    /// are linear instead of exponential (e.g. "div div div … div" on a deep tree).</summary>
    private enum Match { Yes, FailsLocally, FailsAllSiblings, FailsCompletely }

    private Match MatchFrom(HtmlNode node, int idx)
    {
        if (!MatchCompound(node, _parts[idx])) return Match.FailsLocally;
        if (idx == 0) return Match.Yes;
        char comb = _parts[idx].Combinator;
        switch (comb)
        {
            case '>':
                return node.Parent != null && node.Parent.Tag != "#document" ? MatchFrom(node.Parent, idx - 1) : Match.FailsCompletely;
            case '+':
            {
                var prev = PrevElement(node);
                return prev != null ? MatchFrom(prev, idx - 1) : Match.FailsAllSiblings;
            }
            case '~':
                for (var prev = PrevElement(node); prev != null; prev = PrevElement(prev))
                {
                    var r = MatchFrom(prev, idx - 1);
                    if (r is Match.Yes or Match.FailsAllSiblings or Match.FailsCompletely) return r;
                }
                return Match.FailsAllSiblings;
            default:
                for (var p = node.Parent; p != null && p.Tag != "#document"; p = p.Parent)
                {
                    var r = MatchFrom(p, idx - 1);
                    if (r is Match.Yes or Match.FailsCompletely) return r;
                }
                return Match.FailsCompletely;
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
                "first-of-type" => TypeIndex(n) == 0,
                "last-of-type" => TypeIndex(n, fromEnd: true) == 0,
                "only-of-type" => TypeIndex(n) == 0 && TypeIndex(n, fromEnd: true) == 0,
                "nth-of-type" => NthMatch(arg, TypeIndex(n) + 1),
                "nth-last-of-type" => NthMatch(arg, TypeIndex(n, fromEnd: true) + 1),
                "is" or "where" or "matches" or "-webkit-any" => CssParser.SplitTopLevel(arg, ',').Any(a => Parse(a.Trim()) is { } inner && inner.Matches(n)),
                "has" => CssParser.SplitTopLevel(arg, ',').Any(a => HasMatch(n, a.Trim())),
                "disabled" => n.Attr("disabled") != null,
                "enabled" => n.Tag is "input" or "select" or "textarea" or "button" && n.Attr("disabled") == null,
                "required" => n.Attr("required") != null,
                "optional" => n.Tag is "input" or "select" or "textarea" && n.Attr("required") == null,
                "read-only" => n.Attr("readonly") != null || n.Attr("disabled") != null,
                "lang" => (LangOf(n) ?? "").Equals(arg, StringComparison.OrdinalIgnoreCase) || (LangOf(n) ?? "").StartsWith(arg + "-", StringComparison.OrdinalIgnoreCase),
                "link" or "any-link" => n.Tag == "a" && n.Attr("href") != null,
                _ => false
            };
            if (!ok) return false;
        }
        return true;
    }

    /// <summary>Position among the element siblings with the same tag (0-based), from the start or the end.</summary>
    private static int TypeIndex(HtmlNode n, bool fromEnd = false)
    {
        if (n.Parent == null) return 0;
        var same = n.Parent.Children.Where(c => !c.IsText && c.Tag == n.Tag).ToList();
        int i = same.IndexOf(n);
        return fromEnd ? same.Count - 1 - i : i;
    }

    private static string? LangOf(HtmlNode n)
    {
        for (var p = n; p != null; p = p.Parent) if (p.Attr("lang") is { } l) return l;
        return null;
    }

    /// <summary>:has(selector) – a descendant (or with "&gt;" a child, "+" / "~" a following sibling) matches.</summary>
    private static bool HasMatch(HtmlNode n, string rel)
    {
        if (rel.Length == 0) return false;
        char comb = rel[0] is '>' or '+' or '~' ? rel[0] : ' ';
        var inner = Parse(comb == ' ' ? rel : rel[1..].Trim());
        if (inner == null) return false;
        IEnumerable<HtmlNode> candidates = comb switch
        {
            '>' => n.Children.Where(c => !c.IsText),
            '+' => n.Parent?.Children.SkipWhile(c => c != n).Skip(1).Where(c => !c.IsText).Take(1) ?? Enumerable.Empty<HtmlNode>(),
            '~' => n.Parent?.Children.SkipWhile(c => c != n).Skip(1).Where(c => !c.IsText) ?? Enumerable.Empty<HtmlNode>(),
            _ => n.Descendants().Where(c => !c.IsText)
        };
        return candidates.Any(inner.Matches);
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

    /// <summary>
    /// Size of the viewport in points for vw / vh units (HTML conversion: the page area); 0 = unknown (vw is then a
    /// percentage of the containing block, vh unresolved).
    /// </summary>
    [ThreadStatic] internal static float ViewportWidth, ViewportHeight;

    /// <summary>Parses a length into points. % values return NaN and set <paramref name="percent"/>.</summary>
    public static float? Length(string? v, float fontSize, float rootFontSize, out float? percent) =>
        Length(v, fontSize, rootFontSize, null, out percent);

    /// <summary>
    /// Like <see cref="Length(string?, float, float, out float?)"/>; a calc() / min() / max() / clamp() expression that
    /// mixes lengths and percentages is resolved against <paramref name="percentBase"/> (null: unresolved).
    /// </summary>
    internal static float? Length(string? v, float fontSize, float rootFontSize, float? percentBase, out float? percent)
    {
        percent = null;
        if (string.IsNullOrWhiteSpace(v)) return null;
        v = v!.Trim().ToLowerInvariant();
        if (v == "0") return 0;
        if (CssMath.IsMath(v))
        {
            var r = CssMath.Evaluate(v, fontSize, rootFontSize, percentBase);
            if (r == null) return null;
            var (pt, pc) = r.Value;
            if (pc == 0) return pt;
            if (pt == 0 && percentBase == null) { percent = pc; return null; }
            return percentBase is float pb ? pt + pc / 100f * pb : null;
        }
        var m = Regex.Match(v, @"^([+-]?(?:\d+\.?\d*|\.\d+))(px|pt|pc|in|cm|mm|q|em|rem|ex|ch|%|vw|vh|vmin|vmax)?$");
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
            case "vw": if (ViewportWidth > 0) return n / 100f * ViewportWidth; percent = n; return null;
            case "vh": return ViewportHeight > 0 ? n / 100f * ViewportHeight : null;
            case "vmin": return ViewportWidth > 0 ? n / 100f * Math.Min(ViewportWidth, ViewportHeight) : null;
            case "vmax": return ViewportWidth > 0 ? n / 100f * Math.Max(ViewportWidth, ViewportHeight) : null;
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

/// <summary>
/// CSS math functions (calc, min, max, clamp) as linear combinations of points and percentages:
/// <c>calc(100% - 2em)</c> = (-2em in points, 100). Multiplication and division need a plain number on one side.
/// </summary>
internal static class CssMath
{
    internal static bool IsMath(string v) =>
        v.StartsWith("calc(") || v.StartsWith("min(") || v.StartsWith("max(") || v.StartsWith("clamp(") || v.StartsWith("-webkit-calc(");

    private struct Val
    {
        public float Pt, Pct, Num;
        public bool IsNum;
        public static Val Number(float n) => new() { Num = n, IsNum = true };
    }

    /// <summary>(points, percent) or null when the expression is invalid (or min/max/clamp mix units without a base).</summary>
    internal static (float pt, float pct)? Evaluate(string v, float fontSize, float rootFontSize, float? percentBase)
    {
        try
        {
            int i = 0;
            var r = Expr(v.Replace("-webkit-calc(", "calc("), ref i, fontSize, rootFontSize, percentBase);
            if (r == null) return null;
            var x = r.Value;
            if (x.IsNum) return x.Num == 0 ? (0f, 0f) : null; // a bare number is no length (except 0)
            return (x.Pt, x.Pct);
        }
        catch (FormatException) { return null; }
        catch (OverflowException) { return null; }
    }

    private static void Ws(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }

    private static Val? Expr(string s, ref int i, float fs, float rfs, float? pb)
    {
        var a = Term(s, ref i, fs, rfs, pb);
        if (a == null) return null;
        while (true)
        {
            Ws(s, ref i);
            if (i >= s.Length || s[i] is not ('+' or '-')) return a;
            char op = s[i++];
            var b = Term(s, ref i, fs, rfs, pb);
            if (b == null) return null;
            float k = op == '+' ? 1 : -1;
            var x = a.Value; var y = b.Value;
            if (x.IsNum && y.IsNum) a = Val.Number(x.Num + k * y.Num);
            else if (x.IsNum || y.IsNum)
            {
                // 0 + length is accepted by browsers only as a length; a non-zero number with a length is invalid
                if ((x.IsNum ? x.Num : y.Num) != 0) return null;
                a = x.IsNum ? new Val { Pt = k * y.Pt, Pct = k * y.Pct } : x;
            }
            else a = new Val { Pt = x.Pt + k * y.Pt, Pct = x.Pct + k * y.Pct };
        }
    }

    private static Val? Term(string s, ref int i, float fs, float rfs, float? pb)
    {
        var a = Factor(s, ref i, fs, rfs, pb);
        if (a == null) return null;
        while (true)
        {
            Ws(s, ref i);
            if (i >= s.Length || s[i] is not ('*' or '/')) return a;
            char op = s[i++];
            var b = Factor(s, ref i, fs, rfs, pb);
            if (b == null) return null;
            var x = a.Value; var y = b.Value;
            if (op == '*')
            {
                if (x.IsNum && y.IsNum) a = Val.Number(x.Num * y.Num);
                else if (x.IsNum) a = new Val { Pt = y.Pt * x.Num, Pct = y.Pct * x.Num };
                else if (y.IsNum) a = new Val { Pt = x.Pt * y.Num, Pct = x.Pct * y.Num };
                else return null;
            }
            else
            {
                if (!y.IsNum || y.Num == 0) return null;
                a = x.IsNum ? Val.Number(x.Num / y.Num) : new Val { Pt = x.Pt / y.Num, Pct = x.Pct / y.Num };
            }
        }
    }

    private static Val? Factor(string s, ref int i, float fs, float rfs, float? pb)
    {
        Ws(s, ref i);
        if (i >= s.Length) return null;
        if (s[i] == '(')
        {
            i++;
            var r = Expr(s, ref i, fs, rfs, pb);
            Ws(s, ref i);
            if (i >= s.Length || s[i] != ')') return null;
            i++;
            return r;
        }
        // function call
        var fm = Regex.Match(s.Substring(i), @"^(calc|min|max|clamp)\(");
        if (fm.Success)
        {
            string fn = fm.Groups[1].Value;
            i += fm.Length;
            var args = new List<Val>();
            while (true)
            {
                var a = Expr(s, ref i, fs, rfs, pb);
                if (a == null) return null;
                args.Add(a.Value);
                Ws(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == ')') { i++; break; }
                return null;
            }
            if (fn == "calc") return args.Count == 1 ? args[0] : null;
            if (fn == "clamp" && args.Count != 3) return null;
            // compare: all numbers, or lengths resolved against the percentage base
            bool nums = args.All(a => a.IsNum);
            if (!nums && args.Any(a => a.IsNum && a.Num != 0)) return null;
            float Resolve(Val a)
            {
                if (a.IsNum) return a.Num;
                return a.Pt + (a.Pct != 0 ? (pb ?? float.NaN) * a.Pct / 100f : 0);
            }
            var vals = args.Select(Resolve).ToList();
            if (vals.Any(float.IsNaN))
            {
                // percentages without a base: only resolvable when every argument is a pure percentage
                if (!args.All(a => !a.IsNum && a.Pt == 0)) return null;
                var pcts = args.Select(a => a.Pct).ToList();
                float pr = fn == "min" ? pcts.Min() : fn == "max" ? pcts.Max() : Math.Max(pcts[0], Math.Min(pcts[1], pcts[2]));
                return new Val { Pct = pr };
            }
            float r2 = fn == "min" ? vals.Min() : fn == "max" ? vals.Max() : Math.Max(vals[0], Math.Min(vals[1], vals[2]));
            return nums ? Val.Number(r2) : new Val { Pt = r2 };
        }
        var m = Regex.Match(s.Substring(i), @"^([+-]?(?:\d+\.?\d*|\.\d+)(?:e[+-]?\d+)?)(px|pt|pc|in|cm|mm|q|em|rem|ex|ch|%|vw|vh|vmin|vmax)?");
        if (!m.Success) return null;
        i += m.Length;
        float n = float.Parse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture);
        string unit = m.Groups[2].Value;
        if (unit.Length == 0) return Val.Number(n);
        if (unit == "%") return new Val { Pct = n };
        var len = CssValues.Length(m.Value, fs, rfs, out var pct);
        if (len != null) return new Val { Pt = len.Value };
        if (pct != null) return new Val { Pct = pct.Value };
        return null;
    }
}
