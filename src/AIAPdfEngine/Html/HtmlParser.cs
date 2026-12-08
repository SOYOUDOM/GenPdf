using System.Net;
using System.Text;

namespace AIAPdfEngine.Html;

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

    /// <summary>Elements that belong inside a table outside cells (everything else is foster-parented before it).</summary>
    private static readonly HashSet<string> TableContent = new()
    {
        "caption", "colgroup", "col", "thead", "tbody", "tfoot", "tr", "td", "th", "script", "style", "template", "form", "input", "table"
    };

    public static HtmlNode Parse(string html)
    {
        var root = new HtmlNode { Tag = "#document" };
        if (html.Length > 0 && html[0] == '﻿') html = html[1..]; // byte order mark
        var stack = new List<HtmlNode> { root };
        HtmlNode Current() => stack[^1];
        int i = 0, n = html.Length;
        var text = new StringBuilder();

        void FlushText()
        {
            if (text.Length == 0) return;
            var t = WebUtility.HtmlDecode(text.ToString());
            var cur = Current();
            if (cur.Tag is "table" or "tbody" or "thead" or "tfoot" or "tr" && !HtmlBuilder.IsHtmlWhiteSpace(t))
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
                // table-part end tags only close inside the current table (an extra </tr> must not close an outer row)
                if (tag is "tr" or "thead" or "tbody" or "tfoot") { if (InStack(tag, "table", "td", "th")) CloseTag(tag); }
                else CloseTag(tag);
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
            // HTML5: a <table> start tag inside a table but outside a cell closes that table first
            if (tag == "table" && Current().Tag is "table" or "tbody" or "thead" or "tfoot" or "tr") CloseTag("table");

            // HTML5 "in table body": a cell outside a row opens an implied <tr> (and a row directly in <table> an implied <tbody>)
            if (tag is "td" or "th" && Current().Tag is "table" or "tbody" or "thead" or "tfoot")
            {
                if (Current().Tag == "table") { var tb = new HtmlNode { Tag = "tbody" }; AddElement(Current(), tb); stack.Add(tb); }
                var tr = new HtmlNode { Tag = "tr" };
                AddElement(Current(), tr);
                stack.Add(tr);
            }

            var into = Current();
            if (into.Tag is "table" or "tbody" or "thead" or "tfoot" or "tr" && !TableContent.Contains(tag)
                && stack.LastOrDefault(e => e.Tag == "table") is { Parent: { } host } table)
            {
                // HTML5 "foster parenting": an element inside a table but outside any cell goes before the table
                node.Parent = host;
                host.Children.Insert(host.Children.IndexOf(table), node);
            }
            else AddElement(into, node);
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
        EnsureHtmlHeadBody(root);
        return root;
    }

    /// <summary>
    /// Like the HTML5 tree builder: the document always has an &lt;html&gt; element whose content lives in a &lt;body&gt;
    /// (created when the markup omits it), so <c>html</c>/<c>body</c> style rules and the UA body margin always apply.
    /// Leading metadata (head, style, link, meta, title, script) stays before the body; content found before or after an
    /// explicit &lt;body&gt; moves into it.
    /// </summary>
    private static void EnsureHtmlHeadBody(HtmlNode root)
    {
        static void Adopt(HtmlNode parent, IEnumerable<HtmlNode> nodes)
        {
            foreach (var x in nodes) { x.Parent = parent; parent.Children.Add(x); }
        }
        var html = root.Children.FirstOrDefault(c => c.Tag == "html");
        if (html == null || root.Children.Any(c => c != html && (!c.IsText || !HtmlBuilder.IsHtmlWhiteSpace(c.Text))))
        {
            var all = root.Children.ToList();
            root.Children.Clear();
            var newHtml = new HtmlNode { Tag = "html", Parent = root };
            if (html != null) foreach (var a in html.Attributes) newHtml.Attributes[a.Key] = a.Value;
            Adopt(newHtml, all.SelectMany(c => c == html ? html.Children.ToList() : new List<HtmlNode> { c }));
            root.Children.Add(newHtml);
            html = newHtml;
        }
        var body = html.Children.FirstOrDefault(c => c.Tag == "body");
        var head = new List<HtmlNode>(); var before = new List<HtmlNode>(); var after = new List<HtmlNode>();
        bool seenBody = false, content = false;
        foreach (var c in html.Children)
        {
            if (c == body) { seenBody = true; continue; }
            bool meta = c.Tag is "head" or "style" or "link" or "meta" or "title" or "base" or "script" || c.IsText && HtmlBuilder.IsHtmlWhiteSpace(c.Text);
            if (!seenBody && !content && meta) head.Add(c);
            else if (!seenBody) { content = true; before.Add(c); }
            else if (c.IsText && HtmlBuilder.IsHtmlWhiteSpace(c.Text)) continue;
            else after.Add(c);
        }
        if (body != null && before.Count == 0 && after.Count == 0) return;
        body ??= new HtmlNode { Tag = "body" };
        var inner = body.Children.ToList();
        body.Children.Clear();
        Adopt(body, before.Concat(inner).Concat(after));
        html.Children.Clear();
        Adopt(html, head);
        body.Parent = html;
        html.Children.Add(body);
    }

    private static void AddElement(HtmlNode parent, HtmlNode node)
    {
        node.Parent = parent;
        parent.Children.Add(node);
    }
}
