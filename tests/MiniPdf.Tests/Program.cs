using MiniPdf.Barcodes;
using MiniPdf.Forms;
using MiniPdf.Kernel.Crypto;
using MiniPdf.Kernel.Font;
using MiniPdf.Kernel.Geom;
using MiniPdf.Kernel.Parser;
using MiniPdf.Kernel.Pdf;
using MiniPdf.Kernel.Pdf.Canvas;
using MiniPdf.Kernel.Utils;
using MiniPdf.Layout;
using MiniPdf.Layout.Element;
using MiniPdf.Layout.Properties;

// Dependency-free self-checking tests.
//   dotnet run --project tests/MiniPdf.Tests                 -> built-in round-trip tests
//   dotnet run --project tests/MiniPdf.Tests -- <dir> [pwd]  -> also reads/extracts/stamps/merges every PDF in <dir>

int passed = 0, failed = 0;
void Test(string name, Action body)
{
    try { body(); passed++; Console.WriteLine($"  PASS  {name}"); }
    catch (Exception ex) { failed++; Console.WriteLine($"  FAIL  {name}: {ex.GetType().Name}: {ex.Message}"); }
}
void Assert(bool cond, string msg) { if (!cond) throw new Exception(msg); }

byte[] Make(Action<Document> build, WriterProperties? props = null)
{
    var ms = new MemoryStream();
    using (var pdf = new PdfDocument(new PdfWriter(ms, props)))
    using (var doc = new Document(pdf)) build(doc);
    return ms.ToArray();
}

string Text(byte[] pdf, string? pwd = null, int page = 1)
{
    using var d = new PdfDocument(new PdfReader(pdf, pwd == null ? null : new ReaderProperties().SetPassword(pwd)));
    return PdfTextExtractor.GetTextFromPage(d.GetPage(page));
}

Console.WriteLine("Round-trip tests");

Test("hello world text round trip", () =>
{
    var b = Make(d => d.Add(new Paragraph("Hello World!")));
    Assert(Text(b) == "Hello World!", "text mismatch: " + Text(b));
});

Test("WinAnsi characters round trip", () =>
{
    var s = "café – “quotes” € naïve";
    Assert(Text(Make(d => d.Add(new Paragraph(s)))) == s, "mismatch");
});

Test("pagination creates pages", () =>
{
    var b = Make(d => { for (int i = 0; i < 200; i++) d.Add(new Paragraph("Line " + i)); });
    using var r = new PdfDocument(new PdfReader(b));
    Assert(r.GetNumberOfPages() > 3, "expected several pages, got " + r.GetNumberOfPages());
    Assert(PdfTextExtractor.GetTextFromPage(r.GetLastPage()).Contains("Line 199"), "last line missing");
});

Test("table header repeats on each page", () =>
{
    var b = Make(d =>
    {
        var t = new Table(UnitValue.CreatePercentArray(2)).UseAllAvailableWidth();
        t.AddHeaderCell("HEADER-A"); t.AddHeaderCell("HEADER-B");
        for (int i = 0; i < 120; i++) { t.AddCell("r" + i); t.AddCell("v" + i); }
        d.Add(t);
    });
    using var r = new PdfDocument(new PdfReader(b));
    for (int p = 1; p <= r.GetNumberOfPages(); p++)
        Assert(PdfTextExtractor.GetTextFromPage(r.GetPage(p)).Contains("HEADER-A"), $"header missing on page {p}");
});

foreach (var (name, alg) in new[] { ("RC4-128", EncryptionConstants.STANDARD_ENCRYPTION_128), ("AES-128", EncryptionConstants.ENCRYPTION_AES_128), ("AES-256", EncryptionConstants.ENCRYPTION_AES_256) })
{
    foreach (bool full in new[] { false, true })
        Test($"encryption {name}{(full ? " + object streams" : "")} (user & owner password)", () =>
        {
            var props = new WriterProperties().SetStandardEncryption("u", "o", EncryptionConstants.ALLOW_PRINTING, alg).SetFullCompressionMode(full);
            var b = Make(d => d.Add(new Paragraph("Secret text")), props);
            Assert(Text(b, "u") == "Secret text", "user password failed");
            Assert(Text(b, "o") == "Secret text", "owner password failed");
            bool threw = false;
            try { Text(b, "wrong"); } catch (BadPasswordException) { threw = true; }
            Assert(threw, "wrong password accepted");
        });
}

