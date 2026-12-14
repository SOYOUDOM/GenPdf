// PdfCompare: converts our letter templates (samples/AIAPdfEngine.Demo/assets/letters/<Letter>/Html/*.html) with
// AIAPdfEngine and compares each one page by page with its iText7 production pages (listed in <Letter>/compare.txt).
// Writes an A3 report per template with both pages side by side and the measured differences.
// Uses only AIAPdfEngine – no browser, no other tools.
//
//   dotnet run --project tools/PdfCompare                                  all letters
//   dotnet run --project tools/PdfCompare -- M009858A10 E017471A09         only these letters
//   dotnet run --project tools/PdfCompare -- M009858A10/COI_KH             only one template of a letter
//
// Options: --fonts dir   production fonts (default: letters/fonts if it exists, else the demo fonts)
//          --out dir     report folder (default: samples/AIAPdfEngine.Demo/assets/letters-comparison)
//          --khmer-font f.ttf   font for Khmer text in the findings panel (default: demo Hanuman.ttf)
using PdfCompare;

var filters = new List<string>();
var opt = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "-h" || args[i] == "--help") return Usage();
    if (args[i].StartsWith("--"))
    {
        if (i + 1 >= args.Length) return Usage();
        opt[args[i].Substring(2)] = args[++i];
    }
    else filters.Add(args[i]);
}

var assets = FindAssets();
if (assets == null)
{
    Console.Error.WriteLine("Cannot find samples/AIAPdfEngine.Demo/assets/letters – run from inside the GenPdf repository.");
    return 2;
}
var letters = Path.Combine(assets, "letters");
var fonts = opt.GetValueOrDefault("fonts")
            ?? (Directory.Exists(Path.Combine(letters, "fonts")) ? Path.Combine(letters, "fonts") : Path.Combine(assets, "fonts"));
var outDir = opt.GetValueOrDefault("out") ?? Path.Combine(assets, "letters-comparison");
var khmer = opt.GetValueOrDefault("khmer-font") ?? Path.Combine(assets, "fonts", "Hanuman.ttf");
if (!Directory.Exists(fonts)) { Console.Error.WriteLine($"Fonts folder not found: {fonts}"); return 2; }
if (!opt.ContainsKey("fonts") && !fonts.StartsWith(letters))
    Console.WriteLine($"Note: using the demo fonts ({fonts}). Put the production fonts (AIA Everest, Khmer MEF1/MEF2, Arial…) " +
                      $"in {Path.Combine(letters, "fonts")} or pass --fonts <dir> for a real comparison.");

var style = new ReportStyle { KhmerFont = File.Exists(khmer) ? khmer : null };
Compare.PanelHasKhmer = style.KhmerFont != null;
Console.WriteLine($"Letters: {letters}\nFonts:   {fonts}\nReports: {outDir}\n");
return Letters.Run(letters, fonts, outDir, style, filters);

static int Usage()
{
    Console.Error.WriteLine("usage: PdfCompare [Letter | Letter/Template ...] [--fonts dir] [--out dir] [--khmer-font f.ttf]");
    Console.Error.WriteLine("       no letter given = all letters in samples/AIAPdfEngine.Demo/assets/letters");
    return 2;
}

// Walks up from the current folder and from the tool's folder to the repository's demo assets.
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
