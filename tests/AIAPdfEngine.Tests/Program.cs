using AIAPdfEngine.Barcodes;
using AIAPdfEngine.Forms;
using AIAPdfEngine.Kernel.Crypto;
using AIAPdfEngine.Kernel.Exceptions;
using AIAPdfEngine.Kernel.Font;
using AIAPdfEngine.Kernel.Geom;
using AIAPdfEngine.Kernel.Parser;
using AIAPdfEngine.Kernel.Pdf;
using AIAPdfEngine.Kernel.Pdf.Canvas;
using AIAPdfEngine.Kernel.Utils;
using AIAPdfEngine.Layout;
using AIAPdfEngine.Layout.Element;
using AIAPdfEngine.Layout.Properties;

// Dependency-free self-checking tests.
//   dotnet run --project tests/AIAPdfEngine.Tests                 -> built-in round-trip tests
//   dotnet run --project tests/AIAPdfEngine.Tests -- <dir> [pwd]  -> also reads/extracts/stamps/merges every PDF in <dir>

int passed = 0, failed = 0;
void Test(string name, Action body)
{
    try { body(); passed++; Console.WriteLine($"  PASS  {name}"); }
    catch (Exception ex) { failed++; Console.WriteLine($"  FAIL  {name}: {ex.GetType().Name}: {ex.Message}"); }
}
void Assert(bool cond, string msg) { if (!cond) throw new Exception(msg); }

// Results must not depend on private fonts compiled into the DLL on a build machine (Resources/PrivateFonts).
BuiltInFonts.PrivateFontsEnabled = false;

// The library ships without MD5/RC4. Test that legacy encryption (R2-R4) is refused by default, then register a
// test-only MD5/RC4 implementation (TestLegacyAlgorithms below, never shipped) so the R2-R4 code paths stay covered.
Test("Legacy encryption (RC4 / AES-128) is refused by default: the library ships no MD5/RC4", () =>
{
    Assert(!LegacyEncryption.IsEnabled, "no legacy algorithms may be registered by default");
    bool threw = false;
    try
    {
        var ms = new MemoryStream();
        using var pdf = new PdfDocument(new PdfWriter(ms, new WriterProperties().SetStandardEncryption("u", "o", 0, EncryptionConstants.ENCRYPTION_AES_128)));
        using var doc = new Document(pdf); doc.Add(new Paragraph("x"));
    }
    catch (UnsupportedEncryptionException ex) { threw = ex.Message.Contains("ENCRYPTION_AES_256"); }
    Assert(threw, "AES-128 must throw UnsupportedEncryptionException pointing to AES-256");
});
LegacyEncryption.SetAlgorithms(new TestLegacyAlgorithms());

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
string? FindUpDir(string rel)
{
    var d = new DirectoryInfo(AppContext.BaseDirectory);
    while (d != null) { var p = Path.Combine(d.FullName, rel); if (Directory.Exists(p)) return p; d = d.Parent; }
    return null;
}
var khmerFont = FindUp(Path.Combine("samples", "AIAPdfEngine.Demo", "assets", "fonts", "Battambang-Regular.ttf"));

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
            var got = string.Join(' ', AIAPdfEngine.Kernel.Font.Shaping.TextShaper.Shape(ttf, text).Select(g => $"{g.Gid}:{g.XAdvance}:{g.XOffset}:{g.YOffset}"));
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
byte[] Html(string html, AIAPdfEngine.Html.ConverterProperties? props = null, WriterProperties? wp = null)
{
    var ms = new MemoryStream();
    // most HTML tests check Chrome's layout; the library default (pdfHTML) is tested with explicit properties
    props ??= new AIAPdfEngine.Html.ConverterProperties().SetRenderingMode(AIAPdfEngine.Html.HtmlRenderingMode.Chrome);
    AIAPdfEngine.Html.HtmlConverter.ConvertToPdf(html, new PdfWriter(ms, wp), props);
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
    // disc markers are painted shapes like in Chrome (no "•" in the text layer)
    Assert(PdfTextExtractor.GetTextFromPage(r.GetPage(1)).StartsWith("one\ntwo"), PdfTextExtractor.GetTextFromPage(r.GetPage(1)));
    var ops = System.Text.Encoding.Latin1.GetString(r.GetPage(1).GetContentBytes());
    Assert(System.Text.RegularExpressions.Regex.Matches(ops, @" c\s").Count >= 8, "two filled circles");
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
        var props = new AIAPdfEngine.Html.ConverterProperties().SetFontProvider(new AIAPdfEngine.Html.DefaultFontProvider().AddFont(khmerFont));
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
    var w = AIAPdfEngine.Layout.Renderer.LayoutEngine.DistributeWithHints(hints, min, max, null, true, 500);
    Assert(Math.Abs(w.Sum() - 500) < 0.1, $"sum {w.Sum()}");
    for (int i = 0; i < w.Length; i++) Assert(w[i] >= min[i] - 0.01, $"col {i}: {w[i]} < {min[i]}");
    var wide = AIAPdfEngine.Layout.Renderer.LayoutEngine.DistributeWithHints(hints, min, max, null, true, 2000);
    Assert(wide[0] > 2000 * 0.44, $"percent column got {wide[0]}");
});

// widths (CSS px) of the first four columns of a 5-column table, measured between the labels of its first row
float[] ColWidths(string id, string[] firstRow, string tableStyle = "", string cols = "", Dictionary<int, string>? col1Later = null)
{
    var rows = new[]
    {
        new[] { "Benefit Payout 3 (Three) Years after Maturity Date", "EDU2", "Typhon Haregewoin", "17/07/2036", "250,000.00" },
        new[] { "Guaranteed Education Benefit", "", "", "17/07/2036", "Up to 50,000.00" },
        new[] { "For Total Disability or Third-Degree Burns due to accident", "EAD2", "Typhon Haregewoin", "", "5,000.00 / year" },
        new[] { "Death Benefit", "", "", "17/07/2036", "50,000.00" },
    };
    // (the doctype matters for the Chrome reference values: without it Chrome lays tables out in quirks mode)
    var sb = new System.Text.StringBuilder("<!DOCTYPE html><style>body{font-family:Arial;font-size:10px;margin:0} table{width:100%;border-collapse:collapse} " +
                                           "td{border:1px solid #000;padding:0;text-align:left;vertical-align:top}</style>");
    sb.Append($"<table style='{tableStyle}'>{cols}<tr>");
    for (int i = 0; i < 5; i++) sb.Append($"<td {firstRow[i]}>{id}c{i + 1}</td>");
    sb.Append("</tr>");
    for (int r = 0; r < rows.Length; r++)
        sb.Append($"<tr><td {(col1Later != null && col1Later.TryGetValue(r, out var a) ? a : "")}>{rows[r][0]}</td>")
          .Append(string.Concat(rows[r].Skip(1).Select(c => $"<td>{c}</td>"))).Append("</tr>");
    sb.Append("</table>");
    using var d = new PdfDocument(new PdfReader(Html(sb.ToString())));
    var st = new LocationTextExtractionStrategy();
    PdfTextExtractor.GetTextFromPage(d.GetPage(1), st);
    var xs = Enumerable.Range(1, 5).Select(i => st.GetChunks().First(c => c.Text.StartsWith($"{id}c{i}")).X / 0.75f).ToArray();
    return Enumerable.Range(0, 4).Select(i => xs[i + 1] - xs[i]).ToArray();
}
void SameAsChrome(string name, float[] got, params float[] chrome)
{
    for (int i = 0; i < chrome.Length; i++)
        Assert(Math.Abs(got[i] - chrome[i]) < 1, $"{name}: column {i + 1} is {got[i]:0.0}px, Chrome {chrome[i]}px");
}
string[] Widths(string first, params string[] rest) => new[] { first }.Concat(rest.Select(w => w.Length == 0 ? "" : $"style='width:{w}'")).ToArray();

Test("HTML: column widths like Chrome: the largest percentage of any row or <col> wins, percentages beat fixed widths", () =>
{
    // a small width in the first row and a larger one further down (AIAPdfEngine used to take the first and squeeze the column)
    SameAsChrome("1% then 45%", ColWidths("T41", Widths("style='width:1%'", "6%", "12%", "14%", "22%"), col1Later: new() { [3] = "style='width:45%'" }),
        326.8f, 43.6f, 87.1f, 101.7f);
    SameAsChrome("200px then 10%", ColWidths("T44", Widths("style='width:200px'", "6%", "12%", "14%", "22%"), col1Later: new() { [3] = "style='width:10%'" }),
        112.3f, 67.4f, 134.8f, 157.3f);
    SameAsChrome("<col> 10%, cell 45%", ColWidths("T45", Widths("style='width:45%'", "6%", "12%", "14%", "22%"), cols: "<col style='width:10%'><col><col><col><col>"),
        326.8f, 43.6f, 87.1f, 101.7f);
    SameAsChrome("auto first column", ColWidths("T02", Widths("", "6%", "12%", "14%", "22%")), 330.8f, 43.1f, 86.3f, 100.7f);
});

Test("HTML: table width rules like Chrome (percentages over 100%, negative widths, borders, fixed layout, min-content)", () =>
{
    // percentages are capped at 100% in column order (45+6+12+14+25: the last column gets 23%)
    SameAsChrome("sum 102%", ColWidths("T04", Widths("style='width:45%'", "6%", "12%", "14%", "25%")), 323.6f, 43.1f, 86.3f, 100.7f);
    SameAsChrome("100% first", ColWidths("T33", Widths("style='width:100%'", "6%", "12%", "14%", "22%")), 533.7f, 28.8f, 54.4f, 51.1f);
    // a negative width is invalid CSS: the column is auto
    SameAsChrome("-45%", ColWidths("T23", Widths("style='width:-45%'", "6%", "12%", "14%", "22%")), 330.8f, 43.1f, 86.3f, 100.7f);
    // a fixed cell width is the content box: the column adds the (half, collapsed) borders
    SameAsChrome("px columns", ColWidths("T14", Widths("", "40px", "80px", "80px", "60px")), 455.0f, 41.0f, 81.0f, 81.0f);
    SameAsChrome("table-layout: fixed", ColWidths("T10", Widths("style='width:45%'", "6%", "12%", "12%", "10%"), tableStyle: "table-layout:fixed"),
        378.7f, 51.5f, 101.8f, 101.8f);
    // a table is never narrower than its min-content width; "17/07/2036" does not break after '/' (UAX #14 LB25)
    SameAsChrome("width:1px", ColWidths("T60", Widths("", "", "", "", ""), tableStyle: "width:1px"), 53.8f, 28.8f, 54.4f, 51.1f);
});

// a 5-column table whose first row holds the labels {id}c1..{id}c5 and whose second row holds the given cells
string CellTable(string id, string[] cells, string tableStyle = "width:100%") =>
    "<!DOCTYPE html><style>body{font-family:Arial;font-size:10px;margin:0} table{border-collapse:collapse} " +
    "td{border:1px solid #000;padding:0;text-align:left;vertical-align:top}</style>" +
    $"<table style='{tableStyle}'><tr>" + string.Concat(cells.Select((_, i) => $"<td>{id}c{i + 1}</td>")) + "</tr><tr>" +
    string.Concat(cells.Select(c => $"<td>{c}</td>")) + "</tr></table>";
// x (pt, on the final page) where the labels {id}c1..{id}cN start
float[] LabelXs(byte[] pdf, string id, int n)
{
    using var d = new PdfDocument(new PdfReader(pdf));
    var st = new LocationTextExtractionStrategy();
    PdfTextExtractor.GetTextFromPage(d.GetPage(1), st);
    return Enumerable.Range(1, n).Select(i => st.GetChunks().First(c => c.Text.StartsWith($"{id}c{i}")).X).ToArray();
}
void SameXsAsChrome(string name, float[] got, params float[] chrome)
{
    for (int i = 0; i < chrome.Length; i++)
        Assert(Math.Abs(got[i] - chrome[i]) < 1, $"{name}: column {i + 1} starts at {got[i]:0.00}pt, Chrome at {chrome[i]}pt");
}

Test("HTML: blocks, lists, nested tables and images in cells give columns their CSS min/max-content widths (Chrome)", () =>
{
    const string png = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==";
    // (reference values: Chrome print to PDF, A4, default margins)
    SameXsAsChrome("divs", LabelXs(Html(CellTable("N1", new[] { "<div>Benefit Payout 3 (Three) Years after Maturity Date</div>",
        "<div style='padding:0 6px'>EDU2</div>", "<div><div>Typhon Haregewoin</div></div>", "<p style='margin:0 4px'>17/07/2036</p>",
        "<div>Up to 50,000.00 per year</div>" })), "N1", 5), 28.50f, 258.14f, 299.05f, 391.77f, 452.65f);
    SameXsAsChrome("list", LabelXs(Html(CellTable("N2", new[] { "Guaranteed Education Benefit",
        "<ul style='margin:0;padding-left:20px'><li>First item text</li><li>Second</li></ul>", "Typhon Haregewoin", "17/07/2036", "250,000.00" })), "N2", 5),
        28.50f, 206.87f, 313.92f, 432.79f, 500.25f);
    SameXsAsChrome("nested table", LabelXs(Html(CellTable("N3", new[] { "Death Benefit after maturity",
        "<table style='border-collapse:collapse'><tr><td>Inner one</td><td>Inner two words</td></tr></table>", "Typhon Haregewoin", "17/07/2036", "250,000.00" })), "N3", 5),
        28.50f, 181.82f, 327.80f, 440.16f, 503.94f);
    // a fixed-size image is as wide as it is; one sized in percent adds nothing to min-content and its auto size to max-content
    SameXsAsChrome("images", LabelXs(Html(CellTable("N4", new[] { "Death Benefit after maturity date and more words here",
        $"<img src='{png}' style='width:120px;height:10px'>", "Typhon Haregewoin", "17/07/2036", $"<img src='{png}' style='width:100%;height:10px'>" })), "N4", 5),
        28.50f, 275.61f, 399.04f, 490.79f, 542.87f);
});

Test("HTML: no line break inside a word that continues in another inline element (PREMIUM<sup>PAYOR</sup>)", () =>
{
    var pdf = Html(CellTable("N5", new[] { "Benefit Payout 3 (Three) Years after Maturity Date", "AIA PREMIUM<sup>PAYOR</sup> Rider",
        "x<b>y</b>z long<i>italic</i>word", "17/07/2036", "250,000.00" }, "width:300px"));
    SameXsAsChrome("glued words", LabelXs(pdf, "N5", 5), 28.50f, 68.54f, 128.70f, 176.14f, 214.44f);
    using var d = new PdfDocument(new PdfReader(pdf));
    var st = new LocationTextExtractionStrategy();
    PdfTextExtractor.GetTextFromPage(d.GetPage(1), st);
    var chunks = st.GetChunks().ToList();
    // the superscript continues the word on the same line (it is only raised)
    var premium = chunks.First(c => c.Text.Contains("PREMIUM")); var payor = chunks.First(c => c.Text.Contains("PAYOR"));
    Assert(Math.Abs(payor.X - premium.EndX) < 0.5 && payor.Y > premium.Y && payor.Y - premium.Y < 6, $"PREMIUM {premium.X}-{premium.EndX} y{premium.Y}, PAYOR {payor.X} y{payor.Y}");
    Assert(Text(pdf).Contains("longitalicword"), Text(pdf));
});

Test("HTML: a table wider than the page (min-content) shrinks the page like Chrome instead of splitting words", () =>
{
    var tokens = new[] { "Benefit Payout at Maturity Date", "{{BenefitPayoutAtMaturityDateAmountXXXXXXXXXXX}}", "{{InsuredFullNameXXXXXXXXXXXXXXXXXXXXXXX}}",
        "{{PolicyEffectiveDateXXXXXXXXXXXXXXXXXX}}", "{{RewardPayoutAtMaturityDateAmountXXXXXXXXX}}" };
    var pdf = Html(CellTable("N6", tokens) + "<p>N6end after the table</p>");
    // Chrome: the table is laid out at its min-content width (overflowing its container), the page width becomes
    // floor(right edge of the table) CSS px and is scaled down to the paper
    SameXsAsChrome("overflowing table", LabelXs(pdf, "N6", 5), 28.29f, 48.18f, 184.44f, 317.08f, 436.93f);
    var text = Text(pdf);
    foreach (var t in tokens.Skip(1)) Assert(text.Contains(t), $"{t} was split: {text}");
    using var r = new PdfDocument(new PdfReader(pdf));
    Assert(Math.Abs(r.GetFirstPage().GetMediaBox().GetWidth() - PageSize.A4.GetWidth()) < 0.5, "paper stays A4");
});

Test("HTML: an unterminated /* comment swallows the rest of the stylesheet; th is centred only under the initial text-align", () =>
{
    // CSS Syntax 3: a comment without */ runs to the end of the sheet, so the rules after "/* PAGE /" never apply (Chrome)
    Assert(Text(Html("<style>/* PAGE / p { display: none }</style><p>visible</p>")).Contains("visible"), "rule inside the open comment applied");
    Assert(!Text(Html("<style>/* PAGE */ p.h { display: none }</style><p class=h>hidden</p><p>shown</p>")).Contains("hidden"), "closed comment");
    float HeadX(string bodyStyle)
    {
        var pdf = Html($"<!DOCTYPE html><body style='margin:0;{bodyStyle}'><table style='width:100%'><tr><th>Head</th></tr><tr><td>cell</td></tr></table></body>");
        using var d = new PdfDocument(new PdfReader(pdf));
        var st = new LocationTextExtractionStrategy();
        PdfTextExtractor.GetTextFromPage(d.GetPage(1), st);
        return st.GetChunks().First(c => c.Text.StartsWith("Head")).X;
    }
    float centred = HeadX(""), justify = HeadX("text-align:justify"), right = HeadX("text-align:right");
    Assert(centred > 250 && centred < 300, $"th centred by default: {centred}");
    Assert(justify < 40, $"th inherits text-align: justify from body: {justify}");
    Assert(right > 500, $"th inherits text-align: right: {right}");
});

Test("HTML: content wider than the page is shrunk to fit (like Chrome print)", () =>
{
    var b = Html("<div style='width:21cm;padding:0 40px'>wide content</div>");
    using var r = new PdfDocument(new PdfReader(b));
    var box = r.GetFirstPage().GetMediaBox();
    Assert(Math.Abs(box.GetWidth() - PageSize.A4.GetWidth()) < 0.5, $"width {box.GetWidth()}");
    Assert(PdfTextExtractor.GetTextFromPage(r.GetFirstPage()) == "wide content", "text");
    var off = Html("<div style='width:21cm;padding:0 40px'>wide content</div>", new AIAPdfEngine.Html.ConverterProperties().SetShrinkToFit(false));
    Assert(Text(off) == "wide content", "no shrink");
});

// ---- Chrome-mode fixes found by comparing the user's Khmer templates with Chrome (expected values measured in Chrome 131+)
(float x, float y) WordAt(byte[] pdf, string word, int page = 1)
{
    using var d = new PdfDocument(new PdfReader(pdf));
    var st = new LocationTextExtractionStrategy();
    PdfTextExtractor.GetTextFromPage(d.GetPage(page), st);
    var c = st.GetChunks().FirstOrDefault(k => k.Text.StartsWith(word)) ?? throw new Exception($"'{word}' not found");
    return (c.X, c.Y);
}

Test("HTML (Chrome): content starts inside the @page padding", () =>
{
    var (x, _) = WordAt(Html("<!DOCTYPE html><style>@page{size:A4;margin:0;padding:40px 0 0 60px} body{margin:0;font:12px Arial}</style><p style='margin:0'>PADX</p>"), "PADX");
    Assert(Math.Abs(x - 45) < 0.5, $"x {x} (Chrome 45)");
});

Test("HTML (Chrome): @page background image starts at the page box and 'cover' fits the page area width", () =>
{
    const string png = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==";
    string page = "<style>@page{size:A4;margin:20px;padding:30px;background-image:url('" + png + "');background-size:cover;background-repeat:no-repeat} body{margin:0}</style><p>x</p>";
    (float w, float h, float x, float y) Cm(byte[] pdf)
    {
        using var d = new PdfDocument(new PdfReader(pdf));
        var ops = System.Text.Encoding.Latin1.GetString(d.GetPage(1).GetContentBytes());
        var m = System.Text.RegularExpressions.Regex.Match(ops, @"([\d.]+) 0 0 ([\d.]+) ([-\d.]+) ([-\d.]+) cm\s*/\w+ Do");
        Assert(m.Success, "no background image drawn");
        float F(int i) => float.Parse(m.Groups[i].Value, System.Globalization.CultureInfo.InvariantCulture);
        return (F(1), F(2), F(3), F(4));
    }
    // Chrome: x = margin (15pt), width = page area width (595 - 2 * (15 + 22.5) = 520pt); a 1x1 image is 520 x 520
    var c = Cm(Html(page));
    Assert(Math.Abs(c.x - 15) < 0.8 && Math.Abs(c.w - 520) < 1.5 && Math.Abs(c.h - c.w) < 0.01, $"chrome: {c}");
    Assert(Math.Abs(c.y + c.h - (842 - 15)) < 0.8, $"chrome top: {c.y + c.h}");
    // pdfHTML (default mode): the image covers the whole page from its corner
    var p = Cm(Html(page, new AIAPdfEngine.Html.ConverterProperties()));
    Assert(Math.Abs(p.x) < 0.01 && Math.Abs(p.w - 842) < 0.5, $"pdfHTML: {p}");
});

