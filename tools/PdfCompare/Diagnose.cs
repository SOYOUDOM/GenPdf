namespace PdfCompare;

/// <summary>
/// Automatic root-cause hints. These are fixed rules ("presets") that map a measured pattern to the usual cause and the
/// engine code that implements it. They are a starting point only: every reported difference must still be analysed
/// with a minimal HTML repro against real pdfHTML before the engine is changed (never by editing a template).
/// </summary>
static class Diagnose
{
    const string LineBoxes = "Layout/Renderer/LayoutEngine.cs – BreakLines and the line box (pdfHTML: Leading.PdfHtml, FitHeight); " +
                             "Html/FontProvider.cs – font metrics (PdfFont.GetITextMetrics)";
    const string Margins = "Html/HtmlConverter.cs – CollapseSiblingMargins / CollapseIntoParent, UA/default CSS margins; Html/StyleResolver.cs – shorthands";
    const string TableRows = "Layout/Renderer/LayoutEngine.cs – table rows (cell padding, Cell.ContentMinHeight, vertical-align)";
    const string ColumnWidths = "Layout/Renderer/ITextTableWidths.cs – pdfHTML column widths; Html/HtmlConverter.cs – colspan/rowspan (SpanAttr), <col>/width hints";
    const string Images = "Html/HtmlConverter.cs – <img> width/height (attributes, CSS, Image.NoShrink); Layout/Renderer/LayoutEngine.cs – inline image line boxes";
    public static readonly Cause Stroke = new(2, "Text is drawn with an outline stroke on one side only: synthetic bold " +
        "(text render mode 2) for bold text whose font has no bold face. iText7 pdfHTML never emboldens; Chrome does.",
        "Html/HtmlConverter.cs – AddRun (Property.FONT_SYNTHESIS_BOLD, only in Chrome mode); Layout/Renderer/LayoutEngine.cs – " +
        "MakeRun/CloneRun (Run.BoldSim) and the stroke width where BoldSim is drawn");
    const string Fonts = "Html/FontProvider.cs – Find / ITextScore (face selection for font-family, weight, italic, fallback order)";
    const string Breaking = "Layout/KhmerWordBreaker.cs (Khmer words), Layout/Renderer/LayoutEngine.cs – BreakLines (break opportunities, available width)";
    const string Borders = "Layout/Borders.cs, Layout/Renderer/LayoutEngine.cs – collapsed/separate table borders; Html/StyleResolver.cs – border shorthands";
    const string Align = "Layout/Renderer/LayoutEngine.cs – text-align/justify, text-indent; Html/HtmlConverter.cs – padding/margin-left of the box";

    public static readonly Cause Pagination = new(2, "Pagination: the content above the break is taller or shorter, so the page break moves. " +
        "Fix the first vertical difference on the earlier page(s) first – it usually explains this.",
        "Layout/Renderer/LayoutModel.cs – Paginator, LRow.FitHeight, keep-together rules; then the first vertical cause on page 1");

    public static void Page(PageData a, PageData b, PageResult r)
    {
        var la = a.Lines.Where(l => l.Key.Length > 0).ToList();
        var lb = b.Lines.Where(l => l.Key.Length > 0).ToList();
        var pairs = Compare.Lcs(la.Select(l => l.Key).ToList(), lb.Select(l => l.Key).ToList());

        Fonts_(la, lb, pairs, r);
        Vertical(a, b, la, lb, pairs, r);
        Horizontal(la, lb, pairs, r);
        Wrapping(a, b, la, lb, pairs, r);
        Images_(a, b, r);
        if (r.Findings.Any(f => f.Title == "Rules without a partner"))
            r.Causes.Add(new(2, "A border/rule is drawn by only one engine (a border style, width or collapse rule differs, or a row moved to another page).", Borders));
        if (r.Findings.Any(f => f.Title == "Page count")) r.Causes.Add(Pagination);
        // most important first (red before amber, otherwise in the order found = top of the page first)
        var sorted = r.Causes.Select((c, k) => (c, k)).OrderByDescending(x => x.c.Severity).ThenBy(x => x.k).Select(x => x.c).ToList();
        r.Causes.Clear(); r.Causes.AddRange(sorted);
    }

    static void Fonts_(List<TextLine> la, List<TextLine> lb, List<(int a, int b)> pairs, PageResult r)
    {
        var diffs = pairs.Where(p => la[p.a].Fonts != lb[p.b].Fonts && la[p.a].Fonts.Length > 0 && lb[p.b].Fonts.Length > 0)
            .GroupBy(p => (iText: lb[p.b].Fonts, ours: la[p.a].Fonts)).OrderByDescending(g => g.Count()).Take(3);
        foreach (var g in diffs)
        {
            var ex = lb[g.First().b].Text;
            r.Causes.Add(new(1, $"Different font face on {g.Count()} line(s), e.g. \"{Compare.Short(ex, 30)}\": iText7 uses {g.Key.iText}, " +
                $"AIAPdfEngine {g.Key.ours}. A different face changes widths and line heights.",
                Fonts + "; also check the letter's font folder (compare.txt) and the template's font-family"));
        }
    }

