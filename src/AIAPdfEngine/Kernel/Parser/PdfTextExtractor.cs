using System.Text;
using AIAPdfEngine.Kernel.Geom;
using AIAPdfEngine.Kernel.Pdf;

namespace AIAPdfEngine.Kernel.Parser;

/// <summary>A piece of text with its position on the page (user space).</summary>
public sealed class TextChunk
{
    public string Text { get; init; } = "";
    public float X { get; init; }
    public float Y { get; init; }
    public float EndX { get; init; }
    public float FontSize { get; init; }
    public float SpaceWidth { get; init; }
    public string FontName { get; init; } = "";
    /// <summary>Text rendering mode (Tr) the chunk was shown with: 0 fill, 1 stroke, 2 fill + stroke, 3 invisible, 4–7 with clipping.</summary>
    public int RenderMode { get; init; }
}

public interface ITextExtractionStrategy
{
    void EventOccurred(TextChunk chunk);
    string GetResultantText();
}

/// <summary>A painted path (one subpath): its bounds on the page and how it was painted.</summary>
public sealed class PathRenderInfo
{
    /// <summary>Bounds of the subpath's points in page space (without the line width).</summary>
    public Rectangle Bounds { get; init; } = new(0, 0, 0, 0);
    public bool Stroke { get; init; }
    public bool Fill { get; init; }
    /// <summary>Stroke width in page space.</summary>
    public float LineWidth { get; init; }
}

/// <summary>A drawn image: its bounds on the page and its size in pixels.</summary>
public sealed class ImageRenderInfo
{
    public Rectangle Bounds { get; init; } = new(0, 0, 0, 0);
    public int PixelWidth { get; init; }
    public int PixelHeight { get; init; }
}

/// <summary>
/// Optional interface for an extraction strategy that also wants the page's graphics: every painted subpath
/// (lines, rectangles, shapes) and every image, with their positions on the page.
/// </summary>
public interface IGraphicsListener
{
    void PathPainted(PathRenderInfo info);
    void ImageRendered(ImageRenderInfo info);
}

/// <summary>Returns text in content-stream order, adding line breaks when the baseline changes.</summary>
public class SimpleTextExtractionStrategy : ITextExtractionStrategy
{
    private readonly StringBuilder _sb = new();
    private TextChunk? _last;
    public void EventOccurred(TextChunk c)
    {
        if (_last != null)
        {
            if (Math.Abs(c.Y - _last.Y) > Math.Max(1, c.FontSize * 0.3f)) _sb.Append('\n');
            else if (c.X - _last.EndX > c.SpaceWidth * 0.5f && !_sb.ToString().EndsWith(' ') && !c.Text.StartsWith(' ')) _sb.Append(' ');
        }
        _sb.Append(c.Text);
        _last = c;
    }
    public string GetResultantText() => _sb.ToString();
}

/// <summary>Sorts text by position (top to bottom, left to right) – the usual reading order.</summary>
public class LocationTextExtractionStrategy : ITextExtractionStrategy
{
    private readonly List<TextChunk> _chunks = new();
    public void EventOccurred(TextChunk c) { if (c.Text.Length > 0) _chunks.Add(c); }
    public IReadOnlyList<TextChunk> GetChunks() => _chunks;

    public string GetResultantText()
    {
        var lines = new List<List<TextChunk>>();
        foreach (var c in _chunks.OrderByDescending(c => c.Y))
        {
            var line = lines.FirstOrDefault(l => Math.Abs(l[0].Y - c.Y) <= Math.Max(1.5f, Math.Min(l[0].FontSize, c.FontSize) * 0.35f));
            if (line == null) lines.Add(line = new List<TextChunk>());
            line.Add(c);
        }
        var sb = new StringBuilder();
        foreach (var line in lines.OrderByDescending(l => l.Average(c => c.Y)))
        {
            TextChunk? prev = null;
            foreach (var c in line.OrderBy(c => c.X))
            {
                if (prev != null && c.X - prev.EndX > Math.Max(c.SpaceWidth, prev.SpaceWidth) * 0.5f && sb.Length > 0 && sb[^1] != ' ' && !c.Text.StartsWith(' ')) sb.Append(' ');
                sb.Append(c.Text);
                prev = c;
            }
            sb.Append('\n');
        }
        return sb.ToString().TrimEnd('\n');
    }
}