Test("HTML (Chrome): @page background-size/-position lengths and percentages (positioning area = page area x root height)", () =>
{
    const string png = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==";
    (float w, float h, float x, float top) Cm(string pageCss, string body)
    {
        var pdf = Html("<!DOCTYPE html><style>@page{size:A4;background-image:url('" + png + "');background-repeat:no-repeat;" + pageCss + "} html,body{margin:0}</style>" + body);
        using var d = new PdfDocument(new PdfReader(pdf));
        var ops = System.Text.Encoding.Latin1.GetString(d.GetPage(1).GetContentBytes());
        var m = System.Text.RegularExpressions.Regex.Match(ops, @"([\d.]+) 0 0 ([\d.]+) ([-\d.]+) ([-\d.]+) cm\s*/\w+ Do");
        Assert(m.Success, "no background image drawn: " + pageCss);
        float F(int i) => float.Parse(m.Groups[i].Value, System.Globalization.CultureInfo.InvariantCulture);
        return (F(1), F(2), F(3), 842 - F(4) - F(2));
    }
    void Near((float w, float h, float x, float top) c, float w, float h, float x, float top, string what) =>
        Assert(Math.Abs(c.w - w) < 0.8 && Math.Abs(c.h - h) < 0.8 && Math.Abs(c.x - x) < 0.8 && Math.Abs(c.top - top) < 0.8, $"{what}: {c}");
    // expected values measured in Chrome 158 (px * 0.75 = pt); the @page padding does not move the image
    Near(Cm("margin:0;padding:110px 50px 40px 60px;background-size:60px 65px;background-position:65px 20px", "<p>x</p>"), 45, 48.75f, 48.75f, 15, "lengths");
    Near(Cm("margin:20px;padding:10px;background-size:60px 65px;background-position:65px 20px", "<p>x</p>"), 45, 48.75f, 63.75f, 30, "margin");
    Near(Cm("margin:20px;background-size:60px 65px;background-position:left bottom", "<div style='height:300px'></div>"), 45, 48.75f, 15, 191.25f, "bottom of the root");
    Near(Cm("margin:20px;background-size:60px 65px;background-position:0 50%", "<div style='height:300px'></div>"), 45, 48.75f, 15, 103.125f, "50% of the root");
    Near(Cm("margin:20px;background-size:60px 50%", "<div style='height:300px'></div>"), 45, 112.5f, 15, 15, "height % of the root");
    Near(Cm("margin:20px;padding:30px 100px;background-size:100% 65px", "<div style='height:300px'></div>"), 415.5f, 48.75f, 15, 15, "width % of the page area minus padding");
});

Test("HTML (Chrome): a shorthand with one negative part is dropped as a whole", () =>
{
    var b = Html("<!DOCTYPE html><style>@page{size:A4} body{margin:0;font:12px Arial} p{margin:0} .a{padding:-8px 0 0 40px}</style><p class=a>NEGA</p><p>PLAIN</p>");
    float a = WordAt(b, "NEGA").x, plain = WordAt(b, "PLAIN").x;
    Assert(Math.Abs(a - plain) < 0.01, $"padding-left 40px kept: {a} vs {plain}");
});

Test("HTML (Chrome): an absolutely positioned box past the page edge counts for shrink-to-fit", () =>
{
    // Chrome counts it in the document width and shrinks the page (MARK at 548.6pt; without the shrink ~ 539pt)
    var (x, _) = WordAt(Html("<!DOCTYPE html><style>@page{size:A4} body{margin:0;font:12px Arial}</style><table style='width:100%'><tr><td style='width:100px'>logo</td>" +
                             "<th><div style='position:absolute;width:900px'>wide</div></th></tr></table><p style='text-align:right'>MARK</p>"), "MARK");
    Assert(Math.Abs(x - 548.6) < 1.5, $"MARK x {x} (Chrome 548.6)");
});

Test("HTML (Chrome): an absolutely positioned cell keeps its column but gives it no width", () =>
{
    // th.ab is out of flow: its column becomes an auto column and takes the spare 36%, so C4 starts at 80%
    var (x, _) = WordAt(Html("<!DOCTYPE html><style>@page{size:A4;margin:0} body{margin:0;font:12px Arial} table{width:100%} th{text-align:left} .ab{position:absolute}</style>" +
                             "<table><tr><th style='width:24%'>C1</th><td style='width:20%'>C2</td><th class=ab style='width:24%'>C3</th><td style='width:20%'>C4</td></tr></table>"), "C4");
    Assert(Math.Abs(x - 477.15) < 1, $"C4 x {x} (Chrome 477.15)");
});

Test("HTML (Chrome): a block with a CSS width wider than its table cell overflows instead of being squeezed", () =>
{
    var b = Html("<!DOCTYPE html><style>@page{size:A4;margin:0} body{margin:0;font:9px Arial}</style><table style='width:100%'><tr><td style='width:100px'>x</td>" +
                 "<th style='width:36%'><p style='width:220px;padding-left:160px'>GIA Tower, 31st Floor</p></th></tr></table>");
    Assert(Text(b).Contains("GIA Tower, 31st Floor"), "the paragraph was squeezed onto several lines: " + Text(b));
    var gia = WordAt(b, "GIA");
    Assert(Math.Abs(gia.x - 476.4) < 1.5, $"GIA x {gia.x} (Chrome 476.4)");
});

// Khmer safeguard: every bundled Khmer font must shape the template titles without missing glyphs (.notdef = glyph 0) and
// extract back to the logical text, in the default (pdfHTML) and in Chrome mode. A font without GSUB/GPOS tables
// (e.g. one rebuilt from a PDF subset) draws subscripts as gaps in Chrome too: use the original font files.
foreach (var fontFile in new[] { "KhmerOSmuollight.ttf", "Hanuman.ttf", "Hanumanb.ttf", "Battambang-Regular.ttf", "Battambang-Bold.ttf" })
{
    var path = FindUp(Path.Combine("samples", "AIAPdfEngine.Demo", "assets", "fonts", fontFile));
    if (path == null) continue;
    Test($"Khmer safeguard: {fontFile} draws the template titles with no missing glyphs (both modes)", () =>
    {
        string[] titles = { "វិញ្ញាបនបត្រធានារ៉ាប់រង", "ទិន្នន័យបណ្ណសន្យារ៉ាប់រង", "អេ អាយ អេ (ខេមបូឌា) ឡាយហ្វ៍ អុិនសួរេន ម.ក", "តារាងអត្ថប្រយោជន៍ធានារ៉ាប់រង និងបុព្វលាភធានារ៉ាប់រង" };
        string html = "<!DOCTYPE html><style>body{font-family:K}</style>" + string.Concat(titles.Select(t => $"<p>{t}</p>"));
        foreach (var chrome in new[] { false, true })
        {
            var props = new AIAPdfEngine.Html.ConverterProperties().SetFontProvider(new AIAPdfEngine.Html.DefaultFontProvider(registerSystemFonts: false).AddFont(path, "K"));
            if (chrome) props.SetRenderingMode(AIAPdfEngine.Html.HtmlRenderingMode.Chrome);
            var pdf = Html(html, props);
            var text = Text(pdf);
            foreach (var t in titles) Assert(text.Contains(t), $"{(chrome ? "Chrome" : "pdfHTML")}: '{t}' extracts as: {text}");
            using var d = new PdfDocument(new PdfReader(pdf));
            var ops = System.Text.Encoding.Latin1.GetString(d.GetPage(1).GetContentBytes());
            foreach (System.Text.RegularExpressions.Match tj in System.Text.RegularExpressions.Regex.Matches(ops, @"\[([^\]]*)\]\s*TJ"))
                foreach (System.Text.RegularExpressions.Match hex in System.Text.RegularExpressions.Regex.Matches(tj.Groups[1].Value, "<([0-9a-fA-F]+)>"))
                    for (int i = 0; i + 4 <= hex.Groups[1].Value.Length; i += 4)
                        Assert(hex.Groups[1].Value.Substring(i, 4) != "0000", $"{(chrome ? "Chrome" : "pdfHTML")}: .notdef glyph drawn");
        }
    });
}

Test("HTML: stray text inside a table row is foster-parented", () =>
{
    var t = Text(Html("<table><tr><td>cell</td>Approved by</td></tr></table>"));
    Assert(t.Contains("Approved by") && t.Contains("cell"), t);
});

if (khmerFont != null)
    Test("HTML: font-family finds weight variants (\"AIA Everest\" -> \"AIA Everest Medium\")", () =>
    {
        var fp = new AIAPdfEngine.Html.DefaultFontProvider().AddFont(khmerFont, "AIA Everest Medium");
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
        foreach (var s in new[] { "a1", "b1", "a2", "b2" }) t.AddCell(new Cell().Add(new Paragraph(s)).SetBorder(new AIAPdfEngine.Layout.Borders.SolidBorder(1)));
        doc.Add(t);
    });
    var collapsed = LineYs(Build(false));
    var separate = LineYs(Build(true));
    // separate: 5pt spacing between the rows, and each cell keeps its whole 1pt borders instead of half of them
    float extra = Pitch(separate) - Pitch(collapsed);
    Assert(Math.Abs(extra - (5 + 1)) < 0.05, $"extra row pitch {extra}");
    Assert(Text(Build(true)).Contains("b2"), "text");
});

Test("Fonts: system font index reads names and styles without loading the files (incl. .ttc collections)", () =>
{
    if (khmerFont != null)
    {
        var faces = AIAPdfEngine.Html.SystemFonts.ReadFaces(khmerFont);
        Assert(faces.Count == 1 && faces[0].Families.Contains("battambang") && faces[0].Weight == 400, string.Join(",", faces.SelectMany(f => f.Families)));
    }
    var ttc = AIAPdfEngine.Html.SystemFonts.Directories().SelectMany(d => Directory.EnumerateFiles(d, "*.ttc", SearchOption.AllDirectories)).FirstOrDefault();
    if (ttc != null)
    {
        var faces = AIAPdfEngine.Html.SystemFonts.ReadFaces(ttc);
        Assert(faces.Count >= 1 && faces.All(f => f.Families.Count > 0), "ttc faces");
        var last = PdfFontFactory.CreateTtcFont(ttc, faces.Count - 1);
        Assert(last.ContainsGlyph('A'), "ttc face");
    }
});

Test("HTML: font-family finds installed fonts like a browser; Arial/Times/Courier stay standard fonts", () =>
{
    var fp = new AIAPdfEngine.Html.DefaultFontProvider();
    var arial = fp.Find("Arial", false, false, out _, out _);
    Assert(arial != null && arial.GetFontName().Contains("Helvetica"), arial?.GetFontName() ?? "null");
    var file = AIAPdfEngine.Html.SystemFonts.Directories().SelectMany(d => Directory.EnumerateFiles(d, "*.ttf", SearchOption.AllDirectories)).FirstOrDefault();
    if (file == null) return; // no installed fonts on this machine
    var family = AIAPdfEngine.Html.SystemFonts.ReadFaces(file)[0].Families.First();
    var found = fp.Find(family, false, false, out _, out _);
    Assert(found is PdfType0Font, $"{family}: {found?.GetFontName() ?? "null"}");
    var off = new AIAPdfEngine.Html.DefaultFontProvider(registerSystemFonts: false).Find(family, false, false, out _, out _);
    Assert(off is null or PdfType1Font, $"system fonts disabled: {off?.GetFontName()}");
});

Test("HTML: Chrome page box (A4 = 720px wide), shrink = 720 / content width, at most to 2/3", () =>
{
    (float x, float end) Span(int px)
    {
        using var d = new PdfDocument(new PdfReader(Html($"<body style='margin:0'><div style='width:{px}px;text-align:right;font:12px Arial'>END</div></body>")));
        var st = new LocationTextExtractionStrategy();
        PdfTextExtractor.GetTextFromPage(d.GetPage(1), st);
        return (st.GetChunks().Min(c => c.X), st.GetChunks().Max(c => c.EndX));
    }
    const float left = 37 * 0.75f;
    foreach (var (px, want) in new[] { (600, left + 450), (720, left + 540), (900, left + 540), (1080, left + 540) })
        Assert(Math.Abs(Span(px).end - want) < 0.6, $"{px}px: right end {Span(px).end}, expected {want}");
    // "END" in Helvetica at 9pt is 19pt wide; 1200px content is shrunk to 2/3 only (720/1200 would be 0.6)
    var (x0, x1) = Span(1200);
    Assert(Math.Abs((x1 - x0) - 2.111f * 9 * 2 / 3) < 0.2, $"1200px: text width {x1 - x0}");
});

Test("HTML: orphans/widows (CSS default 2) move a two-line paragraph instead of splitting it", () =>
{
    // the A4 page area is 1048px tall: after 1030px there is room for one 14px line only
    string Doc(string extra) => "<body style='margin:0;font:12px Arial'><div style='height:1030px'></div>" +
        $"<p style='margin:0;width:200px{extra}'>alpha beta gamma delta epsilon zeta eta theta iota kappa</p></body>";
    var kept = Html(Doc(""));
    Assert(!Text(kept, null, 1).Contains("alpha") && Text(kept, null, 2).Contains("alpha"), "paragraph must move to page 2");
    var split = Html(Doc(";orphans:1;widows:1"));
    Assert(Text(split, null, 1).Contains("alpha") && !Text(split, null, 2).Contains("alpha"), "orphans:1 lets the paragraph split");
});

Test("Paragraph: SetOrphansControl / SetWidowsControl (iText API)", () =>
{
    byte[] Build(Action<Paragraph> setup) => Make(doc =>
    {
        doc.Add(new Div().SetHeight(PageSize.A4.GetHeight() - 72 - 20).SetMargin(0));
        var p = new Paragraph("one two three four five six seven eight nine ten eleven twelve thirteen fourteen fifteen sixteen")
            .SetWidth(120).SetMargin(0).SetFontSize(12);
        setup(p);
        doc.Add(p);
    });
    Assert(Text(Build(_ => { }), null, 1).Contains("one"), "no control: first line stays on page 1");
    Assert(!Text(Build(p => p.SetOrphansControl(new ParagraphOrphansControl(2))), null, 1).Contains("one"), "orphans 2: moved");
    var widows = Build(p => p.SetWidowsControl(new ParagraphWidowsControl(100, int.MaxValue, false)));
    Assert(!Text(widows, null, 1).Contains("one"), "widows larger than the paragraph: moved");
});

Test("HTML: list item padding indents the text; the marker stays outside the li box (Chrome)", () =>
{
    using var d = new PdfDocument(new PdfReader(Html("<body style='margin:0'><ol style='margin:0;padding-left:40px;font:12px Arial'><li style='padding-left:10px'>Item</li></ol></body>")));
    var st = new LocationTextExtractionStrategy();
    PdfTextExtractor.GetTextFromPage(d.GetPage(1), st);
    var item = st.GetChunks().First(c => c.Text.Contains("Item"));
    var marker = st.GetChunks().First(c => c.Text.Contains("1."));
    float box = 37 * 0.75f + 30; // page area + 40px list padding
    Assert(Math.Abs(item.X - (box + 7.5f)) < 0.3, $"text at {item.X}");
    Assert(Math.Abs(marker.EndX - (box - 0.278f * 9)) < 0.5, $"marker ends at {marker.EndX}");
});

Test("HTML: disc/circle/square markers are shapes sized and placed like Chrome's", () =>
{
    // Arial 14px: ascent 13px, offset 2/3 of it = 8px, bullet (8 + 1) / 2 = 4px, from 15px to 11px before the text,
    // 7px below the top of the text box (= page area top, line-height normal); Chrome paints exactly this rectangle
    using var d = new PdfDocument(new PdfReader(Html("<body style='margin:0'><ul style='margin:0;padding-left:40px;font:14px Arial'><li>Item</li></ul>" +
        "<ul style='list-style:square;margin:0;padding-left:40px;font:14px Arial'><li>Sq</li></ul></body>")));
    var ops = System.Text.Encoding.Latin1.GetString(d.GetPage(1).GetContentBytes());
    var m = System.Text.RegularExpressions.Regex.Match(ops, @"(-?[\d.]+ -?[\d.]+ m\s+)((-?[\d.]+ ){6}c\s+){4}");
    Assert(m.Success, "ellipse path");
    var v = System.Text.RegularExpressions.Regex.Matches(m.Value, @"-?[\d.]+").Select(x => float.Parse(x.Value, System.Globalization.CultureInfo.InvariantCulture)).ToList();
    var xs = v.Where((_, i) => i % 2 == 0).ToList(); var ys = v.Where((_, i) => i % 2 == 1).ToList();
    float text = 37 * 0.75f + 30, top = d.GetPage(1).GetPageSize().GetTop() - 37 * 0.75f;
    Assert(Math.Abs(xs.Min() - (text - 11.25f)) < 0.01 && Math.Abs(xs.Max() - (text - 8.25f)) < 0.01, $"x {xs.Min()}..{xs.Max()}");
    Assert(Math.Abs(ys.Max() - (top - 5.25f)) < 0.01 && Math.Abs(ys.Min() - (top - 8.25f)) < 0.01, $"y {ys.Min()}..{ys.Max()}");
    var sq = System.Text.RegularExpressions.Regex.Match(ops, @"(-?[\d.]+) (-?[\d.]+) 3 3 re");
    Assert(sq.Success && Math.Abs(float.Parse(sq.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) - (text - 11.25f)) < 0.01, "square marker");
    Assert(!PdfTextExtractor.GetTextFromPage(d.GetPage(1)).Contains('•'), "no bullet glyph");
});

Test("HTML: margins stay at the document start and after forced breaks, truncated after automatic breaks (Chrome)", () =>
{
    var b = Html("<body style='margin:0;font:14px Arial'><p style='margin:20px 0;line-height:20px'>first</p>" +
        "<p style='break-before:page;margin:40px 0 20px;line-height:20px'>forced</p>" +
        string.Concat(Enumerable.Range(1, 60).Select(i => $"<p style='margin:20px 0;line-height:20px'>L{i}</p>")) + "</body>");
    using var d = new PdfDocument(new PdfReader(b));
    float top = d.GetPage(1).GetPageSize().GetTop() - 37 * 0.75f;
    float First(int page) => (top - LineYs(b, page)[0]) / 0.75f; // first baseline below the page area top, in px
    // Arial 14px in a 20px line: ascent 13 + half-leading floor((20 - 16) / 2) = 15px
    Assert(Math.Abs(First(1) - 35) < 0.01, $"page 1: {First(1)}px");
    Assert(Math.Abs(First(2) - 55) < 0.01, $"page 2 (forced break): {First(2)}px");
    Assert(Math.Abs(First(3) - 15) < 0.01, $"page 3 (automatic break): {First(3)}px");
});

Test("HTML: line boxes like Blink: LayoutUnit line-height, floored half-leading, baselines on whole px", () =>
{
    // 13pt = 17.333px: line-height 1.6 -> 27.71875px (1/64 px units); Arial ascent 16, descent 4 -> baseline 16 + 3 = 19px;
    // the second paragraph's baseline at 46.72px is painted at 47px like Chrome
    var b = Html("<body style='margin:0'><p style='margin:0;font:13pt Arial;line-height:1.6'>A</p><p style='margin:0;font:13pt Arial;line-height:1.6'>B</p></body>");
    using var d = new PdfDocument(new PdfReader(b));
    float top = d.GetPage(1).GetPageSize().GetTop() - 37 * 0.75f;
    var ys = LineYs(b).Select(y => (top - y) / 0.75f).ToList();
    Assert(Math.Abs(ys[0] - 19) < 0.01 && Math.Abs(ys[1] - 47) < 0.01, string.Join(", ", ys));
    // a percentage or em line-height is computed where it is declared and inherited as a length, a number as a factor
    float PitchPx(string lh) => Pitch(LineYs(Html($"<div style='font:10px Arial;line-height:{lh}'><p style='margin:0;font-size:20px'>A<br>B</p></div>"))) / 0.75f;
    Assert(Math.Abs(PitchPx("200%") - 20) < 0.01 && Math.Abs(PitchPx("2em") - 20) < 0.01, $"200%: {PitchPx("200%")}px, 2em: {PitchPx("2em")}px");
    Assert(Math.Abs(PitchPx("2") - 40) < 0.01, $"2: {PitchPx("2")}px");
});

Test("HTML: @page margins put the page area on whole CSS pixels (1.6cm = 60.47px -> 60px)", () =>
{
    using var d = new PdfDocument(new PdfReader(Html("<style>@page { margin: 1.6cm }</style><body style='margin:0;font:12px Arial'>X</body>")));
    var st = new LocationTextExtractionStrategy();
    PdfTextExtractor.GetTextFromPage(d.GetPage(1), st);
    Assert(Math.Abs(st.GetChunks()[0].X - 45) < 0.01, $"x {st.GetChunks()[0].X}");
});

Test("HTML: inline image margins (negative too) and vertical-align: top shape the line box like Chrome", () =>
{
    const string png = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==";
    float After(string align)
    {
        var b = Html($"<body style='margin:0;font:11px Arial'><div><img src='{png}' style='width:100px;height:100px;margin:-10px;vertical-align:{align}'></div><div>after</div></body>");
        using var d = new PdfDocument(new PdfReader(b));
        float top = d.GetPage(1).GetPageSize().GetTop() - 37 * 0.75f;
        return (top - LineYs(b)[0]) / 0.75f;
    }
    // the margin box is 80px tall; top-aligned it is the whole line box, baseline-aligned the strut adds its 2px descent;
    // the next line's baseline lies 10px (Arial 11px ascent) further down
    Assert(Math.Abs(After("top") - 90) < 0.01, $"top: {After("top")}px");
    Assert(Math.Abs(After("baseline") - 92) < 0.01, $"baseline: {After("baseline")}px");
});


