using MiniPdf.Kernel.Font;

namespace MiniPdf.Html;

/// <summary>
/// Font registry used by the HTML converter: maps CSS font-family names (and bold/italic) to fonts.
/// Register .ttf/.otf files or whole folders; registered fonts are also used as automatic fallbacks
/// for characters the chosen font cannot display (e.g. Khmer text with font-family: Arial).
/// </summary>
public class FontProvider
{
    private sealed class Face
    {
        public string Family = "";
        public bool Bold, Italic, Standard;
        public int Weight = 400;
        public string? Path;
        public byte[]? Data;
        public string? StandardName;
        public PdfFont? Font;
    }

    private readonly List<Face> _faces = new();
    private readonly Dictionary<string, string> _aliases = new(StringComparer.OrdinalIgnoreCase);
    private string _defaultFamily = "times";

    public FontProvider() { }

    /// <summary>Adds the 14 standard PDF fonts with the usual CSS aliases (serif, sans-serif, monospace, Arial ...).</summary>
    public FontProvider AddStandardPdfFonts()
    {
        void Std(string family, string regular, string bold, string italic, string boldItalic)
        {
            _faces.Add(new Face { Family = family, Standard = true, StandardName = regular });
            _faces.Add(new Face { Family = family, Bold = true, Weight = 700, Standard = true, StandardName = bold });
            _faces.Add(new Face { Family = family, Italic = true, Standard = true, StandardName = italic });
            _faces.Add(new Face { Family = family, Bold = true, Weight = 700, Italic = true, Standard = true, StandardName = boldItalic });
        }
        Std("helvetica", StandardFonts.HELVETICA, StandardFonts.HELVETICA_BOLD, StandardFonts.HELVETICA_OBLIQUE, StandardFonts.HELVETICA_BOLDOBLIQUE);
        Std("times", StandardFonts.TIMES_ROMAN, StandardFonts.TIMES_BOLD, StandardFonts.TIMES_ITALIC, StandardFonts.TIMES_BOLDITALIC);
        Std("courier", StandardFonts.COURIER, StandardFonts.COURIER_BOLD, StandardFonts.COURIER_OBLIQUE, StandardFonts.COURIER_BOLDOBLIQUE);
        foreach (var a in new[] { "sans-serif", "arial", "helvetica neue", "verdana", "tahoma", "segoe ui", "system-ui", "-apple-system", "roboto", "open sans", "calibri", "liberation sans", "dejavu sans" })
            _aliases.TryAdd(a, "helvetica");
        foreach (var a in new[] { "serif", "times new roman", "georgia", "cambria", "garamond", "liberation serif", "dejavu serif" })
            _aliases.TryAdd(a, "times");
        foreach (var a in new[] { "monospace", "courier new", "consolas", "menlo", "monaco", "lucida console", "liberation mono", "dejavu sans mono", "ui-monospace" })
            _aliases.TryAdd(a, "courier");
        return this;
    }

    /// <summary>Registers a font file. The family/style come from the font, or from the arguments.</summary>
    public FontProvider AddFont(string path, string? family = null, bool? bold = null, bool? italic = null) =>
        AddFont(File.ReadAllBytes(path), family, bold, italic, path);

    public FontProvider AddFont(byte[] data, string? family = null, bool? bold = null, bool? italic = null, string? path = null)
    {
        var ttf = new TrueTypeFont(data);
        string sub = ttf.SubfamilyName.ToLowerInvariant();
        // like browsers, prefer the typographic family (name ID 16): "AIA Everest Medium" -> "AIA Everest"
        string fam = family ?? (ttf.TypographicFamilyName.Length > 0 ? ttf.TypographicFamilyName : ttf.FamilyName);
        int weight = ttf.WeightClass is >= 1 and <= 1000 ? ttf.WeightClass : 400;
        if (bold == true && weight < 600) weight = 700;
        if (bold == false && weight >= 600) weight = 400;
        var face = new Face
        {
            Family = fam.ToLowerInvariant(),
            Bold = bold ?? (weight >= 600 || sub.Contains("bold")),
            Italic = italic ?? (ttf.ItalicAngle != 0 || sub.Contains("italic") || sub.Contains("oblique")),
            Weight = weight,
            Data = data, Path = path
        };
        if (face.Bold && face.Weight < 600) face.Weight = 700;
        _faces.Add(face);
        // also reachable by PostScript name and by its plain family name (e.g. "AIA Everest Medium")
        _aliases.TryAdd(ttf.PostScriptName.ToLowerInvariant(), face.Family);
        if (ttf.FamilyName.Length > 0 && !ttf.FamilyName.Equals(face.Family, StringComparison.OrdinalIgnoreCase))
            _aliases.TryAdd(ttf.FamilyName.ToLowerInvariant(), face.Family);
        return this;
    }

