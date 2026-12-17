// Adversarial audit harness for AIAPdfEngine. Each case runs in its own process (driver: run.sh) with a timeout and a
// GC heap limit, so hangs, stack overflows and memory bombs are observable. Prints "RESULT <case> <status> <detail>".
using System.Diagnostics;
using System.Text;
using AIAPdfEngine.Barcodes;
using AIAPdfEngine.Html;
using AIAPdfEngine.IO.Image;
using AIAPdfEngine.Kernel.Colors;
using AIAPdfEngine.Kernel.Font;
using AIAPdfEngine.Kernel.Geom;
using AIAPdfEngine.Kernel.Parser;
using AIAPdfEngine.Kernel.Pdf;
using AIAPdfEngine.Kernel.Pdf.Canvas;
using AIAPdfEngine.Kernel.Utils;
using AIAPdfEngine.Kernel.Crypto;
using AIAPdfEngine.Layout;
using AIAPdfEngine.Layout.Element;
using AIAPdfEngine.Svg.Converter;

// the repository root: the first folder above the binary that holds AIAPdfEngine.sln
string Root = AppContext.BaseDirectory;
while (!File.Exists(Path.Combine(Root, "AIAPdfEngine.sln"))) Root = Path.GetDirectoryName(Root.TrimEnd(Path.DirectorySeparatorChar)) ?? throw new Exception("repository root not found");
string Fonts = Path.Combine(Root, "samples/AIAPdfEngine.Demo/assets/fonts");
string Out = Path.Combine(AppContext.BaseDirectory, "out");
Directory.CreateDirectory(Out);

var cases = new Dictionary<string, Func<string>>();
void C(string name, Func<string> f) => cases[name] = f;