// ---- Khmer dictionary line breaking, pdfHTML mode, font matching ------------------------------------
string Segment(string text)
{
    var b = AIAPdfEngine.Layout.KhmerWordBreaker.BreakOpportunities(text);
    var sb = new System.Text.StringBuilder();
    for (int i = 0; i < text.Length; i++) { if (b != null && b[i]) sb.Append('|'); sb.Append(text[i]); }
    return sb.ToString();
}

Test("Khmer: line breaks at dictionary words exactly like ICU 74 (Chrome, iText)", () =>
{
    // reference output of ICU 74 ubrk (line break iterator, locale km); identical for 4400+ strings in development
    var cases = new[]
    {
        "ក្រុមហ៊ុន|នៅ|កាលបរិច្ឆេទ|នៃ|ការ|ទូទាត់|បុព្វលាភ|ធានារ៉ាប់រង",
        "ព្រះរាជាណាចក្រ|កម្ពុជា",
        "ថ្ងៃ។|ប្រសិនបើ|អ្នកមាន|បំណង",
        "ការលើកលែង|ការ|បង់|បុព្វលាភ|ធានារ៉ាប់រង|ករណី|ធ្វើ|រោគ|និ|វិ|ច្ឆ័|យ|ឃើញថា|មាន|ជំងឺ|ធ្ងន់ធ្ងរ|ដំណាក់កាល|ដំបូង",
        "គឺ៖|បង្កួយស្លាប|លេចជារូបរាងឡើង|រហេមរហាម",
    };
    foreach (var c in cases) { var got = Segment(c.Replace("|", "")); Assert(got == c, $"\n  got  {got}\n  want {c}"); }
    Assert(AIAPdfEngine.Layout.KhmerWordBreaker.BreakOpportunities("AIA 100") == null, "no Khmer: no work");
});

if (khmerFont != null)
    Test("Khmer: paragraphs wrap between words; a word wider than the line splits between syllables", () =>
    {
        var s = "លោកអ្នកអាចប្រកាសអំពីព្រឹត្តិការណ៍អកុសលដែលបានកើតឡើងមកកាន់ក្រុមហ៊ុនក្នុងរយៈពេលកំណត់";
        var t = Text(Make(d => d.Add(new Paragraph(s).SetFont(PdfFontFactory.CreateFont(khmerFont)).SetWidth(120))));
        Assert(t.Replace("\n", "") == s, "text changed by line breaking");
        var words = Segment(s).Split('|');
        var ends = new HashSet<int>(); int pos = 0;
        foreach (var w in words) { pos += w.Length; ends.Add(pos); }
        pos = 0;
        foreach (var line in t.Split('\n')[..^1]) { pos += line.Length; Assert(ends.Contains(pos), $"line ends inside a word: {line}"); }
        // one long dictionary word in a narrow column still breaks, but never inside a syllable (coeng + consonant)
        var narrow = Text(Make(d => d.Add(new Paragraph("ព្រះរាជាណាចក្រ").SetFont(PdfFontFactory.CreateFont(khmerFont)).SetWidth(25))));
        Assert(narrow.Contains('\n'), "long word not split");
        foreach (var line in narrow.Split('\n')) Assert(!line.StartsWith('្') && !line.StartsWith('ា') && !line.StartsWith('ះ'), "split inside a syllable: " + line);
    });

if (khmerFont != null)
    Test("HTML: ZERO WIDTH SPACE is a break opportunity and is never drawn", () =>
    {
        var props = new AIAPdfEngine.Html.ConverterProperties().SetFontProvider(new AIAPdfEngine.Html.DefaultFontProvider(registerSystemFonts: false).AddFont(khmerFont));
        var b = Html("<p style='font-family: Battambang'>អគារ​ ជីអាយអេ​ថៅអឺរ</p>", props);
        var t = Text(b);
        Assert(!t.Contains('​') && t.Contains("ថៅអឺរ"), t);
        using var d = new PdfDocument(new PdfReader(b));
        var fonts = d.GetPage(1).GetResources().GetPdfObject().GetAsDictionary(PdfName.Font);
        Assert(fonts != null && fonts.Size() == 1, "U+200B pulled in a fallback font");
    });

Test("HTML pdfHTML mode: screen media, 36pt margins, no shrink, unknown tags have no box", () =>
{
    var pdfHtml = new AIAPdfEngine.Html.ConverterProperties().SetRenderingMode(AIAPdfEngine.Html.HtmlRenderingMode.PdfHtml);
    const string html = "<style>page { display:block; padding: 0 40px; width: 21cm } @media print { .scr { display:none } }</style>" +
                        "<body style='font:12px Arial'><page><p class=scr>screen</p><div style='width:900px'>wide</div></page></body>";
    using (var d = new PdfDocument(new PdfReader(Html(html, pdfHtml))))
    {
        Assert(d.GetPage(1).GetPageSize().GetWidth() == 595, "page must not be enlarged (no shrink-to-fit)");
        var st = new LocationTextExtractionStrategy();
        var text = PdfTextExtractor.GetTextFromPage(d.GetPage(1), st);
        Assert(text.Contains("screen"), "@media print must not apply (pdfHTML uses screen media)");
        // 36pt page margin; pdfHTML's default.css gives body no margin; <page> (unknown to pdfHTML) adds no padding
        Assert(Math.Abs(st.GetChunks()[0].X - 36) < 0.01, $"x {st.GetChunks()[0].X}");
    }
    // Chrome mode: print media hides .scr, the page is shrunk to fit the 21cm + 80px wide <page>
    var chrome = Text(Html(html));
    Assert(!chrome.Contains("screen") && chrome.Contains("wide"), chrome);
});

if (khmerFont != null)
    Test("HTML pdfHTML mode: line boxes count the fallback fonts actually used (iText LineHeightHelper)", () =>
    {
        float PitchPt(AIAPdfEngine.Html.HtmlRenderingMode mode)
        {
            var props = new AIAPdfEngine.Html.ConverterProperties().SetRenderingMode(mode)
                .SetFontProvider(new AIAPdfEngine.Html.DefaultFontProvider(registerSystemFonts: false).AddFont(khmerFont));
            return Pitch(LineYs(Html("<div style='font: 11px Helvetica, Battambang; line-height: 15px'>ក្រុមហ៊ុន<br>ធានារ៉ាប់រង<br>ក្រុមហ៊ុន</div>", props)));
        }
        // Chrome: an inline box with a fixed line-height is that tall whatever the fallback font (15px = 11.25pt);
        // pdfHTML: Battambang's taller ascent + descent (half-leading split evenly) grows the line box
        float chrome = PitchPt(AIAPdfEngine.Html.HtmlRenderingMode.Chrome), itext = PitchPt(AIAPdfEngine.Html.HtmlRenderingMode.PdfHtml);
        Assert(Math.Abs(chrome - 11.25f) < 0.01, $"chrome {chrome}");
        Assert(Math.Abs(itext - 11.47f) < 0.02, $"pdfHTML {itext}"); // real pdfHTML 5.0.2: 11.47pt
    });

// Positions below were measured on the same HTML rendered by iText pdfHTML 5.0.2 (baselines, PDF coordinates).
(float X, float Y) TextAt(byte[] pdf, string text)
{
    using var d = new PdfDocument(new PdfReader(pdf));
    var st = new LocationTextExtractionStrategy();
    PdfTextExtractor.GetTextFromPage(d.GetPage(1), st);
    var c = st.GetChunks().FirstOrDefault(k => k.Text.Trim() == text) ?? st.GetChunks().First(k => k.Text.Trim().StartsWith(text));
    return (c.X, c.Y);
}
void Near((float X, float Y) got, float x, float y, string what) =>
    Assert(Math.Abs(got.X - x) < 0.05 && Math.Abs(got.Y - y) < 0.05, $"{what}: ({got.X}, {got.Y}) expected ({x}, {y})");
AIAPdfEngine.Html.ConverterProperties PdfHtmlProps() => new AIAPdfEngine.Html.ConverterProperties().SetRenderingMode(AIAPdfEngine.Html.HtmlRenderingMode.PdfHtml)
    .SetFontProvider(new AIAPdfEngine.Html.DefaultFontProvider(registerSystemFonts: false));

(float X, float Y)? ChunkAt(byte[] pdf, string text, int page)
{
    using var d = new PdfDocument(new PdfReader(pdf));
    if (page > d.GetNumberOfPages()) return null;
    var st = new LocationTextExtractionStrategy();
    PdfTextExtractor.GetTextFromPage(d.GetPage(page), st);
    var c = st.GetChunks().FirstOrDefault(k => k.Text.Trim() == text);
    return c == null ? null : (c.X, c.Y);
}
void On(byte[] pdf, string text, int page, float x, float y)
{
    var at = ChunkAt(pdf, text, page);
    Assert(at != null, $"'{text}' not on page {page}");
    Near(at!.Value, x, y, $"'{text}' p{page}");
}

Test("HTML pdfHTML: @page :first margins, empty blocks collapse through, inset hr (pdfHTML 5.0.2 output)", () =>
{
    var b = Html("<html><head><style>@page:first{margin:20px 30px} @page{margin:60px 40px} body{margin:0;font:10px Helvetica}</style></head>" +
                 "<body><p style='margin:0'>FIRSTPAGE</p><div style='height:1200px'></div><p style='margin:0'>SECONDPAGE</p></body></html>", PdfHtmlProps());
    On(b, "FIRSTPAGE", 1, 22.5f, 820.39f);
    On(b, "SECONDPAGE", 2, 30, 693.76f);
    var e = Html("<html><head><style>body{margin:0;font:10px Helvetica} p{margin:10px 0}</style></head><body><p>ONE</p><p></p><div><p></p></div>" +
                 "<p style='margin-top:25px'>TWO</p><hr><p>THREE</p></body></html>", PdfHtmlProps());
    On(e, "ONE", 1, 36, 791.89f);
    On(e, "TWO", 1, 36, 764.51f);
    On(e, "THREE", 1, 36, 739.39f);
    // hr: default.css border-style inset, no colour = Border3D gray (212,208,200) and its darker shade
    using var d = new PdfDocument(new PdfReader(e));
    var content = System.Text.Encoding.ASCII.GetString(d.GetPage(1).GetContentBytes());
    Assert(content.Contains("0.8314 0.8157 0.7843 RG") && content.Contains("0.5014 0.4919 0.473 RG"), "hr gray: " + content);
});

Test("HTML pdfHTML: split boxes repeat padding/border/margin, fixed heights continue, lines may overhang by their leading (pdfHTML 5.0.2 output)", () =>
{
    string lines = string.Concat(Enumerable.Range(1, 69).Select(i => $"<p style='margin:0'>Line {i}</p>"));
    var b = Html("<html><head><style>body{margin:0;font:10px Helvetica}</style></head><body><div style='height:700px'>TALL</div>" +
                 $"<div style='padding:20px 0;margin:15px 0;border:2px solid black'>{lines}</div><p style='margin:0'>AFTERBOX</p></body></html>", PdfHtmlProps());
    On(b, "Line 22", 1, 37.5f, 65.51f);   // fits: only its text has to be above the reserved bottom padding/border/margin
    On(b, "Line 23", 2, 37.5f, 771.64f);  // the continuation starts with the box's top margin, border and padding again
    On(b, "AFTERBOX", 2, 36, 338.51f);
    var f = Html("<html><head><style>body{margin:0;font:10px Helvetica}</style></head><body><div style='height:1000px'>top</div>" +
                 "<div style='height:400px'>FIXED</div><p style='margin:0'>BELOW</p></body></html>", PdfHtmlProps());
    On(f, "BELOW", 2, 36, 519.39f);       // the rest of the 400px box continues on page 2
    string many = string.Concat(Enumerable.Range(1, 129).Select(i => $"<p style='margin:0'>{i}</p>"));
    var m = Html($"<html><head><style>@page{{margin:36pt 36pt 40px 36pt}} body{{margin:0;font:10px Helvetica}}</style></head><body>{many}</body></html>", PdfHtmlProps());
    On(m, "90", 1, 36, 31.76f);
});

Test("HTML pdfHTML: images keep their CSS size and overflow, header rows stay with the first body row, row spans split (pdfHTML 5.0.2 output)", () =>
{
    const string png = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==";
    var i = Html($"<html><head><style>body{{margin:0;font:10px Helvetica}} div{{width:100px}}</style></head><body><div><img src='{png}' style='width:250px;height:40px;margin:-30px'>IMGAFTER</div></body></html>", PdfHtmlProps());
    On(i, "IMGAFTER", 1, 36, 790.76f);
    using (var d = new PdfDocument(new PdfReader(i)))
        Assert(System.Text.Encoding.ASCII.GetString(d.GetPage(1).GetContentBytes()).Contains("187.5 0 0 30 13.5"), "image not scaled down, pulled left by its margin");
    string rows = string.Concat(Enumerable.Range(1, 4).Select(k => $"<tr><td>R{k}</td></tr>"));
    var h = Html("<html><head><style>body{margin:0;font:10px Helvetica} td{padding:4px;border:1px solid black}</style></head><body><div style='height:1000px'>top</div>" +
                 $"<table><thead><tr><td>H1</td></tr><tr><td>H2</td></tr></thead><tbody>{rows}</tbody></table></body></html>", PdfHtmlProps());
    On(h, "H1", 2, 41.25f, 794.14f);
    On(h, "R1", 2, 41.25f, 758.89f);
    string span = string.Concat(Enumerable.Range(0, 6).Select(k => $"<tr>{(k == 0 ? "<td rowspan=6>SPAN</td>" : "")}<td>Y{k}</td></tr>"));
    var r = Html("<html><head><style>body{margin:0;font:10px Helvetica} table{border-collapse:collapse} td{border:1px solid black;padding:3px}</style></head><body>" +
                 $"<div style='height:960px'>top</div><table><tr><td>A</td><td>B</td></tr>{span}</table></body></html>", PdfHtmlProps());
    On(r, "Y1", 1, 64.68f, 48.64f);
    On(r, "SPAN", 1, 39, 55.58f);        // centred in the cell's part on page 1
    On(r, "Y2", 2, 64.68f, 796.39f);
    var c = Html("<html><head><style>body{margin:0;font:10px Helvetica} td{width:120px;text-align:center;border:1px solid black}</style></head><body>" +
                 "<table><tr><td>Alpha <br> Bravo</td></tr></table><div style='width:200px;text-align:right'>Xray <br>Yankee</div></body></html>", PdfHtmlProps());
    On(c, "Alpha", 1, 73.37f, 796.39f);  // the space before <br> counts for the alignment
    On(c, "Xray", 1, 168.49f, 776.14f);
});

Test("Parser: IGraphicsListener reports painted paths and images; PdfPage.CopyAsFormXObject places a page on another", () =>
{
    // source: a stroked line, a filled rectangle and an image
    var ms = new MemoryStream();
    using (var pdf = new PdfDocument(new PdfWriter(ms)))
    {
        var page = pdf.AddNewPage(PageSize.A4);
        var pc = new PdfCanvas(page);
        pc.SetLineWidth(2).MoveTo(100, 700).LineTo(300, 700).Stroke();
        pc.Rectangle(50, 500, 120, 1).Fill();
        const string png = "iVBORw0KGgoAAAANSUhEUgAAAAQAAAACCAIAAADwyuo0AAAAEElEQVR4nGO4LOgKRwzIHAB9MglJddVWngAAAABJRU5ErkJggg==";
        pc.AddImageWithTransformationMatrix(AIAPdfEngine.IO.Image.ImageDataFactory.Create(Convert.FromBase64String(png)), 80, 0, 0, 40, 200, 300);
        new PdfCanvas(page).BeginText().SetFontAndSize(PdfFontFactory.CreateFont(StandardFonts.HELVETICA), 12).MoveText(72, 760).ShowText("SOURCE").EndText();
    }
    var src = ms.ToArray();
    using (var d = new PdfDocument(new PdfReader(src)))
    {
        var g = new GraphicsCollector();
        new PdfCanvasProcessor(g).ProcessPageContent(d.GetPage(1));
        Assert(g.Paths.Any(p => p.Stroke && Math.Abs(p.Bounds.GetY() - 700) < 0.01 && Math.Abs(p.Bounds.GetWidth() - 200) < 0.01 && Math.Abs(p.LineWidth - 2) < 0.01), "stroked line");
        Assert(g.Paths.Any(p => p.Fill && Math.Abs(p.Bounds.GetX() - 50) < 0.01 && Math.Abs(p.Bounds.GetWidth() - 120) < 0.01), "filled rectangle");
        Assert(g.Images.Count == 1 && Math.Abs(g.Images[0].Bounds.GetX() - 200) < 0.01 && Math.Abs(g.Images[0].Bounds.GetHeight() - 40) < 0.01 && g.Images[0].PixelWidth == 4, "image");
    }
    // copy the page as a form XObject, scaled by 1/2 at (10, 20): text and graphics move with it
    var outMs = new MemoryStream();
    using (var srcDoc = new PdfDocument(new PdfReader(src)))
    using (var dst = new PdfDocument(new PdfWriter(outMs)))
    {
        var form = srcDoc.GetPage(1).CopyAsFormXObject(dst);
        new PdfCanvas(dst.AddNewPage(PageSize.A4)).AddXObjectWithTransformationMatrix(form, 0.5f, 0, 0, 0.5f, 10, 20);
    }
    using (var d = new PdfDocument(new PdfReader(outMs.ToArray())))
    {
        var at = TextAt(outMs.ToArray(), "SOURCE");
        Near(at, 10 + 72 * 0.5f, 20 + 760 * 0.5f, "copied page text");
        var g = new GraphicsCollector();
        new PdfCanvasProcessor(g).ProcessPageContent(d.GetPage(1));
        Assert(g.Paths.Any(p => p.Stroke && Math.Abs(p.Bounds.GetY() - (20 + 350)) < 0.01 && Math.Abs(p.LineWidth - 1) < 0.01), "copied line scaled");
        Assert(g.Images.Count == 1 && Math.Abs(g.Images[0].Bounds.GetX() - 110) < 0.01, "copied image");
    }
});

Test("HTML pdfHTML: underline / line-through / overline at -1/10, +1/4, +9/10 of the font size, 0.75pt (pdfHTML 5.0.2 output)", () =>
{
    var b = Html("<html><body style='margin:0'><p style='font:10px Helvetica;text-decoration:underline'>Aunder10</p><p style='font:20px Helvetica;text-decoration:underline'>U</p>" +
                 "<p style='font:40px Helvetica;text-decoration:underline'>U</p>" +
                 "<p style='font:40px Helvetica;text-decoration:line-through'>T</p><p style='font:40px Helvetica;text-decoration:overline'>O</p></body></html>", PdfHtmlProps());
    using var d = new PdfDocument(new PdfReader(b));
    var content = System.Text.Encoding.ASCII.GetString(d.GetPage(1).GetContentBytes());
    float h = d.GetPage(1).GetPageSize().GetHeight();
    // baselines 50.11 / 80.35 / 140.82 / 205.32 / 269.82 from the top; lines (pdfHTML 5.0.2):
    var ys = System.Text.RegularExpressions.Regex.Matches(content, @"[\d.]+ ([\d.]+) m\b").Cast<System.Text.RegularExpressions.Match>()
        .Select(m => float.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)).ToList();
    foreach (var y in new[] { 50.86f, 81.85f, 143.82f, 197.82f, 242.82f })
        Assert(ys.Any(v => Math.Abs(h - v - y) < 0.02f), $"decoration line at {y} missing: " + string.Join(",", ys));
});

