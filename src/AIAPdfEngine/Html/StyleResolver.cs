using System.Globalization;
using AIAPdfEngine.Kernel.Colors;

namespace AIAPdfEngine.Html;

/// <summary>Computed style of one element: cascaded declarations + inheritance + resolved font size.</summary>
public sealed class ComputedStyle
{
    internal readonly Dictionary<string, string> Specified = new();
    public ComputedStyle? Parent { get; }
    public float FontSize { get; internal set; } = 12;
    public float RootFontSize { get; internal set; } = 12;

    private static readonly HashSet<string> InheritedProps = new()
    {
        "color", "font-family", "font-size", "font-style", "font-weight", "font-variant", "font-synthesis", "font-synthesis-weight", "line-height", "letter-spacing", "word-spacing",
        "text-align", "text-indent", "text-transform", "white-space", "list-style-type", "list-style-position", "visibility", "direction",
        "border-collapse", "border-spacing", "caption-side", "text-decoration-color", "orphans", "widows", "quotes"
    };

    public ComputedStyle(ComputedStyle? parent) { Parent = parent; if (parent != null) RootFontSize = parent.RootFontSize; }

    public string? Get(string prop) => Get(prop, 0);

    private string? Get(string prop, int depth)
    {
        bool inherited = InheritedProps.Contains(prop) || prop.StartsWith("--");
        // Walks up the ancestors in a loop (not recursively), so deep documents need no stack per level.
        for (var s = this; s != null; s = s.Parent)
        {
            if (s.Specified.TryGetValue(prop, out var v))
            {
                if (v == "inherit" || (v == "unset" && inherited)) continue;
                if (v == "initial" || v == "unset") return null;
                return v.Contains("var(") && depth < 10 ? s.ResolveVars(v, depth) : v;
            }
            if (!inherited) return null;
        }
        return null;
    }

    internal string? SubstituteVars(string v) => ResolveVars(v, 0);

    /// <summary>Substitutes var(--name, fallback) with custom property values.</summary>
    private string? ResolveVars(string v, int depth)
    {
        var result = System.Text.RegularExpressions.Regex.Replace(v, @"var\(\s*(--[\w-]+)\s*(?:,\s*([^()]*(?:\([^()]*\))?[^()]*))?\)", m =>
            Get(m.Groups[1].Value, depth + 1)?.Trim() ?? (m.Groups[2].Success ? m.Groups[2].Value.Trim() : ""));
        return result.Length == 0 ? null : result;
    }

    public string GetOr(string prop, string def) => Get(prop) ?? def;

    /// <summary>Length in points; percentages are resolved against <paramref name="percentBase"/> when given.</summary>
    public float? Length(string prop, float? percentBase = null)
    {
        var v = Get(prop);
        var l = CssValues.Length(v, FontSize, RootFontSize, percentBase, out var pct);
        if (l != null) return l;
        if (pct != null && percentBase != null) return pct.Value / 100f * percentBase.Value;
        return null;
    }

    public float? Percent(string prop)
    {
        CssValues.Length(Get(prop), FontSize, RootFontSize, out var pct);
        return pct;
    }

    public Color? Color(string prop, out float alpha) => CssValues.ParseColor(Get(prop), out alpha);
    public Color? Color(string prop) => CssValues.ParseColor(Get(prop), out _);

    public bool IsBold
    {
        get
        {
            var w = Get("font-weight") ?? "normal";
            if (w is "bold" or "bolder") return true;
            return int.TryParse(w, out var n) && n >= 600;
        }
    }

    public bool IsItalic => (Get("font-style") ?? "normal") is "italic" or "oblique";
    public string Display => Get("display") ?? "inline";
}