// ---------- helpers ----------
byte[] Html(string html, bool chrome = false, ConverterProperties p = null)
{
    p ??= new ConverterProperties();
    if (chrome) p.SetRenderingMode(HtmlRenderingMode.Chrome);
    var ms = new MemoryStream();
    HtmlConverter.ConvertToPdf(html, ms, p);
    return ms.ToArray();
}
string Check(byte[] pdf, string name)
{
    File.WriteAllBytes(Path.Combine(Out, name + ".pdf"), pdf);
    using var d = new PdfDocument(new PdfReader(pdf));
    int n = d.GetNumberOfPages();
    var sb = new StringBuilder();
    for (int i = 1; i <= Math.Min(n, 3); i++) sb.Append(PdfTextExtractor.GetTextFromPage(d.GetPage(i)));
    var raw = Encoding.Latin1.GetString(pdf);
    var nan = raw.Contains("NaN") || raw.Contains("Infinity") || raw.Contains("∞");
    return $"pages={n} bytes={pdf.Length} nanTokens={nan} text={Trunc(sb.ToString())}";
}
string Content(byte[] pdf) { using var d = new PdfDocument(new PdfReader(pdf)); return Encoding.Latin1.GetString(d.GetPage(1).GetContentBytes()); }
string Trunc(string s) => (s.Length > 80 ? s.Substring(0, 80) + "…" : s).Replace("\n", "\\n");
byte[] Layout(Action<Document> build)
{
    var ms = new MemoryStream();
    using (var pdf = new PdfDocument(new PdfWriter(ms)))
    using (var doc = new Document(pdf)) build(doc);
    return ms.ToArray();
}
byte[] SamplePdf()
{
    return Html("<!DOCTYPE html><html><head><title>t</title></head><body><h1>Title</h1><p>Hello <b>world</b></p><table border=1><tr><td>a</td><td>b</td></tr></table><img src='data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=='></body></html>");
}
string Pdf(byte[] data)
{
    using var d = new PdfDocument(new PdfReader(data));
    var sb = new StringBuilder();
    for (int i = 1; i <= d.GetNumberOfPages(); i++) sb.Append(PdfTextExtractor.GetTextFromPage(d.GetPage(i)));
    return $"pages={d.GetNumberOfPages()} text={Trunc(sb.ToString())}";
}
string Nest(string open, string close, int n) => string.Concat(Enumerable.Repeat(open, n)) + "x" + string.Concat(Enumerable.Repeat(close, n));
byte[] MinimalPdf(string extraObjects, string catalogExtra = "", string trailerExtra = "", bool xref = true)
{
    // hand-built PDF; object offsets computed
    var objs = new List<string>
    {
        "<< /Type /Catalog /Pages 2 0 R " + catalogExtra + " >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R /Resources << /Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >> >> >>",
        "<< /Length 30 >>\nstream\nBT /F1 12 Tf 10 10 Td (Hi) Tj ET\nendstream",
    };
    foreach (var e in extraObjects.Split("|||", StringSplitOptions.RemoveEmptyEntries)) objs.Add(e);
    var sb = new StringBuilder("%PDF-1.7\n");
    var offs = new List<int>();
    for (int i = 0; i < objs.Count; i++) { offs.Add(sb.Length); sb.Append($"{i + 1} 0 obj\n{objs[i]}\nendobj\n"); }
    int x = sb.Length;
    if (xref)
    {
        sb.Append($"xref\n0 {objs.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offs) sb.Append($"{o:D10} 00000 n \n");
    }
    sb.Append($"trailer\n<< /Size {objs.Count + 1} /Root 1 0 R {trailerExtra} >>\nstartxref\n{x}\n%%EOF\n");
    return Encoding.Latin1.GetBytes(sb.ToString());
}

// ================= PDF READER / SECURITY (untrusted input) =================
C("reader_fuzz_bitflip", () =>
{
    var src = SamplePdf();
    var rnd = new Random(12345);
    var types = new Dictionary<string, int>();
    int ok = 0;
    var sw = Stopwatch.StartNew();
    for (int it = 0; it < 3000; it++)
    {
        var b = (byte[])src.Clone();
        int flips = rnd.Next(1, 20);
        for (int k = 0; k < flips; k++) b[rnd.Next(b.Length)] = (byte)rnd.Next(256);
        if (rnd.Next(4) == 0) Array.Resize(ref b, rnd.Next(b.Length));
        var t0 = sw.ElapsedMilliseconds;
        try { Pdf(b); ok++; }
        catch (Exception e) { var k = e.GetType().Name; types[k] = types.GetValueOrDefault(k) + 1; if (k is "NullReferenceException" or "IndexOutOfRangeException" or "ArgumentOutOfRangeException" or "InvalidCastException" or "OverflowException" or "KeyNotFoundException" or "ArgumentException") File.WriteAllBytes(Path.Combine(Out, $"fuzz_{k}_{it}.pdf"), b); }
        if (sw.ElapsedMilliseconds - t0 > 3000) { File.WriteAllBytes(Path.Combine(Out, $"fuzz_slow_{it}.pdf"), b); types["SLOW"] = types.GetValueOrDefault("SLOW") + 1; }
    }
    return $"ok={ok} " + string.Join(" ", types.OrderByDescending(k => k.Value).Select(k => $"{k.Key}={k.Value}"));
});
C("reader_fuzz_scanner", () =>
{
    var src = SamplePdf();
    var rnd = new Random(777);
    var types = new Dictionary<string, int>();
    for (int it = 0; it < 2000; it++)
    {
        var b = (byte[])src.Clone();
        for (int k = 0; k < rnd.Next(1, 30); k++) b[rnd.Next(b.Length)] = (byte)rnd.Next(256);
        try { PdfSecurityScanner.FindDangerousFeatures(b); types["ok"] = types.GetValueOrDefault("ok") + 1; }
        catch (Exception e) { types[e.GetType().Name] = types.GetValueOrDefault(e.GetType().Name) + 1; File.WriteAllBytes(Path.Combine(Out, $"scan_{e.GetType().Name}_{it}.pdf"), b); }
    }
    return string.Join(" ", types.Select(k => $"{k.Key}={k.Value}"));
});
C("reader_prev_loop", () =>
{
    var b = Encoding.Latin1.GetString(MinimalPdf(""));
    int sx = b.LastIndexOf("startxref\n") + 10; int x = int.Parse(b.Substring(sx, b.IndexOf('\n', sx) - sx));
    b = b.Replace("/Root 1 0 R ", $"/Root 1 0 R /Prev {x} ");
    return Pdf(Encoding.Latin1.GetBytes(b));
});
C("reader_deep_arrays", () => Pdf(MinimalPdf(Nest("[", "]", 200000).Replace("x", "1"))));
C("reader_deep_dicts", () => Pdf(MinimalPdf(Nest("<< /A ", " >>", 100000).Replace("x", "1"))));
C("reader_pages_cycle", () =>
{
    var b = Encoding.Latin1.GetString(MinimalPdf("")).Replace("/Kids [3 0 R]", "/Kids [3 0 R 2 0 R]");
    return Pdf(Encoding.Latin1.GetBytes(b));
});
C("reader_flate_bomb", () =>
{
    // 1 GB of zeros compressed
    var ms = new MemoryStream();
    using (var z = new System.IO.Compression.ZLibStream(ms, System.IO.Compression.CompressionLevel.SmallestSize, true))
    { var zero = new byte[1 << 20]; for (int i = 0; i < 1024; i++) z.Write(zero); }
    var comp = ms.ToArray();
    var head = Encoding.Latin1.GetBytes($"<< /Length {comp.Length} /Filter /FlateDecode >>\nstream\n");
    // put the bomb as the page content stream
    var pdf = Encoding.Latin1.GetString(MinimalPdf("")).Replace("/Contents 4 0 R", "/Contents 5 0 R");
    int idx = pdf.LastIndexOf("xref\n");
    var pre = Encoding.Latin1.GetBytes(pdf.Substring(0, idx));
    var obj5 = new MemoryStream(); obj5.Write(Encoding.Latin1.GetBytes("5 0 obj\n")); obj5.Write(head); obj5.Write(comp); obj5.Write(Encoding.Latin1.GetBytes("\nendstream\nendobj\n"));
    var full = pre.Concat(obj5.ToArray()).Concat(Encoding.Latin1.GetBytes("trailer\n<< /Size 6 /Root 1 0 R >>\n%%EOF\n")).ToArray(); // no xref -> repair
    var sw = Stopwatch.StartNew();
    var r = Pdf(full);
    return r + $" ms={sw.ElapsedMilliseconds} peakMB={Process.GetCurrentProcess().PeakWorkingSet64 >> 20}";
});
C("reader_scanner_flate_bomb", () =>
{
    var ms = new MemoryStream();
    using (var z = new System.IO.Compression.ZLibStream(ms, System.IO.Compression.CompressionLevel.SmallestSize, true))
    { var zero = new byte[1 << 20]; for (int i = 0; i < 1024; i++) z.Write(zero); }
    var comp = ms.ToArray();
    var pdf = Encoding.Latin1.GetString(MinimalPdf("")).Replace("/Contents 4 0 R", "/Contents 5 0 R");
    int idx = pdf.LastIndexOf("xref\n");
    var o = new MemoryStream(); o.Write(Encoding.Latin1.GetBytes(pdf.Substring(0, idx) + $"5 0 obj\n<< /Length {comp.Length} /Filter /FlateDecode >>\nstream\n")); o.Write(comp); o.Write(Encoding.Latin1.GetBytes("\nendstream\nendobj\ntrailer\n<< /Size 6 /Root 1 0 R >>\n%%EOF\n"));
    var r = PdfSecurityScanner.FindDangerousFeatures(o.ToArray());
    return string.Join(";", r) + $" peakMB={Process.GetCurrentProcess().PeakWorkingSet64 >> 20}";
});
C("reader_huge_length", () => Pdf(Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(MinimalPdf("")).Replace("<< /Length 30 >>", "<< /Length 2147483647 >>"))));
C("reader_negative_length", () => Pdf(Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(MinimalPdf("")).Replace("<< /Length 30 >>", "<< /Length -5 >>"))));
C("reader_objstm_bad", () =>
{
    var pdf = MinimalPdf("<< /Type /ObjStm /N 2147483647 /First -10 /Length 5 >>\nstream\n1 0 2\nendstream");
    return Pdf(pdf);
});
C("reader_self_ref", () => Pdf(MinimalPdf("<< /A 5 0 R /B [5 0 R] >>")));
C("reader_xobject_recursion", () =>
{
    var pdf = Encoding.Latin1.GetString(MinimalPdf("<< /Type /XObject /Subtype /Form /BBox [0 0 10 10] /Resources << /XObject << /X 5 0 R >> >> /Length 7 >>\nstream\n/X Do  \nendstream"));
    pdf = pdf.Replace("/Resources << /Font", "/Resources << /XObject << /X 5 0 R >> /Font").Replace("<< /Length 30 >>\nstream\nBT /F1 12 Tf 10 10 Td (Hi) Tj ET", "<< /Length 30 >>\nstream\n/X Do BT /F1 12 Tf 10 10 Td(Hi)Tj");
    return Pdf(Encoding.Latin1.GetBytes(pdf));
});
C("reader_empty", () => Pdf(Array.Empty<byte>()));
C("reader_garbage", () => Pdf(Encoding.Latin1.GetBytes("%PDF-1.4\n" + new string('x', 100000))));
C("reader_big_xref_count", () =>
{
    var b = Encoding.Latin1.GetString(MinimalPdf("")).Replace("xref\n0 5", "xref\n0 2000000000");
    return Pdf(Encoding.Latin1.GetBytes(b));
});
C("reader_xrefstream_w_huge", () =>
{
    var data = "<< /Type /XRef /Size 6 /W [4 2147483647 4] /Root 1 0 R /Length 3 >>\nstream\nabc\nendstream";
    var pdf = MinimalPdf(data, xref: false);
    var s = Encoding.Latin1.GetString(pdf);
    int off = s.IndexOf("5 0 obj");
    s = s.Substring(0, s.IndexOf("trailer")) + $"startxref\n{off}\n%%EOF\n";
    return Pdf(Encoding.Latin1.GetBytes(s));
});
C("reader_ascii85_hex_bad", () => Pdf(MinimalPdf("<< /Length 6 /Filter [/ASCIIHexDecode /ASCII85Decode /LZWDecode /RunLengthDecode] >>\nstream\nzzzzzz\nendstream").Concat(Array.Empty<byte>()).ToArray()));
C("reader_predictor_bad", () =>
{
    var ms = new MemoryStream();
    using (var z = new System.IO.Compression.ZLibStream(ms, System.IO.Compression.CompressionLevel.Optimal, true)) z.Write(new byte[100]);
    var comp = ms.ToArray();
    var s = Encoding.Latin1.GetString(MinimalPdf("")).Replace("/Contents 4 0 R", "/Contents 5 0 R");
    int idx = s.LastIndexOf("xref\n");
    var o = new MemoryStream(); o.Write(Encoding.Latin1.GetBytes(s.Substring(0, idx) + $"5 0 obj\n<< /Length {comp.Length} /Filter /FlateDecode /DecodeParms << /Predictor 15 /Columns 2147483647 /Colors 100 /BitsPerComponent 16 >> >>\nstream\n")); o.Write(comp); o.Write(Encoding.Latin1.GetBytes("\nendstream\nendobj\ntrailer\n<< /Size 6 /Root 1 0 R >>\n%%EOF\n"));
    return Pdf(o.ToArray());
});
C("reader_bad_password_encrypt", () =>
{
    var ms = new MemoryStream();
    using (var pdf = new PdfDocument(new PdfWriter(ms, new WriterProperties().SetStandardEncryption(Encoding.UTF8.GetBytes("u"), Encoding.UTF8.GetBytes("o"), 0, EncryptionConstants.ENCRYPTION_AES_256))))
    using (var d = new Document(pdf)) d.Add(new Paragraph("secret"));
    try { using var r = new PdfDocument(new PdfReader(ms.ToArray(), new ReaderProperties().SetPassword(Encoding.UTF8.GetBytes("wrong")))); return "OPENED WITH WRONG PASSWORD"; }
    catch (AIAPdfEngine.Kernel.Exceptions.BadPasswordException) { }
    using var r2 = new PdfDocument(new PdfReader(ms.ToArray(), new ReaderProperties().SetPassword(Encoding.UTF8.GetBytes("o"))));
    var t = PdfTextExtractor.GetTextFromPage(r2.GetPage(1));
    using var r3 = new PdfDocument(new PdfReader(ms.ToArray(), new ReaderProperties().SetPassword(Encoding.UTF8.GetBytes("u"))));
    return "owner+user ok text=" + t;
});
C("encrypt_unicode_long_password", () =>
{
    var pw = "ពាក្យសម្ងាត់" + new string('p', 300);
    var ms = new MemoryStream();
    using (var pdf = new PdfDocument(new PdfWriter(ms, new WriterProperties().SetStandardEncryption(Encoding.UTF8.GetBytes(pw), Encoding.UTF8.GetBytes("owner"), 0, EncryptionConstants.ENCRYPTION_AES_256))))
    using (var d = new Document(pdf)) d.Add(new Paragraph("secret"));
    File.WriteAllBytes(Path.Combine(Out, "unicodepw.pdf"), ms.ToArray());
    using var r = new PdfDocument(new PdfReader(ms.ToArray(), new ReaderProperties().SetPassword(Encoding.UTF8.GetBytes(pw))));
    return "reopened: " + PdfTextExtractor.GetTextFromPage(r.GetPage(1));
});
C("encrypt_empty_user_password", () =>
{
    var ms = new MemoryStream();
    using (var pdf = new PdfDocument(new PdfWriter(ms, new WriterProperties().SetStandardEncryption(Array.Empty<byte>(), Encoding.UTF8.GetBytes("owner"), EncryptionConstants.ALLOW_PRINTING, EncryptionConstants.ENCRYPTION_AES_256))))
    using (var d = new Document(pdf)) d.Add(new Paragraph("open without password"));
    File.WriteAllBytes(Path.Combine(Out, "emptypw.pdf"), ms.ToArray());
    using var r = new PdfDocument(new PdfReader(ms.ToArray()));
    return "opened without password: " + PdfTextExtractor.GetTextFromPage(r.GetPage(1));
});
C("encrypt_null_owner", () =>
{
    var ms = new MemoryStream();
    using (var pdf = new PdfDocument(new PdfWriter(ms, new WriterProperties().SetStandardEncryption(Encoding.UTF8.GetBytes("u"), null, EncryptionConstants.ALLOW_PRINTING, EncryptionConstants.ENCRYPTION_AES_256))))
    using (var d = new Document(pdf)) d.Add(new Paragraph("x"));
    File.WriteAllBytes(Path.Combine(Out, "nullowner.pdf"), ms.ToArray());
    // the owner password must not be empty/known: try empty owner password
    try { using var r = new PdfDocument(new PdfReader(ms.ToArray(), new ReaderProperties().SetPassword(Array.Empty<byte>()))); return "OPENED WITH EMPTY PASSWORD (owner pw empty?)"; }
    catch (Exception e) { return "empty pw refused: " + e.GetType().Name; }
});
C("stamp_encrypted_roundtrip", () =>
{
    var ms = new MemoryStream();
    using (var pdf = new PdfDocument(new PdfWriter(ms, new WriterProperties().SetStandardEncryption(Encoding.UTF8.GetBytes("u"), Encoding.UTF8.GetBytes("o"), 0, EncryptionConstants.ENCRYPTION_AES_256))))
    using (var d = new Document(pdf)) d.Add(new Paragraph("stamp me"));
    var outMs = new MemoryStream();
    using (var st = new PdfDocument(new PdfReader(ms.ToArray(), new ReaderProperties().SetPassword(Encoding.UTF8.GetBytes("o"))), new PdfWriter(outMs))) { }
    var raw = Encoding.Latin1.GetString(outMs.ToArray());
    File.WriteAllBytes(Path.Combine(Out, "stamped.pdf"), outMs.ToArray());
    bool enc = raw.Contains("/Encrypt");
    string t;
    try { using var r = new PdfDocument(new PdfReader(outMs.ToArray(), new ReaderProperties().SetPassword(Encoding.UTF8.GetBytes("u")))); t = PdfTextExtractor.GetTextFromPage(r.GetPage(1)); }
    catch (Exception e) { t = "reopen failed " + e.GetType().Name + " " + e.Message; }
    return $"stampedStillEncrypted={enc} text={t}";
});

