using System.Globalization;
using System.Text;
using AIAPdfEngine.Html;
using AIAPdfEngine.IO.Image;
using AIAPdfEngine.Kernel.Pdf.Canvas;
using AIAPdfEngine.Kernel.Colors;
using AIAPdfEngine.Kernel.Font;
using AIAPdfEngine.Kernel.Geom;
using AIAPdfEngine.Kernel.Pdf;

namespace AIAPdfEngine.Svg;

/// <summary>
/// Draws an SVG document (parsed by the tolerant <see cref="HtmlParser"/>) onto a <see cref="PdfCanvas"/> as vector
/// graphics: shapes, paths (all commands, arcs), text/tspan, image, use/symbol, nested svg, linear and radial gradients,
/// clip paths, transforms, opacity (transparency groups), dashes, &lt;style&gt; sheets and presentation attributes.
/// Coordinates are SVG user units (CSS px); the caller places the viewport.
/// </summary>
internal sealed class SvgRenderer
{
    private const float PxToPt = 0.75f;
    private readonly HtmlNode _root;
    private readonly Dictionary<string, HtmlNode> _ids = new(StringComparer.Ordinal);
    private readonly List<CssRule> _rules = new();
    private readonly Func<string, bool, bool, PdfFont?> _font;
    private readonly IReadOnlyList<PdfFont> _fallbacks;
    private readonly Func<string, byte[]?> _fetch;
    private PdfCanvas _cv = null!;
    /// <summary>Inherited properties of the root (color, font-family, font-size, ... from the HTML context).</summary>
    public Dictionary<string, string>? InitialProperties;
    /// <summary>A viewBox for a root without one (an svg file used as an image scales with its intrinsic size).</summary>
    public float[]? ViewBoxOverride;
    private int _depth;
    private int _instances;
    internal const int MaxInstances = 200_000;

    public SvgRenderer(HtmlNode svgRoot, IEnumerable<CssStyleSheet>? sheets, Func<string, bool, bool, PdfFont?> font,
        IReadOnlyList<PdfFont>? fallbacks, Func<string, byte[]?> fetch)
    {
        _root = svgRoot;
        _font = font;
        _fallbacks = fallbacks ?? Array.Empty<PdfFont>();
        _fetch = fetch;
        int order = 0;
        if (sheets != null)
            foreach (var sh in sheets)
                foreach (var r in sh.Rules) _rules.Add(new CssRule { Selector = r.Selector, Declarations = r.Declarations, Order = order++ });
        foreach (var n in Walk(svgRoot))
        {
            if (n.Attr("id") is { Length: > 0 } id && !_ids.ContainsKey(id)) _ids[id] = n;
            if (n.Tag == "style")
            {
                var css = n.InnerText.Replace("<![CDATA[", "").Replace("]]>", "");
                foreach (var r in CssParser.Parse(css).Rules) _rules.Add(new CssRule { Selector = r.Selector, Declarations = r.Declarations, Order = order++ });
            }
        }
    }

    private static IEnumerable<HtmlNode> Walk(HtmlNode n)
    {
        yield return n;
        foreach (var c in n.Children)
            if (!c.IsText) foreach (var d in Walk(c)) yield return d;
    }

    // ===================================================================== sizing

    /// <summary>The intrinsic size of the root svg in px (null = not given), and its viewBox.</summary>
    public static (float? w, float? h, float[]? viewBox) Intrinsic(HtmlNode svg)
    {
        var vb = ParseViewBox(svg.Attr("viewBox"));
        float? w = AbsLength(svg.Attr("width")), h = AbsLength(svg.Attr("height"));
        return (w, h, vb);
    }

    /// <summary>A length that does not depend on a viewport (no percentages), in px.</summary>
    internal static float? AbsLength(string? v)
    {
        if (string.IsNullOrWhiteSpace(v)) return null;
        v = v!.Trim();
        if (v.EndsWith("%", StringComparison.Ordinal) || v == "auto") return null;
        var l = ParseLength(v, 16, 0);
        return l > 0 ? l : null;
    }

    internal static float[]? ParseViewBox(string? v)
    {
        if (string.IsNullOrWhiteSpace(v)) return null;
        var nums = Numbers(v!);
        return nums.Count == 4 && nums[2] > 0 && nums[3] > 0 ? nums.Select(x => (float)x).ToArray() : null;
    }

    /// <summary>The size in px for a box of the given CSS size (either may be null) like a browser's replaced element.</summary>
    public static (float w, float h) ResolveSize(HtmlNode svg, float? cssW, float? cssH, float containerW)
    {
        var (iw, ih, vb) = Intrinsic(svg);
        float? ratio = vb != null ? vb[3] / vb[2] : iw is float a && ih is float b ? b / a : null;
        float? w = cssW ?? iw, h = cssH ?? ih;
        if (w == null && h == null)
        {
            if (ratio is float r0 && svg.Attr("width") == null) { w = containerW; h = containerW * r0; }
            else { w = 300; h = 150; }
        }
        else if (w == null) w = ratio is float r1 ? h!.Value / r1 : 300;
        else if (h == null) h = ratio is float r2 ? w.Value * r2 : 150;
        return (Math.Max(0, w!.Value), Math.Max(0, h!.Value));
    }

    // ===================================================================== entry point

    /// <summary>Draws the root svg into a viewport of w×h px whose top-left corner is the origin of the canvas' user space
    /// (y up, in points): the drawing occupies (0, 0)–(w·0.75, h·0.75) pt.</summary>
    public void Draw(PdfCanvas cv, float wPx, float hPx)
    {
        _cv = cv;
        cv.SaveState();
        cv.ConcatMatrix(PxToPt, 0, 0, -PxToPt, 0, hPx * PxToPt);
        var st = Style.Initial(wPx, hPx);
        if (InitialProperties != null)
        {
            foreach (var kv in InitialProperties) st.Set(kv.Key, kv.Value);
            st.Resolve();
        }
        DrawViewport(_root, st, 0, 0, wPx, hPx, ViewBoxOverride);
        cv.RestoreState();
    }

    private void DrawViewport(HtmlNode svg, Style parent, float x, float y, float w, float h, float[]? viewBoxOverride = null)
    {
        if (w <= 0 || h <= 0) return;
        var vb = viewBoxOverride ?? ParseViewBox(svg.Attr("viewBox"));
        var st = parent.Derive();
        Apply(svg, st);
        if (st.Display == "none") return;
        _cv.SaveState();
        if ((st.Get("overflow") ?? "hidden") is "hidden" or "clip" or "scroll" or "auto")
        {
            _cv.Rectangle(x, y, w, h);
            _cv.Clip();
            _cv.EndPath();
        }
        var m = ViewBoxTransform(vb, svg.Attr("preserveAspectRatio"), x, y, w, h);
        _cv.ConcatMatrix(m);
        st.ViewportW = vb?[2] ?? w;
        st.ViewportH = vb?[3] ?? h;
        DrawChildren(svg, st);
        _cv.RestoreState();
    }

    private static AffineTransform ViewBoxTransform(float[]? vb, string? par, float x, float y, float w, float h)
    {
        if (vb == null) return AffineTransform.Translate(x, y);
        float sx = w / vb[2], sy = h / vb[3];
        var parts = (par ?? "xMidYMid meet").Trim().Split(new[] { ' ', '\t', ',' }, StringSplitOptions.RemoveEmptyEntries);
        string align = parts.Length > 0 ? parts[0] : "xMidYMid";
        if (align == "defer" && parts.Length > 1) { align = parts[1]; parts = parts.Skip(1).ToArray(); }
        bool slice = parts.Length > 1 && parts[1] == "slice";
        if (align != "none")
        {
            float s = slice ? Math.Max(sx, sy) : Math.Min(sx, sy);
            sx = sy = s;
        }
        double tx = x - vb[0] * sx, ty = y - vb[1] * sy;
        if (align != "none")
        {
            float extraW = w - vb[2] * sx, extraH = h - vb[3] * sy;
            if (align.Contains("xMid")) tx += extraW / 2; else if (align.Contains("xMax")) tx += extraW;
            if (align.Contains("YMid")) ty += extraH / 2; else if (align.Contains("YMax")) ty += extraH;
        }
        return new AffineTransform(sx, 0, 0, sy, tx, ty);
    }

    private void DrawChildren(HtmlNode n, Style st)
    {
        foreach (var c in n.Children)
            if (!c.IsText) DrawNode(c, st);
    }

    // ===================================================================== elements