/// <summary>Applies the cascade (user-agent sheet, presentational hints, author sheets, inline styles).</summary>
internal sealed class StyleResolver
{
    internal const string UserAgentCss = @"
html, body, div, p, address, article, aside, blockquote, center, dd, details, dialog, dir, dl, dt, fieldset, figcaption, figure, footer, form,
h1, h2, h3, h4, h5, h6, header, hgroup, hr, legend, main, menu, nav, ol, pre, section, summary, ul, picture, search { display: block }
li { display: list-item }
table { display: table; border-collapse: separate; border-spacing: 2px } caption { display: table-caption; text-align: center }
thead { display: table-header-group } tbody { display: table-row-group } tfoot { display: table-footer-group }
tr { display: table-row } td, th { display: table-cell } col { display: table-column } colgroup { display: table-column-group }
head, script, style, title, meta, link, template, noscript, base, datalist, param, area, map { display: none }
[hidden] { display: none }
body { margin: 8px; line-height: normal }
p { margin-top: 1em; margin-bottom: 1em }
h1 { font-size: 2em; margin-top: 0.67em; margin-bottom: 0.67em; font-weight: bold }
h2 { font-size: 1.5em; margin-top: 0.83em; margin-bottom: 0.83em; font-weight: bold }
h3 { font-size: 1.17em; margin-top: 1em; margin-bottom: 1em; font-weight: bold }
h4 { font-size: 1em; margin-top: 1.33em; margin-bottom: 1.33em; font-weight: bold }
h5 { font-size: 0.83em; margin-top: 1.67em; margin-bottom: 1.67em; font-weight: bold }
h6 { font-size: 0.67em; margin-top: 2.33em; margin-bottom: 2.33em; font-weight: bold }
b, strong { font-weight: bold }
i, em, cite, var, dfn, address { font-style: italic }
u, ins { text-decoration: underline }
s, strike, del { text-decoration: line-through }
small { font-size: smaller } big { font-size: larger }
sub { vertical-align: sub; font-size: smaller } sup { vertical-align: super; font-size: smaller }
code, kbd, samp, tt, pre { font-family: monospace }
pre { white-space: pre; margin-top: 1em; margin-bottom: 1em }
blockquote { margin: 1em 40px } figure { margin: 1em 40px }
ul, ol, menu, dir { margin-top: 1em; margin-bottom: 1em; padding-left: 40px }
ul, menu, dir { list-style-type: disc } ol { list-style-type: decimal }
ul ul, ol ul { list-style-type: circle } ul ul ul, ol ul ul, ul ol ul { list-style-type: square }
li ul, li ol, ul ul, ol ol, ul ol, ol ul { margin-top: 0; margin-bottom: 0 }
dl { margin-top: 1em; margin-bottom: 1em } dd { margin-left: 40px }
hr { margin-top: 0.5em; margin-bottom: 0.5em; border-top: 1px solid #a0a0a0 }
a:link, a[href] { color: #0000EE; text-decoration: underline }
mark { background-color: yellow; color: black }
th { font-weight: bold }
td, th { padding: 1px; vertical-align: middle }
center { text-align: center }
fieldset { margin: 0 2px; padding: 0.35em 0.75em 0.625em; border: 1px solid #c0c0c0 }
legend { padding: 0 2px }
";

    /// <summary>
    /// pdfHTML's default style sheet where it differs from the browser one above: no body margin, smaller monospace
    /// text, plain blue links (header cells are always centred, see <see cref="Compute"/>).
    /// </summary>
    internal const string PdfHtmlUserAgentCss = @"
body { margin: 0 }
pre, tt, code, kbd, samp { font-size: 9pt; line-height: 12pt }
a:link, a[href] { color: blue }
hr { border-style: inset; border-width: 1px; border-top-color: initial; margin-left: auto; margin-right: auto }
";

    private readonly List<(CssRule rule, int origin)> _rules = new();

    private readonly bool _pdfHtml;

    /// <param name="pdfHtml">
    /// pdfHTML's CSS parsing: negative paddings are kept, and a percentage may have white space before the sign
    /// ("100 %": iText parses the number with Java's Float.parseFloat, which trims it); browsers drop both.
    /// </param>
    public StyleResolver(IEnumerable<CssStyleSheet> authorSheets, bool pdfHtml = false)
    {
        _pdfHtml = pdfHtml;
        foreach (var r in CssParser.Parse(UserAgentCss).Rules) _rules.Add((r, 0));
        foreach (var r in CssParser.Parse(HtmlBuilder.FormUserAgentCss).Rules) _rules.Add((r, 0));
        if (pdfHtml) foreach (var r in CssParser.Parse(PdfHtmlUserAgentCss).Rules) _rules.Add((r, 0));
        foreach (var s in authorSheets) foreach (var r in s.Rules) _rules.Add((r, 2));
    }

    /// <summary>The style of an element, or with <paramref name="pseudo"/> ("before" / "after") of its generated box.</summary>
    public ComputedStyle Compute(HtmlNode node, ComputedStyle? parent, string? pseudo = null)
    {
        var cs = new ComputedStyle(parent);
        // gather (important, origin, specificity, order, prop, value) – shorthands are expanded after var() substitution
        var raw = new List<(int imp, int origin, (int, int, int) spec, int order, string prop, string value)>();
        foreach (var (rule, origin) in _rules)
            if (rule.Selector.PseudoElement == pseudo && rule.Selector.Matches(node))
                foreach (var d in rule.Declarations)
                    raw.Add((d.Important ? 1 : 0, origin, rule.Selector.Specificity, rule.Order, d.Property, d.Value));
        int order = 0;
        if (pseudo == null)
        {
            foreach (var (p, v) in PresentationalHints(node))
                raw.Add((0, 1, (0, 0, 0), order++, p, v));
            var inline = node.Attr("style");
            if (!string.IsNullOrWhiteSpace(inline))
                foreach (var d in CssParser.ParseDeclarations(inline!))
                    raw.Add((d.Important ? 1 : 0, 3, (1000, 0, 0), order++, d.Property, d.Value));
        }
        var sorted = raw.OrderBy(d => d.imp).ThenBy(d => d.origin).ThenBy(d => d.spec.Item1).ThenBy(d => d.spec.Item2).ThenBy(d => d.spec.Item3).ThenBy(d => d.order).ToList();
        // 1. custom properties first, so var() can see them
        foreach (var d in sorted.Where(d => d.prop.StartsWith("--"))) cs.Specified[d.prop] = d.value;
        var decls = new List<(int imp, int origin, (int, int, int) spec, int order, string prop, string value)>();
        foreach (var d in sorted.Where(d => !d.prop.StartsWith("--")))
        {
            var value = d.value.Contains("var(") ? cs.SubstituteVars(d.value) : d.value;
            if (value == null) continue;
            if (_pdfHtml && value.IndexOf('%') > 0) value = SpacedPercent.Replace(value, "$1%");
            var longhands = Expand(d.prop, value).ToList();
            // a shorthand with one invalid part (padding: -8px 0 0 20px) is invalid as a whole: browsers drop all of it
            if (!_pdfHtml && longhands.Any(l => IsInvalid(l.Item1, l.Item2))) continue;
            foreach (var (p, v) in longhands)
                if (!IsInvalid(p, v) || (_pdfHtml && p.StartsWith("padding-"))) decls.Add((d.imp, d.origin, d.spec, d.order, p, v));
        }

        foreach (var d in decls) cs.Specified[d.prop] = d.value;
        // th is centred only while its parent's text-align is the initial value (HTML rendering rules, Chrome's
        // -internal-center); otherwise it inherits, e.g. body { text-align: justify } justifies header cells too.
        // pdfHTML centres them always (th { text-align: center } in its default style sheet)
        if (pseudo == null && node.Tag == "th" && !cs.Specified.ContainsKey("text-align") && (_pdfHtml || parent?.Get("text-align") is null or "start"))
            cs.Specified["text-align"] = "center";
        // pdfHTML knows only left / right / center / justify; any other value (start, end, ...) is ignored and the
        // element keeps its parent's alignment
        if (_pdfHtml && cs.Specified.TryGetValue("text-align", out var ta)
            && ta.Trim().ToLowerInvariant() is not ("left" or "right" or "center" or "justify" or "inherit"))
        {
            if (parent?.Get("text-align") is { } pta) cs.Specified["text-align"] = pta;
            else cs.Specified.Remove("text-align");
        }

        // font-size is computed first: everything else in em depends on it
        float parentSize = parent?.FontSize ?? 12;
        var fs = cs.Specified.TryGetValue("font-size", out var fsv) ? fsv : null;
        if (fs != null && fs != "inherit")
        {
            float? size = fs switch
            {
                "smaller" => parentSize / 1.2f,
                "larger" => parentSize * 1.2f,
                _ => null
            };
            size ??= CssValues.Length(fs, parentSize, cs.RootFontSize, out var pct) ?? (pct != null ? pct.Value / 100f * parentSize : null);
            cs.FontSize = size ?? parentSize;
        }
        else cs.FontSize = parentSize;
        if (node.Tag == "html" && pseudo == null) cs.RootFontSize = cs.FontSize;
        // inherited lengths relative to the font (em, ex, rem, % of the font size) compute at the declaring element and
        // inherit as absolute lengths; only a plain number line-height inherits as a factor
        foreach (var prop in FontRelativeInherited)
        {
            if (!cs.Specified.TryGetValue(prop, out var lv) || lv is "normal" or "inherit" or "initial" or "unset") continue;
            if (float.TryParse(lv, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) continue;
            var len = CssValues.Length(lv, cs.FontSize, cs.RootFontSize, out var lpct) ?? (prop == "line-height" && lpct != null ? lpct.Value / 100f * cs.FontSize : null);
            if (len != null) cs.Specified[prop] = len.Value.ToString("0.####", CultureInfo.InvariantCulture) + "pt";
        }
        return cs;
    }

    private static readonly System.Text.RegularExpressions.Regex SpacedPercent = new(@"(\d)\s+%", System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly string[] FontRelativeInherited = { "line-height", "letter-spacing", "word-spacing" };

    private static readonly HashSet<string> NonNegative = new()
    {
        "width", "height", "min-width", "min-height", "max-width", "max-height", "padding-top", "padding-right", "padding-bottom",
        "padding-left", "border-top-width", "border-right-width", "border-bottom-width", "border-left-width", "border-radius",
        "font-size", "line-height", "border-spacing", "gap", "row-gap", "column-gap", "flex-basis", "outline-width"
    };

    /// <summary>Negative lengths where CSS allows none make the declaration invalid: browsers drop it (the cascade falls back).</summary>
    internal static bool IsInvalid(string prop, string value) =>
        NonNegative.Contains(prop) && CssValues.Tokens(value).Any(t => t.Length > 1 && t[0] == '-' && (char.IsDigit(t[1]) || t[1] == '.'));

    /// <summary>HTML attributes that act like CSS (align, bgcolor, width, border, cellpadding ...).</summary>
    private static IEnumerable<(string, string)> PresentationalHints(HtmlNode n)
    {
        string? A(string name) => n.Attr(name);
        string Px(string v) => v.EndsWith('%') ? v : double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out _) ? v + "px" : v;
        if (A("align") is { } align)
        {
            if (n.Tag is "table" or "img") { if (align == "center") { yield return ("margin-left", "auto"); yield return ("margin-right", "auto"); } else if (n.Tag == "img") yield return ("float", align); }
            else yield return ("text-align", align.ToLowerInvariant());
        }
        if (A("valign") is { } valign) yield return ("vertical-align", valign.ToLowerInvariant());
        if (A("bgcolor") is { } bg) yield return ("background-color", bg);
        if (A("width") is { } w && n.Tag is "img" or "svg" or "video" or "canvas" or "iframe" or "embed" or "object" or "table" or "td" or "th" or "col" or "hr") yield return ("width", Px(w));
        if (A("height") is { } h && n.Tag is "img" or "svg" or "video" or "canvas" or "iframe" or "embed" or "object" or "td" or "th" or "tr" or "table") yield return ("height", Px(h));
        if (n.Tag == "font")
        {
            if (A("color") is { } c) yield return ("color", c);
            if (A("face") is { } f) yield return ("font-family", f);
            if (A("size") is { } s && int.TryParse(s.TrimStart('+'), out var sz))
                yield return ("font-size", (s.StartsWith('+') ? 3 + sz : sz) switch { 1 => "x-small", 2 => "small", 3 => "medium", 4 => "large", 5 => "x-large", 6 => "xx-large", _ => "xxx-large" });
        }
        if (n.Tag == "table" && A("cellspacing") is { } cellspacing) yield return ("border-spacing", Px(cellspacing));
        if (n.Tag == "table" && A("border") is { } border && int.TryParse(border, out var bw) && bw > 0)
            foreach (var x in Expand("border", $"{bw}px outset #808080")) yield return x;
        if (n.Tag is "td" or "th")
        {
            var table = n.Parent;
            while (table != null && table.Tag != "table") table = table.Parent;
            if (table?.Attr("border") is { } tb && int.TryParse(tb, out var tbw) && tbw > 0) foreach (var x in Expand("border", "1px inset #808080")) yield return x;
            if (table?.Attr("cellpadding") is { } cp) foreach (var x in Expand("padding", Px(cp))) yield return x;
            if (A("nowrap") != null) yield return ("white-space", "nowrap");
        }
        if (n.Tag == "hr" && A("color") is { } hc) yield return ("border-top-color", hc);
        if (n.Tag == "hr" && A("size") is { } hs) yield return ("border-top-width", Px(hs));
        if (n.Tag is "ol" or "ul" && A("type") is { } t)
            yield return ("list-style-type", t switch { "1" => "decimal", "a" => "lower-alpha", "A" => "upper-alpha", "i" => "lower-roman", "I" => "upper-roman", _ => t });
    }

    private static readonly HashSet<string> BorderStyles = new() { "none", "hidden", "dotted", "dashed", "solid", "double", "groove", "ridge", "inset", "outset" };
    private static readonly string[] Sides = { "top", "right", "bottom", "left" };

    private static string[] FourValues(List<string> t) => t.Count switch
    {
        1 => new[] { t[0], t[0], t[0], t[0] },
        2 => new[] { t[0], t[1], t[0], t[1] },
        3 => new[] { t[0], t[1], t[2], t[1] },
        _ => new[] { t[0], t[1], t[2], t[3] }
    };

    /// <summary>Expands shorthand properties into longhands.</summary>
    internal static IEnumerable<(string, string)> Expand(string prop, string value)
    {
        var tokens = CssValues.Tokens(value);
        if (tokens.Count == 0) yield break;
        switch (prop)
        {
            case "margin":
            case "padding":
            {
                var v = FourValues(tokens);
                for (int i = 0; i < 4; i++) yield return ($"{prop}-{Sides[i]}", v[i]);
                yield break;
            }
            case "border":
            case "border-top":
            case "border-right":
            case "border-bottom":
            case "border-left":
            {
                string width = "medium", style = "none", color = "currentcolor";
                foreach (var t in tokens)
                {
                    if (BorderStyles.Contains(t.ToLowerInvariant())) style = t.ToLowerInvariant();
                    else if (CssValues.ParseColor(t, out _) != null || t is "transparent") color = t;
                    else width = t;
                }
                var sides = prop == "border" ? Sides : new[] { prop[7..] };
                foreach (var s in sides)
                {
                    yield return ($"border-{s}-width", width);
                    yield return ($"border-{s}-style", style);
                    yield return ($"border-{s}-color", color);
                }
                yield break;
            }
            case "border-width":
            case "border-style":
            case "border-color":
            {
                var v = FourValues(tokens);
                string kind = prop[7..];
                for (int i = 0; i < 4; i++) yield return ($"border-{Sides[i]}-{kind}", v[i]);
                yield break;
            }
            case "border-radius":
                yield return ("border-radius", tokens[0].Split('/')[0]);
                yield break;
            case "background":
            {
                // background-image / -repeat / -position / -size are reset by the shorthand; only what it names is set here
                var url = System.Text.RegularExpressions.Regex.Match(value, @"url\([^)]*\)", System.Text.RegularExpressions.RegexOptions.Singleline);
                if (url.Success) yield return ("background-image", url.Value);
                foreach (var t in tokens)
                    if (t is "no-repeat" or "repeat" or "repeat-x" or "repeat-y") yield return ("background-repeat", t);
                foreach (var t in tokens)
                    if (!t.StartsWith("url(", StringComparison.OrdinalIgnoreCase) && CssValues.ParseColor(t, out _) != null) { yield return ("background-color", t); yield break; }
                if (tokens.Any(t => t == "none" || t == "transparent")) yield return ("background-color", "transparent");
                yield break;
            }
            case "font":
            {
                // [style] [variant] [weight] size[/line-height] family
                int i = 0;
                for (; i < tokens.Count; i++)
                {
                    var t = tokens[i].ToLowerInvariant();
                    if (t is "italic" or "oblique") yield return ("font-style", t);
                    else if (t is "bold" or "bolder" or "lighter" || (int.TryParse(t, out var w) && w % 100 == 0 && w <= 900)) yield return ("font-weight", t);
                    else if (t is "normal" or "small-caps") continue;
                    else break;
                }
                if (i < tokens.Count)
                {
                    var sz = tokens[i].Split('/');
                    yield return ("font-size", sz[0]);
                    if (sz.Length > 1) yield return ("line-height", sz[1]);
                    i++;
                }
                if (i < tokens.Count) yield return ("font-family", string.Join(" ", tokens.Skip(i)));
                yield break;
            }
            case "list-style":
                foreach (var t in tokens)
                    if (t is not ("inside" or "outside") && !t.StartsWith("url(")) { yield return ("list-style-type", t); yield break; }
                yield break;
            case "text-decoration":
            case "text-decoration-line":
                yield return ("text-decoration", value.ToLowerInvariant());
                yield break;
            case "break-before":
                yield return ("page-break-before", value is "page" or "always" or "left" or "right" ? "always" : value);
                yield break;
            case "break-after":
                yield return ("page-break-after", value is "page" or "always" or "left" or "right" ? "always" : value);
                yield break;
            case "break-inside":
                yield return ("page-break-inside", value.StartsWith("avoid") ? "avoid" : value);
                yield break;
            case "inset-inline-start":
                yield break;
            default:
                yield return (prop, value);
                yield break;
        }
    }
}