    /// <summary>Registers every .ttf/.otf/.ttc file of a folder (recursively).</summary>
    public FontProvider AddDirectory(string dir)
    {
        if (!Directory.Exists(dir)) return this;
        foreach (var f in Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories))
        {
            var ext = Path.GetExtension(f).ToLowerInvariant();
            if (ext is not (".ttf" or ".otf" or ".ttc")) continue;
            try { AddFont(f); } catch { /* not a usable font */ }
        }
        return this;
    }

    /// <summary>Adds an alias, e.g. AddAlias("Khmer OS", "battambang").</summary>
    public FontProvider AddAlias(string alias, string family) { _aliases[alias] = family.ToLowerInvariant(); return this; }

    /// <summary>Family used when the CSS asks for nothing the provider knows (default "times", like browsers).</summary>
    public FontProvider SetDefaultFamily(string family) { _defaultFamily = family.ToLowerInvariant(); return this; }

    public IEnumerable<string> GetFamilies() => _faces.Select(f => f.Family).Distinct();

    private PdfFont Load(Face f)
    {
        if (f.Font != null) return f.Font;
        f.Font = f.Standard ? PdfFontFactory.CreateFont(f.StandardName!) : PdfFontFactory.CreateFont(f.Data!);
        return f.Font;
    }

    /// <summary>Finds the best face of a family; tells whether bold / italic must be simulated.</summary>
    public PdfFont? Find(string family, bool bold, bool italic, out bool simulateBold, out bool simulateItalic)
    {
        simulateBold = simulateItalic = false;
        var fam = family.Trim().Trim('"', '\'').ToLowerInvariant();
        for (int guard = 0; guard < 4 && !_faces.Any(f => f.Family == fam) && _aliases.TryGetValue(fam, out var target); guard++) fam = target;
        var faces = _faces.Where(f => f.Family == fam).ToList();
        // "AIA Everest" also finds faces registered as "AIA Everest Medium", "AIA Everest Bold" ... (fonts without name ID 16)
        if (faces.Count == 0) faces = _faces.Where(f => f.Family.StartsWith(fam + " ", StringComparison.Ordinal)).ToList();
        if (faces.Count == 0) return null;
        var styled = faces.Where(f => f.Italic == italic).ToList();
        if (styled.Count == 0) styled = faces;
        var pick = styled.OrderBy(f => WeightDistance(f.Weight, bold ? 700 : 400)).First();
        simulateBold = bold && pick.Weight < 600;
        simulateItalic = italic && !pick.Italic;
        return Load(pick);
    }

    /// <summary>CSS font matching order: for 400 try 500, then lighter, then heavier; for 700 try heavier, then lighter.</summary>
    private static int WeightDistance(int have, int want)
    {
        if (have == want) return 0;
        if (want == 400)
        {
            if (have == 500) return 1;
            return have < 400 ? 10 + (400 - have) : 2000 + have;
        }
        return have > want ? have - want : 1000 + (want - have);
    }

    public PdfFont GetDefault(bool bold, bool italic, out bool simBold, out bool simItalic) =>
        Find(_defaultFamily, bold, italic, out simBold, out simItalic) ?? Find("times", bold, italic, out simBold, out simItalic)
        ?? PdfFontFactory.CreateFont(StandardFonts.TIMES_ROMAN);

    /// <summary>Regular faces of all embedded (non standard) fonts – used as glyph fallbacks.</summary>
    internal IEnumerable<PdfFont> EmbeddedFallbacks(bool bold) =>
        _faces.Where(f => !f.Standard).GroupBy(f => f.Family)
            .Select(g => Load(g.FirstOrDefault(f => f.Bold == bold && !f.Italic) ?? g.FirstOrDefault(f => !f.Italic) ?? g.First()));

    internal IEnumerable<PdfFont> StandardFallbacks() =>
        _faces.Where(f => f.Standard && !f.Bold && !f.Italic).Select(Load);
}

/// <summary>A provider with the standard PDF fonts and optionally the operating system's fonts.</summary>
public class DefaultFontProvider : FontProvider
{
    public DefaultFontProvider(bool registerStandardPdfFonts = true, bool registerShippedFonts = false, bool registerSystemFonts = false)
    {
        if (registerStandardPdfFonts) AddStandardPdfFonts();
        if (registerSystemFonts)
        {
            foreach (var dir in new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Fonts),
                // Windows 10+: fonts installed "for current user only"
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Fonts"),
                "/usr/share/fonts", "/usr/local/share/fonts", "/Library/Fonts",
                "/System/Library/Fonts", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".fonts")
            })
                if (!string.IsNullOrEmpty(dir)) AddDirectory(dir);
        }
    }
}