Test("HTML: bold text in a font without a bold face – also a fallback font (Khmer next to bold Latin) – is emboldened like Chrome in both modes (embedded emboldened outlines drawn as plain text: no stroke, no clip), advances unchanged, text extracted once", () =>
{
    var khmer = FindUp(Path.Combine("samples", "AIAPdfEngine.Demo", "assets", "fonts", "KhmerOSmuollight.ttf"));
    const string latin = "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf", latinBold = "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf";
    if (khmer == null || !File.Exists(latin) || !File.Exists(latinBold)) { Console.WriteLine("        (skipped: fonts not found)"); return; }
    foreach (var chrome in new[] { false, true })
    {
        // Chrome 158 draws such text emboldened (fake bold) without changing glyph advances, in fallback fonts too
        (int stroked, float barX) Render(string style)
        {
            var fp = new AIAPdfEngine.Html.FontProvider();
            fp.AddFont(latin); fp.AddFont(latinBold); fp.AddFont(khmer);
            var props = new AIAPdfEngine.Html.ConverterProperties().SetFontProvider(fp);
            if (chrome) props.SetRenderingMode(AIAPdfEngine.Html.HtmlRenderingMode.Chrome);
            var ms = new MemoryStream();
            AIAPdfEngine.Html.HtmlConverter.ConvertToPdf("<!DOCTYPE html><body style=\"margin:0\"><p style=\"font-family:'DejaVu Sans';" + style + "\">AIA \u1780\u17B6\u179A\u1796\u17B6\u179A<span style=\"font-weight:normal\">|</span></p></body>", ms, props);
            using var d = new PdfDocument(new PdfReader(ms.ToArray()));
            var ops = System.Text.Encoding.Latin1.GetString(d.GetPage(1).GetContentBytes());
            // fake bold = an embedded copy of the font with emboldened outlines, drawn as ordinary text (Tr 0): never a
            // stroke (viewers widen thin strokes) nor a clip (pdfium fills text clips without text anti-aliasing)
            Assert(!System.Text.RegularExpressions.Regex.IsMatch(ops, @"\b[1-7] Tr"), "plain filled text only");
            Assert(PdfTextExtractor.GetTextFromPage(d.GetPage(1)).Replace("\n", "").Contains("AIA \u1780\u17B6\u179A\u1796\u17B6\u179A|"), "text extracted once");
            var fonts = d.GetPage(1).GetResources().GetPdfObject().GetAsDictionary(PdfName.Font)!;
            int synthetic = fonts.KeySet().Count(k => (fonts.GetAsDictionary(k)?.GetAsName(new PdfName("BaseFont"))?.GetValue() ?? "").EndsWith("-SyntheticBold"));
            if (synthetic > 0)
            {
                // the emboldened program keeps glyph ids/advances and grows the outlines; it carries no hinting
                var bold = fonts.KeySet().Select(k => fonts.GetAsDictionary(k)!).First(f => f.GetAsName(new PdfName("BaseFont"))!.GetValue().EndsWith("-SyntheticBold"));
                var desc = bold.GetAsArray(new PdfName("DescendantFonts"))!.GetAsDictionary(0)!.GetAsDictionary(new PdfName("FontDescriptor"))!;
                var prog = desc.GetAsStream(new PdfName("FontFile2"))!.GetBytes();
                var ttf = new TrueTypeFont(prog);
                Assert(!ttf.HasTable("fpgm") && !ttf.HasTable("prep"), "emboldened font is unhinted");
            }
            return (synthetic, 0);
        }
        string mode = chrome ? "chrome" : "pdfHTML";
        Assert(Render("font-weight:bold").stroked == 1, $"{mode}: only the Khmer part (font without bold) is emboldened");
        Assert(Render("font-weight:normal").stroked == 0, $"{mode}: normal weight");
        Assert(Render("font-weight:bold;font-synthesis:none").stroked == 0, $"{mode}: font-synthesis: none");
        Assert(Render("font-weight:bold;font-synthesis-weight:none").stroked == 0, $"{mode}: font-synthesis-weight: none");
        Assert(Render("font-weight:bold;font-synthesis:style").stroked == 0, $"{mode}: font-synthesis without weight");
        Assert(WordAt(HtmlWith(mode, "font-weight:bold"), "|").x == WordAt(HtmlWith(mode, "font-weight:bold;font-synthesis:none"), "|").x, $"{mode}: advances unchanged");
    }
    byte[] HtmlWith(string mode, string style)
    {
        var fp = new AIAPdfEngine.Html.FontProvider();
        fp.AddFont(latin); fp.AddFont(latinBold); fp.AddFont(khmer!);
        var props = new AIAPdfEngine.Html.ConverterProperties().SetFontProvider(fp);
        if (mode == "chrome") props.SetRenderingMode(AIAPdfEngine.Html.HtmlRenderingMode.Chrome);
        var ms = new MemoryStream();
        AIAPdfEngine.Html.HtmlConverter.ConvertToPdf("<!DOCTYPE html><body style=\"margin:0\"><p style=\"font-family:'DejaVu Sans';" + style + "\">AIA \u1780\u17B6\u179A\u1796\u17B6\u179A <span style=\"font-weight:normal\">|</span></p></body>", ms, props);
        return ms.ToArray();
    }
});

Test("HTML: no-break spaces made from white-space:nowrap spaces draw the space glyph (both modes); a real &nbsp; too in Chrome mode (Blink)", () =>
{
    var font = FindUp(Path.Combine("samples", "AIAPdfEngine.Demo", "assets", "fonts", "Battambang-Regular.ttf"));
    if (font == null) { Console.WriteLine("        (skipped: font not found)"); return; }
    var ttf = new TrueTypeFont(File.ReadAllBytes(font));
    int space = ttf.GetGlyph(' '), nbsp = ttf.GetGlyph(0xA0);
    Assert(space != nbsp, "test font maps U+00A0 to its own glyph");
    string Hex(int gid) => gid.ToString("x4");
    string Ops(string body, bool chrome)
    {
        var fp = new AIAPdfEngine.Html.FontProvider(); fp.AddFont(font);
        var props = new AIAPdfEngine.Html.ConverterProperties().SetFontProvider(fp);
        if (chrome) props.SetRenderingMode(AIAPdfEngine.Html.HtmlRenderingMode.Chrome);
        var ms = new MemoryStream();
        AIAPdfEngine.Html.HtmlConverter.ConvertToPdf("<!DOCTYPE html><body style=\"font-family:Battambang\">" + body + "</body>", ms, props);
        using var d = new PdfDocument(new PdfReader(ms.ToArray()));
        Assert(PdfTextExtractor.GetTextFromPage(d.GetPage(1)).Contains("ab"[0]), "text extractable");
        return System.Text.Encoding.Latin1.GetString(d.GetPage(1).GetContentBytes()).ToLowerInvariant();
    }
    foreach (var chrome in new[] { false, true })
    {
        var ops = Ops("<p style=\"white-space:nowrap\">a b c</p>", chrome);
        Assert(ops.Contains(Hex(space)) && !ops.Contains(Hex(nbsp)), $"{(chrome ? "chrome" : "pdfHTML")}: nowrap spaces use the space glyph");
    }
    Assert(Ops("<p>a&nbsp;b</p>", true).Contains(Hex(space)), "chrome: &nbsp; drawn with the space glyph (Blink)");
    Assert(Ops("<p>a&nbsp;b</p>", false).Contains(Hex(nbsp)), "pdfHTML: &nbsp; drawn with the font's U+00A0 glyph (iText)");
});

Test("HTML: pages take the PdfDocument's default page size (pdfDoc.SetDefaultPageSize(A4.Rotate()) = landscape, like pdfHTML); CSS @page size wins", () =>
{
    float[] Size(string html, bool chrome)
    {
        var ms = new MemoryStream();
        var writer = new PdfWriter(ms);
        writer.SetCloseStream(false);
        using (var pdfDoc = new PdfDocument(writer))
        {
            pdfDoc.SetDefaultPageSize(PageSize.A4.Rotate());
            var props = new AIAPdfEngine.Html.ConverterProperties();
            if (chrome) props.SetRenderingMode(AIAPdfEngine.Html.HtmlRenderingMode.Chrome);
            using (var document = AIAPdfEngine.Html.HtmlConverter.ConvertToDocument(html, pdfDoc, props)) { }
        }
        using var d = new PdfDocument(new PdfReader(ms.ToArray()));
        var r = d.GetPage(1).GetPageSize();
        return new[] { r.GetWidth(), r.GetHeight() };
    }
    foreach (var chrome in new[] { false, true })
    {
        var s = Size("<!DOCTYPE html><body><p>landscape</p></body>", chrome);
        Assert(Math.Abs(s[0] - 842) < 1 && Math.Abs(s[1] - 595) < 1, $"landscape {s[0]}x{s[1]}");
    }
    var p = Size("<!DOCTYPE html><head><style>@page{size:A4 portrait}</style></head><body><p>x</p></body>", false);
    Assert(Math.Abs(p[0] - 595) < 1 && Math.Abs(p[1] - 842) < 1, $"@page size wins: {p[0]}x{p[1]}");
});

Test("Built-in fonts: Khmer without any font setup is drawn with the embedded Hanuman (HTML both modes, Layout API), never '?' or boxes", () =>
{
    const string kh = "សួស្តីពិភពលោក";
    List<string> Fonts(byte[] pdf)
    {
        using var d = new PdfDocument(new PdfReader(pdf));
        var fonts = d.GetPage(1).GetPdfObject().GetAsDictionary(PdfName.Resources)!.GetAsDictionary(PdfName.Font)!;
        return fonts.KeySet().Select(k => fonts.GetAsDictionary(k)!.GetAsName(new PdfName("BaseFont"))!.GetValue()).ToList();
    }
    foreach (var props in new[] { new AIAPdfEngine.Html.ConverterProperties(), new AIAPdfEngine.Html.ConverterProperties().SetRenderingMode(AIAPdfEngine.Html.HtmlRenderingMode.Chrome),
                                  // a provider without any Khmer font (production-style empty provider + standard fonts)
                                  new AIAPdfEngine.Html.ConverterProperties().SetFontProvider(new AIAPdfEngine.Html.FontProvider().AddStandardPdfFonts()) })
    {
        var ms = new MemoryStream();
        AIAPdfEngine.Html.HtmlConverter.ConvertToPdf("<!DOCTYPE html><body><p>Hello " + kh + "</p><p><b>" + kh + "</b></p></body>", ms, props);
        var pdf = ms.ToArray();
        var t = Text(pdf);
        Assert(t.Split('\n').SequenceEqual(new[] { "Hello " + kh, kh }), "Khmer text extractable: " + t);
        var f = Fonts(pdf);
        Assert(f.Any(n => n.EndsWith("+Hanuman")), "regular Khmer uses the built-in Hanuman: " + string.Join(",", f));
        Assert(f.Any(n => n.EndsWith("+Hanuman-Bold")), "bold Khmer uses the built-in Hanuman Bold: " + string.Join(",", f));
        Assert(f.Any(n => n.Contains("Times")), "Latin text keeps the default Times: " + string.Join(",", f));
    }
    // Layout API with the default Helvetica
    var lm = new MemoryStream();
    using (var pdfDoc = new PdfDocument(new PdfWriter(lm)))
    using (var doc = new Document(pdfDoc))
        doc.Add(new Paragraph("Hello " + kh));
    var lf = Fonts(lm.ToArray());
    Assert(Text(lm.ToArray()).Contains("Hello " + kh), "layout: Khmer text extractable");
    Assert(lf.Any(n => n.Contains("Helvetica")) && lf.Any(n => n.Contains("Hanuman")), "layout: Helvetica + built-in Hanuman: " + string.Join(",", lf));
});

Test("Built-in fonts: private fonts compiled into the DLL are registered without setup and the first regular one becomes the default family", () =>
{
    var dir = FindUpDir(Path.Combine("samples", "AIAPdfEngine.Demo", "assets", "fonts"));
    if (dir == null) { Console.WriteLine("        (skipped: sample fonts not found)"); return; }
    BuiltInFonts.TestPrivateFonts = new List<(string, byte[])> { ("Battambang-Bold.ttf", File.ReadAllBytes(Path.Combine(dir, "Battambang-Bold.ttf"))),
                                                                ("Battambang-Regular.ttf", File.ReadAllBytes(Path.Combine(dir, "Battambang-Regular.ttf"))) };
    BuiltInFonts.PrivateFontsEnabled = true;
    try
    {
        var ms = new MemoryStream();
        AIAPdfEngine.Html.HtmlConverter.ConvertToPdf("<!DOCTYPE html><body><p>Plain</p><p><b>Bold</b></p></body>", ms);
        using var d = new PdfDocument(new PdfReader(ms.ToArray()));
        var fonts = d.GetPage(1).GetPdfObject().GetAsDictionary(PdfName.Resources)!.GetAsDictionary(PdfName.Font)!;
        var names = fonts.KeySet().Select(k => fonts.GetAsDictionary(k)!.GetAsName(new PdfName("BaseFont"))!.GetValue()).ToList();
        Assert(names.Any(n => n.EndsWith("Battambang-Regular")) && names.Any(n => n.EndsWith("Battambang-Bold")) && !names.Any(n => n.Contains("Times")),
            "default family = the private regular font, bold face used for <b>: " + string.Join(",", names));
        // an explicit provider is never changed by the private fonts (production: new FontProvider() + AddDirectory)
        var ms2 = new MemoryStream();
        AIAPdfEngine.Html.HtmlConverter.ConvertToPdf("<!DOCTYPE html><body><p>Plain</p></body>", ms2,
            new AIAPdfEngine.Html.ConverterProperties().SetFontProvider(new AIAPdfEngine.Html.DefaultFontProvider()));
        Assert(Text(ms2.ToArray()) == "Plain" && !System.Text.Encoding.Latin1.GetString(ms2.ToArray()).Contains("Battambang"), "explicit provider unchanged");
    }
    finally { BuiltInFonts.PrivateFontsEnabled = false; BuiltInFonts.TestPrivateFonts = null; }
});

Test("HTML pdfHTML: fonts – unknown family uses the registered fonts (FontSelector), weight picks the face, italic = style bits", () =>
{
    var dir = FindUpDir(Path.Combine("samples", "AIAPdfEngine.Demo", "assets", "fonts"));
    if (dir == null) { Console.WriteLine("        (skipped: sample fonts not found)"); return; }
    string FontOf(byte[] pdf, string word)
    {
        using var d = new PdfDocument(new PdfReader(pdf));
        var content = System.Text.Encoding.ASCII.GetString(d.GetPage(1).GetContentBytes());
        var fonts = d.GetPage(1).GetPdfObject().GetAsDictionary(PdfName.Resources)!.GetAsDictionary(PdfName.Font)!;
        var names = fonts.KeySet().Select(k => fonts.GetAsDictionary(k)!.GetAsName(new PdfName("BaseFont"))!.GetValue()).ToList();
        return string.Join(",", names);
    }
    // like iText's new FontProvider() + AddDirectory: no standard fonts, so no Times
    var fp = new AIAPdfEngine.Html.FontProvider();
    fp.AddDirectory(dir);
    var props = new AIAPdfEngine.Html.ConverterProperties().SetFontProvider(fp);
    var b = Html("<p style=\"font-family:'No Such Font';font-weight:bold\">UNKNOWNBOLD</p>", props);
    var used = FontOf(b, "UNKNOWNBOLD");
    Assert(used.Contains("Battambang-Bold") && !used.Contains("Times"), used);
    // Khmer OS Muol Light has an italic angle but is a regular face (OS/2 / head style bits): not chosen for italic
    var it = Html("<p style=\"font-family:'No Such Font';font-style:italic\">ITALIC</p>", new AIAPdfEngine.Html.ConverterProperties().SetFontProvider(fp));
    used = FontOf(it, "ITALIC");
    Assert(!used.Contains("Muol"), used);
    // an @font-face family hides provider fonts of the same name (CSS Fonts 4; pdfHTML picked the @font-face font too)
    var hanuman = Convert.ToBase64String(File.ReadAllBytes(Path.Combine(dir, "Hanuman.ttf")));
    var ff = Html("<html><head><style>@font-face{font-family:'Battambang';src:url(data:font/ttf;base64," + hanuman + ");font-weight:700}</style></head>" +
                  "<body><p style=\"font-family:Battambang;font-weight:bold\">FACE</p></body></html>", new AIAPdfEngine.Html.ConverterProperties().SetFontProvider(fp));
    used = FontOf(ff, "FACE");
    Assert(used.Contains("Hanuman") && !used.Contains("Battambang"), used);
    // the @font-face font belongs to that document only: the shared provider still gives Battambang to the next one
    used = FontOf(Html("<p style=\"font-family:Battambang;font-weight:bold\">NEXT</p>", new AIAPdfEngine.Html.ConverterProperties().SetFontProvider(fp)), "NEXT");
    Assert(used.Contains("Battambang-Bold") && !used.Contains("Hanuman"), used);
    // weights 800/900 pick ExtraBold/Black and the legacy family name ("Inter Black") finds its face (when Inter is installed)
    var inter = "/usr/share/fonts/opentype/inter";
    if (Directory.Exists(inter) && File.Exists(Path.Combine(inter, "Inter-Black.otf")))
    {
        var ip = new AIAPdfEngine.Html.FontProvider();
        foreach (var n in new[] { "Inter-Regular.otf", "Inter-Bold.otf", "Inter-ExtraBold.otf", "Inter-Black.otf" }) ip.AddFont(Path.Combine(inter, n));
        foreach (var (css, face) in new[] { ("font-family:Inter;font-weight:900", "Inter-Black"), ("font-family:Inter;font-weight:800", "Inter-ExtraBold"),
                                             ("font-family:Inter;font-weight:600", "Inter-Bold"), ("font-family:'Inter Black'", "Inter-Black") })
        {
            used = FontOf(Html($"<p style=\"{css}\">W</p>", new AIAPdfEngine.Html.ConverterProperties().SetFontProvider(ip)), "W");
            Assert(used.Contains(face) && !used.Replace(face, "").Contains("Inter-B"), $"{css}: {used}");
        }
    }
});

Test("HTML: position:relative offsets, transform, overflow clip and fixed height (pdfHTML 5.0.2 output)", () =>
{
    var b = Html("<body style='font:12px Helvetica'><p>A1</p><div style='position:relative;left:30px;top:20px'>REL</div>" +
                 "<div style='transform:translate(40px,10px)'>TRX</div><div style='height:20px;overflow:hidden'>L1<br>L2<br>L3</div>" +
                 "<div style='height:15px'>H1<br>H2</div><p>END</p><div style='box-shadow:2px 2px 4px #000;opacity:.5'>SH</div></body>", PdfHtmlProps());
    Near(TextAt(b, "REL"), 58.5f, 754.72f, "relative offset");
    Near(TextAt(b, "TRX"), 66, 751.87f, "translate");
    Near(TextAt(b, "END"), 36, 713.77f, "after the fixed-height boxes (content overflows them)");
    using var d = new PdfDocument(new PdfReader(b));
    var content = System.Text.Encoding.ASCII.GetString(d.GetPage(1).GetContentBytes());
    Assert(System.Text.RegularExpressions.Regex.IsMatch(content, @"re\s+W\s+n"), "overflow:hidden clip");
    Assert(content.Contains(" f*") || content.Contains("gs"), "shadow / opacity drawn");
});

Test("HTML: position:absolute/fixed with offsets (pdfHTML 5.0.2 and Chrome output), z-index layers", () =>
{
    const string html = "<!DOCTYPE html><html><body style='font:12px Helvetica'><p>Flow 1</p>" +
        "<div style='position:relative;border:1px solid;height:100px;padding:10px;margin-left:50px;width:300px'><p>In container</p>" +
        "<div style='position:absolute;top:20px;left:30px'>ABSTL</div><div style='position:absolute;bottom:5px;right:10px'>ABSBR</div>" +
        "<div style='position:absolute;top:40px;left:10px;right:10px;background:#ddd'>ABSLR</div><div style='position:absolute;left:150px'>ABSSTATIC</div></div>" +
        "<div style='position:absolute;top:300px;left:200px;width:100px'>PAGEABS</div><div style='position:fixed;bottom:20px;right:20px'>FIXEDBOX</div>" +
        "<p>Flow 2</p><div style='page-break-before:always'>Page two</div></body></html>";
    var p = Html(html, PdfHtmlProps());
    Near(TextAt(p, "ABSTL"), 96.75f, 753.97f, "pdfHTML top/left");
    Near(TextAt(p, "ABSBR"), 89.25f, 693.07f, "pdfHTML bottom/right");
    Near(TextAt(p, "ABSLR"), 81.75f, 738.97f, "pdfHTML left+right");
    Near(TextAt(p, "ABSSTATIC"), 186.75f, 768.97f, "pdfHTML static top");
    Near(TextAt(p, "PAGEABS"), 186, 573.07f, "pdfHTML page-level");
    Near(TextAt(p, "FIXEDBOX"), 36, 678.22f, "pdfHTML: fixed is not supported (static)");
    var c = Html(html);
    bool Close((float X, float Y) a, float x, float y) => Math.Abs(a.X - x) < 1 && Math.Abs(a.Y - y) < 1;
    Assert(Close(TextAt(c, "ABSTL"), 94.5f, 761.67f) && Close(TextAt(c, "ABSBR"), 273.98f, 700.92f) && Close(TextAt(c, "ABSSTATIC"), 184.5f, 740.67f)
        && Close(TextAt(c, "PAGEABS"), 177.75f, 580.92f) && Close(TextAt(c, "FIXEDBOX"), 506.48f, 46.17f), "Chrome positions");
    using var d = new PdfDocument(new PdfReader(c));
    var st = new LocationTextExtractionStrategy();
    PdfTextExtractor.GetTextFromPage(d.GetPage(2), st);
    Assert(st.GetChunks().Any(k => k.Text.Contains("FIXEDBOX")), "fixed box repeated on page 2");
});

Test("HTML: float left/right with text wrapping and clear (pdfHTML 5.0.2 output)", () =>
{
    var b = Html("<!DOCTYPE html><html><head><style>body{font:13px/1.4 Arial,Helvetica,sans-serif}.w{width:560px}" +
        ".l{float:left;width:120px;height:80px;background:#9cf;margin:0 10px 6px 0}.r{float:right;width:100px;height:120px;background:#fc9;margin:0 0 6px 10px}" +
        "</style></head><body><div class=w><h3>Floats</h3><div class=l>LEFT</div><div class=r>RIGHT</div>" +
        "<p>Lorem ipsum dolor sit amet, consectetur adipiscing elit. Sed do eiusmod tempor incididunt ut labore et dolore magna aliqua. Ut enim ad minim veniam, quis nostrud exercitation ullamco laboris nisi ut aliquip ex ea commodo consequat.</p>" +
        "<p>Duis aute irure dolor in reprehenderit in voluptate velit esse cillum dolore eu fugiat nulla pariatur. Excepteur sint occaecat cupidatat non proident, sunt in culpa qui officia deserunt mollit anim id est laborum.</p>" +
        "<p style='clear:both'>Cleared paragraph below both floats.</p></div></body></html>", PdfHtmlProps());
    Near(TextAt(b, "LEFT"), 36, 757.4f, "left float");
    Near(TextAt(b, "RIGHT"), 381, 757.4f, "right float");
    Near(TextAt(b, "Lorem"), 133.5f, 757.4f, "first line beside the floats");
    Near(TextAt(b, "commodo"), 133.5f, 702.8f, "fifth line still beside the left float");
    Near(TextAt(b, "Duis"), 36, 679.4f, "below the left float: full width");
    Near(TextAt(b, "Cleared"), 36, 628.7f, "clear: both");
});