// ================= HTML PARSER / CSS (untrusted-ish templates) =================
C("html_deep_div_2000", () => Check(Html("<!DOCTYPE html><body>" + Nest("<div>", "</div>", 2000) + "</body>"), "deep2000"));
C("html_deep_div_20000", () => Check(Html("<!DOCTYPE html><body>" + Nest("<div>", "</div>", 20000) + "</body>"), "deep20000"));
C("html_deep_span_20000", () => Check(Html("<!DOCTYPE html><body><p>" + Nest("<span>", "</span>", 20000) + "</p></body>"), "deepspan"));
C("html_deep_table_300", () => Check(Html("<!DOCTYPE html><body>" + Nest("<table><tr><td>", "</td></tr></table>", 300) + "</body>"), "deeptable"));
C("html_unclosed_b_20000", () => Check(Html("<!DOCTYPE html><body><p>" + string.Concat(Enumerable.Repeat("<b>a", 20000)) + "</p></body>"), "unclosedb"));
C("html_empty", () => Check(Html(""), "empty"));
foreach (var (nm, open) in new[] { ("flex", "<div style='display:flex'>"), ("grid", "<div style='display:grid'>"), ("ib", "<span style='display:inline-block'>"), ("tbl2", "<table><tr><td>a</td><td>") })
{
    C("html_nested_" + nm + "_200", () => Check(Html("<!DOCTYPE html><body>" + string.Concat(Enumerable.Repeat(open, 200)) + "deep"), "nested" + nm));
    C("html_nested_" + nm + "_200_chrome", () => Check(Html("<!DOCTYPE html><body>" + string.Concat(Enumerable.Repeat(open, 200)) + "deep", true), "nested" + nm + "c"));
}
foreach (var (nm, open) in new[] { ("div", "<div>"), ("table", "<table><tr><td>"), ("li", "<ul><li>"), ("span", "<div style='padding:1px'><span>") })
    C("html_small_stack_" + nm, () =>
    {
        // IIS request threads have 256 KB of stack: deep HTML must end in a catchable exception, never a process crash
        Exception? err = null;
        var th = new Thread(() => { try { Html("<!DOCTYPE html><body>" + string.Concat(Enumerable.Repeat(open, 600)) + "x"); } catch (Exception e) { err = e; } }, 256 * 1024);
        th.Start(); th.Join();
        if (err != null && err is not InsufficientExecutionStackException) throw err;
        return "small stack: " + (err?.GetType().Name ?? "converted");
    });