    private void DrawNode(HtmlNode n, Style parent, bool fromUse = false)
    {
        if (_depth > 64) return; // reference loops
        // <use> of <use> grows exponentially ("billion laughs"); like Firefox's use-element clone limit, stop drawing
        // after a fixed number of element instances (real drawings stay far below it)
        if (++_instances > MaxInstances) return;
        switch (n.Tag)
        {
            case "defs": case "style": case "title": case "desc": case "metadata": case "script": case "lineargradient":
            case "radialgradient": case "clippath": case "mask": case "pattern": case "marker": case "filter": case "foreignobject":
                return;
            case "symbol":
                if (!fromUse) return;
                break;
        }
        var st = parent.Derive();
        Apply(n, st);
        if (st.Display == "none") return;
        _depth++;
        try
        {
            var tf = ParseTransform(n.Attr("transform") ?? st.GetOwn("transform"));
            float opacity = st.Opacity;
            bool group = opacity < 1 && n.Tag is "g" or "svg" or "use" or "a" or "switch" or "symbol" or "text" || opacity < 1 && Paints(st) == 2;
            _cv.SaveState();
            if (tf is AffineTransform t) _cv.ConcatMatrix(t);
            if (st.GetOwn("clip-path") is { } cp && Url(cp) is { } cpId && _ids.TryGetValue(cpId, out var clip) && clip.Tag == "clippath")
            {
                if (!ApplyClip(clip, n, st)) { _cv.RestoreState(); return; }
            }
            if (group)
            {
                DrawGroup(opacity, () => DrawElement(n, st, 1));
            }
            else DrawElement(n, st, opacity);
            _cv.RestoreState();
        }
        finally { _depth--; }
    }

    private static int Paints(Style st) => (st.Fill != "none" ? 1 : 0) + (st.Stroke != "none" && st.StrokeWidth > 0 ? 1 : 0);

    /// <summary>Draws content into a transparency group painted with the given opacity (group opacity).</summary>
    private void DrawGroup(float opacity, Action draw)
    {
        var form = new PdfFormXObject(new Rectangle(-100000, -100000, 200000, 200000));
        var outer = _cv;
        var inner = new PdfCanvas(form, outer.GetDocument());
        form.GetPdfObject().Put("Group", new PdfDictionary().Put(PdfName.Type, new PdfName("Group")).Put("S", new PdfName("Transparency")));
        _cv = inner;
        try { draw(); }
        finally { _cv = outer; }
        outer.SetExtGState(new PdfExtGState().SetFillOpacity(opacity).SetStrokeOpacity(opacity));
        var name = outer.GetResources().AddForm(form);
        outer.WriteLiteral($"/{name.Value} Do");
    }

    private void DrawElement(HtmlNode n, Style st, float opacity)
    {
        switch (n.Tag)
        {
            case "svg":
            {
                float x = st.Len(n.Attr("x"), Axis.X), y = st.Len(n.Attr("y"), Axis.Y);
                float w = n.Attr("width") is { } ws ? st.Len(ws, Axis.X) : st.ViewportW;
                float h = n.Attr("height") is { } hs ? st.Len(hs, Axis.Y) : st.ViewportH;
                if (n.Attr("width") is null && n.Attr("height") is null && ReferenceEquals(n, _root)) { w = st.ViewportW; h = st.ViewportH; }
                DrawViewport(n, st.Parent ?? st, x, y, w, h);
                return;
            }
            case "g": case "a": case "symbol":
                DrawChildren(n, st);
                return;
            case "switch":
                foreach (var c in n.Children)
                    if (!c.IsText && c.Attr("requiredFeatures") == null && c.Attr("systemLanguage") == null) { DrawNode(c, st); break; }
                return;
            case "use":
                DrawUse(n, st);
                return;
            case "image":
                DrawImage(n, st, opacity);
                return;
            case "text":
                DrawText(n, st, opacity);
                return;
        }
        var path = ShapePath(n, st);
        if (path == null || path.Empty) return;
        Paint(path, st, opacity);
    }

    private void DrawUse(HtmlNode n, Style st)
    {
        var href = n.Attr("href") ?? n.Attr("xlink:href");
        if (href == null || !href.StartsWith("#", StringComparison.Ordinal) || !_ids.TryGetValue(href.Substring(1), out var target)) return;
        if (IsAncestor(target, n)) return;
        float x = st.Len(n.Attr("x"), Axis.X), y = st.Len(n.Attr("y"), Axis.Y);
        _cv.SaveState();
        if (x != 0 || y != 0) _cv.ConcatMatrix(1, 0, 0, 1, x, y);
        if (target.Tag is "symbol" or "svg")
        {
            // the use element's width/height size the symbol's viewport (default 100%)
            float w = n.Attr("width") is { } ws ? st.Len(ws, Axis.X) : target.Attr("width") is { } tw ? st.Len(tw, Axis.X) : st.ViewportW;
            float h = n.Attr("height") is { } hs ? st.Len(hs, Axis.Y) : target.Attr("height") is { } th ? st.Len(th, Axis.Y) : st.ViewportH;
            var sst = st.Derive();
            Apply(target, sst);
            if (sst.Display != "none" && w > 0 && h > 0)
            {
                _depth++;
                _cv.SaveState();
                var vb = ParseViewBox(target.Attr("viewBox"));
                if ((sst.Get("overflow") ?? "hidden") is "hidden" or "clip") { _cv.Rectangle(0, 0, w, h); _cv.Clip(); _cv.EndPath(); }
                _cv.ConcatMatrix(ViewBoxTransform(vb, target.Attr("preserveAspectRatio"), 0, 0, w, h));
                sst.ViewportW = vb?[2] ?? w;
                sst.ViewportH = vb?[3] ?? h;
                DrawChildren(target, sst);
                _cv.RestoreState();
                _depth--;
            }
        }
        else DrawNode(target, st, fromUse: true);
        _cv.RestoreState();
    }

    private static bool IsAncestor(HtmlNode a, HtmlNode n)
    {
        for (var p = n; p != null; p = p.Parent) if (ReferenceEquals(p, a)) return true;
        return false;
    }

    private void DrawImage(HtmlNode n, Style st, float opacity)
    {
        var href = n.Attr("href") ?? n.Attr("xlink:href");
        if (string.IsNullOrEmpty(href)) return;
        float x = st.Len(n.Attr("x"), Axis.X), y = st.Len(n.Attr("y"), Axis.Y);
        float w = st.Len(n.Attr("width") ?? st.GetOwn("width"), Axis.X), h = st.Len(n.Attr("height") ?? st.GetOwn("height"), Axis.Y);
        var data = _fetch(href!);
        if (data == null) return;
        if (opacity < 1) _cv.SetExtGState(new PdfExtGState().SetFillOpacity(opacity).SetStrokeOpacity(opacity));
        if (LooksLikeSvg(data))
        {
            var doc = HtmlParser.Parse(Encoding.UTF8.GetString(data));
            var svg = doc.Tag == "svg" ? doc : Walk(doc).FirstOrDefault(d => d.Tag == "svg");
            if (svg == null || _depth > 8) return;
            var (iw, ih, ivb) = Intrinsic(svg);
            if (w <= 0) w = iw ?? ivb?[2] ?? 300;
            if (h <= 0) h = ih ?? ivb?[3] ?? 150;
            var inner = new SvgRenderer(svg, null, _font, _fallbacks, _fetch) { _depth = _depth + 4 };
            inner._cv = _cv;
            _cv.SaveState();
            // the referenced svg's own viewBox and the image's preserveAspectRatio
            var m = ViewBoxTransform(new float[] { 0, 0, iw ?? ivb?[2] ?? w, ih ?? ivb?[3] ?? h }, n.Attr("preserveAspectRatio"), x, y, w, h);
            _cv.Rectangle(x, y, w, h); _cv.Clip(); _cv.EndPath();
            _cv.ConcatMatrix(m);
            float vw = iw ?? ivb?[2] ?? w, vh = ih ?? ivb?[3] ?? h;
            inner.DrawViewport(svg, Style.Initial(vw, vh), 0, 0, vw, vh);
            _cv.RestoreState();
            return;
        }
        if (!ImageDataFactory.IsSupportedType(data)) return;
        ImageData id;
        try { id = ImageDataFactory.Create(data); } catch { return; }
        float nw = id.Width, nh = id.Height;
        if (w <= 0 && h <= 0) { w = nw; h = nh; }
        else if (w <= 0) w = nw * h / nh;
        else if (h <= 0) h = nh * w / nw;
        var vt = ViewBoxTransform(new float[] { 0, 0, nw, nh }, n.Attr("preserveAspectRatio"), x, y, w, h);
        _cv.SaveState();
        _cv.Rectangle(x, y, w, h); _cv.Clip(); _cv.EndPath();
        // image space: unit square, y up -> flip into the y-down user space
        var (x0, y0) = vt.Transform(0, 0);
        _cv.AddImageWithTransformationMatrix(id, (float)(vt.A * nw), 0, 0, (float)(-vt.D * nh), (float)x0, (float)(y0 + vt.D * nh));
        _cv.RestoreState();
    }