Test("HTML: flexbox (grow, wrap, justify, auto margins, column) and grid (fr, spans, areas, auto-fill) like Chrome", () =>
{
    var b = Html("<!DOCTYPE html><html><head><style>body{font:13px/1.4 Arial,Helvetica,sans-serif}.row{display:flex;gap:10px;margin:8px 0;background:#f4f4f4;padding:6px}.row>div{background:#cde;padding:6px;border:1px solid #89a}.g1{flex:1}.g2{flex:2}.fixed{width:120px}.wrap{flex-wrap:wrap}.wrap>div{width:150px}.between{justify-content:space-between;align-items:center}.col{display:flex;flex-direction:column;gap:6px;align-items:center;background:#eef;padding:6px;margin:8px 0}.col>div{background:#fdd;padding:4px 10px}.grid{display:grid;grid-template-columns:100px 1fr 2fr;gap:8px;margin:8px 0;background:#f4f4f4;padding:6px}.grid>div{background:#dfd;padding:6px;border:1px solid #7a7}.span2{grid-column:span 2}.tall{grid-row:span 2}.areas{display:grid;grid-template-areas:\"h h\" \"s m\" \"f f\";grid-template-columns:120px 1fr;gap:6px;margin:8px 0}.areas>div{background:#ffd;padding:6px;border:1px solid #cc8}.auto{display:grid;grid-template-columns:repeat(auto-fill,minmax(120px,1fr));gap:6px}.auto>div{background:#ddf;padding:6px}</style></head><body><div class=\"row\"><div class=\"g1\">flex 1</div><div class=\"g2\">flex 2 grows twice as much</div><div class=\"fixed\">fixed 120px</div></div><div class=\"row wrap\"><div>A</div><div>B</div><div>C</div><div>D</div><div>E</div></div><div class=\"row between\"><div>Left</div><div style=\"padding:20px\">Middle tall</div><div>Right</div></div><div class=\"row\"><div>Logo</div><div style=\"margin-left:auto\">Pushed right</div></div><div class=\"col\"><div>Centered column item</div><div>Second, longer column item</div></div><div class=\"grid\"><div>100px</div><div>1fr</div><div>2fr</div><div class=\"span2\">span 2</div><div class=\"tall\">row span 2</div><div>x</div><div>y</div></div><div class=\"areas\"><div style=\"grid-area:h\">Header</div><div style=\"grid-area:s\">Side</div><div style=\"grid-area:m\">Main content area with more text to wrap across the line maybe</div><div style=\"grid-area:f\">Footer</div></div><div class=\"auto\"><div>1</div><div>2</div><div>3</div><div>4</div><div>5</div><div>6</div><div>7</div></div></body></html>");
    bool Close(string t, float x, float y) { var p = TextAt(b, t); return Math.Abs(p.X - x) < 1 && Math.Abs(p.Y - y) < 1; }
    Assert(Close("flex 1", 43.5f, 788.67f) && Close("fixed 120px", 462, 788.67f), "flex-grow: " + TextAt(b, "fixed 120px"));
    Assert(Close("E", 43.5f, 718.17f), "flex-wrap: " + TextAt(b, "E"));
    Assert(Close("Right", 529.23f, 667.92f), "space-between + align-items center: " + TextAt(b, "Right"));
    Assert(Close("Pushed right", 497.25f, 618.42f), "margin-left: auto: " + TextAt(b, "Pushed right"));
    Assert(Close("Second, longer column item", 237.32f, 557.67f), "column + align-items center: " + TextAt(b, "Second"));
    Assert(Close("row span 2", 274.5f, 490.17f), "grid fr tracks + spans: " + TextAt(b, "row span 2"));
    Assert(Close("Main content area", 133.5f, 397.17f) && Close("Footer", 39, 368.67f), "grid-template-areas: " + TextAt(b, "Footer"));
    Assert(Close("7", 144.75f, 311.67f), "repeat(auto-fill, minmax()): " + TextAt(b, "7"));
});

Test("HTML: multi-column (columns, column-width, gap, balancing, BFC) like Chrome", () =>
{
    var b = Html("<!DOCTYPE html><html><head><style>body{font:12px/1.4 Arial,Helvetica,sans-serif}.c3{columns:3;column-gap:24px;column-rule:1px solid #999}.cw{column-width:150px;column-gap:12px;background:#f5f5f5;padding:6px}h4{margin:0 0 4px}</style></head><body><div class=\"c3\"><h4>Terms</h4><p>Lorem ipsum dolor sit amet, consectetur adipiscing elit. Sed do eiusmod tempor incididunt ut labore et dolore magna aliqua.</p><p>Ut enim ad minim veniam, quis nostrud exercitation ullamco laboris nisi ut aliquip ex ea commodo consequat.</p><p>Duis aute irure dolor in reprehenderit in voluptate velit esse cillum dolore eu fugiat nulla pariatur.</p><p>Excepteur sint occaecat cupidatat non proident, sunt in culpa qui officia deserunt mollit anim id est laborum.</p></div><p>After the columns.</p><div class=\"cw\">Inline text in width-based columns. Lorem ipsum dolor sit amet, consectetur adipiscing elit. Sed do eiusmod tempor incididunt ut labore et dolore magna aliqua. Ut enim ad minim veniam, quis nostrud exercitation ullamco laboris.</div></body></html>");
    bool Close(string t, float x, float y) { var p = TextAt(b, t); return Math.Abs(p.X - x) < 0.6f && Math.Abs(p.Y - y) < 0.6f; }
    Assert(Close("aliqua.", 33.75f, 739.92f) && Close("exercitation ullamco", 215.75f, 786.42f) && Close("fugiat nulla", 397.75f, 799.17f), "balanced 3 columns: " + TextAt(b, "fugiat nulla"));
    Assert(Close("After the columns.", 33.75f, 716.67f), "balanced height: " + TextAt(b, "After the columns."));
    Assert(Close("adipiscing elit. Sed do", 170.25f, 690.42f) && Close("ullamco laboris.", 302.25f, 664.92f), "column-width: " + TextAt(b, "ullamco laboris."));
});

Test("SVG: inline svg and <img> of an svg (shapes, gradients, clip, use/symbol, text) at Chrome's positions", () =>
{
    var b = Html("<!DOCTYPE html><html><head><style>body{font:14px Arial,Helvetica,sans-serif;color:#333}.icon path{fill:#c00}svg{border:1px solid #ccc}</style></head><body><p>Inline icon <svg class=\"icon\" width=\"24\" height=\"24\" viewBox=\"0 0 24 24\"><path d=\"M12 2 L15 9 L22 9 L16.5 13.5 L18.5 21 L12 16.5 L5.5 21 L7.5 13.5 L2 9 L9 9 Z\"/></svg> in text.</p><svg width=\"400\" height=\"200\" viewBox=\"0 0 400 200\"> <defs>  <linearGradient id=\"lg\" x1=\"0\" y1=\"0\" x2=\"1\" y2=\"0\"><stop offset=\"0\" stop-color=\"#1e90ff\"/><stop offset=\"0.5\" stop-color=\"#fff\"/><stop offset=\"1\" stop-color=\"#ff4500\"/></linearGradient>  <radialGradient id=\"rg\"><stop offset=\"0%\" stop-color=\"yellow\"/><stop offset=\"100%\" stop-color=\"green\"/></radialGradient>  <clipPath id=\"cp\"><circle cx=\"340\" cy=\"150\" r=\"40\"/></clipPath> </defs> <rect x=\"10\" y=\"10\" width=\"180\" height=\"80\" rx=\"12\" fill=\"url(#lg)\" stroke=\"#333\" stroke-width=\"2\"/> <circle cx=\"250\" cy=\"50\" r=\"40\" fill=\"url(#rg)\"/> <ellipse cx=\"350\" cy=\"50\" rx=\"40\" ry=\"25\" fill=\"none\" stroke=\"purple\" stroke-width=\"4\" stroke-dasharray=\"8 4\"/> <polyline points=\"10,190 40,120 70,170 100,110 130,180\" fill=\"none\" stroke=\"teal\" stroke-width=\"3\" stroke-linejoin=\"round\"/> <path d=\"M150 190 Q 200 100 250 190 T 350 190\" fill=\"none\" stroke=\"#f90\" stroke-width=\"3\"/> <path d=\"M160 120 a 30 20 0 1 0 60 0 a 30 20 0 1 0 -60 0\" fill=\"#9cf\" opacity=\"0.7\"/> <g transform=\"translate(300,110) rotate(15)\" opacity=\"0.5\"><rect width=\"60\" height=\"40\" fill=\"navy\"/><rect x=\"20\" y=\"10\" width=\"60\" height=\"40\" fill=\"red\"/></g> <rect x=\"290\" y=\"100\" width=\"100\" height=\"100\" fill=\"orange\" clip-path=\"url(#cp)\"/> <text x=\"100\" y=\"60\" font-size=\"20\" text-anchor=\"middle\" font-weight=\"bold\" fill=\"#000\">Gradient</text> <text x=\"250\" y=\"105\" font-size=\"12\" text-anchor=\"middle\">r<tspan fill=\"red\" dy=\"-4\">adial</tspan></text> <line x1=\"0\" y1=\"100\" x2=\"400\" y2=\"100\" stroke=\"#aaa\" stroke-linecap=\"round\"/></svg><p>After the SVG.</p><svg viewBox=\"0 0 100 20\" style=\"width:300px\"><rect width=\"100\" height=\"20\" fill=\"#eee\"/><circle cx=\"10\" cy=\"10\" r=\"8\" fill=\"currentColor\"/><text x=\"25\" y=\"14\" font-size=\"10\" font-family=\"serif\">viewBox only</text></svg></body></html>");
    bool Close(byte[] pdf, string t, float x, float y) { var p = TextAt(pdf, t); return Math.Abs(p.X - x) < 0.6f && Math.Abs(p.Y - y) < 0.6f; }
    Assert(Close(b, "Gradient", 78.66f, 725.67f), "svg text-anchor middle + bold: " + TextAt(b, "Gradient"));
    Assert(Close(b, "After the SVG.", 33.75f, 597.42f) && Close(b, "viewBox only", 90.75f, 552.42f), "svg box sizes (attributes, viewBox ratio, border): " + TextAt(b, "viewBox only"));
    var content = System.Text.Encoding.ASCII.GetString(b);
    Assert(content.Contains("/FunctionType 3") && content.Contains("/ShadingType 3"), "multi-stop linear + radial gradients");
    var c = Html("<!DOCTYPE html><html><head><style>body{font:14px Arial,Helvetica,sans-serif}</style></head><body><p>Logo: <img src=\"data:image/svg+xml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHdpZHRoPSIxMjAiIGhlaWdodD0iNDAiPjxyZWN0IHdpZHRoPSIxMjAiIGhlaWdodD0iNDAiIHJ4PSI2IiBmaWxsPSIjMmE3Ii8+PHRleHQgeD0iNjAiIHk9IjI2IiB0ZXh0LWFuY2hvcj0ibWlkZGxlIiBmb250LWZhbWlseT0iQXJpYWwiIGZvbnQtc2l6ZT0iMTYiIGZpbGw9IndoaXRlIj5JTUcgU1ZHPC90ZXh0Pjwvc3ZnPg==\"> and scaled <img src=\"data:image/svg+xml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHdpZHRoPSIxMjAiIGhlaWdodD0iNDAiPjxyZWN0IHdpZHRoPSIxMjAiIGhlaWdodD0iNDAiIHJ4PSI2IiBmaWxsPSIjMmE3Ii8+PHRleHQgeD0iNjAiIHk9IjI2IiB0ZXh0LWFuY2hvcj0ibWlkZGxlIiBmb250LWZhbWlseT0iQXJpYWwiIGZvbnQtc2l6ZT0iMTYiIGZpbGw9IndoaXRlIj5JTUcgU1ZHPC90ZXh0Pjwvc3ZnPg==\" style=\"width:60px\"></p><svg width=\"300\" height=\"120\" xmlns:xlink=\"http://www.w3.org/1999/xlink\"> <style>.lbl{font:bold 12px Arial;fill:#036} #c2{fill:tomato}</style> <defs><symbol id=\"dot\" viewBox=\"0 0 10 10\"><circle cx=\"5\" cy=\"5\" r=\"5\"/></symbol> <g id=\"pair\"><rect width=\"20\" height=\"20\" fill=\"gold\"/><rect x=\"25\" width=\"20\" height=\"20\"/></g></defs> <use xlink:href=\"#dot\" x=\"10\" y=\"10\" width=\"40\" height=\"40\" fill=\"navy\"/> <use href=\"#dot\" id=\"c2\" x=\"60\" y=\"10\" width=\"20\" height=\"20\"/> <use href=\"#pair\" x=\"100\" y=\"10\" fill=\"green\"/> <svg x=\"160\" y=\"0\" width=\"60\" height=\"60\" viewBox=\"0 0 10 10\"><rect width=\"10\" height=\"10\" fill=\"#ddd\"/><path d=\"M1 9 L5 1 L9 9 Z\" fill=\"#a0a\"/></svg> <text x=\"10\" y=\"80\" class=\"lbl\">Label <tspan x=\"10\" dy=\"16\" font-style=\"italic\">second line</tspan></text> <text x=\"290\" y=\"110\" text-anchor=\"end\" font-size=\"10\" fill=\"#666\" letter-spacing=\"2\">END</text> <path d=\"M230 20 h40 v40 h-40 z M240 30 h20 v20 h-20 z\" fill-rule=\"evenodd\" fill=\"#08c\"/></svg><p>Done.</p></body></html>");
    Assert(Close(c, "second line", 41.25f, 688.92f) && Close(c, "Done.", 33.75f, 648.42f), "use/symbol/nested svg/tspan x+dy: " + TextAt(c, "second line"));
    Assert(Close(c, "IMG SVG", 82.32f, 784.17f), "<img> of an svg: " + TextAt(c, "IMG SVG"));
    // pdfHTML mode keeps the svg children (unknown tags are only unwrapped outside svg)
    var d = Html("<svg width='100' height='40'><rect width='100' height='40' fill='#eee'/><text x='5' y='20'>pdfhtml svg</text></svg>", PdfHtmlProps());
    Assert(TextAt(d, "pdfhtml svg").X > 36, "svg in pdfHTML mode: " + TextAt(d, "pdfhtml svg"));
});

Test("SvgConverter: ConvertToImage / DrawOnCanvas; path data with arcs, smooth curves and implicit commands", () =>
{
    var ms = new MemoryStream();
    using (var pdf = new PdfDocument(new PdfWriter(ms)))
    {
        var doc = new Document(pdf);
        var img = AIAPdfEngine.Svg.Converter.SvgConverter.ConvertToImage("<svg xmlns='http://www.w3.org/2000/svg' width='200' height='100'><rect width='200' height='100' fill='#eee'/><text x='10' y='50' font-size='20'>Vector text</text></svg>", pdf);
        Assert(Math.Abs(img.GetImageWidth() - 150) < 0.01f && Math.Abs(img.GetImageHeight() - 75) < 0.01f, "px -> pt size: " + img.GetImageWidth());
        doc.Add(img);
        AIAPdfEngine.Svg.Converter.SvgConverter.DrawOnCanvas("<svg width='40' height='40'><circle cx='20' cy='20' r='20' fill='red'/></svg>", new PdfCanvas(pdf.GetFirstPage()), 300, 300);
        doc.Close();
    }
    Assert(PdfTextExtractor.GetTextFromPage(new PdfDocument(new PdfReader(new MemoryStream(ms.ToArray()))).GetFirstPage()).Contains("Vector text"), "svg text is extractable");
    var p = AIAPdfEngine.Svg.SvgPath.Parse("M10 10 a10 10 0 0 1 20 0 s 10 10 20 0 t 10 0 q5-5 10 0 h-5 v5 l1 1 2 2 z m 1 1 2 2");
    var bb = p.BBox();
    Assert(Math.Abs(bb.y0 - 0) < 0.01 && Math.Abs(bb.x1 - 70) < 0.01, "arc top and extents: " + bb);
    var t = AIAPdfEngine.Svg.SvgRenderer.ParseTransform("translate(10,20) rotate(90) scale(2)")!.Value;
    var (tx, ty) = t.Transform(1, 0);
    Assert(Math.Abs(tx - 10) < 1e-6 && Math.Abs(ty - 22) < 1e-6, "transform list order: " + (tx, ty));
});

Test("HTML form controls: Chrome sizes and baselines; canvas/video boxes; AcroForm fields", () =>
{
    var b = Html("<!DOCTYPE html><body style='font:16px Arial;margin:0'><p style='margin:0'>Name: <input value='Sok Dara'> X <input size=10>Y</p>" +
                 "<p>A<input type=checkbox checked>B<button>Send form</button>C</p><p>D<canvas></canvas>E</p></body>");
    var name = TextAt(b, "Name:");
    var sok = TextAt(b, "Sok");
    Assert(Math.Abs(sok.Y - name.Y) < 0.01f, $"value on the text baseline: {sok.Y} vs {name.Y}");
    // Chrome: a size=20 input is 185px wide (20 x 8px + 25px - 8px + 2 x 4px), size=10 105px; text starts 4px inside
    // (TextAt gives the start of the text chunk, here " X ")
    Near((TextAt(b, "X").X - sok.X, 0), (185 - 4) * 0.75f, 0, "X after the 185px input");
    float xy = TextAt(b, "Y").X - TextAt(b, "X").X;
    Assert(Math.Abs(xy - (4.45f + 10.67f + 4.45f + 105) * 0.75f) < 0.2f, "size=10 input is 105px: " + xy);
    // checkbox 13px + margins 4 + 3; button = text + 2 x 8px
    float ab = TextAt(b, "B").X - TextAt(b, "A").X;
    Assert(Math.Abs(ab - (10.67f + 20) * 0.75f) < 0.6f, "checkbox box: " + ab);
    float de = TextAt(b, "E").X - TextAt(b, "D").X;
    Assert(Math.Abs(de - (11.55f + 300) * 0.75f) < 0.6f, "canvas reserves 300px: " + de);
    Assert(TextAt(b, "Send").Y == TextAt(b, "A").Y, "button text on the baseline");

    var form = "<form><input name=first value='Sok Dara'> <input type=checkbox name=agree checked> <input type=radio name=plan value=basic>" +
               "<input type=radio name=plan value=premium checked> <select name=status><option>Single</option><option selected>Married</option></select>" +
               "<textarea name=note>Hello</textarea><input type=password name=pin value=1234></form>";
    var acro = Html(form, new AIAPdfEngine.Html.ConverterProperties().SetRenderingMode(AIAPdfEngine.Html.HtmlRenderingMode.Chrome).SetCreateAcroForm(true));
    using var doc = new PdfDocument(new PdfReader(new MemoryStream(acro)));
    var fields = AIAPdfEngine.Forms.PdfAcroForm.GetAcroForm(doc, false)!.GetAllFormFields();
    Assert(fields["first"].GetValueAsString() == "Sok Dara", "text field");
    Assert(fields["agree"].GetValueAsString() == "Yes", "checkbox: " + fields["agree"].GetValueAsString());
    Assert(fields["plan"].GetValueAsString() == "premium", "radio group: " + fields["plan"].GetValueAsString());
    Assert(fields["status"].GetValueAsString() == "Married", "combo box");
    Assert(fields["note"].GetValueAsString() == "Hello", "textarea");
    Assert(fields.ContainsKey("pin"), "password");
    Assert(!Text(acro).Contains("[x]"), "no text stand-ins");
    // without the option the controls are only drawn
    var flat = Html(form);
    Assert(AIAPdfEngine.Forms.PdfAcroForm.GetAcroForm(new PdfDocument(new PdfReader(new MemoryStream(flat))), false) == null, "no form by default");
});

Test("HTML: an absolutely positioned inline element is blockified; calc() offsets mix % and px", () =>
{
    var b = Html("<!DOCTYPE html><body style='margin:0;font:16px Helvetica'><div style='position:relative;width:400px'>Title" +
                 "<span style='position:absolute;top:0;right:calc(50% - 60px)'>BADGE</span></div><p>Next</p></body>");
    var badge = TextAt(b, "BADGE");
    float badgeW = 16 * 0.75f * (0.667f + 0.667f + 0.722f + 0.778f + 0.667f);
    // right edge at 400 - (200 - 60) = 260px from the left of the page area (37px)
    Near((badge.X + badgeW, badge.Y), (37 + 260) * 0.75f, TextAt(b, "Title").Y, "badge position");
    Assert(TextAt(b, "Next").Y > TextAt(b, "Title").Y - 30, "the badge takes no space in the flow");
});