    /// <summary>Finds the places where the vertical offset jumps: everything below such a place moves together, so the cause
    /// is the box between the last line that still matched and the first line that moved.</summary>
    static void Vertical(PageData a, PageData b, List<TextLine> la, List<TextLine> lb, List<(int a, int b)> pairs, PageResult r)
    {
        float prev = 0; string? prevText = null; int n = 0;
        foreach (var (i, j) in pairs)
        {
            float dy = la[i].Baseline - lb[j].Baseline;
            float jump = dy - prev;
            if (Math.Abs(jump) > 0.5f && n < 3)
            {
                n++;
                int sev = Math.Abs(jump) > 2 ? 2 : 1;
                string place = prevText == null
                    ? $"above the first matched line \"{Compare.Short(lb[j].Text, 30)}\" (top margin, header, first block)"
                    : $"between \"{Compare.Short(prevText, 26)}\" and \"{Compare.Short(lb[j].Text, 26)}\"";
                var where = new List<string>();
                // an image between the two lines that changed height is the most likely reason
                float y0 = prevText == null ? 0 : lb[pairs[pairs.FindIndex(p => p.b == j) - 1].b].Baseline, y1 = lb[j].Baseline;
                bool imageBetween = b.Images.Any(im => im.Bottom > y0 && im.Top < y1);
                bool tableBetween = b.Rules.Count(rl => rl.Mid > y0 && rl.Mid < y1) > 0;
                string why = imageBetween ? "an image there has a different height, or the line box around it differs"
                    : tableBetween ? "a table row/cell there is taller or shorter (padding, line height, row height)"
                    : "line height, margin/padding or an empty block there differs";
                if (imageBetween) where.Add(Images);
                if (tableBetween) where.Add(TableRows);
                where.Add(LineBoxes);
                where.Add(Margins);
                r.Causes.Add(new(sev, $"Vertical: from \"{Compare.Short(lb[j].Text, 30)}\" down, AIAPdfEngine is {Math.Abs(jump):0.00} pt " +
                    $"{(jump > 0 ? "lower" : "higher")} than one line earlier – something {place} is {(jump > 0 ? "taller" : "shorter")}: {why}.",
                    string.Join("; ", where)));
            }
            prev = dy; prevText = lb[j].Text;
        }
    }

    static void Horizontal(List<TextLine> la, List<TextLine> lb, List<(int a, int b)> pairs, PageResult r)
    {
        var moved = pairs.Where(p => Math.Abs(la[p.a].X0 - lb[p.b].X0) > 0.5f).ToList();
        if (moved.Count == 0) return;
        // several pieces on one baseline that move by different amounts = table columns of different widths
        var rows = moved.GroupBy(p => Math.Round(lb[p.b].Baseline)).Where(g => g.Count() >= 2).ToList();
        if (rows.Count > 0)
        {
            var g = rows.First();
            r.Causes.Add(new(2, $"Horizontal: {moved.Count} text piece(s) moved sideways, several on the same row " +
                $"(e.g. \"{Compare.Short(lb[g.First().b].Text, 20)}\" {la[g.First().a].X0 - lb[g.First().b].X0:+0.0;-0.0} pt) – table column widths differ.",
                ColumnWidths));
            return;
        }
        foreach (var p in moved.Take(2))
        {
            var x = la[p.a]; var y = lb[p.b];
            float dw = (x.X1 - x.X0) - (y.X1 - y.X0);
            r.Causes.Add(Math.Abs(dw) > 1
                ? new(Math.Abs(x.X0 - y.X0) > 2 ? 2 : 1, $"Horizontal: \"{Compare.Short(y.Text, 30)}\" is {dw:+0.0;-0.0} pt wider in AIAPdfEngine – " +
                    "glyph widths (font face/size), letter/word spacing or justification differ.", Fonts + "; " + Align)
                : new(Math.Abs(x.X0 - y.X0) > 2 ? 2 : 1, $"Horizontal: \"{Compare.Short(y.Text, 30)}\" has the same width but starts " +
                    $"{x.X0 - y.X0:+0.0;-0.0} pt elsewhere – alignment, indent, padding or the width of its container differ.", Align + "; " + ColumnWidths));
        }
    }

