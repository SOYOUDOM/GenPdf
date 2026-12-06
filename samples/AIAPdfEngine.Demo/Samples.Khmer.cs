using AIAPdfEngine.Kernel.Colors;
using AIAPdfEngine.Kernel.Events;
using AIAPdfEngine.Kernel.Font;
using AIAPdfEngine.Kernel.Geom;
using AIAPdfEngine.Kernel.Parser;
using AIAPdfEngine.Kernel.Pdf;
using AIAPdfEngine.Kernel.Pdf.Canvas;
using AIAPdfEngine.Kernel.Pdf.Canvas.Draw;
using AIAPdfEngine.Layout;
using AIAPdfEngine.Layout.Borders;
using AIAPdfEngine.Layout.Element;
using AIAPdfEngine.Layout.Properties;

namespace AIAPdfEngine.Demo;

public static partial class Samples
{
    /// <summary>Converts ASCII digits to Khmer digits (០១២៣៤៥៦៧៨៩).</summary>
    internal static string KhmerDigits(string s) => new(s.Select(c => c >= '0' && c <= '9' ? (char)('០' + (c - '0')) : c).ToArray());

    public static void Khmer(string dest)
    {
        // Any Khmer OpenType font file works: Battambang, Khmer OS, Kantumruy, Noto Sans Khmer, Hanuman...
        var regular = PdfFontFactory.CreateFont(Asset("fonts/Battambang-Regular.ttf"));
        var bold = PdfFontFactory.CreateFont(Asset("fonts/Battambang-Bold.ttf"));
        var helvetica = PdfFontFactory.CreateFont(StandardFonts.HELVETICA);
        var brand = new DeviceRgb(0xD3, 0x11, 0x45);

        using var pdf = new PdfDocument(new PdfWriter(dest));
        pdf.GetDocumentInfo().SetTitle("របាយការណ៍ថ្លៃធានារ៉ាប់រង (COI)").SetAuthor("AIAPdfEngine");

        pdf.AddEventHandler(PdfDocumentEvent.END_PAGE, e =>
        {
            var page = e.GetPage();
            int n = e.GetDocument().GetPageNumber(page), total = e.GetDocument().GetNumberOfPages();
            var size = page.GetPageSize();
            using var c = new Canvas(new PdfCanvas(page), size);
            c.SetFont(regular).SetFontSize(9).SetFontColor(ColorConstants.GRAY);
            c.ShowTextAligned(KhmerDigits($"ទំព័រ {n} នៃ {total}"), size.GetWidth() / 2, 22, TextAlignment.CENTER);
        });

        using var doc = new Document(pdf, PageSize.A4);
        doc.SetMargins(50, 50, 50, 50);
        // Khmer font first; Helvetica supplies symbols the Khmer font lacks (– − × ÷ ‰ •)
        doc.SetFont(regular).SetFontSize(11).SetFontFallback(helvetica);

        doc.Add(new Paragraph("ព្រះរាជាណាចក្រកម្ពុជា").SetFont(bold).SetFontSize(14).SetTextAlignment(TextAlignment.CENTER).SetMargin(0));
        doc.Add(new Paragraph("ជាតិ  សាសនា  ព្រះមហាក្សត្រ").SetFont(bold).SetTextAlignment(TextAlignment.CENTER).SetMarginTop(0));
        doc.Add(new LineSeparator(new SolidLine(1f).SetColor(brand)).SetWidth(UnitValue.CreatePercentValue(30)).SetHorizontalAlignment(HorizontalAlignment.CENTER).SetMarginBottom(14));

        doc.Add(new Paragraph("របាយការណ៍ថ្លៃធានារ៉ាប់រង (COI)").SetFont(bold).SetFontSize(20).SetFontColor(brand));

        doc.Add(new Paragraph(
            "ថ្លៃធានារ៉ាប់រង (Cost of Insurance – COI) គឺជាថ្លៃដែលក្រុមហ៊ុនធានារ៉ាប់រងកាត់ពីតម្លៃគណនីបណ្ណសន្យារបស់អ្នកជារៀងរាល់ខែ " +
            "ដើម្បីផ្តល់ការការពារជីវិត។ ថ្លៃនេះគណនាលើចំនួនទឹកប្រាក់ប្រឈមនឹងហានិភ័យ (Net Amount at Risk) " +
            "និងអត្រាដែលកំណត់តាមអាយុ ភេទ និងស្ថានភាពសុខភាពរបស់អ្នកត្រូវបានធានារ៉ាប់រង។")
            .SetTextAlignment(TextAlignment.JUSTIFIED).SetFirstLineIndent(24));

        doc.Add(new Paragraph()
            .Add(new Text("រូបមន្ត៖ ").SetFont(bold))
            .Add("COI ប្រចាំខែ = (ទឹកប្រាក់ធានា − តម្លៃគណនី) × អត្រា COI ÷ ១០០០ ÷ ១២")
            .SetPadding(8).SetBackgroundColor(new DeviceRgb(0xFD, 0xEC, 0xEF)).SetBorderLeft(new SolidBorder(brand, 3)));

        doc.Add(new Paragraph("តារាងគំរូ (ទឹកប្រាក់ធានា ១០០ ០០០ ដុល្លារ)").SetFont(bold).SetFontSize(13).SetMarginTop(10));
        var table = new Table(UnitValue.CreatePercentArray(new float[] { 1, 2, 2, 2, 2 })).UseAllAvailableWidth();
        foreach (var h in new[] { "អាយុ", "ទឹកប្រាក់ធានា", "តម្លៃគណនី", "អត្រា COI/ឆ្នាំ", "COI ប្រចាំខែ" })
            table.AddHeaderCell(new Cell().Add(new Paragraph(h).SetFont(bold).SetFontColor(ColorConstants.WHITE).SetTextAlignment(TextAlignment.CENTER)).SetBackgroundColor(brand));
        decimal sumAssured = 100_000m;
        int row = 0;
        for (int age = 30; age <= 70; age += 5)
        {
            decimal account = 20_000m + (age - 30) * 1_200m;
            decimal rate = Math.Round(0.9m * (decimal)Math.Pow(1.085, age - 30), 2);
            decimal coi = Math.Round((sumAssured - account) * rate / 1000m / 12m, 2);
            var bg = row++ % 2 == 0 ? new DeviceRgb(0xFA, 0xFA, 0xFA) : null;
            var cells = new[]
            {
                new Cell().Add(KhmerDigits(age.ToString())).SetTextAlignment(TextAlignment.CENTER),
                new Cell().Add(sumAssured.ToString("N0") + " $").SetTextAlignment(TextAlignment.RIGHT),
                new Cell().Add(account.ToString("N0") + " $").SetTextAlignment(TextAlignment.RIGHT),
                new Cell().Add(rate.ToString("0.00") + " ‰").SetTextAlignment(TextAlignment.RIGHT),
                new Cell().Add(coi.ToString("N2") + " $").SetTextAlignment(TextAlignment.RIGHT),
            };
            foreach (var c in cells) { c.SetBorder(new SolidBorder(ColorConstants.LIGHT_GRAY, 0.5f)); if (bg != null) c.SetBackgroundColor(bg); table.AddCell(c); }
        }
        doc.Add(table);

        doc.Add(new Paragraph("ចំណុចសំខាន់ៗ").SetFont(bold).SetFontSize(13).SetMarginTop(12));
        doc.Add(new List()
            .Add("ថ្លៃ COI កើនឡើងតាមអាយុរបស់អ្នកត្រូវបានធានារ៉ាប់រង។")
            .Add("ប្រសិនបើតម្លៃគណនីកើនឡើង ចំនួនទឹកប្រាក់ប្រឈមនឹងហានិភ័យនឹងថយចុះ ហើយថ្លៃ COI ក៏ថយចុះដែរ។")
            .Add("សូមពិនិត្យតារាងអត្រាក្នុងឯកសារបណ្ណសន្យារបស់អ្នក ឬទាក់ទងភ្នាក់ងាររបស់អ្នក។"));

        doc.Add(new Paragraph("ឧទាហរណ៍អក្សរស្មុគស្មាញ (ជើងអក្សរ ស្រៈមុខ រោបាទ)").SetFont(bold).SetFontSize(13).SetMarginTop(12));
        doc.Add(new Paragraph("ស្ត្រី  ក្ស័យ  ព្រឹត្តិការណ៍  សង្គ្រាម  ធម៌  គ្រឿង  ឆ្លៀត  កៀក  កោះ  កៅ  ឯកសារ  ឱកាស  ឲ្យ  ប៉ុន្តែ  ឥឡូវ"));

        doc.Add(new Paragraph("Mixed fonts with automatic fallback").SetFont(PdfFontFactory.CreateFont(StandardFonts.HELVETICA_BOLD)).SetFontSize(13).SetMarginTop(12));
        doc.Add(new Paragraph("Policy holder / ម្ចាស់បណ្ណសន្យា: Sok Dara — Policy No. AIA-2026-000123 — លេខបណ្ណសន្យា ០០០១២៣")
            .SetFont(helvetica).SetFontFallback(regular));

        doc.Add(new Paragraph("ឯកសារនេះបង្កើតដោយ AIAPdfEngine (C# សុទ្ធ គ្មានកញ្ចប់ខាងក្រៅ)។ អក្សរខ្មែរត្រូវបានរៀបចំដោយម៉ាស៊ីន OpenType របស់ AIAPdfEngine ផ្ទាល់។")
            .SetFontSize(9).SetFontColor(ColorConstants.GRAY).SetMarginTop(20));
    }
}