public static class PdfTextExtractor
{
    public static string GetTextFromPage(PdfPage page) => GetTextFromPage(page, new LocationTextExtractionStrategy());

    public static string GetTextFromPage(PdfPage page, ITextExtractionStrategy strategy)
    {
        new PdfCanvasProcessor(strategy).ProcessPageContent(page);
        return strategy.GetResultantText();
    }

    public static string GetText(PdfDocument doc)
    {
        var sb = new StringBuilder();
        for (int i = 1; i <= doc.GetNumberOfPages(); i++)
        {
            if (i > 1) sb.Append("\n\f");
            sb.Append(GetTextFromPage(doc.GetPage(i)));
        }
        return sb.ToString();
    }
}

/// <summary>Interprets content stream operators relevant to text extraction.</summary>
public class PdfCanvasProcessor
{
    private readonly ITextExtractionStrategy _strategy;
    private readonly Dictionary<PdfDictionary, FontDecoder> _fonts = new(ReferenceEqualityComparer.Instance);
    private int _depth;

    public PdfCanvasProcessor(ITextExtractionStrategy strategy) => _strategy = strategy;

    private sealed class GState
    {
        public AffineTransform Ctm = AffineTransform.Identity;
        public FontDecoder? Font;
        public float FontSize = 12, Tc, Tw, Tz = 100, TL, Rise, LineWidth = 1;
        public int Tr;
        public GState Clone() => (GState)MemberwiseClone();
    }

    public void ProcessPageContent(PdfPage page) =>
        Process(page.GetContentBytes(), page.GetResources().GetPdfObject(), AffineTransform.Identity);

