using AIAPdfEngine.Barcodes;
using AIAPdfEngine.Forms;
using AIAPdfEngine.Kernel.Colors;
using AIAPdfEngine.Kernel.Crypto;
using AIAPdfEngine.Kernel.Font;
using AIAPdfEngine.Kernel.Geom;
using AIAPdfEngine.Kernel.Parser;
using AIAPdfEngine.Kernel.Pdf;
using AIAPdfEngine.Kernel.Pdf.Annot;
using AIAPdfEngine.Kernel.Pdf.Canvas;
using AIAPdfEngine.Kernel.Pdf.Navigation;
using AIAPdfEngine.Kernel.Utils;
using AIAPdfEngine.Layout;
using AIAPdfEngine.Layout.Element;
using AIAPdfEngine.Layout.Properties;

namespace AIAPdfEngine.Demo;

public static partial class Samples
{
    // ------------------------------------------------------------------------------------------------
    public static void Forms(string dest)
    {
        // 1) create an interactive form
        string formPath = Path.ChangeExtension(dest, ".form.pdf");
        using (var pdf = new PdfDocument(new PdfWriter(formPath)))
        {
            using var doc = new Document(pdf);
            var bold = PdfFontFactory.CreateFont(StandardFonts.HELVETICA_BOLD);
            doc.Add(new Paragraph("Registration form").SetFont(bold).SetFontSize(18));
            var page = pdf.GetFirstPage();
            var form = PdfAcroForm.GetAcroForm(pdf, true)!;
            var labels = new Canvas(new PdfCanvas(page), page.GetPageSize());

            float y = 720;
            void Label(string s, float yy) => labels.ShowTextAligned(s, 50, yy + 6, TextAlignment.LEFT);

            Label("Name:", y);
            form.AddField(PdfFormField.CreateText(pdf, new Rectangle(150, y, 250, 22), "name", "").SetToolTip("Your full name"), page);
            y -= 40; Label("E-mail:", y);
            form.AddField(PdfFormField.CreateText(pdf, new Rectangle(150, y, 250, 22), "email", "").SetBackgroundColor(new DeviceRgb(0xFF, 0xFD, 0xE7)), page);
            y -= 40; Label("Country:", y);
            form.AddField(PdfFormField.CreateComboBox(pdf, new Rectangle(150, y, 150, 22), "country", "Cambodia",
                new[] { "Cambodia", "Thailand", "Vietnam", "Laos", "Other" }), page);
            y -= 40; Label("Newsletter:", y);
            form.AddField(PdfFormField.CreateCheckBox(pdf, new Rectangle(150, y + 2, 18, 18), "newsletter", true), page);
            y -= 40; Label("Plan:", y);
            var plan = PdfFormField.CreateRadioGroup(pdf, "plan", "pro");
            string[] plans = { "free", "pro", "enterprise" };
            for (int i = 0; i < plans.Length; i++)
            {
                PdfFormField.CreateRadioButton(pdf, new Rectangle(150 + i * 100, y + 2, 16, 16), plan, plans[i]);
                labels.ShowTextAligned(plans[i], 170 + i * 100, y + 6, TextAlignment.LEFT);
            }
            form.AddField(plan, page);
            y -= 40; Label("Skills:", y - 40);
            form.AddField(PdfFormField.CreateList(pdf, new Rectangle(150, y - 50, 150, 70), "skills", "C#", new[] { "C#", "Java", "Python", "Go", "Rust" }), page);
            y -= 110; Label("Comments:", y + 40);
            form.AddField(PdfFormField.CreateMultilineText(pdf, new Rectangle(150, y - 20, 350, 80), "comments", "").SetFontSize(10), page);
            y -= 60;
            form.AddField(PdfFormField.CreatePushButton(pdf, new Rectangle(150, y, 100, 24), "reset", "Reset")
                .SetAction(PdfAction.CreateJavaScript("this.resetForm();")), page);
            labels.Close();
        }

        // 2) fill the form, then flatten it (fields become regular page content)
        using (var pdf = new PdfDocument(new PdfReader(formPath), new PdfWriter(dest)))
        {
            var form = PdfAcroForm.GetAcroForm(pdf, false)!;
            var fields = form.GetAllFormFields();
            fields["name"].SetValue("Sok Dara");
            fields["email"].SetValue("dara@example.com");
            fields["country"].SetValue("Cambodia");
            fields["newsletter"].SetValue("Yes");
            fields["plan"].SetValue("enterprise");
            fields["skills"].SetValue("Python");
            fields["comments"].SetValue("Filled in and flattened with AIAPdfEngine. Multi-line text wraps automatically inside the field box.");
            form.FlattenFields();
        }
    }

