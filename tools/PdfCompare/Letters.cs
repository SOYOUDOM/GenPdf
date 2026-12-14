// Converts every template of every letter (letters/<Letter>/Html/*.html) with AIAPdfEngine – pdfHTML default mode,
// fonts registered like production (new FontProvider() + AddDirectory(<product font folder>)) – and writes a comparison
// report against the iText7 pages of that template (listed in letters/<Letter>/compare.txt). Templates are only read,
// never changed. Every output file and report title names the letter and the template file.
using AIAPdfEngine.Html;
using AIAPdfEngine.Kernel.Parser;
using AIAPdfEngine.Kernel.Pdf;
using AIAPdfEngine.Kernel.Utils;

namespace PdfCompare;

static class Letters
{
    sealed class LetterMap
    {
        public string? Fonts;
        public readonly Dictionary<string, (string file, string pages)> Templates = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Checks before anything is converted: every letter has compare.txt, every template a reference line,
    /// every reference file and font folder exists. Returns the problems (empty = ready).</summary>
    public static List<string> Check(string lettersDir, string fontsRoot)
    {
        var problems = new List<string>();
        foreach (var letterDir in LetterDirs(lettersDir))
        {
            var letter = Path.GetFileName(letterDir);
            var cfg = Path.Combine(letterDir, "compare.txt");
            if (!File.Exists(cfg)) { problems.Add($"{letter}: compare.txt is missing"); continue; }
            var map = ReadMap(cfg);
            if (map.Fonts == null) problems.Add($"{letter}: compare.txt has no 'fonts | <folder>' line");
            else if (!HasFonts(Path.Combine(fontsRoot, map.Fonts)))
                problems.Add($"{letter}: font folder {Path.Combine(fontsRoot, map.Fonts)} is missing or has no .ttf/.otf files");
            var templates = Directory.GetFiles(Path.Combine(letterDir, "Html"), "*.html").Select(Path.GetFileName).ToList();
            foreach (var t in templates)
            {
                if (!map.Templates.TryGetValue(t!, out var m)) problems.Add($"{letter}: {t} has no line in compare.txt");
                else if (m.file != "-" && !File.Exists(Path.Combine(letterDir, "iText7", m.file)))
                    problems.Add($"{letter}: {t} -> iText7/{m.file} does not exist");
            }
            foreach (var t in map.Templates.Keys.Where(k => !templates.Contains(k, StringComparer.OrdinalIgnoreCase)))
                problems.Add($"{letter}: compare.txt names {t}, but Html/{t} does not exist");
        }
        return problems;
    }