    internal static bool LooksLikeSvg(byte[] data)
    {
        int len = Math.Min(data.Length, 1024);
        var head = Encoding.UTF8.GetString(data, 0, len).TrimStart('﻿', ' ', '\t', '\r', '\n');
        return head.StartsWith("<svg", StringComparison.OrdinalIgnoreCase) || (head.StartsWith("<?xml", StringComparison.Ordinal) || head.StartsWith("<!", StringComparison.Ordinal)) && head.IndexOf("<svg", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    // ===================================================================== shapes

    private SvgPath? ShapePath(HtmlNode n, Style st)
    {
        var p = new SvgPath();
        switch (n.Tag)
        {
            case "rect":
            {
                float x = st.Len(n.Attr("x") ?? st.GetOwn("x"), Axis.X), y = st.Len(n.Attr("y") ?? st.GetOwn("y"), Axis.Y);
                float w = st.Len(n.Attr("width") ?? st.GetOwn("width"), Axis.X), h = st.Len(n.Attr("height") ?? st.GetOwn("height"), Axis.Y);
                if (w <= 0 || h <= 0) return null;
                string? rxs = n.Attr("rx") ?? st.GetOwn("rx"), rys = n.Attr("ry") ?? st.GetOwn("ry");
                float rx = rxs is null or "auto" ? -1 : st.Len(rxs, Axis.X), ry = rys is null or "auto" ? -1 : st.Len(rys, Axis.Y);
                if (rx < 0 && ry < 0) rx = ry = 0;
                else if (rx < 0) rx = ry;
                else if (ry < 0) ry = rx;
                rx = Math.Min(rx, w / 2); ry = Math.Min(ry, h / 2);
                if (rx <= 0 || ry <= 0) { p.MoveTo(x, y); p.LineTo(x + w, y); p.LineTo(x + w, y + h); p.LineTo(x, y + h); p.Close(); }
                else
                {
                    const double k = 0.5522847498;
                    p.MoveTo(x + rx, y);
                    p.LineTo(x + w - rx, y);
                    p.CurveTo(x + w - rx + k * rx, y, x + w, y + ry - k * ry, x + w, y + ry);
                    p.LineTo(x + w, y + h - ry);
                    p.CurveTo(x + w, y + h - ry + k * ry, x + w - rx + k * rx, y + h, x + w - rx, y + h);
                    p.LineTo(x + rx, y + h);
                    p.CurveTo(x + rx - k * rx, y + h, x, y + h - ry + k * ry, x, y + h - ry);
                    p.LineTo(x, y + ry);
                    p.CurveTo(x, y + ry - k * ry, x + rx - k * rx, y, x + rx, y);
                    p.Close();
                }
                return p;
            }
            case "circle":
            {
                float r = st.Len(n.Attr("r") ?? st.GetOwn("r"), Axis.Diag);
                if (r <= 0) return null;
                p.Ellipse(st.Len(n.Attr("cx") ?? st.GetOwn("cx"), Axis.X), st.Len(n.Attr("cy") ?? st.GetOwn("cy"), Axis.Y), r, r);
                return p;
            }
            case "ellipse":
            {
                string? rxs = n.Attr("rx") ?? st.GetOwn("rx"), rys = n.Attr("ry") ?? st.GetOwn("ry");
                float rx = rxs is null or "auto" ? -1 : st.Len(rxs, Axis.X), ry = rys is null or "auto" ? -1 : st.Len(rys, Axis.Y);
                if (rx < 0) rx = ry;
                if (ry < 0) ry = rx;
                if (rx <= 0 || ry <= 0) return null;
                p.Ellipse(st.Len(n.Attr("cx") ?? st.GetOwn("cx"), Axis.X), st.Len(n.Attr("cy") ?? st.GetOwn("cy"), Axis.Y), rx, ry);
                return p;
            }
            case "line":
                p.MoveTo(st.Len(n.Attr("x1"), Axis.X), st.Len(n.Attr("y1"), Axis.Y));
                p.LineTo(st.Len(n.Attr("x2"), Axis.X), st.Len(n.Attr("y2"), Axis.Y));
                p.IsLine = true;
                return p;
            case "polyline":
            case "polygon":
            {
                var nums = Numbers(n.Attr("points") ?? "");
                if (nums.Count < 4) return null;
                p.MoveTo(nums[0], nums[1]);
                for (int i = 2; i + 1 < nums.Count; i += 2) p.LineTo(nums[i], nums[i + 1]);
                if (n.Tag == "polygon") p.Close();
                return p;
            }
            case "path":
                return SvgPath.Parse(n.Attr("d") ?? st.GetOwn("d") ?? "");
        }
        return null;
    }

    // ===================================================================== painting

    private void Paint(SvgPath path, Style st, float opacity)
    {
        bool evenOdd = (st.Get("fill-rule") ?? "nonzero") == "evenodd";
        var fill = path.IsLine ? null : ResolvePaint(st.Fill, st);
        var stroke = st.StrokeWidth > 0 ? ResolvePaint(st.Stroke, st) : null;
        if (fill != null)
        {
            _cv.SaveState();
            float a = st.FillOpacity * opacity * fill.Alpha;
            if (a < 1) _cv.SetExtGState(new PdfExtGState().SetFillOpacity(Math.Max(0, a)));
            if (fill.Gradient != null)
            {
                path.Emit(_cv);
                if (evenOdd) _cv.EoClip(); else _cv.Clip();
                _cv.EndPath();
                PaintGradient(fill.Gradient, path.BBox(), st);
            }
            else
            {
                _cv.SetFillColor(fill.Color!);
                path.Emit(_cv);
                if (evenOdd) _cv.EoFill(); else _cv.Fill();
            }
            _cv.RestoreState();
        }
        if (stroke != null)
        {
            _cv.SaveState();
            float a = st.StrokeOpacity * opacity * stroke.Alpha;
            if (a < 1) _cv.SetExtGState(new PdfExtGState().SetStrokeOpacity(Math.Max(0, a)));
            _cv.SetLineWidth(st.StrokeWidth);
            _cv.SetLineCapStyle((st.Get("stroke-linecap") ?? "butt") switch { "round" => LineCapStyle.ROUND, "square" => LineCapStyle.PROJECTING_SQUARE, _ => LineCapStyle.BUTT });
            _cv.SetLineJoinStyle((st.Get("stroke-linejoin") ?? "miter") switch { "round" => LineJoinStyle.ROUND, "bevel" => LineJoinStyle.BEVEL, _ => LineJoinStyle.MITER });
            if (float.TryParse(st.Get("stroke-miterlimit"), NumberStyles.Float, CultureInfo.InvariantCulture, out var ml) && ml >= 1) _cv.SetMiterLimit(ml);
            var dash = st.Get("stroke-dasharray");
            if (dash != null && dash.Trim() != "none")
            {
                var parts = dash.Split(new[] { ' ', ',', '\t' }, StringSplitOptions.RemoveEmptyEntries).Select(d => st.Len(d, Axis.Diag)).ToList();
                if (parts.Count > 0 && parts.All(d => d >= 0) && parts.Sum() > 0)
                {
                    if (parts.Count % 2 == 1) parts.AddRange(parts.ToList());
                    _cv.SetLineDash(parts.ToArray(), st.Len(st.Get("stroke-dashoffset"), Axis.Diag));
                }
            }
            if (stroke.Gradient != null)
            {
                // gradient strokes: the stroke outline is not available; paint with the average stop color
                _cv.SetStrokeColor(stroke.Gradient.AverageColor());
            }
            else _cv.SetStrokeColor(stroke.Color!);
            path.Emit(_cv);
            _cv.Stroke();
            _cv.RestoreState();
        }
    }

    private sealed class PaintValue
    {
        public Color? Color;
        public float Alpha = 1;
        public Gradient? Gradient;
    }

    private PaintValue? ResolvePaint(string value, Style st)
    {
        value = value.Trim();
        if (value.Length == 0 || value == "none") return null;
        if (value.StartsWith("url(", StringComparison.OrdinalIgnoreCase))
        {
            int close = value.IndexOf(')');
            var id = Url(value);
            if (id != null && _ids.TryGetValue(id, out var g) && g.Tag is "lineargradient" or "radialgradient")
            {
                var grad = LoadGradient(g, st);
                if (grad != null)
                {
                    if (grad.Colors.Length == 1) return new PaintValue { Color = grad.Colors[0], Alpha = grad.Alphas[0] };
                    return new PaintValue { Gradient = grad, Alpha = grad.Alphas.Average() };
                }
                return null;
            }
            // fallback paint after the url
            var rest = close >= 0 ? value.Substring(close + 1).Trim() : "";
            return rest.Length > 0 ? ResolvePaint(rest, st) : null;
        }
        if (value.Equals("currentColor", StringComparison.OrdinalIgnoreCase)) value = st.Get("color") ?? "black";
        var c = CssValues.ParseColor(value, out var alpha);
        return c == null ? null : new PaintValue { Color = c, Alpha = alpha };
    }

    private static string? Url(string v)
    {
        v = v.Trim();
        if (!v.StartsWith("url(", StringComparison.OrdinalIgnoreCase)) return null;
        int close = v.IndexOf(')');
        if (close < 0) return null;
        var inner = v.Substring(4, close - 4).Trim().Trim('"', '\'');
        int hash = inner.IndexOf('#');
        return hash >= 0 ? inner.Substring(hash + 1) : null;
    }

    private sealed class Gradient
    {
        public bool Radial, UserSpace;
        public float X1, Y1, X2, Y2, Cx, Cy, R, Fx, Fy;
        public AffineTransform? Transform;
        public float[] Offsets = Array.Empty<float>();
        public Color[] Colors = Array.Empty<Color>();
        public float[] Alphas = Array.Empty<float>();
        public string Spread = "pad";

        public Color AverageColor()
        {
            float r = 0, g = 0, b = 0;
            foreach (var c in Colors) { var (cr, cg, cb) = c.ToRgb(); r += cr; g += cg; b += cb; }
            int n = Math.Max(1, Colors.Length);
            return new DeviceRgb(r / n, g / n, b / n);
        }
    }

    private Gradient? LoadGradient(HtmlNode g, Style st)
    {
        // attributes and stops are inherited along the href chain
        var chain = new List<HtmlNode>();
        for (var cur = g; cur != null && chain.Count < 16 && !chain.Contains(cur);)
        {
            chain.Add(cur);
            var href = cur.Attr("href") ?? cur.Attr("xlink:href");
            cur = href != null && href.StartsWith("#", StringComparison.Ordinal) && _ids.TryGetValue(href.Substring(1), out var nx) && nx.Tag is "lineargradient" or "radialgradient" ? nx : null;
        }
        string? A(string name) { foreach (var c in chain) if (c.Attr(name) is { } v) return v; return null; }
        var stopsOwner = chain.FirstOrDefault(c => c.Children.Any(k => k.Tag == "stop"));
        if (stopsOwner == null) return null;
        var gr = new Gradient { Radial = g.Tag == "radialgradient", UserSpace = A("gradientUnits") == "userSpaceOnUse", Spread = A("spreadMethod") ?? "pad" };
        gr.Transform = ParseTransform(A("gradientTransform"));
        float L(string name, string def, Axis axis)
        {
            var v = A(name) ?? def;
            if (gr.UserSpace) return st.Len(v, axis);
            v = v.Trim();
            if (v.EndsWith("%", StringComparison.Ordinal)) return ParseFloat(v.Substring(0, v.Length - 1)) / 100f;
            return ParseFloat(v);
        }
        if (gr.Radial)
        {
            gr.Cx = L("cx", "50%", Axis.X); gr.Cy = L("cy", "50%", Axis.Y); gr.R = L("r", "50%", Axis.Diag);
            gr.Fx = A("fx") != null ? L("fx", "50%", Axis.X) : gr.Cx;
            gr.Fy = A("fy") != null ? L("fy", "50%", Axis.Y) : gr.Cy;
        }
        else
        {
            gr.X1 = L("x1", "0%", Axis.X); gr.Y1 = L("y1", "0%", Axis.Y); gr.X2 = L("x2", "100%", Axis.X); gr.Y2 = L("y2", "0%", Axis.Y);
        }
        var offs = new List<float>(); var cols = new List<Color>(); var alphas = new List<float>();
        foreach (var s in stopsOwner.Children.Where(k => k.Tag == "stop"))
        {
            var ss = st.Derive();
            Apply(s, ss);
            var ov = (s.Attr("offset") ?? ss.GetOwn("offset") ?? "0").Trim();
            float o = ov.EndsWith("%", StringComparison.Ordinal) ? ParseFloat(ov.Substring(0, ov.Length - 1)) / 100f : ParseFloat(ov);
            o = Math.Max(0, Math.Min(1, o));
            if (offs.Count > 0 && o < offs[^1]) o = offs[^1];
            var cv = ss.GetOwn("stop-color") ?? "black";
            if (cv.Equals("currentColor", StringComparison.OrdinalIgnoreCase)) cv = ss.Get("color") ?? "black";
            var c = CssValues.ParseColor(cv, out var a) ?? new DeviceRgb(0, 0, 0);
            float so = float.TryParse(ss.GetOwn("stop-opacity"), NumberStyles.Float, CultureInfo.InvariantCulture, out var sov) ? sov : 1;
            offs.Add(o); cols.Add(c); alphas.Add(Math.Max(0, Math.Min(1, a * so)));
        }
        if (cols.Count == 0) return null;
        gr.Offsets = offs.ToArray(); gr.Colors = cols.ToArray(); gr.Alphas = alphas.ToArray();
        return gr;
    }

    private void PaintGradient(Gradient g, (double x0, double y0, double x1, double y1) box, Style st)
    {
        if (!g.UserSpace)
        {
            double bw = box.x1 - box.x0, bh = box.y1 - box.y0;
            if (bw <= 0 || bh <= 0) return;
            _cv.ConcatMatrix(bw, 0, 0, bh, box.x0, box.y0);
        }
        if (g.Transform is AffineTransform t) _cv.ConcatMatrix(t);
        var offsets = g.Offsets;
        var colors = g.Colors;
        if (g.Spread is "reflect" or "repeat")
        {
            // repeat the stops over a wider range of the axis (enough to cover the shape in practice)
            const int reps = 8;
            var o2 = new List<float>(); var c2 = new List<Color>();
            for (int k = 0; k < reps; k++)
            {
                bool rev = g.Spread == "reflect" && k % 2 == 1;
                for (int i = 0; i < offsets.Length; i++)
                {
                    int j = rev ? offsets.Length - 1 - i : i;
                    float o = rev ? 1 - offsets[j] : offsets[j];
                    o2.Add((k + o) / reps); c2.Add(colors[j]);
                }
            }
            offsets = o2.ToArray(); colors = c2.ToArray();
            if (g.Radial) { g = Clone(g); g.R *= reps; }
            else
            {
                g = Clone(g);
                g.X2 = g.X1 + (g.X2 - g.X1) * reps; g.Y2 = g.Y1 + (g.Y2 - g.Y1) * reps;
            }
        }
        var sh = g.Radial
            ? PdfShading.CreateRadial(g.Fx, g.Fy, 0, g.Cx, g.Cy, g.R, offsets, colors)
            : PdfShading.CreateAxial(g.X1, g.Y1, g.X2, g.Y2, offsets, colors);
        _cv.PaintShading(sh);
    }

    private static Gradient Clone(Gradient g) => new()
    {
        Radial = g.Radial, UserSpace = g.UserSpace, X1 = g.X1, Y1 = g.Y1, X2 = g.X2, Y2 = g.Y2, Cx = g.Cx, Cy = g.Cy, R = g.R,
        Fx = g.Fx, Fy = g.Fy, Transform = g.Transform, Offsets = g.Offsets, Colors = g.Colors, Alphas = g.Alphas, Spread = g.Spread
    };

    // ===================================================================== clipping

    private bool ApplyClip(HtmlNode clip, HtmlNode target, Style st)
    {
        var all = new SvgPath();
        bool evenOdd = false;
        var cst = st.Derive();
        Apply(clip, cst);
        AffineTransform outer = ParseTransform(clip.Attr("transform")) ?? AffineTransform.Identity;
        if (clip.Attr("clipPathUnits") == "objectBoundingBox")
        {
            var tp = ShapePath(target, st);
            if (tp == null || tp.Empty) return false;
            var b = tp.BBox();
            outer = outer.Multiply(new AffineTransform(b.x1 - b.x0, 0, 0, b.y1 - b.y0, b.x0, b.y0));
        }
        void Collect(HtmlNode n, Style ps, AffineTransform m)
        {
            foreach (var c in n.Children)
            {
                if (c.IsText) continue;
                var s = ps.Derive();
                Apply(c, s);
                if (s.Display == "none") continue;
                var cm = (ParseTransform(c.Attr("transform")) ?? AffineTransform.Identity).Multiply(m);
                if (c.Tag == "use")
                {
                    var href = c.Attr("href") ?? c.Attr("xlink:href");
                    if (href != null && href.StartsWith("#", StringComparison.Ordinal) && _ids.TryGetValue(href.Substring(1), out var t) && !IsAncestor(t, c))
                    {
                        var um = AffineTransform.Translate(s.Len(c.Attr("x"), Axis.X), s.Len(c.Attr("y"), Axis.Y)).Multiply(cm);
                        var ts = s.Derive(); Apply(t, ts);
                        var tm = (ParseTransform(t.Attr("transform")) ?? AffineTransform.Identity).Multiply(um);
                        var tp = ShapePath(t, ts);
                        if (tp != null) { all.Append(tp, tm); if ((ts.Get("clip-rule") ?? "nonzero") == "evenodd") evenOdd = true; }
                    }
                    continue;
                }
                if (c.Tag == "text") continue;
                var p = ShapePath(c, s);
                if (p == null) continue;
                all.Append(p, cm);
                if ((s.Get("clip-rule") ?? "nonzero") == "evenodd") evenOdd = true;
            }
        }
        Collect(clip, cst, outer);
        if (all.Empty)
        {
            // an empty clip path hides the element
            return false;
        }
        all.Emit(_cv);
        if (evenOdd) _cv.EoClip(); else _cv.Clip();
        _cv.EndPath();
        return true;
    }

    // ===================================================================== text

    private sealed class TextRun
    {
        public string Text = "";
        public Style Style = null!;
        public float? X, Y;
        public float Dx, Dy;
        public bool NewChunk;
    }

    private void DrawText(HtmlNode n, Style st, float opacity)
    {
        var runs = new List<TextRun>();
        void Collect(HtmlNode node, Style s, bool root)
        {
            bool first = true;
            float? x = FirstLen(node.Attr("x"), s, Axis.X), y = FirstLen(node.Attr("y"), s, Axis.Y);
            float dx = FirstLen(node.Attr("dx"), s, Axis.X) ?? 0, dy = FirstLen(node.Attr("dy"), s, Axis.Y) ?? 0;
            foreach (var c in node.Children)
            {
                if (c.IsText)
                {
                    var r = new TextRun { Text = c.Text, Style = s };
                    if (first) { r.X = x; r.Y = y; r.Dx = dx; r.Dy = dy; r.NewChunk = x != null || y != null; first = false; }
                    runs.Add(r);
                    continue;
                }
                if (c.Tag is not ("tspan" or "a" or "textpath")) continue;
                var cs = s.Derive();
                Apply(c, cs);
                if (cs.Display == "none") continue;
                if (first)
                {
                    // the parent's position applies to its first character, wherever it is
                    runs.Add(new TextRun { Text = "", Style = s, X = x, Y = y, Dx = dx, Dy = dy, NewChunk = x != null || y != null });
                    first = false;
                }
                Collect(c, cs, false);
            }
            if (first && root) runs.Add(new TextRun { Text = "", Style = s, X = x, Y = y, Dx = dx, Dy = dy, NewChunk = true });
        }
        Collect(n, st, true);
        // white space: xml:space default – newlines removed, tabs to spaces, runs of spaces collapsed, leading/trailing trimmed
        bool preserve = (n.Attr("xml:space") ?? "") == "preserve" || (st.Get("white-space") ?? "") is "pre" or "pre-wrap";
        bool lastSpace = true;
        foreach (var r in runs)
        {
            var sb = new StringBuilder();
            foreach (char ch in r.Text)
            {
                if (preserve) { sb.Append(ch is '\n' or '\r' or '\t' ? ' ' : ch); continue; }
                if (ch is '\n' or '\r') continue;
                char cc = ch == '\t' ? ' ' : ch;
                if (cc == ' ') { if (lastSpace) continue; lastSpace = true; }
                else lastSpace = false;
                sb.Append(cc);
            }
            r.Text = sb.ToString();
        }
        if (!preserve)
            for (int i = runs.Count - 1; i >= 0; i--)
            {
                if (runs[i].Text.Length == 0) continue;
                runs[i].Text = runs[i].Text.TrimEnd(' ');
                break;
            }
        // chunks (a new absolute position starts one) for text-anchor
        float penX = 0, penY = 0;
        int k = 0;
        while (k < runs.Count)
        {
            int end = k + 1;
            while (end < runs.Count && !runs[end].NewChunk) end++;
            var chunk = runs.GetRange(k, end - k);
            if (chunk[0].X is float cx) penX = cx;
            if (chunk[0].Y is float cy) penY = cy;
            float width = 0;
            foreach (var r in chunk) width += r.Dx + Measure(r);
            var anchor = chunk[0].Style.Get("text-anchor") ?? "start";
            if (anchor == "middle") penX -= width / 2;
            else if (anchor == "end") penX -= width;
            foreach (var r in chunk)
            {
                penX += r.Dx; penY += r.Dy;
                if (r.Text.Length > 0) penX += DrawRun(r, penX, penY, opacity);
            }
            k = end;
        }
    }

    private static float? FirstLen(string? list, Style s, Axis axis)
    {
        if (string.IsNullOrWhiteSpace(list)) return null;
        var first = list!.Split(new[] { ' ', ',', '\t', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return first == null ? null : s.Len(first, axis);
    }

    private PdfFont FontOf(Style s, string text)
    {
        var fams = (s.Get("font-family") ?? "sans-serif").Split(',').Select(f => f.Trim().Trim('"', '\'')).Where(f => f.Length > 0);
        bool bold = s.Bold, italic = (s.Get("font-style") ?? "normal") is "italic" or "oblique";
        PdfFont? first = null;
        foreach (var f in fams)
        {
            var font = _font(f, bold, italic);
            if (font == null) continue;
            first ??= font;
            if (Covers(font, text)) return font;
        }
        foreach (var f in _fallbacks) if (Covers(f, text)) return f;
        return first ?? _font("sans-serif", bold, italic) ?? PdfFontFactory.CreateFont();
    }

    private static bool Covers(PdfFont f, string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            int cp = char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]) ? char.ConvertToUtf32(text[i], text[++i]) : text[i];
            if (cp is 0x20 or 0x200B or 0x200C or 0x200D) continue;
            if (!f.ContainsGlyph(cp)) return false;
        }
        return true;
    }

    private float Measure(TextRun r)
    {
        if (r.Text.Length == 0) return 0;
        var f = FontOf(r.Style, r.Text);
        float size = r.Style.FontSize;
        float w = f.GetWidth(r.Text, size);
        float ls = r.Style.Len(r.Style.Get("letter-spacing") is { } l && l != "normal" ? l : null, Axis.X);
        return w + ls * r.Text.Length;
    }

    private float DrawRun(TextRun r, float x, float y, float opacity)
    {
        var s = r.Style;
        var f = FontOf(s, r.Text);
        float size = s.FontSize;
        var fill = ResolvePaint(s.Fill, s);
        var stroke = s.StrokeWidth > 0 ? ResolvePaint(s.Stroke, s) : null;
        float w = Measure(r);
        if (fill == null && stroke == null) return w;
        float shift = (s.Get("dominant-baseline") ?? s.Get("alignment-baseline") ?? "") switch
        {
            "middle" or "central" => (f.GetAscent(size) + f.GetDescent() * size / 1000f) / 2,
            "hanging" or "text-before-edge" or "text-top" => f.GetAscent(size),
            "text-after-edge" or "text-bottom" or "ideographic" => f.GetDescent() * size / 1000f,
            _ => 0
        };
        _cv.SaveState();
        float fa = s.FillOpacity * opacity * (fill?.Alpha ?? 1), sa = s.StrokeOpacity * opacity * (stroke?.Alpha ?? 1);
        if (fa < 1 || sa < 1) _cv.SetExtGState(new PdfExtGState().SetFillOpacity(Math.Max(0, fa)).SetStrokeOpacity(Math.Max(0, sa)));
        if (fill != null) _cv.SetFillColor(fill.Color ?? fill.Gradient!.AverageColor());
        if (stroke != null) { _cv.SetStrokeColor(stroke.Color ?? stroke.Gradient!.AverageColor()); _cv.SetLineWidth(s.StrokeWidth); }
        _cv.BeginText();
        _cv.SetFontAndSize(f, size);
        if (fill != null && stroke != null) _cv.SetTextRenderingMode(2);
        else if (stroke != null) _cv.SetTextRenderingMode(1);
        float ls = s.Len(s.Get("letter-spacing") is { } l && l != "normal" ? l : null, Axis.X);
        if (ls != 0) _cv.SetCharacterSpacing(ls);
        if (s.Bold && !f.IsBold() && fill != null && stroke == null)
        {
            // synthetic bold like browsers: fill + thin stroke in the fill color
            _cv.SetTextRenderingMode(2);
            _cv.SetStrokeColor(fill.Color ?? fill.Gradient!.AverageColor());
            _cv.SetLineWidth(size / 30f);
        }
        float skew = (s.Get("font-style") ?? "normal") is "italic" or "oblique" && !f.IsItalic() ? 0.21f : 0;
        _cv.SetTextMatrix(1, 0, -skew, -1, x, y + shift);
        _cv.ShowText(r.Text);
        _cv.EndText();
        var deco = s.Get("text-decoration") ?? "";
        if (deco.Contains("underline") || deco.Contains("line-through"))
        {
            _cv.SetStrokeColor(fill?.Color ?? stroke?.Color ?? new DeviceRgb(0, 0, 0));
            _cv.SetLineWidth(size / 14f);
            _cv.SetTextRenderingMode(0);
            if (deco.Contains("underline")) { _cv.MoveTo(x, y + size * 0.12f); _cv.LineTo(x + w, y + size * 0.12f); _cv.Stroke(); }
            if (deco.Contains("line-through")) { _cv.MoveTo(x, y - size * 0.3f); _cv.LineTo(x + w, y - size * 0.3f); _cv.Stroke(); }
        }
        _cv.RestoreState();
        return w;
    }

    // ===================================================================== styles

    /// <summary>Applies presentation attributes, matching CSS rules and the style attribute (lowest to highest priority).</summary>
    private void Apply(HtmlNode n, Style st)
    {
        foreach (var name in Style.Presentation)
            if (n.Attr(name) is { } v) st.Set(name, v);
        var matched = new List<(CssRule rule, CssDeclaration d)>();
        foreach (var r in _rules)
            if (r.Selector.Matches(n))
                foreach (var d in r.Declarations) matched.Add((r, d));
        foreach (var (r, d) in matched.Where(m => !m.d.Important).OrderBy(m => m.rule.Selector.Specificity).ThenBy(m => m.rule.Order))
            st.Set(d.Property, d.Value);
        if (n.Attr("style") is { } style)
            foreach (var d in CssParser.ParseDeclarations(style).Where(d => !d.Important)) st.Set(d.Property, d.Value);
        foreach (var (r, d) in matched.Where(m => m.d.Important).OrderBy(m => m.rule.Selector.Specificity).ThenBy(m => m.rule.Order))
            st.Set(d.Property, d.Value);
        if (n.Attr("style") is { } style2)
            foreach (var d in CssParser.ParseDeclarations(style2).Where(d => d.Important)) st.Set(d.Property, d.Value);
        st.Resolve();
    }

    internal enum Axis { X, Y, Diag }

    internal sealed class Style
    {
        public static readonly string[] Presentation =
        {
            "fill", "fill-opacity", "fill-rule", "stroke", "stroke-width", "stroke-opacity", "stroke-linecap", "stroke-linejoin",
            "stroke-miterlimit", "stroke-dasharray", "stroke-dashoffset", "opacity", "display", "visibility", "color",
            "font-family", "font-size", "font-weight", "font-style", "text-anchor", "dominant-baseline", "alignment-baseline",
            "letter-spacing", "text-decoration", "clip-path", "clip-rule", "stop-color", "stop-opacity", "overflow", "white-space",
        };

        private static readonly HashSet<string> Inherited = new(StringComparer.Ordinal)
        {
            "fill", "fill-opacity", "fill-rule", "stroke", "stroke-width", "stroke-opacity", "stroke-linecap", "stroke-linejoin",
            "stroke-miterlimit", "stroke-dasharray", "stroke-dashoffset", "visibility", "color", "font-family", "font-size",
            "font-weight", "font-style", "text-anchor", "dominant-baseline", "letter-spacing", "clip-rule", "white-space",
            "text-decoration",
        };

        public Style? Parent;
        private readonly Dictionary<string, string> _own = new(StringComparer.Ordinal);
        public float ViewportW, ViewportH, FontSize = 16;

        public static Style Initial(float w, float h) => new() { ViewportW = w, ViewportH = h };

        public Style Derive() => new() { Parent = this, ViewportW = ViewportW, ViewportH = ViewportH, FontSize = FontSize };

        public void Set(string name, string value)
        {
            name = name.Trim().ToLowerInvariant();
            value = value.Trim();
            if (value == "inherit") { _own.Remove(name); if (Parent?.Get(name) is { } pv) _own[name] = pv; return; }
            if (name == "font")
            {
                // font: [style] [weight] size[/line-height] family
                var parts = value.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < parts.Length; i++)
                {
                    var p = parts[i];
                    if (p is "italic" or "oblique") _own["font-style"] = p;
                    else if (p is "bold" or "bolder" or "lighter" || int.TryParse(p, out _) && p.Length == 3) _own["font-weight"] = p;
                    else if (char.IsDigit(p[0]) || p[0] == '.')
                    {
                        _own["font-size"] = p.Split('/')[0];
                        if (i + 1 < parts.Length) _own["font-family"] = string.Join(" ", parts.Skip(i + 1));
                        break;
                    }
                }
                return;
            }
            _own[name] = value;
        }

        public string? GetOwn(string name) => _own.TryGetValue(name, out var v) ? v : null;

        public string? Get(string name)
        {
            if (_own.TryGetValue(name, out var v)) return v;
            return Inherited.Contains(name) ? Parent?.Get(name) : null;
        }

        public void Resolve()
        {
            if (GetOwn("font-size") is { } fs)
            {
                float parentSize = Parent?.FontSize ?? 16;
                fs = fs.Trim().ToLowerInvariant();
                FontSize = fs switch
                {
                    "xx-small" => 9, "x-small" => 10, "small" => 13, "medium" => 16, "large" => 18, "x-large" => 24, "xx-large" => 32,
                    "smaller" => parentSize / 1.2f, "larger" => parentSize * 1.2f,
                    _ => fs.EndsWith("%", StringComparison.Ordinal) ? parentSize * ParseFloat(fs.Substring(0, fs.Length - 1)) / 100f
                        : ParseLength(fs, parentSize, 0)
                };
                if (FontSize <= 0) FontSize = parentSize;
            }
            // stroke-width is resolved where declared (em/% inherit as computed values)
            if (GetOwn("stroke-width") is { } sw) _strokeWidth = Math.Max(0, Len(sw, Axis.Diag));
            else _strokeWidth = null;
        }

        private float? _strokeWidth;
        public float StrokeWidth
        {
            get
            {
                for (var s = this; s != null; s = s.Parent) if (s._strokeWidth is float w) return w;
                return 1;
            }
        }

        public string Fill => Get("fill") ?? "black";
        public string Stroke => Get("stroke") ?? "none";
        public string Display => GetOwn("display") ?? "inline";
        public bool Hidden => (Get("visibility") ?? "visible") is "hidden" or "collapse";
        public float Opacity => Op(GetOwn("opacity"));
        public float FillOpacity => Op(Get("fill-opacity")) * (Hidden ? 0 : 1);
        public float StrokeOpacity => Op(Get("stroke-opacity")) * (Hidden ? 0 : 1);
        public bool Bold => (Get("font-weight") ?? "normal").Trim() switch
        {
            "bold" or "bolder" => true,
            var w => int.TryParse(w, out var n) && n >= 600,
        };

        private static float Op(string? v)
        {
            if (v == null) return 1;
            v = v.Trim();
            float f = v.EndsWith("%", StringComparison.Ordinal) ? ParseFloat(v.Substring(0, v.Length - 1)) / 100f : ParseFloat(v, 1);
            return Math.Max(0, Math.Min(1, f));
        }

        /// <summary>A length in user units; percentages refer to the viewport (width, height or normalized diagonal).</summary>
        public float Len(string? v, Axis axis)
        {
            if (string.IsNullOrWhiteSpace(v)) return 0;
            float basis = axis switch
            {
                Axis.X => ViewportW,
                Axis.Y => ViewportH,
                _ => (float)(Math.Sqrt(ViewportW * ViewportW + ViewportH * ViewportH) / Math.Sqrt(2)),
            };
            return ParseLength(v!.Trim(), FontSize, basis);
        }
    }

