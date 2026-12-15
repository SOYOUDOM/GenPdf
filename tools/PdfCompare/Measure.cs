using System.Text;
using System.Text.RegularExpressions;
using AIAPdfEngine.Kernel.Parser;
using AIAPdfEngine.Kernel.Pdf;

namespace PdfCompare;

/// <summary>A text line of a page: baseline and edges in points from the page's top-left corner.</summary>
sealed record TextLine(float Baseline, float X0, float X1, float Size, string Text, string Key, string Fonts = "");

/// <summary>A visible horizontal rule (table border, hr, underline) or an image, in points from the top-left corner.</summary>
sealed record Box(float X0, float Top, float X1, float Bottom)
{
    public float Mid => (Top + Bottom) / 2;
}

sealed class PageData
{
    public float Width, Height;
    public List<TextLine> Lines = new();
    public List<Box> Rules = new();
    public List<Box> Images = new();
    /// <summary>Pixel size of each image in <see cref="Images"/> (same order) – tells a different image file from a different scale.</summary>
    public List<(int w, int h)> ImagePixels = new();
    public bool Khmer;
    /// <summary>Visible non-Khmer characters per font face (subset tag removed). Khmer is not counted: iText's Khmer text
    /// reads back in glyph order, so its character count is not comparable.</summary>
    public Dictionary<string, int> CharsPerFont = new();
    /// <summary>Font faces that draw Khmer on this page.</summary>
    public HashSet<string> KhmerFonts = new();
    /// <summary>Visible characters drawn with an outline stroke (text render mode 1, 2, 5, 6: synthetic bold or outlined
    /// text) per font face – such text looks heavier than the font, whatever its position.</summary>
    public Dictionary<string, int> StrokedChars = new();
}

/// <summary>Reads text, painted paths and images of a page with AIAPdfEngine's content parser.</summary>
sealed class Collector : ITextExtractionStrategy, IGraphicsListener
{
    public readonly List<TextChunk> Chunks = new();
    public readonly List<PathRenderInfo> Paths = new();
    public readonly List<ImageRenderInfo> Images = new();
    public void EventOccurred(TextChunk chunk) { if (chunk.Text.Length > 0) Chunks.Add(chunk); }
    public string GetResultantText() => "";
    public void PathPainted(PathRenderInfo info) { if (info.Stroke || info.Fill) Paths.Add(info); }
    public void ImageRendered(ImageRenderInfo info) => Images.Add(info);
}

static class Measure
{
    public static string FontName(string n)
    {
        n = n.TrimStart('/');
        int plus = n.IndexOf('+');
        if (plus == 6) n = n.Substring(7);
        // synthetic bold is drawn with an emboldened copy of the same face ("KhmerMEF1-SyntheticBold"): same face for the
        // font-face check (iText7 draws that text regular in the same font)
        return n.Replace("-Identity-H", "").Replace("-SyntheticBold", "").Replace(",", "-");
    }

    public static bool IsKhmer(char c) => c >= 'ក' && c <= '៿' || c >= '᧠' && c <= '᧿';