C("html_null", () => Check(Html(null), "null"));
C("html_only_text", () => Check(Html("just text"), "onlytext"));
C("css_var_cycle", () => Check(Html("<!DOCTYPE html><style>:root{--a:var(--b);--b:var(--a)} p{color:var(--a);width:var(--a)}</style><p>cycle</p>"), "varcycle"));
C("css_var_exponential", () =>
{
    var sb = new StringBuilder(":root{--v0:x;");
    for (int i = 1; i < 40; i++) sb.Append($"--v{i}:var(--v{i - 1}) var(--v{i - 1});");
    sb.Append("} p{font-family:var(--v39)}");
    return Check(Html("<!DOCTYPE html><style>" + sb + "</style><p>bomb</p>"), "varbomb");
});
C("css_calc_div0_nan", () => Check(Html("<!DOCTYPE html><div style='width:calc(100px/0);height:calc(1px*1e40);margin-left:calc(0px/0);font-size:calc(10px/0)'>nan</div><p style='line-height:calc(1/0)'>x</p>"), "calcnan"));
C("css_calc_div0_nan_chrome", () => Check(Html("<!DOCTYPE html><div style='width:calc(100px/0);height:calc(1px*1e40);margin-left:calc(0px/0);font-size:calc(10px/0)'>nan</div><p style='line-height:calc(1/0)'>x</p>", true), "calcnanc"));
C("css_huge_values", () => Check(Html("<!DOCTYPE html><div style='width:1e30px;padding:1e20px;border:1e10px solid red;font-size:1e9px;letter-spacing:1e9px'>huge</div>"), "huge"));
C("css_huge_values_chrome", () => Check(Html("<!DOCTYPE html><div style='width:1e30px;padding:1e20px;border:1e10px solid red;font-size:1e9px;letter-spacing:1e9px'>huge</div>", true), "hugec"));
C("css_font_size_zero", () => Check(Html("<!DOCTYPE html><p style='font-size:0'>zero size text</p><p>after</p>"), "fs0"));
C("css_negative_everything", () => Check(Html("<!DOCTYPE html><div style='width:-100px;height:-5px;margin:-1000px;line-height:-2;font-size:-4px;border-spacing:-3px'>neg</div><p>visible</p>"), "neg"));
C("css_line_height_zero_many_lines", () => Check(Html("<!DOCTYPE html><p style='line-height:0'>" + string.Concat(Enumerable.Repeat("word ", 5000)) + "</p>"), "lh0"));
C("css_bg_tiny_repeat", () => Check(Html("<!DOCTYPE html><div style=\"height:1000px;background-image:url('data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==');background-size:0.01px 0.01px;background-repeat:repeat\">tiny</div>"), "bgtiny"));
C("css_selector_pathological", () =>
{
    var sel = string.Concat(Enumerable.Repeat("div ", 300));
    var body = Nest("<div>", "</div>", 300);
    return Check(Html("<!DOCTYPE html><style>" + sel + "{color:red} " + string.Concat(Enumerable.Repeat(":not(", 500)) + "p" + new string(')', 500) + "{color:blue}</style><body>" + body + "</body>"), "selpath");
});
C("css_unterminated", () => Check(Html("<!DOCTYPE html><style>p{color:red; /* open comment p{ \"unterminated string</style><p>text</p>"), "cssunterm"));
C("css_import_self", () =>
{
    var dir = Path.Combine(Out, "imp"); Directory.CreateDirectory(dir);
    File.WriteAllText(Path.Combine(dir, "a.css"), "@import 'b.css'; p{color:red}");
    File.WriteAllText(Path.Combine(dir, "b.css"), "@import 'a.css'; p{font-weight:bold}");
    return Check(Html("<!DOCTYPE html><link rel=stylesheet href='a.css'><p>import cycle</p>", false, new ConverterProperties().SetBaseUri(dir)), "importcycle");
});
C("html_colspan_huge", () => Check(Html("<!DOCTYPE html><table border=1><tr><td colspan=100000>a</td></tr><tr><td>b</td></tr></table>"), "colspan"));
C("html_rowspan_huge", () => Check(Html("<!DOCTYPE html><table border=1><tr><td rowspan=100000>a</td><td>x</td></tr><tr><td>b</td></tr></table>"), "rowspan"));
C("html_colspan_huge_chrome", () => Check(Html("<!DOCTYPE html><table border=1><tr><td colspan=100000>a</td></tr><tr><td>b</td></tr></table>", true), "colspanc"));
C("html_cols_many", () => Check(Html("<!DOCTYPE html><table border=1><tr>" + string.Concat(Enumerable.Repeat("<td>c</td>", 3000)) + "</tr></table>"), "cols3000"));
C("html_empty_table_variants", () => Check(Html("<!DOCTYPE html><table></table><table><tr></tr></table><table><tr><td></td></tr></table><table><thead><tr><th>h</th></tr></thead></table><p>after</p>"), "emptytables"));
C("html_row_taller_than_page", () => Check(Html("<!DOCTYPE html><table border=1><tr><td>top</td></tr><tr><td><div style='height:3000px'>tall cell</div>end</td></tr><tr><td>bottom</td></tr></table><p>AFTER</p>"), "tallrow"));
C("html_row_taller_than_page_chrome", () => Check(Html("<!DOCTYPE html><table border=1><tr><td>top</td></tr><tr><td><div style='height:3000px'>tall cell</div>end</td></tr><tr><td>bottom</td></tr></table><p>AFTER</p>", true), "tallrowc"));
C("html_img_taller_than_page", () => Check(Html("<!DOCTYPE html><p>before</p><img style='width:100px;height:5000px' src='data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=='><p>AFTER</p>"), "tallimg"));
C("html_inline_block_taller", () => Check(Html("<!DOCTYPE html><p>a <span style='display:inline-block;height:4000px;width:10px;background:red'></span> b</p><p>AFTER</p>"), "tallib"));
C("html_pre_many_lines", () => Check(Html("<!DOCTYPE html><pre>" + string.Join("\n", Enumerable.Range(0, 20000).Select(i => "line " + i)) + "</pre><p>END</p>"), "pre20000"));
C("html_long_word", () => Check(Html("<!DOCTYPE html><p>" + new string('W', 200000) + "</p><p>END</p>"), "longword"));
C("html_long_word_chrome", () => Check(Html("<!DOCTYPE html><p>" + new string('W', 200000) + "</p><p>END</p>", true), "longwordc"));
C("html_long_khmer_word", () =>
{
    var kh = string.Concat(Enumerable.Repeat("ក្រុមហ៊ុនធានារ៉ាប់រង", 3000));
    var sw = Stopwatch.StartNew();
    var r = Check(Html("<!DOCTYPE html><p>" + kh + "</p><p>END</p>"), "longkh");
    return r + " ms=" + sw.ElapsedMilliseconds;
});
C("html_khmer_noise", () =>
{
    var rnd = new Random(5);
    var sb = new StringBuilder();
    for (int i = 0; i < 20000; i++) sb.Append((char)rnd.Next(0x1780, 0x1800));
    var r = Check(Html("<!DOCTYPE html><p>" + sb + "</p>"), "khnoise");
    return r;
});
C("html_surrogates", () => Check(Html("<!DOCTYPE html><p>emoji 😀👩‍👩‍👧 lone \ud800 high \udc00 low 𝄞 end</p>"), "surr"));
C("html_control_chars", () => Check(Html("<!DOCTYPE html><p>a\u0000b\u0001c\u0008d\u000Be\u001Ff\uFFFEg\uFFFFh</p><title>t\u0000(x)\\</title>"), "ctrl"));
C("html_rtl", () => Check(Html("<!DOCTYPE html><p dir=rtl>مرحبا بالعالم שלום</p>"), "rtl"));
C("html_tabs_spaces", () => Check(Html("<!DOCTYPE html><p>a\t\t\tb      c\r\n\r\nd</p><pre>a\tb\t\tc</pre>"), "tabs"));
C("html_counter_page_overflow", () => Check(Html("<!DOCTYPE html><style>@page{@bottom-center{content:counter(page) ' / ' counter(pages)}}</style>" + string.Concat(Enumerable.Repeat("<p style='page-break-after:always'>p</p>", 300))), "pages300"));
C("html_page_size_weird", () => Check(Html("<!DOCTYPE html><style>@page{size:0 0;margin:500mm}</style><p>tiny page</p>"), "pagesize0"));
C("pm_w0", () => Check(Html("<!DOCTYPE html><style>@page{size:A4;margin:10mm 120mm}</style><p>margins eat the page</p><p>second</p>"), "pmw0"));
C("pm_h0", () => Check(Html("<!DOCTYPE html><style>@page{size:A4;margin:160mm 10mm}</style><p>margins eat the page</p><p>second</p>"), "pmh0"));
C("pm_both0", () => Check(Html("<!DOCTYPE html><style>@page{size:A4;margin:150mm 120mm}</style><p>m</p>"), "pmb0"));
C("pm_hneg", () => Check(Html("<!DOCTYPE html><style>@page{size:A4;margin:200mm 10mm}</style><p>m</p>"), "pmhneg"));
C("pm_200_one", () => Check(Html("<!DOCTYPE html><style>@page{size:A4;margin:200mm}</style><p>m</p>"), "pm200a"));
C("pm_200_two", () => Check(Html("<!DOCTYPE html><style>@page{size:A4;margin:200mm}</style><p>margins eat</p>"), "pm200b"));
C("pdfhtml_tall_row_in_padded_box", () => Check(Html("<!DOCTYPE html><div style='padding:60px;border:1px solid'><p>intro</p><div style='height:1000px;background:#ccc;display:inline-block;width:100px'></div><p>after</p></div>"), "tallpad"));
C("pdfhtml_tall_table_row_in_padded_box", () => Check(Html("<!DOCTYPE html><div style='padding:60px'><p>intro</p><table><tr><td style='height:700px'>tall</td></tr></table><p>after</p></div>"), "tallpadtr"));
C("html_page_margin_bigger_than_page", () => Check(Html("<!DOCTYPE html><style>@page{size:A4;margin:200mm}</style><p>margins eat the page</p><p>second</p>"), "bigmargin"));
C("html_page_margin_bigger_than_page_chrome", () => Check(Html("<!DOCTYPE html><style>@page{size:A4;margin:200mm}</style><p>margins eat the page</p><p>second</p>", true), "bigmarginc"));
C("html_float_storm", () => Check(Html("<!DOCTYPE html><div style='width:300px'>" + string.Concat(Enumerable.Range(0, 2000).Select(i => $"<div style='float:{(i % 2 == 0 ? "left" : "right")};width:{i % 7 + 1}px;height:{i % 13 + 1}px'></div>")) + "text after floats</div>"), "floats"));
C("html_float_wider_than_container", () => Check(Html("<!DOCTYPE html><div style='width:100px'><div style='float:left;width:500px;height:20px;background:red'></div>text</div><p>END</p>"), "floatwide"));
C("html_abs_far", () => Check(Html("<!DOCTYPE html><div style='position:absolute;top:1e9px;left:-1e9px'>far</div><p>visible</p>", true), "absfar"));
C("html_transform_singular", () => Check(Html("<!DOCTYPE html><div style='transform:scale(0);'>gone</div><div style='transform:matrix(0,0,0,0,0,0)'>m</div><div style='transform:rotate(1e30deg)'>r</div><p>ok</p>", true), "transform0"));
C("html_columns_huge", () => Check(Html("<!DOCTYPE html><div style='column-count:100000'>" + string.Concat(Enumerable.Repeat("w ", 100)) + "</div>", true), "cols"));
C("html_grid_huge", () => Check(Html("<!DOCTYPE html><div style='display:grid;grid-template-columns:repeat(100000,1px)'><div>a</div><div style='grid-column:99999'>b</div></div>", true), "grid"));
C("html_grid_span_huge", () => Check(Html("<!DOCTYPE html><div style='display:grid;grid-template-columns:1fr 1fr'><div style='grid-row:1 / span 1000000'>a</div></div>", true), "gridspan"));
C("html_flex_many", () => Check(Html("<!DOCTYPE html><div style='display:flex;flex-wrap:wrap'>" + string.Concat(Enumerable.Repeat("<div style='flex:1 1 0;min-width:1px'>x</div>", 5000)) + "</div>", true), "flexmany"));
C("html_list_huge_start", () => Check(Html("<!DOCTYPE html><ol start=2147483647><li>a</li><li>b</li></ol><ol type=I start=-5><li>x</li></ol><ol style='list-style-type:upper-roman' start=1000000><li>r</li></ol>"), "olhuge"));
C("html_counter_khmer_huge", () => Check(Html("<!DOCTYPE html><style>p::before{content:counter(c, khmer) counter(c, lower-roman) counter(c, upper-alpha)} p{counter-increment:c 2147483647}</style><p>a</p><p>b</p><p>c</p>"), "counterhuge"));
C("html_br_storm", () => Check(Html("<!DOCTYPE html><p>" + string.Concat(Enumerable.Repeat("<br>", 10000)) + "END</p>"), "brs"));
C("html_entities", () => Check(Html("<!DOCTYPE html><p>&amp;&lt;&gt;&quot;&#39;&#x1F600;&#0;&#xD800;&#99999999999;&#x110000;&nosuch;&amp</p>"), "entities"));
C("html_attr_injection_title", () => Check(Html("<!DOCTYPE html><html><head><title>) /Evil (true) >> << /JS (app.alert(1))</title><meta name=author content=')>>stream'></head><body><p>x</p></body></html>"), "titleinj"));
C("html_font_face_corrupt", () => Check(Html("<!DOCTYPE html><style>@font-face{font-family:Bad;src:url(data:font/ttf;base64,AAEAAAALAIAAAwAwT1MvMg==)} @font-face{font-family:Bad2;src:url(data:font/woff2;base64,d09GMgABAAAAAAA=)} p{font-family:Bad} h1{font-family:Bad2}</style><p>corrupt font</p><h1>woff2</h1>"), "badfont"));
C("html_svg_use_recursion", () => Check(Html("<!DOCTYPE html><svg width=100 height=100><defs><g id=a><use href='#a'/></g></defs><use href='#a'/><rect width=10 height=10/></svg><p>after</p>"), "svguse"));
C("html_svg_use_billion_laughs", () =>
{
    var sb = new StringBuilder("<svg width=100 height=100><defs><rect id=l0 width=1 height=1/>");
    for (int i = 1; i < 30; i++) sb.Append($"<g id=l{i}><use href='#l{i - 1}'/><use href='#l{i - 1}'/></g>");
    sb.Append("</defs><use href='#l29'/></svg>");
    var sw = Stopwatch.StartNew();
    var r = Check(Html("<!DOCTYPE html>" + sb + "<p>after</p>"), "svglaughs");
    return r + " ms=" + sw.ElapsedMilliseconds;
});
C("svg_converter_garbage", () =>
{
    var ms = new MemoryStream();
    using var pdf = new PdfDocument(new PdfWriter(ms));
    var results = new List<string>();
    foreach (var s in new[] { "", "<svg", "<svg><path d='M 1e309 0 L NaN 5 Z q q q'/></svg>", "<svg width='-5' height='abc' viewBox='0 0 0 0'><circle r='-1'/></svg>", "<notsvg/>", "<svg><text x='1' y='1'>" + new string('a', 100000) + "</text></svg>" })
        try { SvgConverter.ConvertToXObject(s, pdf); results.Add("ok"); } catch (Exception e) { results.Add(e.GetType().Name); }
    return string.Join(",", results);
});
C("html_svg_path_huge", () => Check(Html("<!DOCTYPE html><svg width=100 height=100><path d='M0 0 " + string.Concat(Enumerable.Repeat("L1 1 ", 200000)) + "'/><circle r='1e308' cx='1e308'/><path d='M 0 0 A 1e-30 1e-30 0 1 1 10 10'/></svg>"), "svgpath"));