    private void Process(byte[] content, PdfDictionary resources, AffineTransform baseCtm)
    {
        if (++_depth > 20) { _depth--; return; }
        var gs = new GState { Ctm = baseCtm };
        var stack = new Stack<GState>();
        var tm = AffineTransform.Identity;
        var tlm = AffineTransform.Identity;
        var ops = new List<PdfObject>();
        var t = new PdfTokenizer(content);
        var graphics = _strategy as IGraphicsListener;
        var subpaths = new List<List<(double x, double y)>>();
        List<(double x, double y)>? cur = null;
        (double x, double y) P(float x, float y) => gs.Ctm.Transform(x, y);
        void Paint(bool stroke, bool fill)
        {
            if (graphics != null)
            {
                double sc = Math.Sqrt(Math.Abs(gs.Ctm.A * gs.Ctm.D - gs.Ctm.B * gs.Ctm.C));
                foreach (var sp in subpaths)
                {
                    if (sp.Count == 0) continue;
                    double x0 = sp.Min(q => q.x), x1 = sp.Max(q => q.x), y0 = sp.Min(q => q.y), y1 = sp.Max(q => q.y);
                    graphics.PathPainted(new PathRenderInfo
                    {
                        Bounds = new Rectangle((float)x0, (float)y0, (float)(x1 - x0), (float)(y1 - y0)),
                        Stroke = stroke, Fill = fill, LineWidth = (float)(gs.LineWidth * sc)
                    });
                }
            }
            subpaths.Clear(); cur = null;
        }
        while (true)
        {
            var o = t.ReadObject(allowRefs: false);
            if (o == null) break;
            if (o is not PdfKeyword kw) { ops.Add(o); continue; }
            string op = kw.Value;
            float F(int i) => i < ops.Count && ops[i] is PdfNumber n ? n.FloatValue() : 0;
            switch (op)
            {
                case "w": gs.LineWidth = F(0); break;
                case "m": cur = new List<(double, double)> { P(F(0), F(1)) }; subpaths.Add(cur); break;
                case "l": if (cur != null) cur.Add(P(F(0), F(1))); break;
                case "c": if (cur != null) { cur.Add(P(F(0), F(1))); cur.Add(P(F(2), F(3))); cur.Add(P(F(4), F(5))); } break;
                case "v": case "y": if (cur != null) { cur.Add(P(F(0), F(1))); cur.Add(P(F(2), F(3))); } break;
                case "re":
                    subpaths.Add(new List<(double, double)> { P(F(0), F(1)), P(F(0) + F(2), F(1)), P(F(0), F(1) + F(3)), P(F(0) + F(2), F(1) + F(3)) });
                    cur = null;
                    break;
                case "S": case "s": Paint(true, false); break;
                case "f": case "F": case "f*": Paint(false, true); break;
                case "B": case "B*": case "b": case "b*": Paint(true, true); break;
                case "n": Paint(false, false); break;
                case "q": stack.Push(gs.Clone()); break;
                case "Q": if (stack.Count > 0) gs = stack.Pop(); break;
                case "cm": gs.Ctm = new AffineTransform(F(0), F(1), F(2), F(3), F(4), F(5)).Multiply(gs.Ctm); break;
                case "BT": tm = tlm = AffineTransform.Identity; break;
                case "Tf":
                    if (ops.Count >= 2 && ops[0] is PdfName fn)
                    {
                        var fd = resources.GetAsDictionary(PdfName.Font)?.GetAsDictionary(fn);
                        gs.Font = fd == null ? null : GetFont(fd);
                        gs.FontSize = F(1);
                    }
                    break;
                case "Tc": gs.Tc = F(0); break;
                case "Tw": gs.Tw = F(0); break;
                case "Tz": gs.Tz = F(0); break;
                case "Tr": gs.Tr = (int)F(0); break;
                case "TL": gs.TL = F(0); break;
                case "Ts": gs.Rise = F(0); break;
                case "Td": tlm = AffineTransform.Translate(F(0), F(1)).Multiply(tlm); tm = tlm; break;
                case "TD": gs.TL = -F(1); tlm = AffineTransform.Translate(F(0), F(1)).Multiply(tlm); tm = tlm; break;
                case "Tm": tlm = tm = new AffineTransform(F(0), F(1), F(2), F(3), F(4), F(5)); break;
                case "T*": tlm = AffineTransform.Translate(0, -gs.TL).Multiply(tlm); tm = tlm; break;
                case "Tj": if (ops.Count > 0 && ops[0] is PdfString s) Show(s.GetValueBytes(), gs, ref tm); break;
                case "'":
                    tlm = AffineTransform.Translate(0, -gs.TL).Multiply(tlm); tm = tlm;
                    if (ops.Count > 0 && ops[^1] is PdfString s1) Show(s1.GetValueBytes(), gs, ref tm);
                    break;
                case "\"":
                    gs.Tw = F(0); gs.Tc = F(1);
                    tlm = AffineTransform.Translate(0, -gs.TL).Multiply(tlm); tm = tlm;
                    if (ops.Count > 2 && ops[2] is PdfString s2) Show(s2.GetValueBytes(), gs, ref tm);
                    break;
                case "TJ":
                    if (ops.Count > 0 && ops[0] is PdfArray arr)
                        foreach (var e in arr)
                        {
                            if (e is PdfString es) Show(es.GetValueBytes(), gs, ref tm);
                            else if (e is PdfNumber adj)
                            {
                                float tx = -adj.FloatValue() / 1000f * gs.FontSize * gs.Tz / 100f;
                                tm = AffineTransform.Translate(tx, 0).Multiply(tm);
                            }
                        }
                    break;
                case "Do":
                    if (graphics != null && ops.Count > 0 && ops[0] is PdfName imn && resources.GetAsDictionary(PdfName.XObject)?.GetAsStream(imn) is { } ims
                        && ims.GetAsName(PdfName.Subtype)?.Value == "Image")
                        graphics.ImageRendered(new ImageRenderInfo
                        {
                            Bounds = UnitSquare(gs.Ctm), PixelWidth = ims.GetAsNumber(PdfName.Width)?.IntValue() ?? 0,
                            PixelHeight = ims.GetAsNumber(PdfName.Height)?.IntValue() ?? 0
                        });
                    if (ops.Count > 0 && ops[0] is PdfName xn && resources.GetAsDictionary(PdfName.XObject)?.GetAsStream(xn) is { } xs
                        && xs.GetAsName(PdfName.Subtype)?.Value == "Form")
                    {
                        var m = xs.GetAsArray(PdfName.Matrix)?.ToFloatArray();
                        var fm = m is { Length: 6 } ? new AffineTransform(m[0], m[1], m[2], m[3], m[4], m[5]) : AffineTransform.Identity;
                        Process(xs.GetBytes(), xs.GetAsDictionary(PdfName.Resources) ?? resources, fm.Multiply(gs.Ctm));
                    }
                    break;
                case "BMC": BeginMarked(null); break;
                case "BDC":
                {
                    var p = ops.Count > 1 ? ops[1] : null;
                    if (p is PdfName pn) p = resources.GetAsDictionary("Properties")?.GetAsDictionary(pn);
                    BeginMarked(p);
                    break;
                }
                case "EMC": EndMarked(); break;
                case "BI":
                    graphics?.ImageRendered(new ImageRenderInfo { Bounds = UnitSquare(gs.Ctm) });
                    // skip inline image data
                    int id = t.IndexOf("ID", t.Pos);
                    int ei = id < 0 ? -1 : FindEI(content, id + 3);
                    t.Pos = ei < 0 ? content.Length : ei + 2;
                    break;
            }
            ops.Clear();
        }
        _depth--;
    }