Test("TrueType embedding + ToUnicode", () =>
{
    var font = new[] { "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf", @"C:\Windows\Fonts\arial.ttf", "/System/Library/Fonts/Supplemental/Arial.ttf" }.FirstOrDefault(File.Exists);
    if (font == null) { Console.WriteLine("        (skipped: no TTF found)"); return; }
    var s = "Ελληνικά Русский";
    var b = Make(d => d.Add(new Paragraph(s).SetFont(PdfFontFactory.CreateFont(font))));
    Assert(Text(b) == s, "unicode mismatch: " + Text(b));
    Assert(b.Length < 120_000, "font was not subset: " + b.Length);
});

Test("merge two documents", () =>
{
    var a = Make(d => d.Add(new Paragraph("Doc A")));
    var c = Make(d => { d.Add(new Paragraph("Doc B1")); d.Add(new AreaBreak()); d.Add(new Paragraph("Doc B2")); });
    var ms = new MemoryStream();
    using (var dest = new PdfDocument(new PdfWriter(ms)))
    {
        var m = new PdfMerger(dest);
        using (var s1 = new PdfDocument(new PdfReader(a))) m.Merge(s1, 1, 1);
        using (var s2 = new PdfDocument(new PdfReader(c))) m.Merge(s2, 1, 2);
    }
    var bytes = ms.ToArray();
    Assert(Text(bytes, null, 3) == "Doc B2", "page 3 text");
});

Test("form fill and read back", () =>
{
    var ms = new MemoryStream();
    using (var pdf = new PdfDocument(new PdfWriter(ms)))
    {
        pdf.AddNewPage();
        var form = PdfAcroForm.GetAcroForm(pdf, true)!;
        form.AddField(PdfFormField.CreateText(pdf, new Rectangle(50, 700, 200, 20), "name", "initial"));
        form.AddField(PdfFormField.CreateCheckBox(pdf, new Rectangle(50, 650, 15, 15), "agree", false));
    }
    var ms2 = new MemoryStream();
    using (var pdf = new PdfDocument(new PdfReader(ms.ToArray()), new PdfWriter(ms2)))
    {
        var f = PdfAcroForm.GetAcroForm(pdf, false)!;
        f.GetField("name")!.SetValue("changed");
        f.GetField("agree")!.SetValue("Yes");
    }
    using var r = new PdfDocument(new PdfReader(ms2.ToArray()));
    var form2 = PdfAcroForm.GetAcroForm(r, false)!;
    Assert(form2.GetField("name")!.GetValueAsString() == "changed", "text value");
    Assert(form2.GetField("agree")!.GetValueAsString() == "Yes", "checkbox value");
});

Test("QR code versions grow with content", () =>
{
    Assert(new BarcodeQRCode("HI").GetVersion() == 1, "v1");
    Assert(new BarcodeQRCode(new string('x', 500)).GetVersion() > 10, "large");
});

Test("stamping keeps original content", () =>
{
    var a = Make(d => d.Add(new Paragraph("Original")));
    var ms = new MemoryStream();
    using (var pdf = new PdfDocument(new PdfReader(a), new PdfWriter(ms)))
        new PdfCanvas(pdf.GetFirstPage()).BeginText().SetFontAndSize(PdfFontFactory.CreateFont(), 12).MoveText(300, 300).ShowText("Stamp").EndText();
    var t = Text(ms.ToArray());
    Assert(t.Contains("Original") && t.Contains("Stamp"), t);
});