// ---- resource retriever security
C("sec_path_traversal", () =>
{
    var dir = Path.Combine(Out, "base"); Directory.CreateDirectory(dir);
    var secret = Path.Combine(Out, "secret.css"); File.WriteAllText(secret, "p{color:red}");
    File.WriteAllText(Path.Combine(Out, "secret.png"), "x");
    var probes = new[] { "../secret.css", "..\\secret.css", "%2e%2e/secret.css", "..%2fsecret.css", "....//secret.css", "file://" + secret, "file:///" + secret.TrimStart('/'), secret, "/etc/passwd", "file:///etc/passwd", "//etc/passwd", "\\\\localhost\\c$\\x.css", "base/../../secret.css", "./../secret.css", "a/%2E%2E/%2E%2E/secret.css" };
    var leaks = new List<string>();
    foreach (var pr in probes)
    {
        var pdf = Html($"<!DOCTYPE html><link rel=stylesheet href='{pr}'><p>t</p>", false, new ConverterProperties().SetBaseUri(dir));
        if (Content(pdf).Contains("1 0 0 rg")) leaks.Add(pr);
    }
    var r = new LocalResourceRetriever(dir);
    foreach (var pr in probes) { try { var bytes = r.GetByteArrayByUrl(new Uri(new Uri(dir + "/"), pr)); if (bytes != null) leaks.Add("retriever:" + pr); } catch (Exception) { } }
    return leaks.Count == 0 ? "no leaks" : "LEAKED: " + string.Join(" | ", leaks);
});
C("sec_symlink_escape", () =>
{
    var dir = Path.Combine(Out, "base2"); Directory.CreateDirectory(dir);
    var outside = Path.Combine(Out, "outside"); Directory.CreateDirectory(outside);
    File.WriteAllText(Path.Combine(outside, "s.css"), "p{color:red}");
    var link = Path.Combine(dir, "link");
    if (!Directory.Exists(link)) Directory.CreateSymbolicLink(link, outside);
    var r = new LocalResourceRetriever(dir);
    var b = r.GetByteArrayByUrl(new Uri(new Uri(dir + "/"), "link/s.css"));
    return b == null ? "symlink refused" : "SYMLINK FOLLOWED OUTSIDE BASE (" + b.Length + " bytes)";
});
C("sec_base_href", () =>
{
    var dir = Path.Combine(Out, "base3"); Directory.CreateDirectory(dir);
    File.WriteAllText(Path.Combine(Out, "up.css"), "p{color:red}");
    var pdf = Html($"<!DOCTYPE html><base href='{Out}/'><link rel=stylesheet href='up.css'><base href='../'><link rel=stylesheet href='up.css'><p>t</p>", false, new ConverterProperties().SetBaseUri(dir));
    return Content(pdf).Contains("1 0 0 rg") ? "LEAK via base href" : "no leak";
});
C("sec_data_uri_huge", () =>
{
    var b64 = Convert.ToBase64String(new byte[30_000_000]);
    return Check(Html("<!DOCTYPE html><img src='data:image/png;base64," + b64 + "'><img src='data:image/png;base64,!!!notbase64'><img src='data:,'><p>after</p>"), "datauri");
});

