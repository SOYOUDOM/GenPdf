using System.Net;
using System.Text;

namespace MiniPdf.Html;

/// <summary>A node of the parsed HTML document (element or text).</summary>
public sealed class HtmlNode
{
    public string? Tag { get; internal set; }          // null for text nodes
    public string Text { get; internal set; } = "";    // text nodes only
    public Dictionary<string, string> Attributes { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<HtmlNode> Children { get; } = new();
    public HtmlNode? Parent { get; internal set; }

    public bool IsText => Tag == null;
    public string? Attr(string name) => Attributes.TryGetValue(name, out var v) ? v : null;
    public string Id => Attr("id") ?? "";
    public IEnumerable<string> Classes => (Attr("class") ?? "").Split(' ', '\t', '\n', '\r').Where(c => c.Length > 0);

    public IEnumerable<HtmlNode> Descendants()
    {
        foreach (var c in Children)
        {
            yield return c;
            foreach (var d in c.Descendants()) yield return d;
        }
    }

    public HtmlNode? Find(string tag) => Descendants().FirstOrDefault(d => d.Tag == tag);

    /// <summary>Concatenated text of the subtree.</summary>
    public string InnerText => IsText ? Text : string.Concat(Children.Select(c => c.InnerText));

    internal int ElementIndex => Parent == null ? 0 : Parent.Children.Where(c => !c.IsText).ToList().IndexOf(this);
    internal int ElementCount => Parent == null ? 1 : Parent.Children.Count(c => !c.IsText);

    public override string ToString() => IsText ? $"\"{Text}\"" : $"<{Tag}>";
}

/// <summary>
/// Forgiving HTML5-style parser: handles void elements, raw-text elements (script/style), entities,
/// comments and the common implicit end tags (p, li, td, tr, option ...).
/// </summary>
public static class HtmlParser
{
    private static readonly HashSet<string> Void = new() { "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr" };
    private static readonly HashSet<string> RawText = new() { "script", "style", "textarea", "title", "xmp" };
    private static readonly HashSet<string> ClosesP = new()
    {
        "address", "article", "aside", "blockquote", "details", "div", "dl", "fieldset", "figcaption", "figure", "footer", "form",
        "h1", "h2", "h3", "h4", "h5", "h6", "header", "hr", "main", "menu", "nav", "ol", "p", "pre", "section", "table", "ul"
    };

