// PdfCompare: compares two PDFs page by page (text positions, table rules, images) and writes an A3 report with both
// pages side by side and the measured differences. Uses only AIAPdfEngine – no browser, no other tools.
//
//   dotnet run --project tools/PdfCompare -- new.pdf reference.pdf report.pdf [options]
//   dotnet run --project tools/PdfCompare -- newFolder referenceFolder reportFolder [options]   (files paired by name)
//   dotnet run --project tools/PdfCompare -- --letters lettersFolder fontsFolder outFolder [options]
//        (converts every letter's Html/*.html and compares it with the iText7 pages listed in its compare.txt)
//
// Options: --title "COI_EN | Policy X"   --new-label "AIAPdfEngine new"   --ref-label "iText7 reference"
//          --khmer-font Hanuman.ttf   (panel text keeps Khmer; otherwise Khmer is shown as [Khmer])
//          --note "text shown under the assessment of pages that contain Khmer"
using AIAPdfEngine.Kernel.Pdf;
using PdfCompare;

var pos = new List<string>();
var opt = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--letters") opt["letters"] = "1";
    else if (args[i].StartsWith("--") && i + 1 < args.Length) opt[args[i].Substring(2)] = args[++i];
    else pos.Add(args[i]);
}
var style = new ReportStyle
{
    NewLabel = opt.GetValueOrDefault("new-label", "AIAPdfEngine new"),
    RefLabel = opt.GetValueOrDefault("ref-label", "iText7 reference"),
    KhmerFont = opt.GetValueOrDefault("khmer-font"),
    KhmerNote = opt.GetValueOrDefault("note", "")
};
Compare.PanelHasKhmer = style.KhmerFont != null;
if (opt.ContainsKey("letters") && pos.Count == 3) return Letters.Run(pos[0], pos[1], pos[2], style);
if (pos.Count != 3)
{
    Console.Error.WriteLine("usage: PdfCompare <new.pdf|folder> <reference.pdf|folder> <report.pdf|folder> [--title t] [--new-label l] [--ref-label l] [--khmer-font f.ttf] [--note text]");
    Console.Error.WriteLine("       PdfCompare --letters <lettersFolder> <fontsFolder> <outFolder> [--khmer-font f.ttf]");
    return 2;
}

var jobs = new List<(string newPdf, string refPdf, string outPdf, string title)>();
if (Directory.Exists(pos[0]))
{
    Directory.CreateDirectory(pos[2]);
    foreach (var f in Directory.GetFiles(pos[0], "*.pdf").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
    {
        var name = Path.GetFileNameWithoutExtension(f);
        var r = Directory.GetFiles(pos[1], "*.pdf").FirstOrDefault(x => string.Equals(Path.GetFileNameWithoutExtension(x), name, StringComparison.OrdinalIgnoreCase));
        if (r == null) { Console.WriteLine($"{name}: no reference PDF with this name – skipped"); continue; }
        jobs.Add((f, r, Path.Combine(pos[2], name + "_comparison.pdf"), name));
    }
}
else jobs.Add((pos[0], pos[1], pos[2], opt.GetValueOrDefault("title", Path.GetFileNameWithoutExtension(pos[0]))));

int worstAll = 0;
foreach (var (newPdf, refPdf, outPdf, title) in jobs)
{
    var pages = Report.Write(newPdf, refPdf, outPdf, opt.GetValueOrDefault("title", title), style);
    worstAll = Math.Max(worstAll, pages.Count == 0 ? 0 : pages.Max());
    Console.WriteLine($"{title,-40} " + string.Join("  ", pages.Select((w, k) => $"p{k + 1}:{"GAR"[w]}")) + $"  -> {outPdf}");
}
Console.WriteLine("G = match (up to 0.5pt), A = review (0.5–2pt), R = differs (> 2pt)");
return 0;