    private static Rectangle UnitSquare(AffineTransform m)
    {
        var pts = new[] { m.Transform(0, 0), m.Transform(1, 0), m.Transform(0, 1), m.Transform(1, 1) };
        double x0 = pts.Min(p => p.x), x1 = pts.Max(p => p.x), y0 = pts.Min(p => p.y), y1 = pts.Max(p => p.y);
        return new Rectangle((float)x0, (float)y0, (float)(x1 - x0), (float)(y1 - y0));
    }

    private static int FindEI(byte[] d, int from)
    {
        for (int i = from; i + 2 < d.Length; i++)
            if (d[i] == 'E' && d[i + 1] == 'I' && PdfTokenizer.IsWhite(d[i - 1]) && (i + 2 >= d.Length || PdfTokenizer.IsWhite(d[i + 2]))) return i;
        return -1;
    }

    // /ActualText spans: glyphs inside are replaced by the span's text (correct logical order for shaped scripts)
    private readonly Stack<ActualSpan?> _marked = new();
    private sealed class ActualSpan { public string Text = ""; public TextChunk? First, Last; }
    private ActualSpan? ActiveSpan => _marked.FirstOrDefault(m => m != null);

    private void BeginMarked(PdfObject? props)
    {
        var dict = props as PdfDictionary;
        var at = dict?.GetAsString("ActualText");
        _marked.Push(at != null && ActiveSpan == null ? new ActualSpan { Text = at.GetValue() } : null);
    }

    private void EndMarked()
    {
        if (_marked.Count == 0) return;
        var span = _marked.Pop();
        if (span?.First == null) return;
        _strategy.EventOccurred(new TextChunk
        {
            Text = span.Text, X = span.First.X, Y = span.First.Y, EndX = span.Last!.EndX,
            FontSize = span.First.FontSize, SpaceWidth = span.First.SpaceWidth, FontName = span.First.FontName,
            RenderMode = span.First.RenderMode
        });
    }

    private void Emit(TextChunk chunk)
    {
        var span = ActiveSpan;
        if (span == null) { _strategy.EventOccurred(chunk); return; }
        span.First ??= chunk;
        span.Last = chunk;
    }

    private void Show(byte[] bytes, GState gs, ref AffineTransform tm)
    {
        var font = gs.Font;
        if (font == null) return;
        var sb = new StringBuilder();
        var start = new AffineTransform(1, 0, 0, 1, 0, gs.Rise).Multiply(tm).Multiply(gs.Ctm);
        float scale = gs.Tz / 100f;
        foreach (var (code, len) in font.Codes(bytes))
        {
            sb.Append(font.Decode(code));
            float w = font.Width(code) / 1000f * gs.FontSize;
            float adv = (w + gs.Tc + (len == 1 && code == 32 ? gs.Tw : 0)) * scale;
            tm = AffineTransform.Translate(adv, 0).Multiply(tm);
        }
        var end = new AffineTransform(1, 0, 0, 1, 0, gs.Rise).Multiply(tm).Multiply(gs.Ctm);
        var (x0, y0) = start.Transform(0, 0);
        var (x1, _) = end.Transform(0, 0);
        double sy = Math.Sqrt(start.C * start.C + start.D * start.D);
        float effSize = (float)(gs.FontSize * sy);
        double sx = Math.Sqrt(start.A * start.A + start.B * start.B);
        Emit(new TextChunk
        {
            Text = sb.ToString(), X = (float)x0, Y = (float)y0, EndX = (float)x1, FontSize = effSize,
            SpaceWidth = (float)(font.Width(32) / 1000f * gs.FontSize * sx * scale) is var spw && spw > 0 ? spw : effSize * 0.25f,
            FontName = font.Name, RenderMode = gs.Tr
        });
    }