    // ------------------------------------------------------------------------------------------------
    public static void Barcodes(string dest)
    {
        using var pdf = new PdfDocument(new PdfWriter(dest));
        using var doc = new Document(pdf);
        var bold = PdfFontFactory.CreateFont(StandardFonts.HELVETICA_BOLD);

        doc.Add(new Paragraph("QR codes").SetFont(bold).SetFontSize(16));
        var table = new Table(UnitValue.CreatePercentArray(3)).UseAllAvailableWidth();
        foreach (var (text, ecl) in new[] { ("https://github.com", ErrorCorrectionLevel.M), ("HELLO AIAPDFENGINE 12345", ErrorCorrectionLevel.Q), ("សួស្តី — UTF-8 text ✓", ErrorCorrectionLevel.H) })
        {
            var qr = new BarcodeQRCode(text, ecl);
            var cell = new Cell().SetBorder(AIAPdfEngine.Layout.Borders.Border.NO_BORDER);
            cell.Add(new Image(qr.CreateFormXObject(ColorConstants.BLACK, 4, pdf)).SetWidth(140).SetHorizontalAlignment(HorizontalAlignment.CENTER));
            string caption = text.Any(ch => ch > 0x7F) ? "Khmer + symbols (UTF-8 byte mode)" : text;
            cell.Add(new Paragraph($"{caption}\nversion {qr.GetVersion()}, ECC {ecl}").SetFontSize(8).SetTextAlignment(TextAlignment.CENTER));
            table.AddCell(cell);
        }
        doc.Add(table);

        doc.Add(new Paragraph("Code 128").SetFont(bold).SetFontSize(16).SetMarginTop(20));
        foreach (var code in new[] { "AIAPDFENGINE-2026", "0123456789012", "Order #A-77/9" })
        {
            var b = new Barcode128(pdf);
            b.SetCode(code);
            doc.Add(new Image(b.CreateFormXObject(null, null, pdf)).Scale(1.5f, 1.5f).SetMarginBottom(10));
        }

        doc.Add(new Paragraph("EAN-13").SetFont(bold).SetFontSize(16).SetMarginTop(10));
        var ean = new BarcodeEAN(pdf);
        ean.SetCode("590123412345");
        doc.Add(new Image(ean.CreateFormXObject(null, null, pdf)).Scale(1.5f, 1.5f));
    }

    // ------------------------------------------------------------------------------------------------
    public static void Encryption(string dest)
    {
        var props = new WriterProperties()
            .SetStandardEncryption("user123", "owner456", EncryptionConstants.ALLOW_PRINTING | EncryptionConstants.ALLOW_COPY,
                EncryptionConstants.ENCRYPTION_AES_256)
            .SetFullCompressionMode(true);
        using (var pdf = new PdfDocument(new PdfWriter(dest, props)))
        {
            pdf.GetDocumentInfo().SetTitle("Encrypted document");
            using var doc = new Document(pdf);
            doc.Add(new Paragraph("This document is AES-256 encrypted.").SetFontSize(16));
            doc.Add(new Paragraph("User password: user123 — owner password: owner456. Printing and copying are allowed; editing is not."));
        }

        // read it back with the user password
        using var reader = new PdfDocument(new PdfReader(dest, new ReaderProperties().SetPassword("user123")));
        var text = PdfTextExtractor.GetTextFromPage(reader.GetFirstPage());
        if (!text.Contains("AES-256")) throw new Exception("Decryption round-trip failed");
    }

    // ------------------------------------------------------------------------------------------------
    public static void MergeStampExtract(string dest)
    {
        var dir = Path.GetDirectoryName(dest)!;
        string a = Path.Combine(dir, "02_TextAndFonts.pdf"), b = Path.Combine(dir, "04_Lists.pdf"), c = Path.Combine(dir, "06_HeaderFooterBookmarks.pdf");
        if (!File.Exists(a)) TextAndFonts(a);
        if (!File.Exists(b)) Lists(b);
        if (!File.Exists(c)) HeaderFooterBookmarks(c);

        // 1) merge three documents (bookmarks of the sources are kept)
        string merged = Path.ChangeExtension(dest, ".merged.pdf");
        using (var target = new PdfDocument(new PdfWriter(merged)))
        {
            var merger = new PdfMerger(target);
            foreach (var src in new[] { a, b, c })
            {
                using var source = new PdfDocument(new PdfReader(src));
                merger.Merge(source, 1, source.GetNumberOfPages());
            }
        }

        // 2) stamp every page of the merged file (reader + writer = "stamping mode")
        using (var pdf = new PdfDocument(new PdfReader(merged), new PdfWriter(dest)))
        {
            var bold = PdfFontFactory.CreateFont(StandardFonts.HELVETICA_BOLD);
            int n = pdf.GetNumberOfPages();
            for (int i = 1; i <= n; i++)
            {
                var page = pdf.GetPage(i);
                var size = page.GetPageSize();
                var canvas = new PdfCanvas(page);
                canvas.SaveState().SetExtGState(new PdfExtGState().SetFillOpacity(0.6f)).SetFillColor(new DeviceRgb(0xC6, 0x28, 0x28))
                    .RoundRectangle(size.GetRight() - 130, 10, 120, 22, 4).Fill().RestoreState();
                canvas.BeginText().SetFontAndSize(bold, 10).SetFillColor(ColorConstants.WHITE)
                    .MoveText(size.GetRight() - 122, 17).ShowText($"MERGED {i}/{n}").EndText();
            }
            pdf.GetFirstPage().AddAnnotation(new PdfTextAnnotation(new Rectangle(560, 800, 20, 20))
                .SetOpen(false).SetContents("This file was produced with PdfMerger and then stamped.").SetTitle("AIAPdfEngine"));
            pdf.GetDocumentInfo().SetTitle("Merged and stamped");
        }

        // 3) extract the text of page 1 to a .txt file
        using (var pdf = new PdfDocument(new PdfReader(dest)))
        {
            File.WriteAllText(Path.ChangeExtension(dest, ".txt"), PdfTextExtractor.GetTextFromPage(pdf.GetFirstPage()));
        }
    }
}