// ---- Khmer shaping ---------------------------------------------------------------------------------
string? FindUp(string rel)
{
    var d = new DirectoryInfo(AppContext.BaseDirectory);
    while (d != null) { var p = Path.Combine(d.FullName, rel); if (File.Exists(p)) return p; d = d.Parent; }
    return null;
}
var khmerFont = FindUp(Path.Combine("samples", "MiniPdf.Demo", "assets", "fonts", "Battambang-Regular.ttf"));

// Expected output produced by HarfBuzz 11 (uharfbuzz) for Battambang-Regular: gid:advance:xOffset:yOffset
var harfbuzzReference = new (string text, string glyphs)[]
{
    ("ស្ត្រី", "205:610:0:0 84:1831:0:0 307:0:0:0 277:0:0:0"),
    ("ព្រឹត្តិការណ៍", "205:610:0:0 75:1221:0:0 278:0:0:0 68:1221:0:0 307:0:0:0 275:0:0:0 122:1221:0:0 121:610:0:0 79:610:0:0 67:2442:0:0 289:0:0:0"),
    ("កៀក កោះ", "110:610:0:0 53:1221:0:0 109:610:0:0 53:1221:0:0 259:700:0:0 110:610:0:0 122:1221:0:0 121:610:0:0 115:828:0:0"),
    ("ធម៌", "71:1221:0:0 77:1221:0:0 288:0:0:0"),
    ("ថ្លៃធានារ៉ាប់រង", "112:610:0:0 69:1221:0:0 316:0:0:0 158:1221:0:0 121:610:0:0 160:1221:0:0 121:610:0:0 174:610:0:0 343:0:0:0 121:610:0:0 73:1221:0:0 287:0:0:0 79:610:0:0 57:1221:0:0"),
    ("សង្គ្រាម", "84:1831:0:0 207:610:0:0 130:1221:0:0 297:0:0:0 121:610:0:0 77:1221:0:0"),
    ("ឲ្យ", "101:1264:0:0 204:610:0:0"),
    ("្ក", "272:1217:0:0 295:0:0:0"),
};
if (khmerFont == null) Console.WriteLine("  (Khmer tests skipped: Battambang-Regular.ttf not found)");
else
{
    var ttf = new TrueTypeFont(File.ReadAllBytes(khmerFont));
    foreach (var (text, expected) in harfbuzzReference)
        Test($"Khmer shaping == HarfBuzz: {text}", () =>
        {
            var got = string.Join(' ', MiniPdf.Kernel.Font.Shaping.TextShaper.Shape(ttf, text).Select(g => $"{g.Gid}:{g.XAdvance}:{g.XOffset}:{g.YOffset}"));
            Assert(got == expected, $"\n        expected {expected}\n        got      {got}");
        });

    Test("Khmer PDF round trip (ActualText extraction)", () =>
    {
        var s = "ព្រះរាជាណាចក្រកម្ពុជា ស្ត្រី ធម៌ គ្រឿង";
        var b = Make(d => d.Add(new Paragraph(s).SetFont(PdfFontFactory.CreateFont(khmerFont))));
        Assert(Text(b) == s, "extracted: " + Text(b));
    });

    Test("Khmer line breaking keeps syllables whole", () =>
    {
        var s = string.Concat(Enumerable.Repeat("ក្រុមហ៊ុនធានារ៉ាប់រង", 12));
        var b = Make(d => d.Add(new Paragraph(s).SetFont(PdfFontFactory.CreateFont(khmerFont)).SetWidth(200)));
        var t = Text(b);
        Assert(t.Replace("\n", "") == s, "text changed by line breaking");
        Assert(t.Count(ch => ch == '\n') >= 3, "expected several lines");
        foreach (var line in t.Split('\n')) Assert(!line.StartsWith('\u17D2') && !line.StartsWith('\u17B6'), "line starts inside a syllable: " + line);
    });
}

