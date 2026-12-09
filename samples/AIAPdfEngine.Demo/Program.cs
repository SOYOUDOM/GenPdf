using AIAPdfEngine.Demo;

// Usage: dotnet run -- [outputDir] [sampleName...]
var outDir = args.Length > 0 ? args[0] : Path.Combine(AppContext.BaseDirectory, "output");
Directory.CreateDirectory(outDir);
var only = args.Skip(1).ToHashSet(StringComparer.OrdinalIgnoreCase);

var samples = new (string name, Action<string> run)[]
{
    ("01_HelloWorld", Samples.HelloWorld),
    ("02_TextAndFonts", Samples.TextAndFonts),
    ("03_Tables", Samples.Tables),
    ("04_Lists", Samples.Lists),
    ("05_Images", Samples.Images),
    ("06_HeaderFooterBookmarks", Samples.HeaderFooterBookmarks),
    ("07_CanvasDrawing", Samples.CanvasDrawing),
    ("08_Forms", Samples.Forms),
    ("09_Barcodes", Samples.Barcodes),
    ("10_Encryption", Samples.Encryption),
    ("11_MergeStampExtract", Samples.MergeStampExtract),
    ("12_Khmer", Samples.Khmer),
    ("13_HtmlShowcase", Samples.HtmlShowcase),
    ("14_HtmlKhmerStatement", Samples.HtmlKhmerStatement),
    ("15_HtmlInvoice", Samples.HtmlInvoice),
    ("16_HtmlKhmerCertificate", Samples.HtmlKhmerCertificate),
    ("17_SecurityScan", Samples.SecurityScan),
    ("18_HtmlModernLayout", Samples.HtmlModernLayout),
};

foreach (var (name, run) in samples)
{
    if (only.Count > 0 && !only.Contains(name)) continue;
    var path = Path.Combine(outDir, name + ".pdf");
    var sw = System.Diagnostics.Stopwatch.StartNew();
    run(path);
    Console.WriteLine($"{name,-28} {new FileInfo(path).Length,9:N0} bytes  {sw.ElapsedMilliseconds,5} ms  -> {path}");
}
