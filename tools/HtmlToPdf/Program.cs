// CLI: HtmlToPdf <input.html> <output.pdf> [fontFile ...]
using MiniPdf.Html;

if (args.Length < 2) { Console.Error.WriteLine("usage: HtmlToPdf <input.html> <output.pdf> [font.ttf ...]"); return 1; }
var props = new ConverterProperties().SetBaseUri(Path.GetDirectoryName(Path.GetFullPath(args[0]))!);
if (args.Length > 2)
{
    var fp = new DefaultFontProvider();
    foreach (var f in args.Skip(2)) fp.AddFont(f);
    props.SetFontProvider(fp);
}
var sw = System.Diagnostics.Stopwatch.StartNew();
HtmlConverter.ConvertToPdf(new FileInfo(args[0]), new FileInfo(args[1]), props);
Console.WriteLine($"{args[1]} ({sw.ElapsedMilliseconds} ms)");
return 0;