// ---- HTML to PDF -------------------------------------------------------------------------------------
byte[] Html(string html, MiniPdf.Html.ConverterProperties? props = null, WriterProperties? wp = null)
{
    var ms = new MemoryStream();
    MiniPdf.Html.HtmlConverter.ConvertToPdf(html, new PdfWriter(ms, wp), props);
    return ms.ToArray();
}

Test("HTML: paragraphs, entities, whitespace collapsing", () =>
{
    var t = Text(Html("<html><body><p>Hello   <b>bold</b>\n  world &amp; &euro;</p><p>Second</p></body></html>"));
    Assert(t == "Hello bold world & €\nSecond", t);
});

Test("HTML: CSS specificity and display:none", () =>
{
    var b = Html("<style>p{color:red} .a{color:blue} #x{display:none}</style><p class=a>visible</p><p id=x>hidden</p>");
    var t = Text(b);
    Assert(t == "visible", t);
});

Test("HTML: table with rowspan/colspan keeps cell order", () =>
{
    var t = Text(Html("<table border=1><tr><th rowspan=2>R</th><th colspan=2>C</th></tr><tr><td>A</td><td>B</td></tr></table>"));
    Assert(t.Contains("R") && t.Contains("C") && t.IndexOf('A') < t.IndexOf('B'), t);
});

Test("HTML: lists and page break", () =>
{
    var b = Html("<ul><li>one</li><li>two</li></ul><div style='page-break-before:always'>page two</div>");
    using var r = new PdfDocument(new PdfReader(b));
    Assert(r.GetNumberOfPages() == 2, "pages " + r.GetNumberOfPages());
    Assert(PdfTextExtractor.GetTextFromPage(r.GetPage(1)).Contains("• one"), "bullet");
    Assert(PdfTextExtractor.GetTextFromPage(r.GetPage(2)) == "page two", "page 2");
});

Test("HTML: @page counters in margin boxes", () =>
{
    var b = Html("<style>@page { @bottom-center { content: 'Page ' counter(page) ' of ' counter(pages) } }</style><p>a</p><p style='break-before:page'>b</p>");
    using var r = new PdfDocument(new PdfReader(b));
    Assert(PdfTextExtractor.GetTextFromPage(r.GetPage(2)).Contains("Page 2 of 2"), PdfTextExtractor.GetTextFromPage(r.GetPage(2)));
});

Test("HTML: CSS variables and encryption", () =>
{
    var b = Html("<style>:root{--c:#123456} p{color:var(--c)}</style><p>secret html</p>", null,
        new WriterProperties().SetStandardEncryption("pw", "owner", EncryptionConstants.ALLOW_PRINTING, EncryptionConstants.ENCRYPTION_AES_256));
    Assert(Text(b, "pw") == "secret html", "decrypt");
});

if (khmerFont != null)
    Test("HTML: Khmer text through FontProvider fallback", () =>
    {
        var props = new MiniPdf.Html.ConverterProperties().SetFontProvider(new MiniPdf.Html.DefaultFontProvider().AddFont(khmerFont));
        var s = "ព្រះរាជាណាចក្រកម្ពុជា";
        var t = Text(Html($"<p style='font-family: Arial'>Hello {s}</p>", props));
        Assert(t == "Hello " + s, t);
    });

Test("HTML: auto table layout keeps long tokens whole (percent widths are hints)", () =>
{
    var b = Html("<table style='width:100%;border-collapse:collapse'><tr><td style='width:45%'>Type</td><td style='width:6%'>F</td>" +
                 "<td style='width:10%'>{{WAPayorWaivePremiumEarlyStageCriticalIllnessAmount}}</td></tr></table>");
    var t = Text(b);
    Assert(t.Contains("{{WAPayorWaivePremiumEarlyStageCriticalIllnessAmount}}"), t);
});