    public static PageData Read(PdfPage page)
    {
        var col = new Collector();
        new PdfCanvasProcessor(col).ProcessPageContent(page);
        var box = page.GetCropBox();
        float top = box.GetY() + box.GetHeight(), left = box.GetX();
        var d = new PageData { Width = box.GetWidth(), Height = box.GetHeight() };

        foreach (var c in col.Chunks)
        {
            int n = c.Text.Count(ch => !char.IsWhiteSpace(ch));
            if (n == 0 || c.RenderMode == 3) continue;   // 7 = clip: synthetic bold fills the clipped glyphs, so it is visible
            string f = FontName(c.FontName);
            int latin = c.Text.Count(ch => !char.IsWhiteSpace(ch) && !IsKhmer(ch));
            if (latin > 0) d.CharsPerFont[f] = d.CharsPerFont.GetValueOrDefault(f) + latin;
            if (c.Text.Any(IsKhmer)) d.KhmerFonts.Add(f);
            if (c.RenderMode is 1 or 2 or 5 or 6) d.StrokedChars[f] = d.StrokedChars.GetValueOrDefault(f) + n;
        }

        // text: chunks on one baseline (within 1pt) form a line; a gap wider than 12pt starts a new line
        var rows = new List<(float bl, List<TextChunk> cs)>();
        foreach (var c in col.Chunks.Where(c => c.Text.Trim().Length > 0))
        {
            float bl = top - c.Y;
            var row = rows.FirstOrDefault(r => Math.Abs(r.bl - bl) < 1f);
            if (row.cs == null) rows.Add((bl, new List<TextChunk> { c })); else row.cs.Add(c);
        }
        foreach (var (bl, cs) in rows.OrderBy(r => r.bl))
        {
            cs.Sort((a, b) => a.X.CompareTo(b.X));
            var seg = new List<TextChunk> { cs[0] };
            void Flush()
            {
                var text = new StringBuilder();
                foreach (var s in seg) text.Append(s.Text);
                string t = Regex.Replace(text.ToString(), @"\s+", " ").Trim();
                string key = new string(t.Where(ch => ch < 128 && char.IsLetterOrDigit(ch)).ToArray());
                // font names without the subset tag ("ABCDEF+Hanuman-Bold" -> "Hanuman-Bold"), in drawing order
                var fonts = string.Join(", ", seg.Select(s => FontName(s.FontName)).Where(f => f.Length > 0).Distinct());
                d.Lines.Add(new TextLine(bl, seg[0].X - left, seg.Max(s => s.EndX) - left, seg[0].FontSize, t, key.Length >= 2 ? key : "", fonts));
                if (t.Any(IsKhmer)) d.Khmer = true;
            }
            foreach (var c in cs.Skip(1))
            {
                if (c.X - seg.Max(s => s.EndX) > 12) { Flush(); seg = new List<TextChunk>(); }
                seg.Add(c);
            }
            Flush();
        }

        // rules: thin horizontal paths, whatever drew them (stroked lines, filled rectangles or shapes)
        var segs = new List<Box>();
        foreach (var p in col.Paths)
        {
            var r = p.Bounds;
            float w = r.GetWidth(), h = r.GetHeight();
            if (w < 3 || h > 3.5f) continue;
            float t0 = top - (r.GetY() + h), b0 = top - r.GetY();
            if (p.Stroke) { t0 -= p.LineWidth / 2; b0 += p.LineWidth / 2; }
            segs.Add(new Box(r.GetX() - left, t0, r.GetX() + w - left, b0));
        }
        var bands = new List<Box>();
        foreach (var s in segs.OrderBy(s => s.Top))
        {
            int i = bands.FindIndex(b => s.Top <= b.Bottom + 0.8f && s.Bottom >= b.Top - 0.8f && s.X0 <= b.X1 + 2 && s.X1 >= b.X0 - 2);
            if (i < 0) bands.Add(s);
            else { var b = bands[i]; bands[i] = new Box(Math.Min(b.X0, s.X0), Math.Min(b.Top, s.Top), Math.Max(b.X1, s.X1), Math.Max(b.Bottom, s.Bottom)); }
        }
        var merged = new List<Box>();
        foreach (var b in bands.OrderBy(b => b.Mid).ThenBy(b => b.X0))
        {
            if (merged.Count > 0 && Math.Abs(merged[^1].Mid - b.Mid) < 0.8f)
            {
                var o = merged[^1];
                merged[^1] = new Box(Math.Min(o.X0, b.X0), Math.Min(o.Top, b.Top), Math.Max(o.X1, b.X1), Math.Max(o.Bottom, b.Bottom));
            }
            else merged.Add(b);
        }
        d.Rules = merged.Where(b => b.X1 - b.X0 >= 20).ToList();

        foreach (var im in col.Images)
        {
            var r = im.Bounds;
            d.Images.Add(new Box(r.GetX() - left, top - (r.GetY() + r.GetHeight()), r.GetX() + r.GetWidth() - left, top - r.GetY()));
            d.ImagePixels.Add((im.PixelWidth, im.PixelHeight));
        }
        return d;
    }
}
