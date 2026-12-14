using AIAPdfEngine.Kernel.Pdf.Canvas;
using AIAPdfEngine.Kernel.Colors;
using AIAPdfEngine.Kernel.Font;
using AIAPdfEngine.Kernel.Geom;
using AIAPdfEngine.Kernel.Pdf;
using AIAPdfEngine.Layout;
using AIAPdfEngine.Layout.Element;

namespace PdfCompare;

sealed class ReportStyle
{
    public string NewLabel = "AIAPdfEngine new", RefLabel = "iText7 reference", KhmerNote = "";
    /// <summary>Optional text shown at the start of the second header line (e.g. the reference file name).</summary>
    public string Source = "";
    public string? KhmerFont;
}

/// <summary>Draws the report: per page an A3 landscape sheet with the reference page, the new page and the findings.</summary>
static class Report
{
    static readonly Color Navy = new DeviceRgb(20, 33, 61), Panel = new DeviceRgb(244, 246, 250), Ink = new DeviceRgb(28, 36, 48),
        Muted = new DeviceRgb(91, 102, 118), White = new DeviceRgb(255, 255, 255), Foot = new DeviceRgb(201, 209, 221);
    static readonly Color[] SevColor = { new DeviceRgb(46, 125, 50), new DeviceRgb(217, 139, 0), new DeviceRgb(198, 40, 40) };
    static readonly string[] Verdict = { "Matches the reference on this page.", "Small offsets to review.", "Differs from the reference – see the items in red." };

    /// <summary>Writes the report and returns the worst severity of every page. When <paramref name="details"/> is given,
    /// the amber/red findings of every page are added to it as Markdown lines (same text as the findings panel).</summary>
    public static List<int> Write(string newPdf, string refPdf, string outPdf, string title, ReportStyle st, List<string>? details = null)
        => Write(newPdf, refPdf, outPdf, title, st, details, null);