    // ===================================================================== parsing helpers

    internal static float ParseFloat(string s, float def = 0) =>
        float.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : def;

    /// <summary>Parses "12", "12px", "1.5em", "10%", "2mm" ... into px.</summary>
    internal static float ParseLength(string v, float fontSize, float percentBasis)
    {
        v = v.Trim().ToLowerInvariant();
        int i = 0;
        while (i < v.Length && (char.IsDigit(v[i]) || v[i] is '.' or '-' or '+' || (v[i] == 'e' && i + 1 < v.Length && (char.IsDigit(v[i + 1]) || v[i + 1] is '-' or '+')))) i++;
        float num = ParseFloat(v.Substring(0, i));
        var unit = v.Substring(i).Trim();
        return unit switch
        {
            "" or "px" => num,
            "pt" => num / 0.75f,
            "pc" => num * 16,
            "mm" => num * 96 / 25.4f,
            "cm" => num * 96 / 2.54f,
            "in" => num * 96,
            "q" => num * 96 / 101.6f,
            "em" => num * fontSize,
            "rem" => num * 16,
            "ex" => num * fontSize / 2,
            "%" => num * percentBasis / 100f,
            _ => num,
        };
    }

    internal static List<double> Numbers(string s)
    {
        var list = new List<double>();
        int i = 0;
        while (i < s.Length)
        {
            char c = s[i];
            if (char.IsDigit(c) || c is '.' or '-' or '+')
            {
                int start = i;
                if (c is '-' or '+') i++;
                bool dot = false;
                while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.' && !dot)) { if (s[i] == '.') dot = true; i++; }
                if (i < s.Length && s[i] is 'e' or 'E' && i + 1 < s.Length && (char.IsDigit(s[i + 1]) || s[i + 1] is '-' or '+'))
                {
                    i += 2;
                    while (i < s.Length && char.IsDigit(s[i])) i++;
                }
                if (double.TryParse(s.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) list.Add(d);
                continue;
            }
            i++;
        }
        return list;
    }

    internal static AffineTransform? ParseTransform(string? v)
    {
        if (string.IsNullOrWhiteSpace(v) || v!.Trim() == "none") return null;
        var m = AffineTransform.Identity;
        int i = 0;
        bool any = false;
        while (i < v.Length)
        {
            while (i < v.Length && (char.IsWhiteSpace(v[i]) || v[i] == ',')) i++;
            int nameStart = i;
            while (i < v.Length && char.IsLetter(v[i])) i++;
            var name = v.Substring(nameStart, i - nameStart).ToLowerInvariant();
            while (i < v.Length && char.IsWhiteSpace(v[i])) i++;
            if (name.Length == 0 || i >= v.Length || v[i] != '(') break;
            int close = v.IndexOf(')', i);
            if (close < 0) break;
            var raw = v.Substring(i + 1, close - i - 1);
            var a = Numbers(raw);
            bool deg = !raw.Contains("rad");
            i = close + 1;
            AffineTransform t;
            switch (name)
            {
                case "matrix" when a.Count == 6: t = new AffineTransform(a[0], a[1], a[2], a[3], a[4], a[5]); break;
                case "translate" when a.Count >= 1: t = AffineTransform.Translate(a[0], a.Count > 1 ? a[1] : 0); break;
                case "translatex" when a.Count == 1: t = AffineTransform.Translate(a[0], 0); break;
                case "translatey" when a.Count == 1: t = AffineTransform.Translate(0, a[0]); break;
                case "scale" when a.Count >= 1: t = AffineTransform.Scale(a[0], a.Count > 1 ? a[1] : a[0]); break;
                case "rotate" when a.Count >= 1:
                {
                    double rad = deg ? a[0] * Math.PI / 180 : a[0];
                    t = AffineTransform.Rotation(rad);
                    if (a.Count == 3) t = AffineTransform.Translate(-a[1], -a[2]).Multiply(t).Multiply(AffineTransform.Translate(a[1], a[2]));
                    break;
                }
                case "skewx" when a.Count == 1: t = new AffineTransform(1, 0, Math.Tan(a[0] * Math.PI / 180), 1, 0, 0); break;
                case "skewy" when a.Count == 1: t = new AffineTransform(1, Math.Tan(a[0] * Math.PI / 180), 0, 1, 0, 0); break;
                default: continue;
            }
            // transform lists apply right to left: the rightmost transform acts on the points first
            m = t.Multiply(m);
            any = true;
        }
        return any ? m : null;
    }
}

/// <summary>An SVG path in absolute coordinates (move, line, cubic, close), parsed from path data or built from shapes.</summary>
internal sealed class SvgPath
{
    private readonly List<(char op, double[] p)> _segs = new();
    public bool IsLine;
    public bool Empty => _segs.Count == 0 || _segs.All(s => s.op == 'M');

