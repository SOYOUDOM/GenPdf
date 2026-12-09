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
            break;
    }
}
if (fp != null) props.SetFontProvider(fp);
props.SetResourceRetriever(new LocalResourceRetriever(allowed.ToArray()));
var sw = System.Diagnostics.Stopwatch.StartNew();
HtmlConverter.ConvertToPdf(new FileInfo(args[0]), new FileInfo(args[1]), props);
Console.WriteLine($"{args[1]} ({sw.ElapsedMilliseconds} ms)");
return 0;