Test("Brotli decoder (RFC 7932) == .NET BrotliEncoder at all qualities and window sizes", () =>
{
    var inputs = new List<byte[]>
    {
        Array.Empty<byte>(),
        System.Text.Encoding.UTF8.GetBytes("a"),
        System.Text.Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("The quick brown fox jumps over the lazy dog. ", 400))),
        System.Text.Encoding.UTF8.GetBytes("<html><head><title>Insurance policy</title></head><body><p>This is the statement of the policy holder, with the information about the coverage, the premium and the beneficiary. Thank you for choosing us!</p></body></html>"),
        System.Text.Encoding.UTF8.GetBytes("ការធានារ៉ាប់រងអាយុជីវិត ក្រុមហ៊ុន ការធានារ៉ាប់រង ប័ណ្ណសន្យារ៉ាប់រង"),
    };
    var rnd = new byte[70000];
    new System.Security.Cryptography.HMACSHA256(new byte[] { 1 }).ComputeHash(new byte[] { 2 }).CopyTo(rnd, 0);
    for (int i = 32; i < rnd.Length; i++) rnd[i] = (byte)(rnd[i - 32] * 31 + rnd[i - 7] + i);
    inputs.Add(rnd);
    if (khmerFont != null) inputs.Add(File.ReadAllBytes(khmerFont));
    int n = 0;
    foreach (var data in inputs)
        foreach (int q in new[] { 0, 1, 4, 5, 9, 11 })
            foreach (int w in new[] { 10, 16, 22, 24 })
            {
                if (data.Length > 100000 && q > 9 && w < 22) continue;
                var dst = new byte[data.Length + 1024];
                Assert(System.IO.Compression.BrotliEncoder.TryCompress(data, dst, out int len, q, w), "encode");
                byte[] back;
                try { back = BrotliDecoder.Decompress(dst.Take(len).ToArray()); }
                catch (Exception e) { throw new Exception($"q={q} w={w} len={data.Length}: {e.Message}"); }
                Assert(back.SequenceEqual(data), $"round trip q={q} w={w} len={data.Length}");
                n++;
            }
    Assert(n > 150, "cases: " + n);
});

Test("WOFF and WOFF2 fonts decode to the same font as the TTF; @font-face woff2 renders Khmer", () =>
{
    if (khmerFont == null) return;
    var ttf = new TrueTypeFont(File.ReadAllBytes(khmerFont));
    foreach (var name in new[] { "Battambang-Regular.woff", "Battambang-Regular.woff2" })
    {
        var path = Path.Combine(AppContext.BaseDirectory, "fixtures", name);
        var w = new TrueTypeFont(File.ReadAllBytes(path));
        Assert(w.NumGlyphs == ttf.NumGlyphs, name + " glyph count");
        for (int g = 0; g < ttf.NumGlyphs; g++) Assert(w.GetAdvance(g) == ttf.GetAdvance(g), name + " advance " + g);
        Assert(w.GetCmap().Count == ttf.GetCmap().Count && w.GetCmap().All(kv => ttf.GetCmap()[kv.Key] == kv.Value), name + " cmap");
        Assert(w.Data.Length > 0, name + " sfnt");
    }
    var dir = Path.Combine(AppContext.BaseDirectory, "fixtures");
    var props = new AIAPdfEngine.Html.ConverterProperties().SetBaseUri(dir).SetRenderingMode(AIAPdfEngine.Html.HtmlRenderingMode.Chrome);
    var b = Html("<html><head><style>@font-face { font-family: Web; src: url(Battambang-Regular.woff2) format('woff2'); }</style></head>" +
                 "<body style='font-family: Web'>ក្រុមហ៊ុន Web font</body></html>", props);
    var text = Text(b);
    Assert(text.Contains("ក្រុមហ៊ុន") && text.Contains("Web font"), "text: " + text);
    Assert(System.Text.Encoding.ASCII.GetString(b).Contains("Battambang"), "Battambang embedded");
});

Test("HTML pdfHTML mode: position:absolute without offsets is out of flow at the cell top; cell height is content-box", () =>
{
    var b = Html("<body style='font:12px Helvetica'><table style='width:300px;border-collapse:collapse'><tr><td style='height:60px;vertical-align:bottom;padding:4px'>" +
                 "<div style='position:absolute'>HEAD LONG LONG LONG TEXT</div>BODY</td><td>X</td></tr></table></body>", PdfHtmlProps());
    Near(TextAt(b, "HEAD"), 39, 798.07f, "absolute box");
    Near(TextAt(b, "X"), 218.44f, 777.74f, "second column (the absolute box adds no width)");
    Near(TextAt(b, "BODY"), 39, 760.42f, "bottom-aligned content");
});

Test("HTML pdfHTML mode: heights (cell content-box, tr ignored, div border-box = height + padding + border)", () =>
{
    var b = Html("<body style='font:12px Helvetica'>" +
                 "<table style='border-collapse:collapse'><tr><td style='height:60px;padding:4px;border:2px solid black'>A</td><td>B</td></tr></table><p>C</p>" +
                 "<table><tr style='height:60px'><td style='padding:4px'>D</td></tr></table><p>E</p>" +
                 "<div style='height:60px;padding:4px;border:2px solid black'>F</div><p>G</p>" +
                 "<table><tr><td style='height:60px;padding:4px;vertical-align:top'>H</td></tr></table><p>I</p></body>", PdfHtmlProps());
    Near(TextAt(b, "C"), 36, 735.07f, "after the 60px cell");
    Near(TextAt(b, "E"), 36, 687.37f, "after the row with height (ignored)");
    Near(TextAt(b, "G"), 36, 605.02f, "after the 60px div");
    Near(TextAt(b, "I"), 36, 522.67f, "after the top-aligned 60px cell");
});

Test("HTML pdfHTML mode: colspan '2 ' = 2 (iText .NET Convert.ToInt32), &nbsp; cells, empty padded p, text-align end, bolder", () =>
{
    var b = Html("<body style='font:12px Helvetica'><table style='width:400px'><tr><td colspan='2 '>A</td><td>B</td></tr><tr><td>C</td><td>D</td><td>E</td></tr></table>" +
                 "<p style='padding:10px 0'></p><p>after</p><table><tr><td>&nbsp;</td><td>F</td></tr></table>" +
                 "<p style='text-align:end'>G</p><p style='font-weight:bolder'>H</p></body>", PdfHtmlProps());
    Near(TextAt(b, "B"), 241.37f, 795.82f, "B in column 3 ('2 ' spans two columns)");
    Near(TextAt(b, "E"), 241.37f, 782.47f, "E in column 3");
    Near(TextAt(b, "after"), 36, 736.87f, "after the empty padded paragraph");
    Near(TextAt(b, "F"), 43.8f, 715.27f, "F after a non-breaking space cell");
    Near(TextAt(b, "G"), 36, 693.67f, "text-align: end is not supported by pdfHTML (left)");
    Near(TextAt(b, "H"), 36, 674.32f, "bolder");
    using var d = new PdfDocument(new PdfReader(b));
    var names = d.GetPage(1).GetResources().GetPdfObject().GetAsDictionary(PdfName.Font)!.EntrySet().Select(e => (e.Value as PdfDictionary)?.GetAsName(new PdfName("BaseFont"))?.GetValue() ?? "").ToList();
    Assert(!string.Join(" ", names).Contains("Bold"), "bolder must select the normal face in pdfHTML mode");
});

Test("HTML: background-image (contain, no-repeat) and inline-block boxes on the line", () =>
{
    const string png = "iVBORw0KGgoAAAANSUhEUgAAAAQAAAACCAIAAADwyuo0AAAAEElEQVR4nGO4LOgKRwzIHAB9MglJddVWngAAAABJRU5ErkJggg==";
    var b = Html("<body style='font:12px Helvetica'><table style='width:100%'><tr><td><div style=\"width:120px;height:80px;background-image:url('data:image/png;base64," + png +
                 "');background-size:contain;background-repeat:no-repeat\"></div></td><td>T</td></tr></table>" +
                 "<p>E <span style='display:inline-block;width:50px;height:80px'></span> F</p><p>G</p></body>", PdfHtmlProps());
    Near(TextAt(b, "T"), 521.36f, 770.99f, "cell next to the 80px box");
    Near(TextAt(b, "F"), 82.01f, 672.5f, "text after the inline-block (50px wide)");
    Near(TextAt(b, "G"), 36, 653.15f, "line under the 80px tall inline-block");
    using var d = new PdfDocument(new PdfReader(b));
    var content = System.Text.Encoding.ASCII.GetString(d.GetPage(1).GetContentBytes());
    // the 4x2 image contained in 90 x 60pt: 90 x 45 at the top left of the box (iText: x 38.25, y 758.75)
    Assert(content.Contains("90 0 0 45 38.25 758.75 cm"), "background image not drawn as expected");
});

Test("HTML pdfHTML mode: font-family parsing and glyph fallback order like iText's FontSelector", () =>
{
    var fams = AIAPdfEngine.Html.HtmlBuilder.ITextFontFamilies("AIA Everest, 'Khmer OS', \"A.B\", Arial, \"Times New Roman\"");
    Assert(string.Join("|", fams) == "Khmer OS|Arial|Times New Roman", string.Join("|", fams));
    var dir = FindUpDir(Path.Combine("samples", "AIAPdfEngine.Demo", "assets", "fonts"));
    if (dir == null) return;
    var fp = new AIAPdfEngine.Html.DefaultFontProvider(registerSystemFonts: false).AddDirectory(dir);
    // bold text in a family that has no Khmer: the first bold face of the registered fonts (Battambang Bold before Hanuman Bold)
    var bold = fp.RankedFallbacks(new List<string> { "Helvetica" }, 700, false).Select(f => f.GetFontName()).ToList();
    var firstKhmer = bold.First(n => !n.StartsWith("Helvetica") && !n.StartsWith("Times") && !n.StartsWith("Courier") && n != "Symbol" && n != "ZapfDingbats");
    Assert(firstKhmer.Contains("Battambang-Bold"), string.Join(", ", bold));
    var regular = fp.RankedFallbacks(new List<string> { "Helvetica" }, 400, false).Select(f => f.GetFontName()).ToList();
    Assert(regular.First(n => n.Contains("Battambang") || n.Contains("Hanuman") || n.Contains("Khmer")).Contains("Battambang-Regular"), string.Join(", ", regular));
});

Test("HTML parser: a cell outside a row gets an implied <tr> (HTML5 'in table body')", () =>
{
    var root = AIAPdfEngine.Html.HtmlParser.Parse("<table><thead><td>X</td><th>Y</th></tr></thead></table><p>after</p>");
    var td = root.Find("td")!;
    Assert(td.Parent?.Tag == "tr" && td.Parent.Parent?.Tag == "thead", td.Parent?.Tag ?? "null");
    var t = Text(Html("<table><thead><td>X</td><th>Y</th></tr></thead></table><p>after</p>", PdfHtmlProps()));
    Assert(t.Contains("X") && t.Contains("Y") && t.Contains("after"), t);
});

Test("HTML pdfHTML mode: a collapsed table's padding is taken off its width, not off its position", () =>
{
    var pdfHtml = new AIAPdfEngine.Html.ConverterProperties().SetRenderingMode(AIAPdfEngine.Html.HtmlRenderingMode.PdfHtml);
    var b = Html("<body style='margin:0;font:12px Arial'><table style='width:100%;border-collapse:collapse;padding:0 20px'>" +
                 "<tr><td style='width:50%;padding:0'>A</td><td style='width:50%;padding:0'>B</td></tr></table></body>", pdfHtml);
    using var d = new PdfDocument(new PdfReader(b));
    var st = new LocationTextExtractionStrategy();
    PdfTextExtractor.GetTextFromPage(d.GetPage(1), st);
    var xs = st.GetChunks().Select(c => c.X).OrderBy(x => x).ToList();
    // page area 523pt from x=36, table 523 - 30 = 493pt wide: B starts at 36 + 246.5
    Assert(Math.Abs(xs[0] - 36) < 0.01 && Math.Abs(xs[1] - (36 + 493 / 2f)) < 0.01, string.Join(", ", xs));
});

if (khmerFont != null)
    Test("Fonts: a family prefers its normal-width face (AIA Everest Regular, not Condensed), like CSS font-stretch", () =>
    {
        var regular = File.ReadAllBytes(khmerFont);
        var condensed = (byte[])regular.Clone();
        // patch OS/2 usWidthClass to 3 (condensed)
        int numTables = (condensed[4] << 8) | condensed[5];
        for (int i = 0; i < numTables; i++)
        {
            int rec = 12 + i * 16;
            if (System.Text.Encoding.ASCII.GetString(condensed, rec, 4) != "OS/2") continue;
            int off = (condensed[rec + 8] << 24) | (condensed[rec + 9] << 16) | (condensed[rec + 10] << 8) | condensed[rec + 11];
            condensed[off + 6] = 0; condensed[off + 7] = 3;
        }
        var fp = new AIAPdfEngine.Html.DefaultFontProvider(registerSystemFonts: false).AddFont(condensed, "Body Font");
        var onlyCondensed = fp.Find("Body Font", false, false, out _, out _);
        fp.AddFont(regular, "Body Font");
        var pick = fp.Find("Body Font", false, false, out _, out _);
        Assert(onlyCondensed != null && pick != null && !ReferenceEquals(pick, onlyCondensed), "condensed face chosen over the regular one");
    });

Test("iText compatibility: IsOpenedWithFullPermission, SetCloseStream, HtmlConverter overloads with PdfWriter / Stream", () =>
{
    var plain = Make(d => d.Add(new Paragraph("x")));
    using (var r = new PdfReader(plain)) { using var d = new PdfDocument(r); Assert(r.IsOpenedWithFullPermission(), "unencrypted"); }
    foreach (var alg in new[] { EncryptionConstants.ENCRYPTION_AES_256, EncryptionConstants.ENCRYPTION_AES_128 })
    {
        var enc = Make(d => d.Add(new Paragraph("x")), new WriterProperties().SetStandardEncryption("user", "owner", EncryptionConstants.ALLOW_PRINTING, alg));
        var asUser = new PdfReader(enc, new ReaderProperties().SetPassword(System.Text.Encoding.ASCII.GetBytes("user")));
        using (new PdfDocument(asUser)) Assert(!asUser.IsOpenedWithFullPermission(), $"user password must not give full permission ({alg})");
        var asOwner = new PdfReader(enc, new ReaderProperties().SetPassword(System.Text.Encoding.ASCII.GetBytes("owner")));
        using (new PdfDocument(asOwner)) Assert(asOwner.IsOpenedWithFullPermission(), $"owner password ({alg})");
        var unethical = new PdfReader(enc, new ReaderProperties().SetPassword(System.Text.Encoding.ASCII.GetBytes("user"))).SetUnethicalReading(true);
        using (new PdfDocument(unethical)) Assert(unethical.IsOpenedWithFullPermission(), "unethical reading");
    }

    // a stream writer keeps the stream open by default; SetCloseStream(true) closes it
    var keep = new MemoryStream();
    var w1 = new PdfWriter(keep); w1.SetCloseStream(false);
    AIAPdfEngine.Html.HtmlConverter.ConvertToPdf("<p>open</p>", w1);
    Assert(keep.CanRead && Text(keep.ToArray()) == "open", "stream must stay open");
    var closed = new MemoryStream();
    var w2 = new PdfWriter(closed); w2.SetCloseStream(true);
    AIAPdfEngine.Html.HtmlConverter.ConvertToPdf("<p>closed</p>", w2);
    Assert(!closed.CanRead && Text(closed.ToArray()) == "closed", "stream must be closed");

    var ms = new MemoryStream();
    var doc = AIAPdfEngine.Html.HtmlConverter.ConvertToDocument("<p>first</p>", new PdfWriter(ms));
    doc.Add(new Paragraph("second"));
    doc.Close();
    Assert(Text(ms.ToArray()) == "first\nsecond", Text(ms.ToArray()));

    var fromStream = new MemoryStream();
    AIAPdfEngine.Html.HtmlConverter.ConvertToPdf(new MemoryStream(System.Text.Encoding.UTF8.GetBytes("<p>ស្ទ្រីម stream</p>")), new PdfWriter(fromStream));
    Assert(Text(fromStream.ToArray()).Contains("stream"), Text(fromStream.ToArray()));
});

// ---- modern CSS (features beyond pdfHTML 5) ----------------------------------------------------------------------
Test("HTML: calc(), min(), max(), clamp() and viewport units", () =>
{
    // Chrome mode: the page area starts at 37px (27.75pt), body margin 8px; body content 704px = 528pt wide (A4)
    var b = Html("<body style='font:10pt Helvetica'><p style='margin:0;margin-left:calc(10pt + 2em)'>CALC</p>" +
                 "<p style='margin:0;margin-left:calc(50% - 100pt)'>MIXED</p><p style='margin:0;margin-left:max(10pt, 20pt)'>MAXF</p>" +
                 "<p style='margin:0;margin-left:clamp(5pt, 100pt, 40pt)'>CLAMP</p><p style='margin:0;margin-left:10vw'>VW</p>" +
                 "<p style='margin:0;margin-left:calc((100% - 28pt) / 2 * 1)'>NESTED</p></body>");
    float x0 = 33.75f;
    Assert(Math.Abs(TextAt(b, "CALC").X - (x0 + 30)) < 0.05, "calc: " + TextAt(b, "CALC").X);
    Assert(Math.Abs(TextAt(b, "MIXED").X - (x0 + 164)) < 0.05, "mixed: " + TextAt(b, "MIXED").X);
    Assert(Math.Abs(TextAt(b, "MAXF").X - (x0 + 20)) < 0.05, "max: " + TextAt(b, "MAXF").X);
    Assert(Math.Abs(TextAt(b, "CLAMP").X - (x0 + 40)) < 0.05, "clamp: " + TextAt(b, "CLAMP").X);
    Assert(Math.Abs(TextAt(b, "VW").X - (x0 + 54)) < 0.05, "vw (page area 540pt): " + TextAt(b, "VW").X);
    Assert(Math.Abs(TextAt(b, "NESTED").X - (x0 + 250)) < 0.05, "nested: " + TextAt(b, "NESTED").X);
});

Test("HTML: @media queries (Chrome: print + page area width; pdfHTML: its default device)", () =>
{
    const string html = "<style>p{font:12pt Helvetica;margin:0} @media screen{.a{margin-left:50pt}} @media print{.b{margin-left:50pt}}" +
        "@media (min-width:100px){.c{margin-left:50pt}} @media (max-width:100px){.d{margin-left:50pt}} @media (orientation:portrait){.f{margin-left:50pt}}" +
        "@media print and (max-width: 500px){.g{margin-left:50pt}}</style><p class=a>AAA</p><p class=b>BBB</p><p class=c>CCC</p><p class=d>DDD</p><p class=f>FFF</p><p class=g>GGG</p>";
    var c = Html(html);
    bool Moved(byte[] pdf, string t, float x0) => TextAt(pdf, t).X > x0 + 40;
    Assert(!Moved(c, "AAA", 33.75f) && Moved(c, "BBB", 33.75f) && Moved(c, "CCC", 33.75f) && !Moved(c, "DDD", 33.75f) && Moved(c, "FFF", 33.75f) && !Moved(c, "GGG", 33.75f), "Chrome");
    // real pdfHTML 5.0.2: type "all" device with width 0 – neither screen nor print, max-width matches, orientation not
    var p = Html(html, PdfHtmlProps());
    Assert(!Moved(p, "AAA", 36) && !Moved(p, "BBB", 36) && !Moved(p, "CCC", 36) && Moved(p, "DDD", 36) && !Moved(p, "FFF", 36), "pdfHTML");
});

Test("HTML: ::before / ::after content, attr(), counters, quotes (pdfHTML 5.0.2 output)", () =>
{
    const string html = "<style>body{font:12pt Helvetica} p{margin:0} .a::before{content:'[' attr(data-x) '] '} .a::after{content:' (end)'}" +
        ".blk::before{content:'BLOCK BEFORE';display:block} ol.c{counter-reset:sec;list-style:none} ol.c li{counter-increment:sec}" +
        "ol.c li::before{content:counter(sec) '. '} ol.c ol{counter-reset:sec;list-style:none} ol.c ol li::before{content:counters(sec, '.') ' '}" +
        "q::before{content:open-quote} q::after{content:close-quote} .esc::before{content:'\\201C x'} h2{counter-increment:h;margin:0;font-size:12pt}" +
        "h2::before{content:'Chapter ' counter(h, upper-roman) ': '}</style>" +
        "<p class=a data-x=42>middle</p><div class=blk>after block</div><ol class=c><li>one</li><li>two<ol><li>sub a</li><li>sub b</li></ol></li><li>three</li></ol>" +
        "<p>He said <q>hi <q>there</q></q>.</p><p class=esc>escaped</p><h2>Intro</h2><h2>Next</h2>";
    var p = Html(html, PdfHtmlProps());
    var t = Text(p);
    foreach (var want in new[] { "[42] middle (end)", "BLOCK BEFORE\nafter block", "1. one", "2. two", "2.1 sub a", "2.2 sub b", "3. three", "He said «hi «there»».", "\u201Cxescaped", "Chapter I: Intro", "Chapter II: Next" })
        Assert(t.Replace(" escaped", "escaped").Replace("\u201C x", "\u201Cx").Contains(want), $"missing '{want}' in: {t}");
    Near(TextAt(p, "BLOCK BEFORE"), 36, 781.62f, "block ::before (pdfHTML)");
    Near(TextAt(p, "2.1"), 96, 714.42f, "nested counters (pdfHTML)");
    // Chrome: “ ” then ‘ ’
    Assert(Text(Html(html)).Contains("He said \u201Chi \u2018there\u2019\u201D."), "Chrome quotes");
});