    public static int Run(string lettersDir, string fontsRoot, string runDir, ReportStyle style)
    {
        Directory.CreateDirectory(runDir);
        var summary = new List<string>
        {
            $"# Letter comparison {Path.GetFileName(runDir)}: AIAPdfEngine vs iText7 production",
            "",
            $"Every template was converted again in this run ({DateTime.Now:yyyy-MM-dd HH:mm:ss}) with the current AIAPdfEngine build and compared with the existing iText7 output.",
            "G = match (up to 0.5pt), A = review (0.5–2pt), R = differs (> 2pt). LANGUAGE = the two pages are not in the same language.",
            "",
            "| Letter | Template | Fonts | iText7 reference (pages) | Result per page | Report |",
            "|---|---|---|---|---|---|"
        };
        var notCompared = new List<string>();
        var details = new List<string>();
        int count = 0, missing = 0, mismatches = 0;
        foreach (var letterDir in LetterDirs(lettersDir))
        {
            var letter = Path.GetFileName(letterDir);
            var map = ReadMap(Path.Combine(letterDir, "compare.txt"));
            var fonts = Path.Combine(fontsRoot, map.Fonts!);
            var letterOut = Path.Combine(runDir, letter);
            Directory.CreateDirectory(letterOut);
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var html in Directory.GetFiles(Path.Combine(letterDir, "Html"), "*.html").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                var template = Path.GetFileName(html);
                var stem = Path.GetFileNameWithoutExtension(html);
                var newPdf = Path.Combine(letterOut, $"{letter}_{stem}_AIAPdfEngine.pdf");
                Convert(html, newPdf, fonts);
                count++;
                var m = map.Templates[template];
                if (m.file == "-")
                {
                    missing++;
                    Console.WriteLine($"{letter,-24} {template,-22} converted, no iText7 file to compare with");
                    summary.Add($"| {letter} | {template} | {map.Fonts} | – (no iText7 file) | – | [{Path.GetFileName(newPdf)}]({Link(letter, newPdf)}) |");
                    continue;
                }
                used.Add(m.file);
                var refPdf = Path.Combine(letterOut, $"{letter}_{stem}_iText7.pdf");
                ExtractPages(Path.Combine(letterDir, "iText7", m.file), m.pages, refPdf);
                var report = Path.Combine(letterOut, $"{letter}_{stem}_comparison.pdf");
                style.Source = $"iText7: {m.file}, page {m.pages} | fonts: {map.Fonts}";
                var found = new List<string>();
                var causes = new List<string>();
                var pages = Report.Write(newPdf, refPdf, report, $"{letter} | {template}", style, found, causes);
                var res = string.Join(" ", pages.Select((w, k) => $"p{k + 1}:{"GAR"[w]}"));
                var lang = LanguageCheck(newPdf, refPdf);
                if (lang != null) { mismatches++; res += " LANGUAGE: " + lang; found.Insert(0, "- [R] LANGUAGE: " + lang); }
                if (found.Count > 0)
                {
                    details.Add("");
                    details.Add($"### {letter} / {template} ({res})");
                    details.Add($"iText7: {m.file}, page {m.pages}. Report: {letter}/{Path.GetFileName(report)}");
                    details.AddRange(found);
                    if (causes.Count > 0)
                    {
                        details.Add("- *Probable cause & where to look (automatic guess from fixed rules – always re-analyse):*");
                        details.AddRange(causes);
                    }
                }
                Console.WriteLine($"{letter,-24} {template,-22} {res}");
                summary.Add($"| {letter} | {template} | {map.Fonts} | {m.file} ({m.pages}) | {res} | [{Path.GetFileName(report)}]({Link(letter, report)}) |");
            }
            foreach (var f in Directory.GetFiles(Path.Combine(letterDir, "iText7"), "*.pdf").Select(Path.GetFileName)
                         .Where(f => !used.Contains(f!)).OrderBy(f => f))
                notCompared.Add($"- {letter}: iText7/{f} – {WhyNotCompared(f!)}");
        }
        summary.Add("");
        summary.Add($"{count} templates converted, {count - missing} compared, {missing} without an iText7 file, {mismatches} language mismatches.");
        summary.Add("");
        summary.Add("## Details of every amber/red page");
        summary.Add("Positions are PDF points from the top of the page; \"lower\" = AIAPdfEngine is lower than iText7.");
        if (details.Count == 0) { summary.Add(""); summary.Add("Nothing to report – every page matches."); }
        summary.AddRange(details);
        if (notCompared.Count > 0)
        {
            summary.Add("");
            summary.Add("iText7 files not compared page by page (their pages are covered by the files above):");
            summary.AddRange(notCompared);
        }
        File.WriteAllLines(Path.Combine(runDir, "SUMMARY.md"), summary);
        Console.WriteLine($"\n{count} templates converted, {count - missing} compared, {missing} without an iText7 file, {mismatches} language mismatches.");
        Console.WriteLine("G = match (up to 0.5pt), A = review (0.5–2pt), R = differs (> 2pt)");
        Console.WriteLine($"Reports and SUMMARY.md: {runDir}");
        return mismatches > 0 ? 1 : 0;
    }