// ================= IMAGES =================
C("img_fuzz", () =>
{
    var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
    var srcs = new List<byte[]> { png };
    foreach (var f in Directory.GetFiles(Path.Combine(Root, "samples/AIAPdfEngine.Demo/assets"), "*.*", SearchOption.AllDirectories).Where(f => f.EndsWith(".png") || f.EndsWith(".jpg") || f.EndsWith(".bmp")).Take(6)) srcs.Add(File.ReadAllBytes(f));
    var rnd = new Random(42);
    var types = new Dictionary<string, int>();
    for (int it = 0; it < 3000; it++)
    {
        var b = (byte[])srcs[it % srcs.Count].Clone();
        for (int k = 0; k < rnd.Next(1, 10); k++) b[rnd.Next(Math.Min(b.Length, 200))] = (byte)rnd.Next(256);
        if (rnd.Next(3) == 0) Array.Resize(ref b, rnd.Next(1, b.Length));
        try
        {
            var img = ImageDataFactory.Create(b);
            var ms = new MemoryStream();
            using (var pdf = new PdfDocument(new PdfWriter(ms))) using (var d = new Document(pdf)) d.Add(new AIAPdfEngine.Layout.Element.Image(img));
            types["ok"] = types.GetValueOrDefault("ok") + 1;
        }
        catch (Exception e) { types[e.GetType().Name] = types.GetValueOrDefault(e.GetType().Name) + 1; if (e is NullReferenceException or IndexOutOfRangeException or OverflowException or OutOfMemoryException or ArgumentOutOfRangeException or InvalidCastException or DivideByZeroException) File.WriteAllBytes(Path.Combine(Out, $"img_{e.GetType().Name}_{it}.bin"), b); }
    }
    return string.Join(" ", types.OrderByDescending(k => k.Value).Select(k => $"{k.Key}={k.Value}"));
});
C("img_png_huge_dims", () =>
{
    // valid header claiming 65535 x 65535 RGBA, tiny IDAT
    var ihdr = new byte[] { 0, 0, 0xFF, 0xFF, 0, 0, 0xFF, 0xFF, 8, 6, 0, 0, 0 };
    var png = BuildPng(ihdr, new byte[] { 0x78, 0x9c, 0x03, 0, 0, 0, 0, 1 });
    var sw = Stopwatch.StartNew();
    try { var img = ImageDataFactory.Create(png); return $"decoded {img.Width}x{img.Height} ms={sw.ElapsedMilliseconds} peakMB={Process.GetCurrentProcess().PeakWorkingSet64 >> 20}"; }
    catch (Exception e) { return e.GetType().Name + ": " + e.Message + $" peakMB={Process.GetCurrentProcess().PeakWorkingSet64 >> 20}"; }
});
C("img_png_int_overflow_dims", () =>
{
    var ihdr = new byte[] { 0x7F, 0xFF, 0xFF, 0xFF, 0x7F, 0xFF, 0xFF, 0xFF, 16, 6, 0, 0, 0 };
    var png = BuildPng(ihdr, new byte[] { 0x78, 0x9c, 0x03, 0, 0, 0, 0, 1 });
    try { var img = ImageDataFactory.Create(png); return $"decoded {img.Width}x{img.Height}"; }
    catch (Exception e) { return e.GetType().Name + ": " + e.Message + e.StackTrace?.Split('\n')[0]; }
});
C("img_png_zero_dims", () =>
{
    var ihdr = new byte[] { 0, 0, 0, 0, 0, 0, 0, 1, 8, 2, 0, 0, 0 };
    var png = BuildPng(ihdr, new byte[] { 0x78, 0x9c, 0x03, 0, 0, 0, 0, 1 });
    try { var img = ImageDataFactory.Create(png); var ms = new MemoryStream(); using (var pdf = new PdfDocument(new PdfWriter(ms))) using (var d = new Document(pdf)) d.Add(new AIAPdfEngine.Layout.Element.Image(img)); return Check(ms.ToArray(), "png0"); }
    catch (Exception e) { return e.GetType().Name + ": " + e.Message; }
});
C("img_bmp_huge", () =>
{
    var bmp = new byte[60];
    bmp[0] = (byte)'B'; bmp[1] = (byte)'M';
    BitConverter.GetBytes(54).CopyTo(bmp, 10); BitConverter.GetBytes(40).CopyTo(bmp, 14);
    BitConverter.GetBytes(int.MaxValue).CopyTo(bmp, 18); BitConverter.GetBytes(int.MinValue).CopyTo(bmp, 22);
    BitConverter.GetBytes((short)1).CopyTo(bmp, 26); BitConverter.GetBytes((short)24).CopyTo(bmp, 28);
    try { var img = ImageDataFactory.Create(bmp); return $"decoded {img.Width}x{img.Height}"; } catch (Exception e) { return e.GetType().Name + ": " + e.Message + e.StackTrace?.Split('\n')[0]; }
});
C("img_jpeg_bad", () =>
{
    var res = new List<string>();
    foreach (var b in new[] { new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }, new byte[] { 0xFF, 0xD8, 0xFF, 0xC0, 0x00, 0x02 }, new byte[] { 0xFF, 0xD8, 0xFF, 0xC0, 0xFF, 0xFF, 8, 0, 0, 0, 0, 3 }, new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x00 } })
        try { var i = ImageDataFactory.Create(b); res.Add($"ok {i.Width}x{i.Height}"); } catch (Exception e) { res.Add(e.GetType().Name); }
    return string.Join(",", res);
});

// ================= FONTS =================
C("font_fuzz_ttf", () =>
{
    var src = File.ReadAllBytes(Path.Combine(Fonts, "Battambang-Regular.ttf"));
    var rnd = new Random(99);
    var types = new Dictionary<string, int>();
    for (int it = 0; it < 400; it++)
    {
        var b = (byte[])src.Clone();
        for (int k = 0; k < rnd.Next(1, 40); k++) { int p = rnd.Next(2) == 0 ? rnd.Next(Math.Min(b.Length, 2000)) : rnd.Next(b.Length); b[p] = (byte)rnd.Next(256); }
        try
        {
            var f = PdfFontFactory.CreateFont(b);
            var ms = new MemoryStream();
            using (var pdf = new PdfDocument(new PdfWriter(ms))) using (var d = new Document(pdf)) d.Add(new Paragraph("Hello សួស្តី ក្រុមហ៊ុន").SetFont(f));
            types["ok"] = types.GetValueOrDefault("ok") + 1;
        }
        catch (Exception e) { var k = e.GetType().Name; types[k] = types.GetValueOrDefault(k) + 1; if (k is "NullReferenceException" or "IndexOutOfRangeException" or "OverflowException" or "OutOfMemoryException" or "DivideByZeroException" or "InvalidOperationException") File.WriteAllBytes(Path.Combine(Out, $"font_{k}_{it}.ttf"), b); }
    }
    return string.Join(" ", types.OrderByDescending(k => k.Value).Select(k => $"{k.Key}={k.Value}"));
});
C("font_fuzz_woff2", () =>
{
    var woff2 = Directory.GetFiles(Root, "*.woff2", SearchOption.AllDirectories).FirstOrDefault(f => !f.Contains("/bin/") && !f.Contains("/obj/"));
    if (woff2 == null) return "no woff2 sample";
    var src = File.ReadAllBytes(woff2);
    var rnd = new Random(3);
    var types = new Dictionary<string, int>();
    var sw = Stopwatch.StartNew();
    for (int it = 0; it < 400; it++)
    {
        var b = (byte[])src.Clone();
        for (int k = 0; k < rnd.Next(1, 20); k++) b[rnd.Next(b.Length)] = (byte)rnd.Next(256);
        var t0 = sw.ElapsedMilliseconds;
        try { new TrueTypeFont(b); types["ok"] = types.GetValueOrDefault("ok") + 1; }
        catch (Exception e) { var k = e.GetType().Name; types[k] = types.GetValueOrDefault(k) + 1; if (k is "NullReferenceException" or "IndexOutOfRangeException" or "OverflowException" or "OutOfMemoryException") File.WriteAllBytes(Path.Combine(Out, $"woff2_{k}_{it}.woff2"), b); }
        if (sw.ElapsedMilliseconds - t0 > 2000) types["SLOW"] = types.GetValueOrDefault("SLOW") + 1;
    }
    return woff2 + " " + string.Join(" ", types.OrderByDescending(k => k.Value).Select(k => $"{k.Key}={k.Value}"));
});
C("font_missing_glyph_layout", () => Check(Layout(d => d.Add(new Paragraph("Helvetica cannot draw: Ω € ✓ 😀 中文 ក"))), "missingglyph"));