    /// <param name="causes">receives the automatic root-cause hints of every page as Markdown lines</param>
    public static List<int> Write(string newPdf, string refPdf, string outPdf, string title, ReportStyle st, List<string>? details, List<string>? causes)
    {
        using var newDoc = new PdfDocument(new PdfReader(newPdf));
        using var refDoc = new PdfDocument(new PdfReader(refPdf));
        using var report = new PdfDocument(new PdfWriter(outPdf));
        report.GetDocumentInfo().SetTitle(title + " – comparison");
        var regular = PdfFontFactory.CreateFont(StandardFonts.HELVETICA);
        var bold = PdfFontFactory.CreateFont(StandardFonts.HELVETICA_BOLD);
        PdfFont? khmer = st.KhmerFont != null ? PdfFontFactory.CreateFont(st.KhmerFont) : null;

        int n = Math.Max(newDoc.GetNumberOfPages(), refDoc.GetNumberOfPages());
        var worst = new List<int>();
        for (int i = 1; i <= n; i++)
        {
            var a = i <= newDoc.GetNumberOfPages() ? Measure.Read(newDoc.GetPage(i)) : null;
            var b = i <= refDoc.GetNumberOfPages() ? Measure.Read(refDoc.GetPage(i)) : null;
            var res = Compare.Page(a, b, "AIAPdfEngine", "the reference");
            if (i == 1 && newDoc.GetNumberOfPages() != refDoc.GetNumberOfPages())
                res.Findings.Insert(0, new(2, "Page count", $"The reference has {refDoc.GetNumberOfPages()} pages, AIAPdfEngine {newDoc.GetNumberOfPages()}."));
            worst.Add(res.Worst);
            if (causes != null && res.Causes.Count > 0)
            {
                causes.Add($"  - Page {i}:");
                foreach (var c in res.Causes)
                    causes.Add($"    - [{(c.Severity == 2 ? "R" : "A")}] {c.What.Replace("|", "/")}  \n      *Where:* {c.Where.Replace("|", "/")}");
            }
            if (details != null && res.Worst > 0)
            {
                details.Add($"- **Page {i}** ({"GAR"[res.Worst]})");
                string? head = null;
                foreach (var f in res.Findings)
                {
                    if (!f.Sub) head = f.Title;
                    if (f.Severity == 0) continue;
                    var tag = f.Severity == 2 ? "R" : "A";
                    var text = f.Text.Replace("\n", " ").Replace("|", "/").Trim();
                    details.Add(f.Sub ? $"  - [{tag}] {head} – {f.Title}: {text}" : $"  - [{tag}] {f.Title}: {text}");
                }
            }

            var sheet = report.AddNewPage(new PageSize(PageSize.A3.GetHeight(), PageSize.A3.GetWidth()));
            float W = sheet.GetPageSize().GetWidth(), H = sheet.GetPageSize().GetHeight();
            var pc = new PdfCanvas(sheet);
            pc.SaveState().SetFillColor(Navy).Rectangle(0, 0, W, H).Fill().RestoreState();

            Paragraph P(string text, PdfFont f, float size, Color c)
            {
                var p = new Paragraph(text).SetFont(f).SetFontSize(size).SetFontColor(c).SetMargin(0).SetMultipliedLeading(1.2f);
                if (khmer != null) p.SetFontFallback(khmer);
                return p;
            }
            void TextAt(string text, PdfFont f, float size, Color c, float x, float y, float w)
            {
                using var cv = new Canvas(pc, new Rectangle(x, y - size * 1.5f, w, size * 1.6f));
                cv.Add(P(text, f, size, c));
            }

            TextAt($"{title} | Page {i} of {n}", bold, 22, White, 28, H - 22, W - 56);
            TextAt((st.Source.Length > 0 ? st.Source + " | " : "") + "Red = confirmed (> 2 pt) | Amber = review (0.5–2 pt) | Green = match (up to 0.5 pt)", regular, 10, White, 28, H - 52, W - 56);

            float boxW = 360, boxH = H - 140, top = H - 100;
            var sides = new[] { (doc: refDoc, data: b, marks: res.RefMarks, label: st.RefLabel), (doc: newDoc, data: a, marks: res.NewMarks, label: st.NewLabel) };
            for (int k = 0; k < 2; k++)
            {
                float x0 = 28 + k * (boxW + 22);
                var (doc, data, marks, label) = sides[k];
                TextAt(label, bold, 12, White, x0, top + 22, boxW);
                if (data == null)
                {
                    pc.SaveState().SetStrokeColor(SevColor[2]).SetLineWidth(1).Rectangle(x0, top - boxH, boxW, boxH).Stroke().RestoreState();
                    TextAt("no page", bold, 16, SevColor[2], x0 + boxW / 2 - 30, top - boxH / 2, 120);
                    continue;
                }
                var page = doc.GetPage(i);
                var crop = page.GetCropBox();
                float s = Math.Min(boxW / data.Width, boxH / data.Height), pw = data.Width * s, ph = data.Height * s;
                float px = x0 + (boxW - pw) / 2, py = top - ph;
                pc.SaveState().SetFillColor(White).Rectangle(px - 6, py - 6, pw + 12, ph + 12).Fill().RestoreState();
                var form = page.CopyAsFormXObject(report);
                pc.SaveState().Rectangle(px, py, pw, ph).Clip().EndPath()
                  .AddXObjectWithTransformationMatrix(form, s, 0, 0, s, px - crop.GetX() * s, py - crop.GetY() * s).RestoreState();
                foreach (var m in marks)
                {
                    var c = SevColor[Math.Max(1, m.Severity)];
                    float rx = px + m.X0 * s - 1.5f, ry = py + ph - m.Bottom * s - 1.5f, rw = (m.X1 - m.X0) * s + 3, rh = (m.Bottom - m.Top) * s + 3;
                    pc.SaveState().SetExtGState(new PdfExtGState().SetFillOpacity(0.12f)).SetFillColor(c).Rectangle(rx, ry, rw, rh).Fill().RestoreState();
                    pc.SaveState().SetStrokeColor(c).SetLineWidth(1).Rectangle(rx, ry, rw, rh).Stroke().RestoreState();
                }
            }

            // findings panel
            float fx = 28 + 2 * (boxW + 22), fw = W - fx - 28;
            pc.SaveState().SetFillColor(Panel).RoundRectangle(fx, top - boxH, fw, boxH + 6, 10).Fill().RestoreState();
            // upper part: measured differences; lower part: automatic root-cause hints (fixed rules, always re-check)
            float causesH = res.Causes.Count == 0 ? 0 : Math.Min(330, 70 + 58 * res.Causes.Count);
            using (var cv = new Canvas(pc, new Rectangle(fx + 16, top - boxH + 120 + causesH, fw - 32, boxH - 130 - causesH)))
            {
                cv.Add(P("Difference from the reference", bold, 15, Ink).SetMarginBottom(12));
                int num = 0;
                foreach (var f in res.Findings.Take(12))
                {
                    var c = SevColor[f.Severity];
                    if (!f.Sub) cv.Add(P($"{++num}. {f.Title}", bold, 11, c).SetMarginTop(6));
                    else cv.Add(P("• " + f.Title, bold, 8.5f, c).SetMarginLeft(14).SetMarginTop(3));
                    cv.Add(P(f.Text, regular, 9.5f, Ink).SetMarginLeft(f.Sub ? 22 : 0));
                }
            }
            if (causesH > 0)
            {
                pc.SaveState().SetStrokeColor(Muted).SetLineWidth(0.5f).MoveTo(fx + 16, top - boxH + 116 + causesH).LineTo(fx + fw - 16, top - boxH + 116 + causesH).Stroke().RestoreState();
                using var cv = new Canvas(pc, new Rectangle(fx + 16, top - boxH + 112, fw - 32, causesH));
                cv.Add(P("Probable cause & where to look (automatic guess – always re-analyse)", bold, 11.5f, Ink).SetMarginBottom(4));
                int num = 0;
                foreach (var c in res.Causes.Take(5))
                {
                    cv.Add(P($"{++num}. {c.What}", regular, 8.5f, SevColor[c.Severity]).SetMarginTop(4));
                    cv.Add(P("Where: " + c.Where, regular, 7.5f, Muted).SetMarginLeft(10));
                }
            }
            using (var cv = new Canvas(pc, new Rectangle(fx + 16, top - boxH + 10, fw - 32, 100)))
            {
                cv.Add(P("Assessment", bold, 12, Ink).SetMarginBottom(4));
                cv.Add(P(Verdict[res.Worst], bold, 10.5f, SevColor[res.Worst]).SetMarginBottom(4));
                if (st.KhmerNote.Length > 0 && ((a?.Khmer ?? false) || (b?.Khmer ?? false))) cv.Add(P(st.KhmerNote, regular, 9, Muted));
            }
            TextAt("Measured from the two PDFs with AIAPdfEngine: text baselines and left edges, horizontal rules, images. Positions in PDF points from the page top. " +
                   "Boxes mark the measured differences.", regular, 9, Foot, 28, 26, W - 56);
        }
        return worst;
    }
}