    public void MoveTo(double x, double y) => _segs.Add(('M', new[] { x, y }));
    public void LineTo(double x, double y) => _segs.Add(('L', new[] { x, y }));
    public void CurveTo(double x1, double y1, double x2, double y2, double x, double y) => _segs.Add(('C', new[] { x1, y1, x2, y2, x, y }));
    public void Close() => _segs.Add(('Z', Array.Empty<double>()));

    public void Ellipse(double cx, double cy, double rx, double ry)
    {
        const double k = 0.5522847498;
        MoveTo(cx + rx, cy);
        CurveTo(cx + rx, cy + k * ry, cx + k * rx, cy + ry, cx, cy + ry);
        CurveTo(cx - k * rx, cy + ry, cx - rx, cy + k * ry, cx - rx, cy);
        CurveTo(cx - rx, cy - k * ry, cx - k * rx, cy - ry, cx, cy - ry);
        CurveTo(cx + k * rx, cy - ry, cx + rx, cy - k * ry, cx + rx, cy);
        Close();
    }

    public void Append(SvgPath other, AffineTransform m)
    {
        foreach (var (op, p) in other._segs)
        {
            var q = new double[p.Length];
            for (int i = 0; i + 1 < p.Length; i += 2) { var (x, y) = m.Transform(p[i], p[i + 1]); q[i] = x; q[i + 1] = y; }
            _segs.Add((op, q));
        }
    }

