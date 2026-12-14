// PdfCompare: compares ALL our letter templates with their iText7 production output.
//
//   dotnet run --project tools/PdfCompare        (or F5 in Visual Studio with PdfCompare as startup project)
//
// For every letter in samples/AIAPdfEngine.Demo/assets/letters/<Letter>/ it converts each Html/*.html with AIAPdfEngine
// (fonts from letters/fonts/<folder named in compare.txt>) and compares it page by page with the iText7 pages listed in
// <Letter>/compare.txt. Each run writes a new folder, older runs are kept:
//
//   Letter-Comparison/Letters-comparison_yyyyMMdd_HHmmss/<Letter>/<Letter>_<Template>_comparison.pdf (+ both PDFs)
//   Letter-Comparison/Letters-comparison_yyyyMMdd_HHmmss/SUMMARY.md
//
// Letter-Comparison/ and letters/fonts/ are git-ignored. Uses only AIAPdfEngine – no browser, no other tools.
using PdfCompare;

var assets = FindAssets();
if (assets == null)
{
    Console.Error.WriteLine("Cannot find samples/AIAPdfEngine.Demo/assets/letters – run from inside the GenPdf repository.");
    return 2;
}
var letters = Path.Combine(assets, "letters");
var fonts = Path.Combine(letters, "fonts");
var repoRoot = Path.GetFullPath(Path.Combine(assets, "..", "..", ".."));
var runDir = Path.Combine(repoRoot, "Letter-Comparison", "Letters-comparison_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));

// Nothing is converted until every letter, template, iText7 file and font folder is in place, so no file is missed.
var problems = Letters.Check(letters, fonts);
if (problems.Count > 0)
{
    Console.Error.WriteLine("Cannot start – fix these first:");
    foreach (var p in problems) Console.Error.WriteLine("  " + p);
    Console.Error.WriteLine($"Fonts go into {fonts}/<folder>/ (see the README there).");
    return 2;
}

// Khmer text in the findings panel is drawn with the bundled demo Hanuman (OFL); without it Khmer shows as [Khmer].
var khmer = Path.Combine(assets, "fonts", "Hanuman.ttf");
var style = new ReportStyle { KhmerFont = File.Exists(khmer) ? khmer : null };
Compare.PanelHasKhmer = style.KhmerFont != null;
Console.WriteLine($"Letters: {letters}\nFonts:   {fonts}\nOutput:  {runDir}\n");
return Letters.Run(letters, fonts, runDir, style);

// Walks up from the current folder and from the program's folder to the repository's demo assets.
static string? FindAssets()
{
    foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        for (var d = new DirectoryInfo(start); d != null; d = d.Parent)
        {
            var a = Path.Combine(d.FullName, "samples", "AIAPdfEngine.Demo", "assets");
            if (Directory.Exists(Path.Combine(a, "letters"))) return a;
        }
    return null;
}