Test("HtmlConverter defaults to pdfHTML mode (code written for iText pdfHTML needs no changes)", () =>
{
    float FirstX(AIAPdfEngine.Html.ConverterProperties? props)
    {
        var ms = new MemoryStream();
        if (props == null) AIAPdfEngine.Html.HtmlConverter.ConvertToPdf("<p style='font:12px Helvetica'>x</p>", new PdfWriter(ms));
        else AIAPdfEngine.Html.HtmlConverter.ConvertToPdf("<p style='font:12px Helvetica'>x</p>", new PdfWriter(ms), props);
        using var d = new PdfDocument(new PdfReader(ms.ToArray()));
        var st = new LocationTextExtractionStrategy();
        PdfTextExtractor.GetTextFromPage(d.GetPage(1), st);
        return st.GetChunks()[0].X;
    }
    // pdfHTML: 36pt page margin, body without margin; Chrome: page area at 37px + 8px body margin
    Assert(Math.Abs(FirstX(null) - 36) < 0.01, $"no properties: {FirstX(null)}");
    Assert(Math.Abs(FirstX(new AIAPdfEngine.Html.ConverterProperties().SetFontProvider(new AIAPdfEngine.Html.DefaultFontProvider(registerSystemFonts: false))) - 36) < 0.01, "properties without a mode");
    Assert(Math.Abs(FirstX(new AIAPdfEngine.Html.ConverterProperties().SetRenderingMode(AIAPdfEngine.Html.HtmlRenderingMode.Chrome)) - 45 * 0.75f) < 0.01, "Chrome mode");
});

Test("Library targets .NET Standard 2.0 (runs on .NET Framework 4.6.1+ and .NET Core / .NET 5+)", () =>
{
    var tfm = typeof(PdfDocument).Assembly.GetCustomAttributes(typeof(System.Runtime.Versioning.TargetFrameworkAttribute), false)
        .OfType<System.Runtime.Versioning.TargetFrameworkAttribute>().Single().FrameworkName;
    Assert(tfm == ".NETStandard,Version=v2.0", tfm);
    Assert(typeof(PdfDocument).Assembly.GetName().Name == "AIAPdfEngine", typeof(PdfDocument).Assembly.GetName().Name!);
});

Test("FlateEncode writes standard zlib data (header + Adler-32) that the framework decoder accepts", () =>
{
    var rnd = new Random(7);
    foreach (int size in new[] { 0, 1, 5551, 5552, 5553, 100_000 })
    {
        var data = new byte[size];
        for (int i = 0; i < size; i++) data[i] = (byte)(i % 3 == 0 ? rnd.Next(256) : 255);
        var enc = Filters.FlateEncode(data);
        using var z = new System.IO.Compression.ZLibStream(new MemoryStream(enc), System.IO.Compression.CompressionMode.Decompress);
        using var o = new MemoryStream();
        z.CopyTo(o);
        Assert(o.ToArray().AsSpan().SequenceEqual(data), $"size {size}");
        // Adler-32 trailer
        uint a = 1, b2 = 0;
        foreach (var x in data) { a = (a + x) % 65521; b2 = (b2 + a) % 65521; }
        uint adler = (b2 << 16) | a, got = (uint)(enc[^4] << 24 | enc[^3] << 16 | enc[^2] << 8 | enc[^1]);
        Assert(adler == got, $"adler size {size}");
    }
});

Test("PdfSecurityScanner: JavaScript / Launch open actions are found, clean and password-protected files pass", () =>
{
    byte[] Make(Action<PdfDocument>? setup, WriterProperties? props = null)
    {
        var ms = new MemoryStream();
        using (var pdf = new PdfDocument(new PdfWriter(ms, props)))
        {
            setup?.Invoke(pdf);
            using var doc = new Document(pdf);
            doc.Add(new Paragraph("x"));
        }
        return ms.ToArray();
    }
    var clean = Make(null);
    var js = Make(p => p.SetOpenAction(AIAPdfEngine.Kernel.Pdf.Navigation.PdfAction.CreateJavaScript("app.alert(1)")));
    var launch = Make(p => p.SetOpenAction(AIAPdfEngine.Kernel.Pdf.Navigation.PdfAction.CreateLaunch("calc.exe")));
    var gotoPage = Make(p => p.SetOpenAction(AIAPdfEngine.Kernel.Pdf.Navigation.PdfExplicitDestination.CreateFit(p.AddNewPage())));
    var locked = Make(null, new WriterProperties().SetStandardEncryption("1234", "owner", EncryptionConstants.ALLOW_PRINTING, EncryptionConstants.ENCRYPTION_AES_256));
    var lockedJs = Make(p => p.SetOpenAction(AIAPdfEngine.Kernel.Pdf.Navigation.PdfAction.CreateJavaScript("app.alert(1)")),
        new WriterProperties().SetStandardEncryption(null, "owner", EncryptionConstants.ALLOW_PRINTING, EncryptionConstants.ENCRYPTION_AES_128));

    Assert(PdfSecurityScanner.FindDangerousFeatures(clean).Count == 0, "clean");
    Assert(PdfSecurityScanner.FindDangerousFeatures(gotoPage).Count == 0, "a GoTo open action is harmless");
    Assert(PdfSecurityScanner.FindDangerousFeatures(js).SequenceEqual(new[] { "OpenAction executes JavaScript" }), "js");
    Assert(PdfSecurityScanner.FindDangerousFeatures(launch).SequenceEqual(new[] { "OpenAction launches external application" }), "launch");
    Assert(PdfSecurityScanner.FindDangerousFeatures(locked).Count == 0, "user-password file passes (option B)");
    // owner password only (opens without a password): it is decrypted and checked
    Assert(PdfSecurityScanner.FindDangerousFeatures(lockedJs).SequenceEqual(new[] { "OpenAction executes JavaScript" }), "owner-only encrypted js");

    var junk = PdfSecurityScanner.FindDangerousFeatures(System.Text.Encoding.ASCII.GetBytes("not a pdf at all"));
    Assert(junk.Count == 1 && junk[0].StartsWith("Corrupted PDF Structure:"), string.Join("|", junk));

    // the caller's stream position is restored and the stream stays open
    var s = new MemoryStream(js);
    s.Position = 7;
    PdfSecurityScanner.FindDangerousFeatures(s);
    Assert(s.Position == 7 && s.CanRead, "stream position");
});

Test("PdfSecurityScanner: hand-written file with an indirect /OpenAction action is found", () =>
{
    var objs = new[]
    {
        "<< /Type /Catalog /Pages 2 0 R /OpenAction 4 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>",
        "<< /S /JavaScript /JS (this.print\\(\\);) >>",
    };
    var sb = new System.Text.StringBuilder("%PDF-1.7\n");
    var offsets = new List<int>();
    for (int i = 0; i < objs.Length; i++) { offsets.Add(sb.Length); sb.Append($"{i + 1} 0 obj\n{objs[i]}\nendobj\n"); }
    int xref = sb.Length;
    sb.Append($"xref\n0 {objs.Length + 1}\n0000000000 65535 f \n");
    foreach (var o in offsets) sb.Append($"{o:D10} 00000 n \n");
    sb.Append($"trailer\n<< /Size {objs.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
    var f = PdfSecurityScanner.FindDangerousFeatures(System.Text.Encoding.ASCII.GetBytes(sb.ToString()));
    Assert(f.SequenceEqual(new[] { "OpenAction executes JavaScript" }), string.Join("|", f));
});

Test("HTML resources: default retriever reads only inside the base folder, never remote (CWE-73 / CWE-918)", () =>
{
    var root = Path.Combine(Path.GetTempPath(), "aiapdf-res-" + Guid.NewGuid().ToString("N"));
    var site = Path.Combine(root, "site");
    var fonts = Path.Combine(root, "fonts");
    Directory.CreateDirectory(Path.Combine(site, "img")); Directory.CreateDirectory(fonts);
    File.WriteAllText(Path.Combine(site, "img", "a.txt"), "inside");
    File.WriteAllText(Path.Combine(root, "secret.txt"), "secret");
    File.WriteAllText(Path.Combine(fonts, "f.txt"), "font");
    try
    {
        string? Get(AIAPdfEngine.Html.ConverterProperties p, string url)
        {
            var b = new AIAPdfEngine.Html.HtmlBuilder(p).Fetch(url);
            return b == null ? null : System.Text.Encoding.UTF8.GetString(b);
        }
        var props = new AIAPdfEngine.Html.ConverterProperties().SetBaseUri(site);
        Assert(Get(props, "img/a.txt") == "inside", "relative");
        Assert(Get(props, "img/../img/a.txt") == "inside", "dot-dot that stays inside");
        Assert(Get(props, "../secret.txt") == null, "../ escape");
        Assert(Get(props, "img/../../secret.txt") == null, "nested ../ escape");
        Assert(Get(props, "..%2Fsecret.txt") == null, "encoded ../ escape");
        Assert(Get(props, Path.Combine(root, "secret.txt")) == null, "absolute path");
        Assert(Get(props, new Uri(Path.Combine(root, "secret.txt")).AbsoluteUri) == null, "file: URL");
        Assert(Get(props, "http://169.254.169.254/latest/meta-data/") == null, "http");
        Assert(Get(props, "//example.com/x.png") == null, "protocol-relative");
        Assert(Get(props, "data:text/plain;base64,aGk=") == "hi", "data: URI");
        // <base href> in the HTML cannot move the allowed folder
        var bld = new AIAPdfEngine.Html.HtmlBuilder(props);
        bld.Prepare(AIAPdfEngine.Html.HtmlParser.Parse("<html><head><base href=\"..\"></head><body></body></html>"));
        Assert(bld.Fetch("secret.txt") == null, "<base href> escape");

        // explicit extra folders
        var two = new AIAPdfEngine.Html.ConverterProperties().SetBaseUri(site)
            .SetResourceRetriever(new AIAPdfEngine.Html.LocalResourceRetriever(site, fonts));
        Assert(Get(two, "../fonts/f.txt") == "font", "allowed second folder");
        Assert(Get(two, "../secret.txt") == null, "still not the parent");
        // a prefix of an allowed folder name is not inside it ("site" vs "site2")
        Directory.CreateDirectory(site + "2"); File.WriteAllText(Path.Combine(site + "2", "b.txt"), "x");
        Assert(Get(props, "../site2/b.txt") == null, "sibling with same prefix");

        // a custom retriever gets absolute URLs (the application decides what is allowed)
        var seen = new List<Uri>();
        var custom = new AIAPdfEngine.Html.ConverterProperties().SetBaseUri("https://cdn.example.com/templates/")
            .SetResourceRetriever(new RecordingRetriever(seen));
        Get(custom, "logo.png"); Get(custom, "https://other.example/x.css");
        Assert(seen.Select(u => u.AbsoluteUri).SequenceEqual(new[] { "https://cdn.example.com/templates/logo.png", "https://other.example/x.css" }),
            string.Join(", ", seen));
        // a remote base URI without a retriever loads nothing
        Assert(Get(new AIAPdfEngine.Html.ConverterProperties().SetBaseUri("https://cdn.example.com/"), "logo.png") == null, "remote base");
    }
    finally { Directory.Delete(root, true); }
});

Test("No System.Random / HttpClient in the library; file IDs and subset tags use the crypto RNG", () =>
{
    var asm = typeof(PdfDocument).Assembly;
    Assert(!asm.GetTypes().Any(t => t.GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)
        .Any(f => f.FieldType == typeof(System.Net.Http.HttpClient) || f.FieldType == typeof(Random))), "HttpClient/Random field");
    // two documents never share an ID
    byte[] Id() { var ms = new MemoryStream(); using (var d = new PdfDocument(new PdfWriter(ms))) d.AddNewPage(); using var r = new PdfDocument(new PdfReader(ms.ToArray())); return ((PdfString)r.GetReader()!.GetTrailer().GetAsArray(PdfName.ID)!.Get(0)).GetValueBytes(); }
    var a = Id(); var b = Id();
    Assert(a.Length == 16 && !a.SequenceEqual(b), "ids");
});

Test("Legacy encryption is off without registered algorithms: clear error, AES-256 still works, the scanner still inspects", () =>
{
    var legacyJs = Make(d => { d.GetPdfDocument().SetOpenAction(AIAPdfEngine.Kernel.Pdf.Navigation.PdfAction.CreateJavaScript("app.alert(1)")); d.Add(new Paragraph("x")); },
        new WriterProperties().SetStandardEncryption(null, "owner", EncryptionConstants.ALLOW_PRINTING, EncryptionConstants.STANDARD_ENCRYPTION_128));
    var legacyUser = Make(d => d.Add(new Paragraph("x")),
        new WriterProperties().SetStandardEncryption("1234", "owner", EncryptionConstants.ALLOW_PRINTING, EncryptionConstants.ENCRYPTION_AES_128));
    LegacyEncryption.SetAlgorithms(null);
    try
    {
        bool threw = false;
        try { Make(d => d.Add(new Paragraph("x")), new WriterProperties().SetStandardEncryption("u", "o", 0, EncryptionConstants.STANDARD_ENCRYPTION_128)); }
        catch (UnsupportedEncryptionException) { threw = true; }
        Assert(threw, "writing RC4 without MD5/RC4");
        threw = false;
        try { Text(legacyJs); } catch (UnsupportedEncryptionException) { threw = true; }
        Assert(threw, "reading RC4 without MD5/RC4");
        var aes = Make(d => d.Add(new Paragraph("secret")), new WriterProperties().SetStandardEncryption("u", "o", 0, EncryptionConstants.ENCRYPTION_AES_256));
        Assert(Text(aes, "u").Contains("secret"), "AES-256 without MD5/RC4");
        Assert(PdfSecurityScanner.FindDangerousFeatures(legacyJs).SequenceEqual(new[] { "OpenAction executes JavaScript" }), "scan of RC4 file without decryption");
        Assert(PdfSecurityScanner.FindDangerousFeatures(legacyUser).Count == 0, "user-password AES-128 file");
    }
    finally { LegacyEncryption.SetAlgorithms(new TestLegacyAlgorithms()); }
    Assert(Text(legacyJs).Contains("x"), "readable again with MD5/RC4 registered");
});

Test("Core DLL references no MD5, HttpClient, WebClient, System.Random or Process (static-analysis rules)", () =>
{
    using var pe = new System.Reflection.PortableExecutable.PEReader(File.OpenRead(typeof(PdfDocument).Assembly.Location));
    var md = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
    var types = md.TypeReferences.Select(h => md.GetTypeReference(h)).Select(t => md.GetString(t.Namespace) + "." + md.GetString(t.Name)).ToList();
    var banned = new[] { "System.Security.Cryptography.MD5", "System.Security.Cryptography.SHA1", "System.Net.Http.HttpClient", "System.Net.WebClient",
        "System.Random", "System.Diagnostics.Process" };
    var hits = types.Where(banned.Contains).ToList();
    Assert(hits.Count == 0, string.Join(", ", hits));
});