    private FontDecoder GetFont(PdfDictionary fd)
    {
        if (!_fonts.TryGetValue(fd, out var f)) _fonts[fd] = f = new FontDecoder(fd);
        return f;
    }
}

/// <summary>Maps character codes of a font to Unicode and glyph widths.</summary>
internal sealed class FontDecoder
{
    public string Name { get; }
    private readonly bool _twoByte;
    private readonly Dictionary<int, string> _toUnicode = new();
    private readonly string?[] _encoding = new string?[256];
    private readonly Dictionary<int, float> _widths = new();
    private readonly float _defaultWidth;
    private readonly List<(int lo, int hi, int bytes)> _codespace = new();

    public FontDecoder(PdfDictionary font)
    {
        Name = font.GetAsName("BaseFont")?.Value ?? "";
        var subtype = font.GetAsName(PdfName.Subtype)?.Value;
        _twoByte = subtype == "Type0";
        if (_twoByte)
        {
            var cid = font.GetAsArray("DescendantFonts")?.GetAsDictionary(0);
            _defaultWidth = cid?.GetAsFloat("DW") ?? 1000;
            if (cid?.GetAsArray("W") is { } w)
            {
                for (int i = 0; i < w.Size();)
                {
                    if (w.Get(i) is not PdfNumber first) { i++; continue; }
                    if (i + 1 < w.Size() && w.Get(i + 1) is PdfArray list)
                    {
                        int c = first.IntValue();
                        foreach (var v in list) if (v is PdfNumber n) _widths[c++] = n.FloatValue();
                        i += 2;
                    }
                    else if (i + 2 < w.Size() && w.Get(i + 1) is PdfNumber last && w.Get(i + 2) is PdfNumber val)
                    {
                        for (int c = first.IntValue(); c <= last.IntValue() && c - first.IntValue() < 65536; c++) _widths[c] = val.FloatValue();
                        i += 3;
                    }
                    else i++;
                }
            }
        }
        else
        {
            _defaultWidth = StandardWidth(Name, 32) > 0 ? 0 : 500;
            int firstChar = font.GetAsInt("FirstChar") ?? 0;
            if (font.GetAsArray("Widths") is { } ws)
                for (int i = 0; i < ws.Size(); i++) if (ws.Get(i) is PdfNumber n) _widths[firstChar + i] = n.FloatValue();
            BuildSimpleEncoding(font);
            if (subtype == "Type3" && font.GetAsArray("FontMatrix") is { } fm && fm.Size() > 0 && fm.Get(0) is PdfNumber sx)
                foreach (var k in _widths.Keys.ToList()) _widths[k] *= sx.FloatValue() * 1000f;
        }
        if (font.GetAsStream("ToUnicode") is { } tu) ParseCMap(tu.GetBytes());
    }

    private static int StandardWidth(string baseFont, int code)
    {
        if (!Font.StandardFonts.IsStandardFont(baseFont)) return 0;
        return new Font.PdfType1Font(baseFont).GetWidth(code);
    }