// ================= LAYOUT API =================
C("layout_nan_size", () => Check(Layout(d => { d.Add(new Paragraph("nan").SetFontSize(float.NaN)); d.Add(new Paragraph("inf").SetFontSize(float.PositiveInfinity)); d.Add(new Paragraph("neg").SetFontSize(-12)); d.Add(new Paragraph("zero").SetFontSize(0)); d.Add(new Paragraph("after")); }), "nanlayout"));
C("layout_nan_margins", () => Check(Layout(d => { d.Add(new Paragraph("m").SetMarginTop(float.NaN).SetPaddingLeft(float.PositiveInfinity).SetWidth(float.NaN)); d.Add(new Paragraph("after")); }), "nanmargin"));
C("layout_empty_things", () => Check(Layout(d => { d.Add(new Paragraph("")); d.Add(new Paragraph((string)null)); d.Add(new Table(new float[] { 1 })); d.Add(new Table(Array.Empty<float>())); d.Add(new Paragraph("after")); }), "emptylayout"));
C("layout_cell_taller_than_page", () => Check(Layout(d => { var t = new Table(new float[] { 100, 100 }); t.AddCell(new Cell().Add(new Paragraph(string.Join("\n", Enumerable.Range(0, 300).Select(i => "row line " + i))))); t.AddCell("b"); d.Add(t); d.Add(new Paragraph("AFTER")); }), "tallcell"));
C("layout_image_bigger_than_page", () =>
{
    var img = ImageDataFactory.CreateRawImage(new byte[3 * 10 * 10], 10, 10, 3);
    return Check(Layout(d => { d.Add(new Paragraph("before")); d.Add(new AIAPdfEngine.Layout.Element.Image(img).SetWidth(5000).SetHeight(5000)); d.Add(new Paragraph("AFTER")); }), "bigimg");
});
C("layout_1000_pages", () =>
{
    var sw = Stopwatch.StartNew();
    var r = Check(Layout(d => { for (int i = 0; i < 1000; i++) { d.Add(new Paragraph("page " + i)); d.Add(new AreaBreak()); } }), "pages1000");
    return r + " ms=" + sw.ElapsedMilliseconds;
});
C("layout_close_twice_add_after", () =>
{
    var ms = new MemoryStream();
    var pdf = new PdfDocument(new PdfWriter(ms));
    var d = new Document(pdf);
    d.Add(new Paragraph("x"));
    d.Close();
    string r = "closed once";
    try { d.Close(); r += "; second close ok"; } catch (Exception e) { r += "; second close " + e.GetType().Name; }
    try { d.Add(new Paragraph("after close")); r += "; add after close accepted silently"; } catch (Exception e) { r += "; add after close " + e.GetType().Name; }
    try { pdf.Close(); r += "; pdf close ok"; } catch (Exception e) { r += "; pdf close " + e.GetType().Name; }
    return r + " " + Pdf(ms.ToArray());
});
C("canvas_nan", () =>
{
    var ms = new MemoryStream();
    using (var pdf = new PdfDocument(new PdfWriter(ms)))
    {
        var c = new PdfCanvas(pdf.AddNewPage());
        c.MoveTo(double.NaN, 1).LineTo(double.PositiveInfinity, 1e300).Stroke();
        c.SetLineWidth(float.NaN).Rectangle(0, 0, float.NegativeInfinity, 5).Fill();
    }
    var raw = Encoding.Latin1.GetString(ms.ToArray());
    return (raw.Contains("NaN") || raw.Contains("Infinity") || raw.Contains("∞") || raw.Contains("E+") ? "INVALID NUMBER TOKENS in content " : "numbers ok ") + Check(ms.ToArray(), "canvasnan");
});
C("pdfstring_unicode_metadata", () =>
{
    var ms = new MemoryStream();
    using (var pdf = new PdfDocument(new PdfWriter(ms)))
    {
        pdf.GetDocumentInfo().SetTitle("ឯកសារ (test) \\ 😀").SetAuthor("a)b(c\\d\r\n").SetSubject("\u0000x");
        using var d = new Document(pdf); d.Add(new Paragraph("x"));
    }
    using var r = new PdfDocument(new PdfReader(ms.ToArray()));
    var t = r.GetDocumentInfo().GetTitle();
    var a = r.GetDocumentInfo().GetAuthor();
    return (t == "ឯកសារ (test) \\ 😀" ? "title ok" : "TITLE CORRUPTED: " + t) + " | " + (a == "a)b(c\\d\r\n" ? "author ok" : "AUTHOR CORRUPTED: " + a);
});
C("pdfname_special", () =>
{
    var ms = new MemoryStream();
    using (var pdf = new PdfDocument(new PdfWriter(ms)))
    {
        pdf.GetCatalog().GetPdfObject().Put(new PdfName("A B#C/D(E)ä"), new PdfString("v"));
        using var d = new Document(pdf); d.Add(new Paragraph("x"));
    }
    using var r = new PdfDocument(new PdfReader(ms.ToArray()));
    var keys = r.GetCatalog().GetPdfObject().KeySet().Select(k => k.GetValue()).ToList();
    return keys.Contains("A B#C/D(E)ä") ? "name roundtrip ok" : "NAME CORRUPTED: " + string.Join(",", keys);
});
C("barcodes_edge", () =>
{
    var res = new List<string>();
    var ms = new MemoryStream();
    using var pdf = new PdfDocument(new PdfWriter(ms));
    foreach (var s in new[] { "", new string('A', 4296), new string('9', 7090), new string('x', 3000) + "ពាក្យ", new string('A', 5000) })
        try { new BarcodeQRCode(s).CreateFormXObject(null, pdf); res.Add("qr ok len " + s.Length); } catch (Exception e) { res.Add($"qr len {s.Length}: {e.GetType().Name}"); }
    foreach (var s in new[] { "", "12345", "abcdefghijkl", "1234567890128", "12345678901234567" })
        try { var b = new BarcodeEAN(pdf); b.SetCode(s); b.CreateFormXObject(null, null, pdf); res.Add("ean ok " + s); } catch (Exception e) { res.Add($"ean '{s}': {e.GetType().Name}"); }
    foreach (var s in new[] { "", "ពាក្យ", "\u0000\u00FF", new string('x', 10000) })
        try { var b = new Barcode128(pdf); b.SetCode(s); b.CreateFormXObject(null, null, pdf); res.Add("128 ok len " + s.Length); } catch (Exception e) { res.Add($"128 len {s.Length}: {e.GetType().Name}"); }
    return string.Join(" | ", res);
});
C("merge_self_and_empty", () =>
{
    var src = SamplePdf();
    var ms = new MemoryStream();
    using (var dst = new PdfDocument(new PdfWriter(ms)))
    {
        var m = new PdfMerger(dst);
        using var a = new PdfDocument(new PdfReader(src));
        m.Merge(a, 1, 1); m.Merge(a, 1, 1);
        try { m.Merge(a, 5, 9); } catch (Exception e) { Console.Error.WriteLine("range " + e.GetType().Name); }
        try { m.Merge(a, 0, 0); } catch (Exception e) { Console.Error.WriteLine("zero " + e.GetType().Name); }
    }
    return Check(ms.ToArray(), "merged");
});

// ================= CONCURRENCY =================
C("concurrency_html_determinism", () =>
{
    var fp = new FontProvider();
    fp.AddDirectory(Fonts);
    string Doc(int i) => $"<!DOCTYPE html><style>p{{color:#{(i * 37 % 255):x2}0000}} .k{{font-family:Hanuman}} @page{{size:{(i % 2 == 0 ? "A4" : "A5 landscape")}}}</style><body><h1>Doc {i}</h1><p class=k>ក្រុមហ៊ុនធានារ៉ាប់រងអាយុជីវិត {i}</p><table border=1><tr><td>{i}</td><td><b>bold</b></td></tr></table>" + string.Concat(Enumerable.Repeat("<p>filler text for page flow</p>", 30)) + "</body>";
    string Sig(byte[] pdf) { using var d = new PdfDocument(new PdfReader(pdf)); var s = new StringBuilder(); for (int p = 1; p <= d.GetNumberOfPages(); p++) { var r = d.GetPage(p).GetPageSize(); s.Append($"[{r.GetWidth()}x{r.GetHeight()}]"); s.Append(PdfTextExtractor.GetTextFromPage(d.GetPage(p))); } return s.ToString(); }
    var expected = new Dictionary<int, string>();
    for (int i = 0; i < 16; i++) expected[i] = Sig(Html(Doc(i), i % 3 == 0, new ConverterProperties().SetFontProvider(fp)));
    var bad = new System.Collections.Concurrent.ConcurrentBag<string>();
    for (int round = 0; round < 6; round++)
        Parallel.For(0, 64, new ParallelOptions { MaxDegreeOfParallelism = 16 }, k =>
        {
            int i = k % 16;
            try { var s = Sig(Html(Doc(i), i % 3 == 0, new ConverterProperties().SetFontProvider(fp))); if (s != expected[i]) bad.Add($"doc{i} differs"); }
            catch (Exception e) { bad.Add($"doc{i} {e.GetType().Name}: {e.Message}"); }
        });
    return bad.IsEmpty ? "deterministic under concurrency (384 runs)" : "NONDETERMINISTIC: " + string.Join(" | ", bad.Distinct().Take(10)) + $" total={bad.Count}";
});
C("concurrency_css_cascade_order", () =>
{
    // later rule must win; races in a shared rule counter would flip it
    var bad = new System.Collections.Concurrent.ConcurrentBag<string>();
    var html = "<!DOCTYPE html><style>" + string.Concat(Enumerable.Range(0, 200).Select(i => $".c{i}{{color:#ff0000}} ")) + "p{color:#ff0000} p{color:#0000ff}</style><p>blue</p>";
    Parallel.For(0, 400, new ParallelOptions { MaxDegreeOfParallelism = 16 }, k =>
    {
        using var d = new PdfDocument(new PdfReader(Html(html)));
        var raw = Encoding.Latin1.GetString(d.GetPage(1).GetContentBytes());
        if (!raw.Contains("0 0 1 rg")) bad.Add("red won");
    });
    return bad.IsEmpty ? "cascade order stable" : $"CASCADE ORDER BROKEN {bad.Count}/400";
});
C("concurrency_shared_font_layout", () =>
{
    var font = PdfFontFactory.CreateFont(Path.Combine(Fonts, "Hanuman.ttf"));
    var bad = new System.Collections.Concurrent.ConcurrentBag<string>();
    Parallel.For(0, 200, new ParallelOptions { MaxDegreeOfParallelism = 16 }, k =>
    {
        try
        {
            var txt = "ក្រុមហ៊ុន " + k + " " + new string((char)('a' + k % 26), 5);
            var pdf = Layout(d => d.Add(new Paragraph(txt).SetFont(font)));
            using var r = new PdfDocument(new PdfReader(pdf));
            var t = PdfTextExtractor.GetTextFromPage(r.GetPage(1));
            if (t.Trim() != txt) bad.Add($"{k}: '{t}'");
        }
        catch (Exception e) { bad.Add($"{k} {e.GetType().Name}: {e.Message}"); }
    });
    return bad.IsEmpty ? "shared font ok" : "SHARED FONT PROBLEMS: " + string.Join(" | ", bad.Take(5)) + $" total={bad.Count}";
});
C("concurrency_register_font", () =>
{
    var bad = new System.Collections.Concurrent.ConcurrentBag<string>();
    var files = Directory.GetFiles(Fonts, "*.ttf");
    Parallel.For(0, 400, new ParallelOptions { MaxDegreeOfParallelism = 16 }, k =>
    {
        try { PdfFontFactory.Register(files[k % files.Length], "alias" + k); PdfFontFactory.IsRegistered("alias" + (k / 2)); }
        catch (Exception e) { bad.Add(e.GetType().Name); }
    });
    return bad.IsEmpty ? "register ok" : "REGISTER RACE: " + string.Join(",", bad.Distinct()) + " n=" + bad.Count;
});