Test("LocalResourceRetriever opens only files found by listing the allowed folder", () =>
{
    var root = Path.Combine(Path.GetTempPath(), "aiapdf-walk-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(Path.Combine(root, "a", "b"));
    File.WriteAllText(Path.Combine(root, "a", "b", "c.txt"), "deep");
    try
    {
        var r = new AIAPdfEngine.Html.LocalResourceRetriever(root);
        Assert(r.GetByteArrayByUrl(new Uri(Path.Combine(root, "a", "b", "c.txt"))) is { Length: 4 }, "nested file");
        Assert(r.GetByteArrayByUrl(new Uri(Path.Combine(root, "a", "missing.txt"))) == null, "missing file");
        Assert(r.GetByteArrayByUrl(new Uri(Path.Combine(root, "a", "b"))) == null, "a folder is not a file");
        Assert(r.GetByteArrayByUrl(new Uri(Path.Combine(root, "a", "b", "c.txt") + ":stream")) == null, "alternate data stream name");
    }
    finally { Directory.Delete(root, true); }
});

Test("Third-party encrypted files with object streams (qpdf, owner password only) open and keep their open action", () =>
{
    // fixtures: qpdf --encrypt "" owner 128|256 --use-aes=y -- --object-streams=generate (contain a harmless app.alert open action)
    foreach (var f in new[] { "qpdf_aes128_objstm.pdf", "qpdf_aes256_objstm.pdf" })
    {
        var bytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", f));
        Assert(Text(bytes).Contains("Uploaded document"), f + ": text");
        Assert(PdfSecurityScanner.FindDangerousFeatures(bytes).SequenceEqual(new[] { "OpenAction executes JavaScript" }), f + ": scan");
    }
});

// ---- audit regressions: hostile / corrupt input must fail cleanly, never crash, hang or exhaust memory -------------
byte[] RawPdf(string contentObj, string extra = "")
{
    // hand-built one-page PDF; the page content is object 4
    var objs = new List<string>
    {
        "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R /Resources << /Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >> >> >>",
        contentObj,
    };
    if (extra.Length > 0) objs.Add(extra);
    var sb = new System.Text.StringBuilder("%PDF-1.7\n");
    var offs = new List<int>();
    for (int i = 0; i < objs.Count; i++) { offs.Add(sb.Length); sb.Append($"{i + 1} 0 obj\n{objs[i]}\nendobj\n"); }
    int x = sb.Length;
    sb.Append($"xref\n0 {objs.Count + 1}\n0000000000 65535 f \n");
    foreach (var o in offs) sb.Append($"{o:D10} 00000 n \n");
    sb.Append($"trailer\n<< /Size {objs.Count + 1} /Root 1 0 R >>\nstartxref\n{x}\n%%EOF\n");
    return System.Text.Encoding.Latin1.GetBytes(sb.ToString());
}
byte[] RawStreamPdf(string dict, byte[] data)
{
    var head = RawPdf("<< /Length 30 >>\nstream\nBT /F1 12 Tf 10 10 Td (Hi) Tj ET\nendstream");
    // replace the content stream by the given one (the reader repairs the xref offsets)
    var s = System.Text.Encoding.Latin1.GetString(head);
    int a = s.IndexOf("4 0 obj\n"), b = s.IndexOf("endobj\n", a) + 7;
    var ms = new MemoryStream();
    var pre = System.Text.Encoding.Latin1.GetBytes(s.Substring(0, a) + $"4 0 obj\n<< /Length {data.Length} {dict} >>\nstream\n");
    ms.Write(pre, 0, pre.Length); ms.Write(data, 0, data.Length);
    var post = System.Text.Encoding.Latin1.GetBytes("\nendstream\nendobj\n" + s.Substring(b));
    ms.Write(post, 0, post.Length);
    return ms.ToArray();
}

Test("Audit: deeply nested PDF arrays/dictionaries are refused instead of overflowing the stack", () =>
{
    // 100 000 levels used to kill the process with a StackOverflowException (it cannot be caught)
    string deep(string o, string c) => string.Concat(Enumerable.Repeat(o, 100_000)) + "1" + string.Concat(Enumerable.Repeat(c, 100_000));
    foreach (var obj in new[] { deep("[", "]"), deep("<< /A ", " >>") })
    {
        var pdf = RawPdf("<< /Length 30 >>\nstream\nBT /F1 12 Tf 10 10 Td (Hi) Tj ET\nendstream", obj);
        Assert(Text(pdf) == "Hi", "the rest of the file stays readable");
    }
    var t = new PdfTokenizer(System.Text.Encoding.Latin1.GetBytes(deep("[", "]")));
    bool threw = false;
    try { t.ReadObject(); } catch (InvalidDataException) { threw = true; }
    Assert(threw, "nesting deeper than PdfTokenizer.MaxNesting must throw InvalidDataException");
    var ok = new PdfTokenizer(System.Text.Encoding.Latin1.GetBytes(string.Concat(Enumerable.Repeat("[", 500)) + string.Concat(Enumerable.Repeat("]", 500))));
    Assert(ok.ReadObject() is PdfArray, "500 levels are still accepted");
});

Test("Audit: a Flate decompression bomb in a PDF stream throws PdfException instead of exhausting memory", () =>
{
    var zeros = new byte[64 << 20]; // 64 MB of zeros -> about 64 KB compressed, far above 100 x the file size
    var bomb = Filters.FlateEncode(zeros);
    var pdf = RawStreamPdf("/Filter /FlateDecode", bomb);
    using var d = new PdfDocument(new PdfReader(pdf));
    var st = (PdfStream)d.GetPage(1).GetPdfObject().Get(PdfName.Contents)!;
    bool threw = false;
    try { st.GetBytes(); } catch (PdfException e) { threw = e.Message.Contains("decompression bomb"); }
    Assert(threw, "the decode limit (iText: 100 x file size, at least ~21 MB) must stop the bomb");
    // ordinary streams and streams built in memory are not limited
    Assert(new PdfStream(zeros).GetBytes().Length == zeros.Length, "a stream created by the application has no limit");
});

Test("Audit: absurd predictor parameters are refused, odd ones take the defaults", () =>
{
    var comp = Filters.FlateEncode(new byte[100]);
    var pdf = RawStreamPdf("/Filter /FlateDecode /DecodeParms << /Predictor 15 /Columns 2147483647 /Colors 100 /BitsPerComponent 16 >>", comp);
    using var d = new PdfDocument(new PdfReader(pdf));
    var st = (PdfStream)d.GetPage(1).GetPdfObject().Get(PdfName.Contents)!;
    bool threw = false;
    try { st.GetBytes(); } catch (InvalidDataException) { threw = true; }
    Assert(threw, "a row of 400 GB must throw InvalidDataException, not OverflowException / OutOfMemoryException");
    var row = new byte[] { 0, 1, 2, 3, 0, 1, 1, 1 }; // two PNG 'None' rows of 3 bytes
    var parms = new PdfDictionary(); parms.Put(new PdfName("Predictor"), new PdfNumber(12)); parms.Put(new PdfName("Columns"), new PdfNumber(3));
    parms.Put(new PdfName("Colors"), new PdfNumber(0)); // 0 = default 1 (pdf.js too)
    var r = Filters.ApplyPredictor(row, parms);
    Assert(r.SequenceEqual(new byte[] { 1, 2, 3, 1, 1, 1 }), string.Join(",", r));
});

Test("Audit: deeply nested HTML is kept at Blink's 512-level tree depth instead of overflowing the stack", () =>
{
    foreach (var tag in new[] { "div", "span", "b" })
    {
        var html = "<!DOCTYPE html><body>" + string.Concat(Enumerable.Repeat($"<{tag}>", 20_000)) + "x" + string.Concat(Enumerable.Repeat($"</{tag}>", 20_000)) + "<p>end</p>";
        var t = Text(Html(html));
        Assert(t.Contains("x") && t.Contains("end"), tag + ": " + t);
    }
    var root = AIAPdfEngine.Html.HtmlParser.Parse(string.Concat(Enumerable.Repeat("<div>", 600)) + "<p>deep</p>");
    int depth = 0;
    for (var n = root.Descendants().First(n => n.Tag == "p"); n.Parent != null; n = n.Parent) depth++;
    // the parser keeps elements at MaxTreeDepth below the document; html and body are wrapped around afterwards
    Assert(depth <= AIAPdfEngine.Html.HtmlParser.MaxTreeDepth + 2, "tree depth " + depth);
    var shallow = AIAPdfEngine.Html.HtmlParser.Parse("<div><div><p>x</p></div></div>");
    Assert(shallow.Descendants().First(n => n.Tag == "p").Parent!.Parent!.Tag == "div", "normal nesting is unchanged");
});

Test("Audit: lone UTF-16 surrogates in text are drawn as U+FFFD instead of crashing (HTML and Layout API)", () =>
{
    var t = Text(Html("<!DOCTYPE html><p>a \ud800 b \udc00 c 😀</p>"));
    Assert(t.StartsWith("a ") && t.Contains(" b ") && t.Contains(" c"), t);
    var font = PdfFontFactory.CreateFont(File.ReadAllBytes(khmerFont!));
    var pdf = Make(doc => doc.Add(new Paragraph("name \ud800 x").SetFont(font)));
    Assert(Text(pdf).Contains("name") && Text(pdf).Contains("\uFFFD"), Text(pdf));
});

Test("Audit: long descendant selectors on deep trees match in linear time (Blink's 'fails completely' rule)", () =>
{
    var sw = System.Diagnostics.Stopwatch.StartNew();
    // a selector that cannot match (no .nomatch ancestor) tried C(60, 20) ancestor combinations before the fix
    var miss60 = ".nomatch " + string.Concat(Enumerable.Repeat("div ", 20)) + "p";
    var sel = string.Concat(Enumerable.Repeat("div ", 40)) + "p";
    var html = "<!DOCTYPE html><style>" + miss60 + "{color:#00ff00}" + sel + "{color:#ff0000} div > div p.x{color:#0000ff}</style>" +
               string.Concat(Enumerable.Repeat("<div>", 60)) + "<p>red</p><p class=x>blue</p>";
    var pdf = Html(html);
    Assert(sw.ElapsedMilliseconds < 20_000, "took " + sw.ElapsedMilliseconds + " ms (exponential backtracking)");
    using var d = new PdfDocument(new PdfReader(pdf));
    var content = System.Text.Encoding.Latin1.GetString(d.GetPage(1).GetContentBytes());
    Assert(content.Contains("1 0 0 rg") && content.Contains("0 0 1 rg") && !content.Contains("0 1 0 rg"), "matching rules still match, the other does not");
    // misses stay misses: 'section div p' must not match without a section
    var miss = Html("<!DOCTYPE html><style>section div p{color:#ff0000}</style><div><div><p>x</p></div></div>");
    using var d2 = new PdfDocument(new PdfReader(miss));
    Assert(!System.Text.Encoding.Latin1.GetString(d2.GetPage(1).GetContentBytes()).Contains("1 0 0 rg"), "no section ancestor: no match");
});

Test("Audit: @page margins larger than the page terminate (pdfHTML) and are ignored like Chrome (Chrome mode)", () =>
{
    const string html = "<!DOCTYPE html><style>@page{size:A4;margin:200mm}</style><p>margins eat the page</p><p>second</p>";
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var pdfHtml = Html(html, new AIAPdfEngine.Html.ConverterProperties());
    Assert(sw.ElapsedMilliseconds < 20_000, "pdfHTML mode used to loop forever (orphans planning)");
    Assert(new PdfDocument(new PdfReader(pdfHtml)).GetNumberOfPages() >= 1, "pages");
    // Chrome (measured, Chrome 131+): an @page rule that leaves no page area is ignored - default page and margins
    var chrome = Html(html);
    using var d = new PdfDocument(new PdfReader(chrome));
    Assert(d.GetNumberOfPages() == 1, "Chrome prints one page, got " + d.GetNumberOfPages());
    Assert(Text(chrome) == "margins eat the page\nsecond", Text(chrome));
    // a narrow but positive page area is kept (Chrome: margin 104mm on A4 still applies)
    var narrow = Html("<!DOCTYPE html><style>@page{size:A4;margin:10mm 100mm}</style><p>ab</p>");
    Assert(new PdfDocument(new PdfReader(narrow)).GetPage(1).GetPageSize().GetWidth() > 590, "A4 kept");
});

Test("Audit: SVG <use> expansion is bounded (billion laughs)", () =>
{
    var sb = new System.Text.StringBuilder("<!DOCTYPE html><svg width=100 height=100><defs><rect id=l0 width=1 height=1/>");
    for (int i = 1; i < 30; i++) sb.Append($"<g id=l{i}><use href='#l{i - 1}'/><use href='#l{i - 1}'/></g>");
    sb.Append("</defs><use href='#l29'/></svg><p>after</p>");
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var t = Text(Html(sb.ToString()));
    Assert(sw.ElapsedMilliseconds < 20_000 && t.Contains("after"), sw.ElapsedMilliseconds + " ms");
});

Test("Audit: LocalResourceRetriever never follows a symbolic link out of the allowed folder", () =>
{
    var root = Path.Combine(Path.GetTempPath(), "aia-audit-" + Guid.NewGuid().ToString("N"));
    var allowed = Path.Combine(root, "allowed"); var outside = Path.Combine(root, "outside");
    Directory.CreateDirectory(allowed); Directory.CreateDirectory(outside);
    try
    {
        File.WriteAllText(Path.Combine(outside, "secret.css"), "p{color:red}");
        File.WriteAllText(Path.Combine(allowed, "ok.css"), "p{color:blue}");
        try { Directory.CreateSymbolicLink(Path.Combine(allowed, "link"), outside); File.CreateSymbolicLink(Path.Combine(allowed, "file.css"), Path.Combine(outside, "secret.css")); }
        catch (Exception) { return; } // no symlink privilege (Windows without developer mode)
        var r = new AIAPdfEngine.Html.LocalResourceRetriever(allowed);
        Uri U(string rel) => new(new Uri(allowed + Path.DirectorySeparatorChar), rel);
        Assert(r.GetByteArrayByUrl(U("ok.css")) != null, "plain files load");
        Assert(r.GetByteArrayByUrl(U("link/secret.css")) == null, "directory symlink followed");
        Assert(r.GetByteArrayByUrl(U("file.css")) == null, "file symlink followed");
    }
    finally { Directory.Delete(root, true); }
});

Test("Audit: stamping an encrypted PDF opened with only the user password is refused (iText BadPasswordException)", () =>
{
    var src = Make(doc => doc.Add(new Paragraph("restricted")),
        new WriterProperties().SetStandardEncryption(System.Text.Encoding.UTF8.GetBytes("u"), System.Text.Encoding.UTF8.GetBytes("o"), EncryptionConstants.ALLOW_PRINTING, EncryptionConstants.ENCRYPTION_AES_256));
    bool threw = false;
    try { using var st = new PdfDocument(new PdfReader(src, new ReaderProperties().SetPassword("u")), new PdfWriter(new MemoryStream())); }
    catch (BadPasswordException e) { threw = e.Message == "PdfReader is not opened with owner password"; }
    Assert(threw, "the user password alone would have produced an unprotected copy");
    // the owner password and SetUnethicalReading(true) still work, and reading with the user password still works
    using (var st = new PdfDocument(new PdfReader(src, new ReaderProperties().SetPassword("o")), new PdfWriter(new MemoryStream()))) { }
    using (var st = new PdfDocument(new PdfReader(src, new ReaderProperties().SetPassword("u")).SetUnethicalReading(true), new PdfWriter(new MemoryStream()))) { }
    Assert(Text(src, "u") == "restricted", "reading");
});

Test("Audit: corrupt PNG / BMP / JPEG headers throw InvalidDataException before allocating huge buffers", () =>
{
    byte[] Png(int w, int h, byte depth, byte color, byte[] idat)
    {
        var ms = new MemoryStream();
        ms.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, 0, 8);
        void Chunk(string type, byte[] d)
        {
            var len = new[] { (byte)(d.Length >> 24), (byte)(d.Length >> 16), (byte)(d.Length >> 8), (byte)d.Length };
            ms.Write(len, 0, 4); ms.Write(System.Text.Encoding.ASCII.GetBytes(type), 0, 4); ms.Write(d, 0, d.Length); ms.Write(new byte[4], 0, 4);
        }
        Chunk("IHDR", new[] { (byte)(w >> 24), (byte)(w >> 16), (byte)(w >> 8), (byte)w, (byte)(h >> 24), (byte)(h >> 16), (byte)(h >> 8), (byte)h, depth, color, (byte)0, (byte)0, (byte)0 });
        Chunk("IDAT", idat); Chunk("IEND", Array.Empty<byte>());
        return ms.ToArray();
    }
    var tiny = Filters.FlateEncode(new byte[] { 0, 0, 0, 0 });
    var cases = new (string name, byte[] data)[]
    {
        ("65535 x 65535 from 20 bytes", Png(65535, 65535, 8, 6, tiny)),
        ("2^31-1 x 2^31-1", Png(int.MaxValue, int.MaxValue, 16, 6, tiny)),
        ("bit depth 7", Png(1, 1, 7, 2, tiny)),
        ("zero width", Png(0, 1, 8, 2, tiny)),
    };
    foreach (var (name, data) in cases)
    {
        bool ok = false;
        try { AIAPdfEngine.IO.Image.ImageDataFactory.Create(data); } catch (InvalidDataException) { ok = true; }
        Assert(ok, "PNG " + name);
    }
    var good = AIAPdfEngine.IO.Image.ImageDataFactory.Create(Png(1, 1, 8, 2, Filters.FlateEncode(new byte[] { 0, 255, 0, 0 })));
    Assert(good.GetWidth() == 1 && good.GetHeight() == 1, "a valid 1x1 PNG still decodes");
    var bmp = new byte[60]; bmp[0] = (byte)'B'; bmp[1] = (byte)'M';
    BitConverter.GetBytes(54).CopyTo(bmp, 10); BitConverter.GetBytes(40).CopyTo(bmp, 14);
    BitConverter.GetBytes(int.MaxValue).CopyTo(bmp, 18); BitConverter.GetBytes(int.MinValue).CopyTo(bmp, 22);
    BitConverter.GetBytes((short)24).CopyTo(bmp, 28);
    bool bmpOk = false;
    try { AIAPdfEngine.IO.Image.ImageDataFactory.Create(bmp); } catch (InvalidDataException) { bmpOk = true; }
    Assert(bmpOk, "BMP with int.MinValue height");
    var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F' };
    bool jpgOk = false;
    try { AIAPdfEngine.IO.Image.ImageDataFactory.Create(jpeg); } catch (InvalidDataException) { jpgOk = true; }
    Assert(jpgOk, "truncated JFIF header");
});

Test("Audit: corrupt fonts throw InvalidDataException (table outside the file, unitsPerEm 0, rule-count explosion)", () =>
{
    var src = File.ReadAllBytes(khmerFont!);
    int numTables = (src[4] << 8) | src[5];
    var bad = (byte[])src.Clone();
    bad[12 + 8] = 0x7F; // first table record's offset -> far outside the file
    bool threw = false;
    try { new TrueTypeFont(bad); } catch (InvalidDataException) { threw = true; }
    Assert(threw, "table offset outside the file");
    int head = -1;
    for (int i = 0; i < numTables; i++) if (System.Text.Encoding.ASCII.GetString(src, 12 + i * 16, 4) == "head") head = (int)((uint)(src[12 + i * 16 + 8] << 24) | (uint)(src[12 + i * 16 + 9] << 16) | (uint)(src[12 + i * 16 + 10] << 8) | src[12 + i * 16 + 11]);
    var zeroUpm = (byte[])src.Clone(); zeroUpm[head + 18] = 0; zeroUpm[head + 19] = 0;
    threw = false;
    try { new TrueTypeFont(zeroUpm); } catch (InvalidDataException) { threw = true; }
    Assert(threw, "unitsPerEm 0 would make every width NaN/infinite");
    // a GSUB whose context rule counts multiply to billions is dropped (the font still works, unshaped)
    var gsub = new byte[64];
    void W16(int o, int v) { gsub[o] = (byte)(v >> 8); gsub[o + 1] = (byte)v; }
    W16(0, 1); W16(4, 10); W16(6, 12); W16(8, 14); W16(10, 0); W16(12, 0); W16(14, 1); W16(16, 4); // 1 lookup at 18
    W16(18, 5); W16(20, 0); W16(22, 1); W16(24, 6); // type 5, 1 subtable at 24
    W16(24, 1); W16(26, 0); W16(28, 0xFFFF); // format 1, coverage 0, 65535 rule sets all pointing at offset 0 (count 1, rule 0xFFFF...)
    Assert(AIAPdfEngine.Kernel.Font.Shaping.LayoutTable.Parse(gsub, false) is var lt && (lt == null || lt.ToString() != null), "no OutOfMemoryException");
});

Test("Audit: HTML5 numeric character references (0, surrogates, > U+10FFFF, C1 codes, missing ';')", () =>
{
    var t = Text(Html("<!DOCTYPE html><p>[&#0;][&#xD800;][&#99999999999;][&#x110000;][&#128;][&#65][&#x1F600;][&amp;#65;]</p>"));
    Assert(t == "[\uFFFD][\uFFFD][\uFFFD][\uFFFD][€][A][😀][&#65;]", t);
});

Test("Audit: counter styles fall back to decimal outside their range; counters saturate like Chrome", () =>
{
    Assert(List.Number(ListNumberingType.ROMAN_UPPER, 4000) == "4000" && List.Number(ListNumberingType.ROMAN_UPPER, 3999) == "MMMCMXCIX", "roman range 1-3999");
    Assert(List.Number(ListNumberingType.ROMAN_LOWER, 0) == "0" && List.Number(ListNumberingType.ENGLISH_LOWER, 0) == "0" && List.Number(ListNumberingType.ENGLISH_UPPER, -3) == "-3", "alphabetic >= 1");
    Assert(List.Number(ListNumberingType.ENGLISH_LOWER, 27) == "aa" && List.Number(ListNumberingType.GREEK_LOWER, 0) == "0", "in range unchanged");
    var t = Text(Html("<!DOCTYPE html><ol start=2147483647><li>a</li><li>b</li></ol><ol type=I start=-5><li>x</li></ol><ol type=I start=1000000><li>r</li></ol>"));
    Assert(t == "2147483647. a\n2147483647. b\n-5. x\n1000000. r", t);
    var k = Text(Html("<!DOCTYPE html><style>p{counter-reset:c -12}p::before{content:counter(c, khmer)}</style><p>x</p>"));
    Assert(k == "-១២x", k);
});

Test("Audit: PdfFontFactory.Register / CreateRegisteredFont are safe from many threads", () =>
{
    var path = khmerFont!;
    var errors = 0;
    System.Threading.Tasks.Parallel.For(0, 200, i =>
    {
        try { PdfFontFactory.Register(path, "audit-" + i); _ = PdfFontFactory.IsRegistered("audit-" + (i / 2)); PdfFontFactory.CreateRegisteredFont("audit-" + i); }
        catch (Exception) { System.Threading.Interlocked.Increment(ref errors); }
    });
    Assert(errors == 0, errors + " threads failed");
});

Test("Audit: nested flex boxes and inline-blocks lay out in polynomial time (each level was laid out twice)", () =>
{
    foreach (var open in new[] { "<div style='display:flex'>", "<span style='display:inline-block'>" })
    {
        string html = "<!DOCTYPE html><body>" + string.Concat(Enumerable.Repeat(open, 60)) + "deep text";
        var sw = System.Diagnostics.Stopwatch.StartNew();
        // before the fix: 24 nested flex boxes took minutes, 20 inline-blocks more than a minute
        var t = System.Threading.Tasks.Task.Run(() => { Html(html); return Text(Html(html, new AIAPdfEngine.Html.ConverterProperties())); });
        Assert(t.Wait(60000), open + ": 60 levels did not finish within 60 s");
        Assert(t.Result.Contains("deep text"), t.Result);
        Console.WriteLine($"        {open} ×60: {sw.ElapsedMilliseconds} ms (both modes)");
    }
});

Test("Audit: deep HTML on a small-stack thread (IIS: 256 KB) throws InsufficientExecutionStackException, never a stack overflow", () =>
{
    Exception? error = null; byte[]? small = null;
    var th = new System.Threading.Thread(() =>
    {
        try
        {
            // a normal document still converts on a 256 KB stack
            small = Html("<!DOCTYPE html><body>" + string.Concat(Enumerable.Repeat("<div><table><tr><td>", 5)) + "ok");
            // 500 nested tables: a StackOverflowException here would end the whole process (it cannot be caught)
            Html("<!DOCTYPE html><body>" + string.Concat(Enumerable.Repeat("<table><tr><td>", 500)) + "x");
        }
        catch (Exception e) { error = e; }
    }, 256 * 1024);
    th.Start(); th.Join();
    Assert(small != null && Text(small).Contains("ok"), "a shallow document converts on a 256 KB stack");
    Assert(error is InsufficientExecutionStackException, "expected InsufficientExecutionStackException, got " + (error?.GetType().Name ?? "no exception"));
});

Test("Audit: EAN-13 accepts 12 digits or 13 with the right check digit; anything else throws ArgumentException", () =>
{
    string Bars(string code)
    {
        var ms = new MemoryStream();
        using (var pdf = new PdfDocument(new PdfWriter(ms)))
        {
            var b = new BarcodeEAN(pdf); b.SetCode(code);
            new PdfCanvas(pdf.AddNewPage()).AddXObjectAt(b.CreateFormXObject(null, null, pdf), 10, 10);
        }
        return Text(ms.ToArray());
    }
    // 590123412345 → check digit 7 (GS1 example); both forms draw the same code
    Bars("590123412345"); Bars("5901234123457");
    Assert(BarcodeEAN.CalculateEANParity("590123412345") == 7, "check digit");
    // before: letters became zeros, short codes were padded, long ones cut, a wrong check digit silently replaced
    foreach (var bad in new[] { "", "12345", "abcdefghijkl", "59012341234X", "5901234123458", "12345678901234567", "٥٩٠١٢٣٤١٢٣٤٥", " 590123412345" })
    {
        bool threw = false;
        try { Bars(bad); } catch (ArgumentException) { threw = true; }
        Assert(threw, "accepted invalid EAN-13 \"" + bad + "\"");
    }
});

// ---- external files ---------------------------------------------------------------------------------
if (args.Length > 0 && Directory.Exists(args[0]))
{
    string? pwd = args.Length > 1 ? args[1] : null;
    Console.WriteLine($"\nExternal files in {args[0]}");
    var outDir = Path.Combine(Path.GetTempPath(), "aiapdfengine-tests");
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

sealed class RecordingRetriever : AIAPdfEngine.Html.IResourceRetriever
{
    private readonly List<Uri> _seen;
    public RecordingRetriever(List<Uri> seen) => _seen = seen;
    public byte[]? GetByteArrayByUrl(Uri url) { _seen.Add(url); return null; }
}

sealed class GraphicsCollector : ITextExtractionStrategy, IGraphicsListener
{
    public readonly List<PathRenderInfo> Paths = new();
    public readonly List<ImageRenderInfo> Images = new();
    public void EventOccurred(TextChunk chunk) { }
    public string GetResultantText() => "";
    public void PathPainted(PathRenderInfo info) => Paths.Add(info);
    public void ImageRendered(ImageRenderInfo info) => Images.Add(info);
}

/// <summary>Test-only MD5/RC4 for the legacy security handler code paths. Not part of the library.</summary>
sealed class TestLegacyAlgorithms : ILegacyEncryptionAlgorithms
{
    public byte[] Md5(byte[] data) { using var md5 = System.Security.Cryptography.MD5.Create(); return md5.ComputeHash(data); }
    public byte[] Rc4(byte[] key, byte[] data)
    {
        var s = new byte[256];
        for (int i = 0; i < 256; i++) s[i] = (byte)i;
        for (int i = 0, j = 0; i < 256; i++) { j = (j + s[i] + key[i % key.Length]) & 255; (s[i], s[j]) = (s[j], s[i]); }
        var r = new byte[data.Length];
        for (int n = 0, i = 0, j = 0; n < data.Length; n++)
        { i = (i + 1) & 255; j = (j + s[i]) & 255; (s[i], s[j]) = (s[j], s[i]); r[n] = (byte)(data[n] ^ s[(s[i] + s[j]) & 255]); }
        return r;
    }
}