    private void BuildSimpleEncoding(PdfDictionary font)
    {
        var enc = font.Get("Encoding");
        string baseEnc = enc is PdfName n ? n.Value : (enc as PdfDictionary)?.GetAsName("BaseEncoding")?.Value ?? "StandardEncoding";
        for (int i = 0; i < 256; i++)
        {
            _encoding[i] = baseEnc switch
            {
                "MacRomanEncoding" => i < 128 ? ((char)i).ToString() : MacRoman(i),
                _ => i >= 32 ? Font.WinAnsi.ToUnicode(i).ToString() : null
            };
        }
        if (enc is PdfDictionary ed && ed.GetAsArray("Differences") is { } diffs)
        {
            int code = 0;
            foreach (var d in diffs)
            {
                if (d is PdfNumber num) code = num.IntValue();
                else if (d is PdfName gn && code < 256)
                {
                    if (gn.Value == ".notdef") { code++; continue; }
                    var u = GlyphNames.ToUnicode(gn.Value);
                    if (u.Length == 0)
                    {
                        // pdfTeX / Type3 style names such as /a72 or /g65: the number is the character code
                        var m = System.Text.RegularExpressions.Regex.Match(gn.Value, @"^[A-Za-z]{1,2}(\d{2,3})$");
                        if (m.Success && int.TryParse(m.Groups[1].Value, out var gcode) && gcode >= 32 && gcode < 256) u = Font.WinAnsi.ToUnicode(gcode).ToString();
                    }
                    _encoding[code++] = u;
                }
            }
        }
    }

    private static string MacRoman(int i)
    {
        try { return Encoding.GetEncoding(10000).GetString(new[] { (byte)i }); }
        catch { return Font.WinAnsi.ToUnicode(i).ToString(); }
    }

    private void ParseCMap(byte[] data)
    {
        var t = new PdfTokenizer(data);
        var operands = new List<PdfObject>();
        while (true)
        {
            var o = t.ReadObject(false);
            if (o == null) break;
            if (o is not PdfKeyword k) { operands.Add(o); continue; }
            switch (k.Value)
            {
                case "endcodespacerange":
                    for (int i = 0; i + 1 < operands.Count; i += 2)
                        if (operands[i] is PdfString lo && operands[i + 1] is PdfString hi)
                            _codespace.Add((ToInt(lo.GetValueBytes()), ToInt(hi.GetValueBytes()), lo.GetValueBytes().Length));
                    break;
                case "endbfchar":
                    for (int i = 0; i + 1 < operands.Count; i += 2)
                        if (operands[i] is PdfString src)
                            _toUnicode[ToInt(src.GetValueBytes())] = operands[i + 1] is PdfString dst ? Utf16(dst.GetValueBytes()) : operands[i + 1] is PdfName nm ? GlyphNames.ToUnicode(nm.Value) : "";
                    break;
                case "endbfrange":
                    for (int i = 0; i + 2 < operands.Count; i += 3)
                    {
                        if (operands[i] is not PdfString lo || operands[i + 1] is not PdfString hi) continue;
                        int a = ToInt(lo.GetValueBytes()), b = ToInt(hi.GetValueBytes());
                        if (operands[i + 2] is PdfString dst)
                        {
                            var db = dst.GetValueBytes();
                            for (int c = a; c <= b && c - a < 65536; c++)
                            {
                                var copy = (byte[])db.Clone();
                                int inc = c - a;
                                for (int j = copy.Length - 1; j >= 0 && inc > 0; j--) { int v = copy[j] + inc; copy[j] = (byte)v; inc = v >> 8; }
                                _toUnicode[c] = Utf16(copy);
                            }
                        }
                        else if (operands[i + 2] is PdfArray arr)
                            for (int c = a; c <= b && c - a < arr.Size(); c++)
                                if (arr.Get(c - a) is PdfString s) _toUnicode[c] = Utf16(s.GetValueBytes());
                    }
                    break;
            }
            if (k.Value.StartsWith("end") || k.Value.StartsWith("begin")) operands.Clear();
        }
    }

    private static int ToInt(byte[] b) { int v = 0; foreach (var x in b) v = (v << 8) | x; return v; }
    private static string Utf16(byte[] b) => b.Length % 2 == 0 ? Encoding.BigEndianUnicode.GetString(b) : NetCompat.Latin1.GetString(b);