    public static HtmlNode Parse(string html)
    {
        var root = new HtmlNode { Tag = "#document" };
        var stack = new List<HtmlNode> { root };
        HtmlNode Current() => stack[^1];
        int i = 0, n = html.Length;
        var text = new StringBuilder();

        void FlushText()
        {
            if (text.Length == 0) return;
            var t = WebUtility.HtmlDecode(text.ToString());
            var cur = Current();
            if (cur.Tag is "table" or "tbody" or "thead" or "tfoot" or "tr" && !string.IsNullOrWhiteSpace(t))
            {
                // HTML5 "foster parenting": stray text inside a table (outside any cell) goes before the table
                var table = stack.LastOrDefault(e => e.Tag == "table");
                if (table?.Parent is { } host)
                {
                    int at = host.Children.IndexOf(table);
                    if (at > 0 && host.Children[at - 1].IsText) host.Children[at - 1].Text += t;
                    else host.Children.Insert(Math.Max(0, at), new HtmlNode { Text = t, Parent = host });
                    text.Clear();
                    return;
                }
            }
            if (cur.Children.Count > 0 && cur.Children[^1].IsText) cur.Children[^1].Text += t;
            else cur.Children.Add(new HtmlNode { Text = t, Parent = cur });
            text.Clear();
        }

        bool InStack(string tag, params string[] stopAt)
        {
            for (int k = stack.Count - 1; k > 0; k--)
            {
                if (stack[k].Tag == tag) return true;
                if (stopAt.Contains(stack[k].Tag)) return false;
            }
            return false;
        }

        void CloseTag(string tag)
        {
            for (int k = stack.Count - 1; k > 0; k--)
                if (stack[k].Tag == tag) { stack.RemoveRange(k, stack.Count - k); return; }
        }

        while (i < n)
        {
            char c = html[i];
            if (c != '<') { text.Append(c); i++; continue; }

            if (string.CompareOrdinal(html, i, "<!--", 0, 4) == 0)
            {
                int e = html.IndexOf("-->", i + 4, StringComparison.Ordinal);
                i = e < 0 ? n : e + 3;
                continue;
            }
            if (i + 1 < n && (html[i + 1] == '!' || html[i + 1] == '?'))
            {
                int e = html.IndexOf('>', i);
                i = e < 0 ? n : e + 1;
                continue;
            }
            bool closing = i + 1 < n && html[i + 1] == '/';
            int p = i + (closing ? 2 : 1);
            int nameStart = p;
            while (p < n && (char.IsLetterOrDigit(html[p]) || html[p] == '-' || html[p] == ':' || html[p] == '_')) p++;
            if (p == nameStart) { text.Append(c); i++; continue; } // a lone '<'
            string tag = html.Substring(nameStart, p - nameStart).ToLowerInvariant();

            if (closing)
            {
                int e = html.IndexOf('>', p);
                i = e < 0 ? n : e + 1;
                FlushText();
                if (tag == "br") { AddElement(Current(), new HtmlNode { Tag = "br" }); continue; }
                if (tag == "p" && !InStack("p", "button")) { AddElement(Current(), new HtmlNode { Tag = "p" }); continue; }
                CloseTag(tag);
                continue;
            }

            // attributes
            var node = new HtmlNode { Tag = tag };
            bool selfClose = false;
            while (p < n)
            {
                while (p < n && char.IsWhiteSpace(html[p])) p++;
                if (p >= n) break;
                if (html[p] == '>') { p++; break; }
                if (html[p] == '/' && p + 1 < n && html[p + 1] == '>') { selfClose = true; p += 2; break; }
                if (html[p] == '/') { p++; continue; }
                int an = p;
                while (p < n && !char.IsWhiteSpace(html[p]) && html[p] != '=' && html[p] != '>' && !(html[p] == '/' && p + 1 < n && html[p + 1] == '>')) p++;
                string aname = html.Substring(an, p - an).ToLowerInvariant();
                while (p < n && char.IsWhiteSpace(html[p])) p++;
                string aval = "";
                if (p < n && html[p] == '=')
                {
                    p++;
                    while (p < n && char.IsWhiteSpace(html[p])) p++;
                    if (p < n && (html[p] == '"' || html[p] == '\''))
                    {
                        char q = html[p++];
                        int ve = html.IndexOf(q, p);
                        if (ve < 0) ve = n;
                        aval = html.Substring(p, ve - p);
                        p = Math.Min(n, ve + 1);
                    }
                    else
                    {
                        int vs = p;
                        while (p < n && !char.IsWhiteSpace(html[p]) && html[p] != '>') p++;
                        aval = html.Substring(vs, p - vs);
                    }
                }
                if (aname.Length > 0 && !node.Attributes.ContainsKey(aname)) node.Attributes[aname] = WebUtility.HtmlDecode(aval);
            }
            i = p;
            FlushText();

            // implicit end tags
            if (ClosesP.Contains(tag) && InStack("p", "button", "table", "td", "th", "li")) CloseTag("p");
            if (tag == "li" && InStack("li", "ul", "ol")) CloseTag("li");
            if ((tag == "dt" || tag == "dd") && (InStack("dt", "dl") || InStack("dd", "dl"))) { CloseTag("dt"); CloseTag("dd"); }
            if ((tag == "td" || tag == "th") && (InStack("td", "tr", "table") || InStack("th", "tr", "table"))) { CloseTag("td"); CloseTag("th"); }
            if (tag == "tr" && InStack("tr", "table")) CloseTag("tr");
            if ((tag == "thead" || tag == "tbody" || tag == "tfoot") && (InStack("thead", "table") || InStack("tbody", "table") || InStack("tfoot", "table")))
            { CloseTag("thead"); CloseTag("tbody"); CloseTag("tfoot"); }
            if (tag == "option" && InStack("option", "select")) CloseTag("option");

            AddElement(Current(), node);
            if (RawText.Contains(tag) && !selfClose)
            {
                int e = html.IndexOf("</" + tag, i, StringComparison.OrdinalIgnoreCase);
                if (e < 0) e = n;
                var raw = html.Substring(i, e - i);
                node.Children.Add(new HtmlNode { Text = tag == "textarea" || tag == "title" ? WebUtility.HtmlDecode(raw) : raw, Parent = node });
                int close = html.IndexOf('>', e);
                i = close < 0 ? n : close + 1;
                continue;
            }
            if (!Void.Contains(tag) && !selfClose) stack.Add(node);
        }
        FlushText();
        return root;
    }

    private static void AddElement(HtmlNode parent, HtmlNode node)
    {
        node.Parent = parent;
        parent.Children.Add(node);
    }
}