    static void Wrapping(PageData a, PageData b, List<TextLine> la, List<TextLine> lb, List<(int a, int b)> pairs, PageResult r)
    {
        // Lines with Latin letters/digits that found no partner: compared by their text.
        var onlyA = la.Where((l, i) => !pairs.Any(p => p.a == i)).Select(l => l.Text).ToList();
        var onlyB = lb.Where((l, j) => !pairs.Any(p => p.b == j)).Select(l => l.Text).ToList();
        if (onlyA.Count + onlyB.Count > 0)
        {
            string Join(IEnumerable<string> ts) => new string(string.Concat(ts).Where(char.IsLetterOrDigit).Where(c => c < 128).ToArray());
            string ja = Join(onlyA), jb = Join(onlyB);
            if (ja == jb || ja.Length > 0 && jb.Length > 0 && (ja.Contains(jb) || jb.Contains(ja)))
                r.Causes.Add(new(2, $"Line breaking: the same text is split into lines differently ({onlyB.Count} line(s) in iText7, {onlyA.Count} in AIAPdfEngine) " +
                    "– the available width or the break opportunities differ (Khmer: iText breaks some words inside the word – known, kept on purpose).",
                    Breaking + "; " + ColumnWidths));
            else
                r.Causes.Add(new(1, $"Different text: {onlyB.Count} line(s) only in iText7 (e.g. \"{Compare.Short(onlyB.FirstOrDefault() ?? "", 26)}\"), " +
                    $"{onlyA.Count} only in AIAPdfEngine (e.g. \"{Compare.Short(onlyA.FirstOrDefault() ?? "", 26)}\"). If the words differ, the template data " +
                    "differs from the production data (not an engine issue).", "the template data; " + Breaking));
        }
        // Khmer-only lines: iText7 writes Khmer unshaped, so its text reads back in visual order and cannot be compared
        // letter by letter – compare how many there are and where their baselines are instead.
        var ka = a.Lines.Where(l => l.Key.Length == 0 && l.Text.Any(Measure.IsKhmer)).Select(l => l.Baseline).ToList();
        var kb = b.Lines.Where(l => l.Key.Length == 0 && l.Text.Any(Measure.IsKhmer)).Select(l => l.Baseline).ToList();
        var freeA = new List<float>(ka);
        int unmatched = 0;
        foreach (var y in kb)
        {
            int k = freeA.FindIndex(x => Math.Abs(x - y) <= 2.5f);
            if (k >= 0) freeA.RemoveAt(k); else unmatched++;
        }
        if (unmatched + freeA.Count > 0)
            r.Causes.Add(new(ka.Count != kb.Count ? 2 : 1, $"Khmer lines: {kb.Count} Khmer-only line(s) in iText7, {ka.Count} in AIAPdfEngine; " +
                $"{unmatched + freeA.Count} have no partner at the same height – a Khmer paragraph wraps into a different number of lines " +
                "or moved (see the vertical causes above).", Breaking + "; " + Fonts));
    }

    static void Images_(PageData a, PageData b, PageResult r)
    {
        if (a.Images.Count != b.Images.Count)
        {
            r.Causes.Add(new(2, $"Image count differs ({b.Images.Count} in iText7, {a.Images.Count} in AIAPdfEngine): an image is missing, " +
                "not loaded (src/base folder) or on another page.", Images + "; Html/ResourceRetriever.cs – image loading"));
            return;
        }
        for (int k = 0; k < a.Images.Count; k++)
        {
            var x = a.Images[k]; var y = b.Images[k];
            float dw = (x.X1 - x.X0) - (y.X1 - y.X0), dh = (x.Bottom - x.Top) - (y.Bottom - y.Top);
            if (Math.Abs(dw) <= 0.5f && Math.Abs(dh) <= 0.5f) continue;
            var (pa, pb) = (a.ImagePixels[k], b.ImagePixels[k]);
            bool otherFile = pa != pb && pa.w > 0 && pb.w > 0;
            r.Causes.Add(otherFile
                ? new(1, $"Image {k + 1} is a different image file (iText7 {pb.w}×{pb.h} px, AIAPdfEngine {pa.w}×{pa.h} px), drawn " +
                    $"{y.X1 - y.X0:0}×{y.Bottom - y.Top:0} vs {x.X1 - x.X0:0}×{x.Bottom - x.Top:0} pt: the HTML embeds another picture than production " +
                    "(data, e.g. a signature) – not an engine issue unless the HTML is the same.", "the <img> in the template/data; " + Images)
                : new(2, $"Image {k + 1} is the same picture drawn at another size ({y.X1 - y.X0:0}×{y.Bottom - y.Top:0} pt in iText7, " +
                    $"{x.X1 - x.X0:0}×{x.Bottom - x.Top:0} pt in AIAPdfEngine) – width/height resolution differs.", Images));
        }
    }
}