    public IEnumerable<(int code, int len)> Codes(byte[] bytes)
    {
        int i = 0;
        while (i < bytes.Length)
        {
            int len = _twoByte ? 2 : 1;
            if (_twoByte && _codespace.Count > 0)
            {
                for (int n = 1; n <= 4 && i + n <= bytes.Length; n++)
                {
                    int v = 0;
                    for (int j = 0; j < n; j++) v = (v << 8) | bytes[i + j];
                    if (_codespace.Any(cs => cs.bytes == n && v >= cs.lo && v <= cs.hi)) { len = n; break; }
                }
            }
            if (i + len > bytes.Length) len = bytes.Length - i;
            int code = 0;
            for (int j = 0; j < len; j++) code = (code << 8) | bytes[i + j];
            yield return (code, len);
            i += len;
        }
    }

    public string Decode(int code)
    {
        if (_toUnicode.TryGetValue(code, out var s)) return s;
        if (!_twoByte && code < 256 && _encoding[code] != null) return _encoding[code]!;
        return _twoByte ? "" : ((char)code).ToString();
    }

    public float Width(int code)
    {
        if (_widths.TryGetValue(code, out var w)) return w;
        if (!_twoByte)
        {
            int sw = StandardWidth(Name, code < 256 && _encoding[code] is { Length: 1 } e ? e[0] : code);
            if (sw > 0) return sw;
        }
        return _defaultWidth > 0 ? _defaultWidth : 500;
    }
}

/// <summary>A small subset of the Adobe Glyph List.</summary>
internal static class GlyphNames
{
    private static readonly Dictionary<string, string> Map = new()
    {
        ["space"] = " ", ["exclam"] = "!", ["quotedbl"] = "\"", ["numbersign"] = "#", ["dollar"] = "$", ["percent"] = "%", ["ampersand"] = "&",
        ["quotesingle"] = "'", ["quoteright"] = "’", ["quoteleft"] = "‘", ["parenleft"] = "(", ["parenright"] = ")", ["asterisk"] = "*",
        ["plus"] = "+", ["comma"] = ",", ["hyphen"] = "-", ["period"] = ".", ["slash"] = "/", ["colon"] = ":", ["semicolon"] = ";", ["less"] = "<",
        ["equal"] = "=", ["greater"] = ">", ["question"] = "?", ["at"] = "@", ["bracketleft"] = "[", ["backslash"] = "\\", ["bracketright"] = "]",
        ["asciicircum"] = "^", ["underscore"] = "_", ["grave"] = "`", ["braceleft"] = "{", ["bar"] = "|", ["braceright"] = "}", ["asciitilde"] = "~",
        ["zero"] = "0", ["one"] = "1", ["two"] = "2", ["three"] = "3", ["four"] = "4", ["five"] = "5", ["six"] = "6", ["seven"] = "7", ["eight"] = "8", ["nine"] = "9",
        ["bullet"] = "•", ["endash"] = "–", ["emdash"] = "—", ["ellipsis"] = "…", ["quotedblleft"] = "“", ["quotedblright"] = "”",
        ["fi"] = "fi", ["fl"] = "fl", ["ff"] = "ff", ["ffi"] = "ffi", ["ffl"] = "ffl", ["Euro"] = "€", ["trademark"] = "™", ["copyright"] = "©",
        ["registered"] = "®", ["degree"] = "°", ["nbspace"] = " ", ["eacute"] = "é", ["egrave"] = "è", ["agrave"] = "à", ["ccedilla"] = "ç",
        ["udieresis"] = "ü", ["odieresis"] = "ö", ["adieresis"] = "ä", ["germandbls"] = "ß",
    };

    public static string ToUnicode(string name)
    {
        if (Map.TryGetValue(name, out var s)) return s;
        if (name.Length == 1) return name;
        if (name.StartsWith("uni") && name.Length >= 7 && int.TryParse(name.Substring(3, 4), System.Globalization.NumberStyles.HexNumber, null, out var u)) return ((char)u).ToString();
        if (name.StartsWith("u") && name.Length >= 5 && int.TryParse(name.Substring(1), System.Globalization.NumberStyles.HexNumber, null, out var u2) && u2 < 0x110000 && (u2 < 0xD800 || u2 > 0xDFFF)) return char.ConvertFromUtf32(u2);
        int dot = name.IndexOf('.');
        if (dot > 0) return ToUnicode(name[..dot]);
        return "";
    }
}