Test("table column distribution with hints honours minimum widths", () =>
{
    var hints = new (float?, float?)[] { (null, 45f), (null, 6f), (null, 12f), (null, 12f), (null, 10f) };
    var min = new float[] { 50, 20, 60, 100, 200 };
    var max = new float[] { 300, 30, 80, 140, 220 };
    var w = MiniPdf.Layout.Renderer.LayoutEngine.DistributeWithHints(hints, min, max, null, true, 500);
    Assert(Math.Abs(w.Sum() - 500) < 0.1, $"sum {w.Sum()}");
    for (int i = 0; i < w.Length; i++) Assert(w[i] >= min[i] - 0.01, $"col {i}: {w[i]} < {min[i]}");
    var wide = MiniPdf.Layout.Renderer.LayoutEngine.DistributeWithHints(hints, min, max, null, true, 2000);
    Assert(wide[0] > 2000 * 0.44, $"percent column got {wide[0]}");
});

Test("HTML: content wider than the page is shrunk to fit (like Chrome print)", () =>
{
    var b = Html("<div style='width:21cm;padding:0 40px'>wide content</div>");
    using var r = new PdfDocument(new PdfReader(b));
    var box = r.GetFirstPage().GetMediaBox();
    Assert(Math.Abs(box.GetWidth() - PageSize.A4.GetWidth()) < 0.5, $"width {box.GetWidth()}");
    Assert(PdfTextExtractor.GetTextFromPage(r.GetFirstPage()) == "wide content", "text");
    var off = Html("<div style='width:21cm;padding:0 40px'>wide content</div>", new MiniPdf.Html.ConverterProperties().SetShrinkToFit(false));
    Assert(Text(off) == "wide content", "no shrink");
});

Test("HTML: stray text inside a table row is foster-parented", () =>
{
    var t = Text(Html("<table><tr><td>cell</td>Approved by</td></tr></table>"));
    Assert(t.Contains("Approved by") && t.Contains("cell"), t);
});

if (khmerFont != null)
    Test("HTML: font-family finds weight variants (\"AIA Everest\" -> \"AIA Everest Medium\")", () =>
    {
        var fp = new MiniPdf.Html.DefaultFontProvider().AddFont(khmerFont, "AIA Everest Medium");
        var f = fp.Find("AIA Everest", false, false, out _, out var _);
        Assert(f != null && !f.GetFontName().Contains("Helvetica") && !f.GetFontName().Contains("Times"), f?.GetFontName() ?? "not found");
        fp.Find("AIA Everest", true, false, out var simBold, out _);
        Assert(simBold, "bold must be simulated when only a medium weight exists");
    });

List<float> LineYs(byte[] pdf, int page = 1)
{
    using var d = new PdfDocument(new PdfReader(pdf));
    var strategy = new LocationTextExtractionStrategy();
    PdfTextExtractor.GetTextFromPage(d.GetPage(page), strategy);
    return strategy.GetChunks().Select(c => c.Y).Distinct().OrderByDescending(y => y).ToList();
}
float Pitch(List<float> ys, int i = 0) => ys[i] - ys[i + 1];

Test("HTML: line-height normal follows the font metrics like Chrome (Arial 12px = 14px, Times 12px = 15px)", () =>
{
    var arial = LineYs(Html("<div style='font: 12px Arial'>A<br>B<br>C</div>"));
    Assert(Math.Abs(Pitch(arial) - 14 * 0.75f) < 0.05 && Math.Abs(Pitch(arial, 1) - 14 * 0.75f) < 0.05, $"Arial pitch {Pitch(arial)}");
    var times = LineYs(Html("<div style='font: 12px \"Times New Roman\"'>A<br>B<br>C</div>"));
    Assert(Math.Abs(Pitch(times) - 15 * 0.75f) < 0.05, $"Times pitch {Pitch(times)}");
});

Test("HTML: collapsed borders take half their width inside each cell (rows as tall as in Chrome)", () =>
{
    const string td = "<td style='border-bottom: 1px solid #ccc; padding: 6px 4px; font: 13.3333px Arial'>";
    var ys = LineYs(Html($"<table style='border-collapse: collapse'><tr>{td}A</td></tr><tr>{td}B</td></tr><tr>{td}C</td></tr></table>"));
    // Chrome: 15px line + 12px padding + 0.5px + 0.5px border halves = 28px per row
    Assert(Math.Abs(Pitch(ys) - 28 * 0.75f) < 0.05 && Math.Abs(Pitch(ys, 1) - 28 * 0.75f) < 0.05, $"row pitch {Pitch(ys)} / {Pitch(ys, 1)}");
});