    public void Emit(PdfCanvas cv)
    {
        foreach (var (op, p) in _segs)
        {
            switch (op)
            {
                case 'M': cv.MoveTo(p[0], p[1]); break;
                case 'L': cv.LineTo(p[0], p[1]); break;
                case 'C': cv.CurveTo(p[0], p[1], p[2], p[3], p[4], p[5]); break;
                case 'Z': cv.ClosePath(); break;
            }
        }
    }

    /// <summary>The bounding box (exact for lines, the control polygon for curves – exact for circles and ellipses).</summary>
    public (double x0, double y0, double x1, double y1) BBox()
    {
        double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
        foreach (var (_, p) in _segs)
            for (int i = 0; i + 1 < p.Length; i += 2)
            {
                x0 = Math.Min(x0, p[i]); x1 = Math.Max(x1, p[i]);
                y0 = Math.Min(y0, p[i + 1]); y1 = Math.Max(y1, p[i + 1]);
            }
        return x0 > x1 ? (0, 0, 0, 0) : (x0, y0, x1, y1);
    }

    /// <summary>Parses SVG path data (all commands, relative and absolute, implicit repeats, arcs).</summary>
    public static SvgPath Parse(string d)
    {
        var path = new SvgPath();
        int i = 0;
        double cx = 0, cy = 0, sx = 0, sy = 0, lcx = 0, lcy = 0; // current, subpath start, last control point
        char cmd = ' ', prev = ' ';
        bool Num(out double v)
        {
            v = 0;
            while (i < d.Length && (char.IsWhiteSpace(d[i]) || d[i] == ',')) i++;
            if (i >= d.Length) return false;
            int start = i;
            if (d[i] is '-' or '+') i++;
            bool dot = false, digits = false;
            while (i < d.Length && (char.IsDigit(d[i]) || d[i] == '.' && !dot)) { if (d[i] == '.') dot = true; else digits = true; i++; }
            if (!digits) { i = start; return false; }
            if (i < d.Length && d[i] is 'e' or 'E' && i + 1 < d.Length && (char.IsDigit(d[i + 1]) || d[i + 1] is '-' or '+'))
            {
                i += 2;
                while (i < d.Length && char.IsDigit(d[i])) i++;
            }
            return double.TryParse(d.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        }
        bool Flag(out bool f)
        {
            f = false;
            while (i < d.Length && (char.IsWhiteSpace(d[i]) || d[i] == ',')) i++;
            if (i >= d.Length || d[i] is not ('0' or '1')) return false;
            f = d[i] == '1';
            i++;
            return true;
        }
        while (true)
        {
            while (i < d.Length && (char.IsWhiteSpace(d[i]) || d[i] == ',')) i++;
            if (i >= d.Length) break;
            if (char.IsLetter(d[i]) && d[i] is not ('e' or 'E')) { cmd = d[i]; i++; }
            else if (cmd == ' ') break;
            bool rel = char.IsLower(cmd);
            char up = char.ToUpperInvariant(cmd);
            double ox = rel ? cx : 0, oy = rel ? cy : 0;
            switch (up)
            {
                case 'M':
                {
                    if (!Num(out var x) || !Num(out var y)) return path;
                    cx = ox + x; cy = oy + y; sx = cx; sy = cy;
                    path.MoveTo(cx, cy);
                    cmd = rel ? 'l' : 'L'; // following pairs are lines
                    lcx = cx; lcy = cy;
                    prev = 'M';
                    continue;
                }
                case 'L':
                {
                    if (!Num(out var x) || !Num(out var y)) return path;
                    cx = ox + x; cy = oy + y; path.LineTo(cx, cy);
                    break;
                }
                case 'H':
                {
                    if (!Num(out var x)) return path;
                    cx = (rel ? cx : 0) + x; path.LineTo(cx, cy);
                    break;
                }
                case 'V':
                {
                    if (!Num(out var y)) return path;
                    cy = (rel ? cy : 0) + y; path.LineTo(cx, cy);
                    break;
                }
                case 'C':
                {
                    if (!Num(out var x1) || !Num(out var y1) || !Num(out var x2) || !Num(out var y2) || !Num(out var x) || !Num(out var y)) return path;
                    path.CurveTo(ox + x1, oy + y1, ox + x2, oy + y2, ox + x, oy + y);
                    lcx = ox + x2; lcy = oy + y2; cx = ox + x; cy = oy + y;
                    prev = 'C';
                    continue;
                }
                case 'S':
                {
                    if (!Num(out var x2) || !Num(out var y2) || !Num(out var x) || !Num(out var y)) return path;
                    double x1 = prev is 'C' or 'S' ? 2 * cx - lcx : cx, y1 = prev is 'C' or 'S' ? 2 * cy - lcy : cy;
                    path.CurveTo(x1, y1, ox + x2, oy + y2, ox + x, oy + y);
                    lcx = ox + x2; lcy = oy + y2; cx = ox + x; cy = oy + y;
                    prev = 'S';
                    continue;
                }
                case 'Q':
                {
                    if (!Num(out var qx) || !Num(out var qy) || !Num(out var x) || !Num(out var y)) return path;
                    Quad(path, cx, cy, ox + qx, oy + qy, ox + x, oy + y);
                    lcx = ox + qx; lcy = oy + qy; cx = ox + x; cy = oy + y;
                    prev = 'Q';
                    continue;
                }
                case 'T':
                {
                    if (!Num(out var x) || !Num(out var y)) return path;
                    double qx = prev is 'Q' or 'T' ? 2 * cx - lcx : cx, qy = prev is 'Q' or 'T' ? 2 * cy - lcy : cy;
                    Quad(path, cx, cy, qx, qy, ox + x, oy + y);
                    lcx = qx; lcy = qy; cx = ox + x; cy = oy + y;
                    prev = 'T';
                    continue;
                }
                case 'A':
                {
                    if (!Num(out var rx) || !Num(out var ry) || !Num(out var rot) || !Flag(out var large) || !Flag(out var sweep) || !Num(out var x) || !Num(out var y)) return path;
                    Arc(path, cx, cy, rx, ry, rot, large, sweep, ox + x, oy + y);
                    cx = ox + x; cy = oy + y;
                    break;
                }
                case 'Z':
                    path.Close();
                    cx = sx; cy = sy;
                    prev = 'Z';
                    lcx = cx; lcy = cy;
                    // a command letter must follow
                    while (i < d.Length && (char.IsWhiteSpace(d[i]) || d[i] == ',')) i++;
                    if (i < d.Length && !char.IsLetter(d[i])) return path;
                    continue;
                default:
                    return path;
            }
            prev = up;
            lcx = cx; lcy = cy;
        }
        return path;
    }

    private static void Quad(SvgPath p, double x0, double y0, double qx, double qy, double x, double y) =>
        p.CurveTo(x0 + 2.0 / 3 * (qx - x0), y0 + 2.0 / 3 * (qy - y0), x + 2.0 / 3 * (qx - x), y + 2.0 / 3 * (qy - y), x, y);

    /// <summary>An elliptical arc (SVG endpoint parameterization, F.6) as cubic Béziers.</summary>
    private static void Arc(SvgPath p, double x1, double y1, double rx, double ry, double phiDeg, bool large, bool sweep, double x2, double y2)
    {
        if (x1 == x2 && y1 == y2) return;
        rx = Math.Abs(rx); ry = Math.Abs(ry);
        if (rx == 0 || ry == 0) { p.LineTo(x2, y2); return; }
        double phi = phiDeg * Math.PI / 180, cos = Math.Cos(phi), sin = Math.Sin(phi);
        double dx = (x1 - x2) / 2, dy = (y1 - y2) / 2;
        double x1p = cos * dx + sin * dy, y1p = -sin * dx + cos * dy;
        double lambda = x1p * x1p / (rx * rx) + y1p * y1p / (ry * ry);
        if (lambda > 1) { double s = Math.Sqrt(lambda); rx *= s; ry *= s; }
        double num = rx * rx * ry * ry - rx * rx * y1p * y1p - ry * ry * x1p * x1p;
        double den = rx * rx * y1p * y1p + ry * ry * x1p * x1p;
        double coef = Math.Sqrt(Math.Max(0, num / den)) * (large == sweep ? -1 : 1);
        double cxp = coef * rx * y1p / ry, cyp = -coef * ry * x1p / rx;
        double cx = cos * cxp - sin * cyp + (x1 + x2) / 2, cy = sin * cxp + cos * cyp + (y1 + y2) / 2;
        double Angle(double ux, double uy, double vx, double vy)
        {
            double a = Math.Atan2(ux * vy - uy * vx, ux * vx + uy * vy);
            return a;
        }
        double th1 = Angle(1, 0, (x1p - cxp) / rx, (y1p - cyp) / ry);
        double dth = Angle((x1p - cxp) / rx, (y1p - cyp) / ry, (-x1p - cxp) / rx, (-y1p - cyp) / ry);
        if (!sweep && dth > 0) dth -= 2 * Math.PI;
        else if (sweep && dth < 0) dth += 2 * Math.PI;
        int segs = (int)Math.Ceiling(Math.Abs(dth) / (Math.PI / 2) - 1e-9);
        segs = Math.Max(1, segs);
        double delta = dth / segs;
        double t = 4.0 / 3 * Math.Tan(delta / 4);
        double th = th1;
        for (int k = 0; k < segs; k++)
        {
            double c1 = Math.Cos(th), s1 = Math.Sin(th), c2 = Math.Cos(th + delta), s2 = Math.Sin(th + delta);
            double ex1 = c1 - t * s1, ey1 = s1 + t * c1, ex2 = c2 + t * s2, ey2 = s2 - t * c2;
            (double, double) Map(double ux, double uy) => (cx + rx * ux * cos - ry * uy * sin, cy + rx * ux * sin + ry * uy * cos);
            var (ax, ay) = Map(ex1, ey1);
            var (bx, by) = Map(ex2, ey2);
            var (ex, ey) = Map(c2, s2);
            p.CurveTo(ax, ay, bx, by, ex, ey);
            th += delta;
        }
    }
}
