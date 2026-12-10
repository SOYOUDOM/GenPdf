// CLI: HtmlToPdf <input.html> <output.pdf> [options] [fontFile|fontFolder ...]
//   --chrome         lay out like Chrome's print-to-PDF (default: like iText pdfHTML; --pdfhtml is accepted too)
//   --no-shrink      do not shrink wide content to the page (Chrome mode)
//   --acroform       make form controls fillable AcroForm fields
//   --margin <pt>    default page margin in points
//   --allow-dir <d>  also read images/CSS/fonts referenced by the HTML from this folder (default: the HTML file's folder only)
using AIAPdfEngine.Html;

if (args.Length < 2)
{
    Console.Error.WriteLine("usage: HtmlToPdf <input.html> <output.pdf> [--chrome|--pdfhtml] [--no-shrink] [--acroform] [--margin pt] [--allow-dir dir] [font.ttf|fontDir ...]");
    return 1;
}
var htmlDir = Path.GetDirectoryName(Path.GetFullPath(args[0]))!;
var props = new ConverterProperties().SetBaseUri(htmlDir);
var allowed = new List<string> { htmlDir };
DefaultFontProvider? fp = null;
for (int i = 2; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--pdfhtml": props.SetRenderingMode(HtmlRenderingMode.PdfHtml); break;
        case "--chrome": props.SetRenderingMode(HtmlRenderingMode.Chrome); break;
        case "--no-shrink": props.SetShrinkToFit(false); break;
        case "--acroform": props.SetCreateAcroForm(true); break;
        case "--allow-dir": allowed.Add(args[++i]); break;
        case "--margin": props.SetDefaultMargin(float.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture)); break;
        default:
            fp ??= new DefaultFontProvider();
            if (Directory.Exists(args[i])) fp.AddDirectory(args[i]); else fp.AddFont(args[i]);
            foreach (var f in Directory.Exists(args[i]) ? Directory.GetFiles(args[i]) : new[] { args[i] }) WarnIfKhmerWithoutShaping(f);
            break;
    }
}
if (fp != null) props.SetFontProvider(fp);
props.SetResourceRetriever(new LocalResourceRetriever(allowed.ToArray()));
var sw = System.Diagnostics.Stopwatch.StartNew();
HtmlConverter.ConvertToPdf(new FileInfo(args[0]), new FileInfo(args[1]), props);
Console.WriteLine($"{args[1]} ({sw.ElapsedMilliseconds} ms)");
return 0;

// A Khmer font without GSUB/GPOS cannot form subscripts or place vowels (browsers draw the same gaps). Such files usually
// come from fonts extracted out of PDFs; ask for the original font file instead.
static void WarnIfKhmerWithoutShaping(string path)
{
    try
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".ttf" or ".otf")) return;
        var d = File.ReadAllBytes(path);
        int U16(int o) => d[o] << 8 | d[o + 1];
        uint U32(int o) => (uint)(d[o] << 24 | d[o + 1] << 16 | d[o + 2] << 8 | d[o + 3]);
        var tables = new Dictionary<string, int>();
        for (int i = 0, n = U16(4); i < n; i++)
            tables[System.Text.Encoding.ASCII.GetString(d, 12 + 16 * i, 4)] = (int)U32(12 + 16 * i + 8);
        if (tables.ContainsKey("GSUB") || !tables.TryGetValue("cmap", out int cmap)) return;
        bool khmer = false;
        for (int i = 0, n = U16(cmap + 2); i < n && !khmer; i++)
        {
            int sub = cmap + (int)U32(cmap + 4 + 8 * i + 4);
            if (U16(sub) != 4) continue;
            int segs = U16(sub + 6) / 2;
            for (int k = 0; k < segs && !khmer; k++)
            {
                int end = U16(sub + 14 + 2 * k), start = U16(sub + 16 + 2 * segs + 2 * k);
                khmer = start <= 0x17FF && end >= 0x1780 && end != 0xFFFF;
            }
        }
        if (khmer) Console.Error.WriteLine($"warning: {Path.GetFileName(path)} has Khmer characters but no GSUB table: subscripts and vowels will " +
                                           "show gaps (in browsers too). Use the original font file, not one extracted from a PDF.");
    }
    catch (Exception) { /* not a font we can read: AddFont reports real problems */ }
}