    static IEnumerable<string> LetterDirs(string lettersDir) =>
        Directory.GetDirectories(lettersDir).Where(d => Directory.Exists(Path.Combine(d, "Html")))
            .OrderBy(d => d, StringComparer.OrdinalIgnoreCase);

    static bool HasFonts(string dir) =>
        Directory.Exists(dir) && Directory.EnumerateFiles(dir).Any(f =>
            f.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".otf", StringComparison.OrdinalIgnoreCase));

    static string Link(string letter, string file) => $"{letter}/{Uri.EscapeDataString(Path.GetFileName(file))}";

    static string WhyNotCompared(string file)
    {
        var f = file.ToUpperInvariant();
        if (f.Contains("PWD")) return "password-protected copy";
        if (f.Contains("CCOI") || f.Contains("LRICOI")) return "combined certificate (the per-language files or pages are compared)";
        return "not listed in compare.txt";
    }

    /// <summary>Compares the share of Khmer letters on each page pair; returns a description when one page is Khmer and
    /// the other is not (e.g. a Khmer template paired with English iText7 pages), else null.</summary>
    static string? LanguageCheck(string newPdf, string refPdf)
    {
        var a = PageLanguages(newPdf);
        var b = PageLanguages(refPdf);
        var bad = new List<string>();
        for (int i = 0; i < Math.Min(a.Count, b.Count); i++)
            if (a[i] != null && b[i] != null && a[i] != b[i]) bad.Add($"p{i + 1} AIAPdfEngine {a[i]}, iText7 {b[i]}");
        return bad.Count == 0 ? null : string.Join("; ", bad);
    }

    static List<string?> PageLanguages(string pdf)
    {
        var list = new List<string?>();
        using var doc = new PdfDocument(new PdfReader(pdf));
        for (int p = 1; p <= doc.GetNumberOfPages(); p++)
        {
            var text = PdfTextExtractor.GetTextFromPage(doc.GetPage(p));
            int khmer = text.Count(c => c >= 'ក' && c <= '៿'), latin = text.Count(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z');
            list.Add(khmer + latin < 20 ? null : khmer > latin / 4 ? "Khmer" : "English");
        }
        return list;
    }

    static void Convert(string html, string outPdf, string fontsDir)
    {
        var fp = new FontProvider();
        fp.AddDirectory(fontsDir);
        var props = new ConverterProperties().SetFontProvider(fp).SetBaseUri(Path.GetDirectoryName(Path.GetFullPath(html))!);
        using var o = File.Create(outPdf);
        HtmlConverter.ConvertToPdf(File.ReadAllText(html), o, props);
    }

    /// <summary>Copies the pages "all", "last", "3" or "2-4" of <paramref name="src"/> into a new PDF.</summary>
    static void ExtractPages(string src, string pages, string outPdf)
    {
        using var from = new PdfDocument(new PdfReader(src));
        int n = from.GetNumberOfPages(), a, b;
        if (pages == "all") { a = 1; b = n; }
        else if (pages == "last") a = b = n;
        else
        {
            var p = pages.Split('-');
            a = int.Parse(p[0]);
            b = p.Length > 1 ? int.Parse(p[1]) : a;
        }
        using var to = new PdfDocument(new PdfWriter(outPdf));
        new PdfMerger(to).Merge(from, a, Math.Min(b, n));
    }

    /// <summary>compare.txt: "fonts | FLX_FONTS" and one "template | iText7 file | pages" line per template.</summary>
    static LetterMap ReadMap(string path)
    {
        var map = new LetterMap();
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;
            var p = line.Split('|').Select(s => s.Trim()).ToArray();
            if (p.Length == 2 && p[0].Equals("fonts", StringComparison.OrdinalIgnoreCase)) map.Fonts = p[1];
            else if (p.Length == 3) map.Templates[p[0]] = (p[1], p[2]);
        }
        return map;
    }
}