C("sec_traversal_positive_control", () =>
{
    var dir = Path.Combine(Out, "base4"); Directory.CreateDirectory(dir);
    File.WriteAllText(Path.Combine(dir, "in.css"), "p{color:red}");
    var pdf = Html("<!DOCTYPE html><link rel=stylesheet href='in.css'><p>t</p>", false, new ConverterProperties().SetBaseUri(dir));
    return Content(pdf).Contains("1 0 0 rg") ? "control: allowed file applied (detector works)" : "DETECTOR BROKEN";
});
C("stamp_user_password_only", () =>
{
    var ms = new MemoryStream();
    using (var pdf = new PdfDocument(new PdfWriter(ms, new WriterProperties().SetStandardEncryption(Encoding.UTF8.GetBytes("u"), Encoding.UTF8.GetBytes("o"), EncryptionConstants.ALLOW_PRINTING, EncryptionConstants.ENCRYPTION_AES_256))))
    using (var d = new Document(pdf)) d.Add(new Paragraph("restricted"));
    var outMs = new MemoryStream();
    try { using (var st = new PdfDocument(new PdfReader(ms.ToArray(), new ReaderProperties().SetPassword(Encoding.UTF8.GetBytes("u"))), new PdfWriter(outMs))) { } }
    catch (Exception e) { return "refused: " + e.GetType().Name + " " + e.Message; }
    return "STAMPED WITH USER PASSWORD ONLY -> output encrypted=" + Encoding.Latin1.GetString(outMs.ToArray()).Contains("/Encrypt");
});
C("ean_invalid_render", () =>
{
    var res = new List<string>();
    foreach (var s in new[] { "abcdefghijkl", "12345", "12345678901234567", "1234567890123" })
    {
        // D16: invalid numbers must be refused, never drawn as a different valid-looking code
        try
        {
            var ms = new MemoryStream();
            using (var pdf = new PdfDocument(new PdfWriter(ms)))
            { var b = new BarcodeEAN(pdf); b.SetCode(s); var x = b.CreateFormXObject(null, null, pdf); var c = new PdfCanvas(pdf.AddNewPage()); c.AddXObjectAt(x, 10, 10); }
            throw new Exception("invalid EAN-13 rendered: " + s);
        }
        catch (ArgumentException) { res.Add(s + " refused"); }
    }
    return string.Join(",", res);
});
C("code128_nonlatin", () =>
{
    var ms = new MemoryStream();
    using (var pdf = new PdfDocument(new PdfWriter(ms)))
    { var b = new Barcode128(pdf); b.SetCode("AB-ពាក្យ-é"); var x = b.CreateFormXObject(null, null, pdf); var c = new PdfCanvas(pdf.AddNewPage()); c.AddXObjectAt(x, 10, 10); }
    File.WriteAllBytes(Path.Combine(Out, "c128.pdf"), ms.ToArray());
    return "rendered";
});
C("layout_lone_surrogate", () => Check(Layout(d => d.Add(new Paragraph("name \ud83d truncated").SetFont(PdfFontFactory.CreateFont(Path.Combine(Fonts, "Hanuman.ttf"))))), "lonesurr"));
C("css_desc_selector_only", () => Check(Html("<!DOCTYPE html><style>" + string.Concat(Enumerable.Repeat("div ", 40)) + "span{color:red}</style><body>" + Nest("<div>", "</div>", 60) + "</body>"), "desc40"));
C("css_not_nesting_only", () => Check(Html("<!DOCTYPE html><style>" + string.Concat(Enumerable.Repeat(":not(", 500)) + "p" + new string(')', 500) + "{color:blue}</style><p>x</p>"), "notnest"));
C("html_page_margin_big_small", () => Check(Html("<!DOCTYPE html><style>@page{size:A4;margin:110mm 10mm}</style><p>tall margins</p>"), "bigmargin2"));

C("reader_ref_chain", () =>
{
    var sb = new StringBuilder();
    int n = 200000;
    for (int i = 5; i < 5 + n; i++) sb.Append($"[{i + 1} 0 R]|||");
    sb.Append("[1]");
    var pdf = Encoding.Latin1.GetString(MinimalPdf(sb.ToString())).Replace("/Pages 2 0 R ", "/Pages 2 0 R /X 5 0 R ");
    return Pdf(Encoding.Latin1.GetBytes(pdf));
});
C("reader_ref_chain_noxref", () =>
{
    var sb = new StringBuilder();
    int n = 200000;
    for (int i = 5; i < 5 + n; i++) sb.Append($"[{i + 1} 0 R]|||");
    sb.Append("[1]");
    var pdf = Encoding.Latin1.GetString(MinimalPdf(sb.ToString(), xref: false)).Replace("/Pages 2 0 R ", "/Pages 2 0 R /X 5 0 R ");
    return Pdf(Encoding.Latin1.GetBytes(pdf));
});
C("reader_ref_chain_stamp", () =>
{
    var sb = new StringBuilder();
    int n = 200000;
    for (int i = 5; i < 5 + n; i++) sb.Append($"<< /N {i + 1} 0 R >>|||");
    sb.Append("[1]");
    var pdf = Encoding.Latin1.GetString(MinimalPdf(sb.ToString())).Replace("/Pages 2 0 R ", "/Pages 2 0 R /X 5 0 R ");
    var o = new MemoryStream();
    using (var d = new PdfDocument(new PdfReader(Encoding.Latin1.GetBytes(pdf)), new PdfWriter(o))) { }
    return Pdf(o.ToArray());
});
C("reader_tounicode_huge_range", () =>
{
    var cmap = "/CIDInit /ProcSet findresource begin 12 dict begin begincmap 1 begincodespacerange <0000> <FFFF> endcodespacerange 2 beginbfrange <0000> <FFFF> <0041> <0000> <FFFF> [<41>] endbfrange endcmap end end";
    var pdf = Encoding.Latin1.GetString(MinimalPdf($"<< /Length {cmap.Length} >>\nstream\n{cmap}\nendstream")).Replace("/BaseFont /Helvetica", "/BaseFont /Helvetica /ToUnicode 5 0 R");
    return Pdf(Encoding.Latin1.GetBytes(pdf));
});
C("reader_type3_recursion", () =>
{
    var pdf = Encoding.Latin1.GetString(MinimalPdf("<< /Length 9 >>\nstream\nBT /F1 1 Tf (A) Tj ET\nendstream")).Replace("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>", "<< /Type /Font /Subtype /Type3 /FontMatrix [1 0 0 1 0 0] /FontBBox [0 0 1 1] /Encoding << /Differences [65 /a] >> /CharProcs << /a 5 0 R >> /Resources << /Font << /F1 6 0 R >> >> /FirstChar 65 /LastChar 65 /Widths [1] >>").Replace("(Hi)", "(AAAA)");
    return Pdf(Encoding.Latin1.GetBytes(pdf));
});
C("html_lone_surrogate_metadata", () => Check(Html("<!DOCTYPE html><html><head><title>t\ud800itle</title></head><body><p>x</p></body></html>"), "lonemeta"));
C("html_img_corrupt_png_in_html", () => Check(Html("<!DOCTYPE html><img src='data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmM'><p>after</p>"), "corruptpnghtml"));

// ---------- runner ----------
if (args.Length == 0 || args[0] == "list") { foreach (var k in cases.Keys) Console.WriteLine(k); return; }
foreach (var name in args)
{
    var sw = Stopwatch.StartNew();
    string res;
    try { res = "OK " + cases[name](); }
    catch (Exception e) { res = $"EXC {e.GetType().Name}: {Trunc(e.Message)} @ {Trunc(e.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("AIAPdfEngine")) ?? "")}"; }
    Console.WriteLine($"RESULT {name} {sw.ElapsedMilliseconds}ms {res}");
}

static byte[] BuildPng(byte[] ihdr, byte[] idat)
{
    var ms = new MemoryStream();
    ms.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
    void Chunk(string type, byte[] data)
    {
        var len = BitConverter.GetBytes(data.Length); Array.Reverse(len); ms.Write(len);
        var t = Encoding.ASCII.GetBytes(type); ms.Write(t); ms.Write(data);
        uint crc = Crc(t.Concat(data).ToArray()); var c = BitConverter.GetBytes(crc); Array.Reverse(c); ms.Write(c);
    }
    Chunk("IHDR", ihdr); Chunk("IDAT", idat); Chunk("IEND", Array.Empty<byte>());
    return ms.ToArray();
}
static uint Crc(byte[] b)
{
    uint c = 0xFFFFFFFF;
    foreach (var x in b) { c ^= x; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; }
    return c ^ 0xFFFFFFFF;
}