Test("HTML: separate borders use border-spacing (default 2px, cellspacing, CSS)", () =>
{
    string T(string attrs) => $"<table {attrs}><tr><td style='padding:0;font:12px Arial'>A</td></tr><tr><td style='padding:0;font:12px Arial'>B</td></tr></table>";
    Assert(Math.Abs(Pitch(LineYs(Html(T("")))) - 16 * 0.75f) < 0.05, "default spacing 2px");
    Assert(Math.Abs(Pitch(LineYs(Html(T("cellspacing='0'")))) - 14 * 0.75f) < 0.05, "cellspacing=0");
    Assert(Math.Abs(Pitch(LineYs(Html(T("style='border-spacing: 0 10px'")))) - 24 * 0.75f) < 0.05, "border-spacing 0 10px");
    Assert(Math.Abs(Pitch(LineYs(Html(T("style='border-collapse: collapse; border-spacing: 10px'")))) - 14 * 0.75f) < 0.05, "collapse ignores spacing");
});

Test("Table: separate border model with border spacing (iText API)", () =>
{
    byte[] Build(bool separate) => Make(doc =>
    {
        var t = new Table(2).UseAllAvailableWidth();
        if (separate) t.SetBorderCollapse(BorderCollapsePropertyValue.SEPARATE).SetHorizontalBorderSpacing(6).SetVerticalBorderSpacing(5);
        foreach (var s in new[] { "a1", "b1", "a2", "b2" }) t.AddCell(new Cell().Add(new Paragraph(s)).SetBorder(new MiniPdf.Layout.Borders.SolidBorder(1)));
        doc.Add(t);
    });
    var collapsed = LineYs(Build(false));
    var separate = LineYs(Build(true));
    // separate: 5pt spacing between the rows, and each cell keeps its whole 1pt borders instead of half of them
    float extra = Pitch(separate) - Pitch(collapsed);
    Assert(Math.Abs(extra - (5 + 1)) < 0.05, $"extra row pitch {extra}");
    Assert(Text(Build(true)).Contains("b2"), "text");
});

// ---- external files ---------------------------------------------------------------------------------
if (args.Length > 0 && Directory.Exists(args[0]))
{
    string? pwd = args.Length > 1 ? args[1] : null;
    Console.WriteLine($"\nExternal files in {args[0]}");
    var outDir = Path.Combine(Path.GetTempPath(), "minipdf-tests");
    Directory.CreateDirectory(outDir);
    var files = Directory.GetFiles(args[0], "*.pdf").Where(f => !Path.GetFileName(f).StartsWith("out_")).OrderBy(f => f).ToList();
    foreach (var f in files)
        Test(Path.GetFileName(f), () =>
        {
            var props = pwd == null ? null : new ReaderProperties().SetPassword(pwd);
            using var src = new PdfDocument(new PdfReader(f, props));
            int n = src.GetNumberOfPages();
            Assert(n > 0, "no pages");
            var text = PdfTextExtractor.GetTextFromPage(src.GetFirstPage());
            var outPath = Path.Combine(outDir, "out_" + Path.GetFileName(f));
            using (var dest = new PdfDocument(new PdfWriter(outPath)))
            {
                src.CopyPagesTo(1, n, dest);
                new PdfCanvas(dest.GetFirstPage()).SetFillColorRgb(1, 0, 0).Rectangle(5, 5, 20, 20).Fill();
            }
            Console.WriteLine($"        pages={n}, text: {text.Replace('\n', ' ')[..Math.Min(70, text.Length)]}");
        });
    Console.WriteLine($"  (copies written to {outDir})");
}

Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
