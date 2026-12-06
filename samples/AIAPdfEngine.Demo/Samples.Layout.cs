using AIAPdfEngine.IO.Image;
using AIAPdfEngine.Kernel.Colors;
using AIAPdfEngine.Kernel.Events;
using AIAPdfEngine.Kernel.Font;
using AIAPdfEngine.Kernel.Geom;
using AIAPdfEngine.Kernel.Pdf;
using AIAPdfEngine.Kernel.Pdf.Canvas;
using AIAPdfEngine.Kernel.Pdf.Canvas.Draw;
using AIAPdfEngine.Kernel.Pdf.Navigation;
using AIAPdfEngine.Layout;
using AIAPdfEngine.Layout.Borders;
using AIAPdfEngine.Layout.Element;
using AIAPdfEngine.Layout.Properties;

namespace AIAPdfEngine.Demo;

public static partial class Samples
{
    internal static string Asset(string name) => Path.Combine(AppContext.BaseDirectory, "assets", name);

    /// <summary>Finds a TrueType font with good Unicode coverage on this machine (Windows, macOS or Linux).</summary>
    internal static string? FindUnicodeFont()
    {
        var candidates = new[]
        {
            Asset("DejaVuSans.ttf"),
            @"C:\Windows\Fonts\arial.ttf", @"C:\Windows\Fonts\segoeui.ttf",
            "/System/Library/Fonts/Supplemental/Arial.ttf", "/Library/Fonts/Arial.ttf",
            "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf", "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf",
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    internal const string Lorem =
        "Lorem ipsum dolor sit amet, consectetur adipiscing elit. Integer nec odio. Praesent libero. Sed cursus ante dapibus diam. " +
        "Sed nisi. Nulla quis sem at nibh elementum imperdiet. Duis sagittis ipsum. Praesent mauris. Fusce nec tellus sed augue semper porta. " +
        "Mauris massa. Vestibulum lacinia arcu eget nulla. Class aptent taciti sociosqu ad litora torquent per conubia nostra.";

    // ------------------------------------------------------------------------------------------------
    public static void HelloWorld(string dest)
    {
        using var pdf = new PdfDocument(new PdfWriter(dest));
        using var document = new Document(pdf);
        document.Add(new Paragraph("Hello World!"));
    }

    // ------------------------------------------------------------------------------------------------
    public static void TextAndFonts(string dest)
    {
        using var pdf = new PdfDocument(new PdfWriter(dest));
        pdf.GetDocumentInfo().SetTitle("Text and fonts").SetAuthor("AIAPdfEngine");
        using var doc = new Document(pdf, PageSize.A4);
        doc.SetMargins(50, 50, 50, 50);

        var bold = PdfFontFactory.CreateFont(StandardFonts.HELVETICA_BOLD);
        var times = PdfFontFactory.CreateFont(StandardFonts.TIMES_ROMAN);
        var courier = PdfFontFactory.CreateFont(StandardFonts.COURIER);

        doc.Add(new Paragraph("Text and fonts").SetFont(bold).SetFontSize(24).SetFontColor(new DeviceRgb(0x1F, 0x4E, 0x79)));
        doc.Add(new LineSeparator(new SolidLine(1f)).SetMarginBottom(8));

        doc.Add(new Paragraph()
            .Add(new Text("Mixed styles: "))
            .Add(new Text("bold ").SetBold())
            .Add(new Text("italic ").SetItalic())
            .Add(new Text("bold-italic ").SetBold().SetItalic())
            .Add(new Text("underlined ").SetUnderline())
            .Add(new Text("struck").SetLineThrough())
            .Add(new Text(", "))
            .Add(new Text("red").SetFontColor(ColorConstants.RED))
            .Add(new Text(", "))
            .Add(new Text(" highlighted ").SetBackgroundColor(ColorConstants.YELLOW))
            .Add(new Text(", E = mc"))
            .Add(new Text("2").SetTextRise(5).SetFontSize(8))
            .Add(new Text(" and H"))
            .Add(new Text("2").SetTextRise(-3).SetFontSize(8))
            .Add(new Text("O, and spaced out").SetCharacterSpacing(2)));

        doc.Add(new Paragraph("Times Roman: The quick brown fox jumps over the lazy dog.").SetFont(times).SetFontSize(14));
        doc.Add(new Paragraph("Courier: The quick brown fox jumps over the lazy dog.").SetFont(courier));
        doc.Add(new Paragraph("Latin-1 & WinAnsi with standard fonts: café, naïve, Zürich, São Paulo, “quotes”, – dashes —, € 1,234.56 ™ •"));

        var fontPath = FindUnicodeFont();
        if (fontPath != null)
        {
            var unicode = PdfFontFactory.CreateFont(fontPath, PdfEncodings.IDENTITY_H);
            doc.Add(new Paragraph("Embedded TrueType (subset, Identity-H): Ελληνικά, Русский, Tiếng Việt, ✓ ★ → ∑ ∞ ≠ ≤").SetFont(unicode));
        }

        foreach (var align in new[] { TextAlignment.LEFT, TextAlignment.CENTER, TextAlignment.RIGHT, TextAlignment.JUSTIFIED })
        {
            doc.Add(new Paragraph(align.ToString()).SetFont(bold).SetFontSize(10).SetMarginBottom(0).SetKeepWithNext(true));
            doc.Add(new Paragraph(Lorem).SetTextAlignment(align).SetFontSize(10));
        }

        doc.Add(new Paragraph("First-line indent, fixed leading 18pt, padding, border, rounded background:").SetFont(bold).SetFontSize(10));
        doc.Add(new Paragraph(Lorem).SetFirstLineIndent(24).SetFixedLeading(18).SetFontSize(10)
            .SetPadding(10).SetBackgroundColor(new DeviceRgb(0xEE, 0xF4, 0xFB)).SetBorder(new SolidBorder(new DeviceRgb(0x5B, 0x9B, 0xD5), 1)).SetBorderRadius(6));

        doc.Add(new Paragraph()
            .Add("Links: ")
            .Add(new Link("an external URL", PdfAction.CreateURI("https://github.com")).SetFontColor(ColorConstants.BLUE).SetUnderline())
            .Add(" and ")
            .Add(new Link("an internal jump to the end of the document", PdfAction.CreateGoTo("end")).SetFontColor(ColorConstants.BLUE).SetUnderline())
            .Add("."));

        var div = new Div().SetPadding(8).SetBorder(new DashedBorder(ColorConstants.GRAY, 1)).SetMarginTop(10).SetWidth(UnitValue.CreatePercentValue(70))
            .SetHorizontalAlignment(HorizontalAlignment.CENTER).SetBackgroundColor(new DeviceRgb(0xFF, 0xF8, 0xE1));
        div.Add(new Paragraph("A Div: a centred container 70% wide").SetFont(bold).SetTextAlignment(TextAlignment.CENTER));
        div.Add(new Paragraph("Elements inherit font settings from their parents. This text is green because the Div sets it.").SetMargin(0));
        div.SetFontColor(new DeviceRgb(0x2E, 0x7D, 0x32));
        doc.Add(div);

        doc.Add(new Paragraph("Text with a tab\there and an explicit\nline break.").SetMarginTop(10));

        for (int i = 0; i < 6; i++) doc.Add(new Paragraph($"Filler paragraph {i + 1}. " + Lorem).SetFontSize(9).SetFontColor(ColorConstants.DARK_GRAY));
        doc.Add(new Paragraph("This is the end (target of the internal link).").SetDestination("end").SetFont(bold));
    }

    // ------------------------------------------------------------------------------------------------
    public static void Tables(string dest)
    {
        using var pdf = new PdfDocument(new PdfWriter(dest));
        using var doc = new Document(pdf, PageSize.A4);
        var bold = PdfFontFactory.CreateFont(StandardFonts.HELVETICA_BOLD);
        var headerBg = new DeviceRgb(0x1F, 0x4E, 0x79);

        doc.Add(new Paragraph("1. Percent widths, header & footer repeated on every page").SetFont(bold).SetFontSize(14));
        var table = new Table(UnitValue.CreatePercentArray(new float[] { 1, 4, 2, 2 })).UseAllAvailableWidth();
        foreach (var h in new[] { "#", "Product", "Qty", "Price" })
            table.AddHeaderCell(new Cell().Add(new Paragraph(h).SetFont(bold).SetFontColor(ColorConstants.WHITE)).SetBackgroundColor(headerBg));
        table.AddFooterCell(new Cell(1, 4).Add(new Paragraph("Continued on next page / end of table").SetFontSize(8).SetItalic()).SetTextAlignment(TextAlignment.RIGHT));
        var rnd = new Random(7);
        decimal total = 0;
        for (int i = 1; i <= 60; i++)
        {
            var bg = i % 2 == 0 ? new DeviceRgb(0xF2, 0xF2, 0xF2) : null;
            int qty = rnd.Next(1, 20);
            decimal price = Math.Round((decimal)(rnd.NextDouble() * 100), 2);
            total += qty * price;
            var cells = new[] { new Cell().Add(i.ToString()), new Cell().Add($"Product number {i}"),
                new Cell().Add(qty.ToString()).SetTextAlignment(TextAlignment.RIGHT), new Cell().Add(price.ToString("N2")).SetTextAlignment(TextAlignment.RIGHT) };
            foreach (var c in cells) { if (bg != null) c.SetBackgroundColor(bg); table.AddCell(c); }
        }
        table.AddCell(new Cell(1, 3).Add(new Paragraph("Total").SetFont(bold)).SetTextAlignment(TextAlignment.RIGHT));
        table.AddCell(new Cell().Add(new Paragraph(total.ToString("N2")).SetFont(bold)).SetTextAlignment(TextAlignment.RIGHT));
        doc.Add(table);

        doc.Add(new AreaBreak());
        doc.Add(new Paragraph("2. Row span / col span, alignment, borders").SetFont(bold).SetFontSize(14));
        var t2 = new Table(new float[] { 100, 100, 100, 150 });
        t2.AddCell(new Cell(2, 1).Add("rowspan 2, middle").SetVerticalAlignment(VerticalAlignment.MIDDLE).SetBackgroundColor(new DeviceRgb(0xFF, 0xE0, 0xB2)));
        t2.AddCell(new Cell(1, 2).Add("colspan 2, centred").SetTextAlignment(TextAlignment.CENTER).SetBackgroundColor(new DeviceRgb(0xC8, 0xE6, 0xC9)));
        t2.AddCell(new Cell(3, 1).Add("rowspan 3, bottom").SetVerticalAlignment(VerticalAlignment.BOTTOM).SetBackgroundColor(new DeviceRgb(0xBB, 0xDE, 0xFB)));
        t2.AddCell("b1"); t2.AddCell("b2");
        t2.AddCell(new Cell(1, 3).Add("colspan 3 with a thick red border").SetBorder(new SolidBorder(ColorConstants.RED, 2)));
        t2.AddCell(new Cell().Add("dashed").SetBorder(new DashedBorder(1)));
        t2.AddCell(new Cell().Add("dotted").SetBorder(new DottedBorder(1)));
        t2.AddCell(new Cell().Add("no border").SetBorder(Border.NO_BORDER));
        t2.AddCell(new Cell().Add("double").SetBorder(new DoubleBorder(3)));
        t2.SetHorizontalAlignment(HorizontalAlignment.CENTER).SetMarginBottom(20);
        doc.Add(t2);

        doc.Add(new Paragraph("3. Automatic column widths (sized from content)").SetFont(bold).SetFontSize(14));
        var t3 = new Table(3);
        t3.AddHeaderCell(new Cell().Add(new Paragraph("Key").SetFont(bold)));
        t3.AddHeaderCell(new Cell().Add(new Paragraph("Value").SetFont(bold)));
        t3.AddHeaderCell(new Cell().Add(new Paragraph("Description").SetFont(bold)));
        t3.AddCell("id"); t3.AddCell("42"); t3.AddCell("The answer.");
        t3.AddCell("name"); t3.AddCell("AIAPdfEngine"); t3.AddCell("A dependency-free PDF library for .NET with an iText-like API, able to wrap long text inside cells automatically.");
        doc.Add(t3.SetMarginBottom(20));

        doc.Add(new Paragraph("4. Nested table, image and list in cells").SetFont(bold).SetFontSize(14));
        var outer = new Table(UnitValue.CreatePercentArray(2)).UseAllAvailableWidth();
        var inner = new Table(UnitValue.CreatePercentArray(2)).UseAllAvailableWidth();
        inner.AddCell("inner A"); inner.AddCell("inner B"); inner.AddCell("inner C"); inner.AddCell("inner D");
        outer.AddCell(new Cell().Add(inner).SetPadding(6));
        outer.AddCell(new Cell().Add(new Image(ImageDataFactory.Create(Asset("sample.jpg"))).SetAutoScale(true)));
        outer.AddCell(new Cell().Add(new List().Add("first").Add("second").Add("third")));
        outer.AddCell(new Cell().Add(new Paragraph(Lorem).SetFontSize(8)).SetBackgroundColor(new DeviceRgb(0xF3, 0xE5, 0xF5)));
        doc.Add(outer);
    }

    // ------------------------------------------------------------------------------------------------
    public static void Lists(string dest)
    {
        using var pdf = new PdfDocument(new PdfWriter(dest));
        using var doc = new Document(pdf);
        var bold = PdfFontFactory.CreateFont(StandardFonts.HELVETICA_BOLD);

        doc.Add(new Paragraph("Bulleted list (default symbol)").SetFont(bold));
        doc.Add(new List().Add("Apples").Add("Oranges").Add("Bananas with a rather long description that wraps onto the next line to show the hanging indent of list items."));

        doc.Add(new Paragraph("Numbered list (decimal) with nested lists").SetFont(bold));
        var numbered = new List(ListNumberingType.DECIMAL);
        numbered.Add("Step one");
        var item2 = new ListItem();
        item2.Add(new Paragraph("Step two has sub-steps:").SetMargin(0));
        item2.Add(new List(ListNumberingType.ENGLISH_LOWER).SetPostSymbolText(")").Add("prepare").Add("execute").Add("verify"));
        numbered.Add(item2);
        numbered.Add("Step three");
        doc.Add(numbered);

        doc.Add(new Paragraph("Roman numerals, custom start index, colour").SetFont(bold));
        doc.Add(new List(ListNumberingType.ROMAN_UPPER).SetItemStartIndex(4).SetFontColor(new DeviceRgb(0x6A, 0x1B, 0x9A)).Add("Four").Add("Five").Add("Six"));

        doc.Add(new Paragraph("Custom symbols").SetFont(bold));
        doc.Add(new List().SetListSymbol("\u2013").Add("dash item").Add("another dash item"));
        doc.Add(new List().SetListSymbol(new Text(">>").SetFontColor(ColorConstants.RED).SetBold()).SetSymbolIndent(20).Add("arrow item").Add("another arrow item"));
    }

    // ------------------------------------------------------------------------------------------------
    public static void Images(string dest)
    {
        using var pdf = new PdfDocument(new PdfWriter(dest));
        using var doc = new Document(pdf);
        var bold = PdfFontFactory.CreateFont(StandardFonts.HELVETICA_BOLD);
        var jpg = ImageDataFactory.Create(Asset("sample.jpg"));
        var png = ImageDataFactory.Create(Asset("logo.png"));

        doc.Add(new Paragraph("JPEG (passthrough), natural size").SetFont(bold));
        doc.Add(new Image(jpg));
        doc.Add(new Paragraph("Scaled to fit 150×150, centred / right aligned").SetFont(bold));
        doc.Add(new Image(jpg).ScaleToFit(150, 150).SetHorizontalAlignment(HorizontalAlignment.CENTER));
        doc.Add(new Image(jpg).ScaleToFit(100, 100).SetHorizontalAlignment(HorizontalAlignment.RIGHT));
        doc.Add(new Paragraph("PNG with alpha channel on a coloured background, rotated 30°, 50% opacity").SetFont(bold));
        var div = new Div().SetBackgroundColor(new DeviceRgb(0xC8, 0xE6, 0xC9)).SetPadding(10);
        div.Add(new Image(png).ScaleAbsolute(60, 60));
        div.Add(new Image(png).ScaleAbsolute(60, 60).SetRotationAngle(Math.PI / 6).SetOpacity(0.5f));
        doc.Add(div);
        doc.Add(new Paragraph().Add("Inline image ").Add(new Image(png).ScaleAbsolute(14, 14)).Add(" inside a line of text."));
        doc.Add(new Image(png).ScaleAbsolute(80, 80).SetFixedPosition(1, 480, 700, 80));
        doc.Add(new Paragraph("(The logo at the top right uses SetFixedPosition.)").SetFontSize(8));
    }

    // ------------------------------------------------------------------------------------------------
    public static void HeaderFooterBookmarks(string dest)
    {
        using var pdf = new PdfDocument(new PdfWriter(dest));
        pdf.GetDocumentInfo().SetTitle("Report with header, footer and bookmarks");
        var bold = PdfFontFactory.CreateFont(StandardFonts.HELVETICA_BOLD);

        // Page events: END_PAGE handlers run when the document is closed, so the total page count is known.
        pdf.AddEventHandler(PdfDocumentEvent.END_PAGE, e =>
        {
            var page = e.GetPage();
            var doc2 = e.GetDocument();
            int n = doc2.GetPageNumber(page), total = doc2.GetNumberOfPages();
            var size = page.GetPageSize();
            var canvas = new PdfCanvas(page);
            canvas.SetStrokeColor(ColorConstants.GRAY).SetLineWidth(0.5f).MoveTo(36, size.GetTop() - 30).LineTo(size.GetRight() - 36, size.GetTop() - 30).Stroke();
            using var layout = new Canvas(canvas, size);
            layout.SetFontSize(9).SetFontColor(ColorConstants.GRAY);
            layout.ShowTextAligned("AIAPdfEngine sample report", 36, size.GetTop() - 26, TextAlignment.LEFT);
            layout.ShowTextAligned(DateTime.Today.ToString("yyyy-MM-dd"), size.GetRight() - 36, size.GetTop() - 26, TextAlignment.RIGHT);
            layout.ShowTextAligned($"Page {n} of {total}", size.GetWidth() / 2, 20, TextAlignment.CENTER);
            // watermark
            var wm = new PdfCanvas(page, true);
            wm.SaveState().SetExtGState(new PdfExtGState().SetFillOpacity(0.08f));
            new Canvas(wm, size).ShowTextAligned(new Paragraph("DRAFT").SetFont(bold).SetFontSize(110), size.GetWidth() / 2, size.GetHeight() / 2,
                TextAlignment.CENTER, VerticalAlignment.MIDDLE, (float)(Math.PI / 4));
            wm.RestoreState();
        });

        using var doc = new Document(pdf);
        doc.SetMargins(50, 36, 40, 36);
        var root = pdf.GetOutlines();
        for (int ch = 1; ch <= 4; ch++)
        {
            if (ch > 1) doc.Add(new AreaBreak());
            string chapterDest = $"chapter{ch}";
            doc.Add(new Paragraph($"Chapter {ch}").SetFont(bold).SetFontSize(20).SetDestination(chapterDest));
            var chapterOutline = root.AddOutline($"Chapter {ch}").AddDestination(new PdfStringDestination(chapterDest));
            for (int s = 1; s <= 3; s++)
            {
                string sectionDest = $"c{ch}s{s}";
                doc.Add(new Paragraph($"Section {ch}.{s}").SetFont(bold).SetFontSize(13).SetDestination(sectionDest).SetKeepWithNext(true));
                chapterOutline.AddOutline($"Section {ch}.{s}").AddDestination(new PdfStringDestination(sectionDest));
                for (int k = 0; k < 3; k++) doc.Add(new Paragraph(Lorem).SetTextAlignment(TextAlignment.JUSTIFIED));
            }
        }
        root.AddOutline("External link (URL)").AddAction(PdfAction.CreateURI("https://example.com")).SetColor(ColorConstants.BLUE).SetStyle(PdfOutline.FLAG_ITALIC);
    }

    // ------------------------------------------------------------------------------------------------
    public static void CanvasDrawing(string dest)
    {
        using var pdf = new PdfDocument(new PdfWriter(dest));
        var page = pdf.AddNewPage(PageSize.A4);
        var c = new PdfCanvas(page);
        var helv = PdfFontFactory.CreateFont(StandardFonts.HELVETICA);
        var bold = PdfFontFactory.CreateFont(StandardFonts.HELVETICA_BOLD);

        c.BeginText().SetFontAndSize(bold, 18).MoveText(40, 790).ShowText("Low-level PdfCanvas drawing").EndText();

        // shapes
        c.SetFillColor(new DeviceRgb(0x42, 0x85, 0xF4)).Rectangle(40, 640, 120, 100).Fill();
        c.SetStrokeColor(new DeviceRgb(0xDB, 0x44, 0x37)).SetLineWidth(4).Circle(240, 690, 50).Stroke();
        c.SetFillColor(new DeviceRgb(0xF4, 0xB4, 0x00)).SetStrokeColor(ColorConstants.BLACK).SetLineWidth(1).RoundRectangle(320, 640, 120, 100, 20).FillStroke();
        c.SetFillColor(new DeviceCmyk(0, 0.8f, 0.4f, 0)).Ellipse(460, 650, 560, 730).Fill();

        // lines & dashes
        float y = 600;
        foreach (var cap in new[] { LineCapStyle.BUTT, LineCapStyle.ROUND, LineCapStyle.PROJECTING_SQUARE })
        {
            c.SetStrokeColor(ColorConstants.DARK_GRAY).SetLineWidth(8).SetLineCapStyle(cap).MoveTo(60, y).LineTo(220, y).Stroke();
            y -= 20;
        }
        c.SetLineCapStyle(LineCapStyle.BUTT).SetLineWidth(2).SetLineDash(10, 5, 0).MoveTo(260, 600).LineTo(540, 600).Stroke();
        c.SetLineDash(new float[] { 2, 2, 8, 2 }, 0).MoveTo(260, 580).LineTo(540, 580).Stroke();
        c.SetLineDash(0);

        // bezier & star
        c.SetStrokeColor(new DeviceRgb(0x0F, 0x9D, 0x58)).SetLineWidth(3).MoveTo(40, 450).CurveTo(120, 560, 200, 340, 280, 450).Stroke();
        c.SetFillColor(new DeviceRgb(0xAB, 0x47, 0xBC));
        double cx = 430, cy = 470, R = 60, r = 25;
        for (int i = 0; i < 10; i++)
        {
            double a = Math.PI / 2 + i * Math.PI / 5, rr = i % 2 == 0 ? R : r;
            double px = cx + rr * Math.Cos(a), py = cy + rr * Math.Sin(a);
            if (i == 0) c.MoveTo(px, py); else c.LineTo(px, py);
        }
        c.ClosePath().Fill();

        // pie chart with wedges
        var colors = new[] { new DeviceRgb(0x42, 0x85, 0xF4), new DeviceRgb(0xDB, 0x44, 0x37), new DeviceRgb(0xF4, 0xB4, 0x00), new DeviceRgb(0x0F, 0x9D, 0x58) };
        var values = new[] { 40.0, 25, 20, 15 };
        double start = 90;
        for (int i = 0; i < values.Length; i++)
        {
            double extent = -values[i] * 3.6;
            c.SetFillColor(colors[i]).Wedge(60, 200, 240, 380, start, extent).Fill();
            start += extent;
        }

        // gradient + transparency + clipping
        c.SaveState().RoundRectangle(300, 220, 240, 140, 16).Clip().EndPath()
            .PaintShading(PdfShading.CreateAxial(300, 0, new DeviceRgb(0x00, 0x96, 0x88), 540, 0, new DeviceRgb(0x3F, 0x51, 0xB5))).RestoreState();
        c.SaveState().SetExtGState(new PdfExtGState().SetFillOpacity(0.5f)).SetFillColor(ColorConstants.WHITE).Circle(420, 290, 50).Fill().RestoreState();

        // text operators
        c.BeginText().SetFontAndSize(helv, 12).SetLeading(16).MoveText(40, 150)
            .ShowText("Text with leading: line one").NewlineShowText("line two")
            .SetCharacterSpacing(3).NewlineShowText("character spacing").SetCharacterSpacing(0)
            .SetHorizontalScaling(150).NewlineShowText("horizontal scaling 150%").SetHorizontalScaling(100)
            .EndText();
        c.BeginText().SetFontAndSize(bold, 28).SetTextRenderingMode(TextRenderingMode.STROKE).SetStrokeColor(ColorConstants.RED).SetLineWidth(1)
            .MoveText(300, 140).ShowText("Outlined").SetTextRenderingMode(TextRenderingMode.FILL).EndText();
        c.SaveState().ConcatMatrix(AffineTransform.Translate(480, 60).Multiply(AffineTransform.Identity)).ConcatMatrix(Math.Cos(0.5), Math.Sin(0.5), -Math.Sin(0.5), Math.Cos(0.5), 0, 0)
            .BeginText().SetFontAndSize(helv, 14).MoveText(0, 0).ShowText("Rotated text").EndText().RestoreState();

        // reusable form XObject (template) drawn three times
        var stamp = new PdfFormXObject(new Rectangle(0, 0, 60, 30));
        var sc = new PdfCanvas(stamp, pdf);
        sc.SetFillColor(new DeviceRgb(0xFF, 0xEB, 0x3B)).RoundRectangle(0, 0, 60, 30, 6).Fill();
        sc.BeginText().SetFontAndSize(bold, 12).SetFillColor(ColorConstants.BLACK).MoveText(10, 10).ShowText("STAMP").EndText();
        for (int i = 0; i < 3; i++) c.AddXObjectAt(stamp, 40 + i * 80, 40);
    }
}
