using AIAPdfEngine.Kernel.Font;

namespace AIAPdfEngine.Html;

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
        public int Stretch = 5;           // OS/2 width class, 5 = normal
        public string? Path;
        public int Index;                 // face index in a font collection (.ttc)
        public byte[]? Data;
        public string? StandardName;
        public PdfFont? Font;
    }

    private readonly List<Face> _faces = new();
    private readonly Dictionary<string, string> _aliases = new(StringComparer.OrdinalIgnoreCase);
    // families that only look roughly like a standard font (Verdana ~ Helvetica): used when the real font is not available
    private readonly Dictionary<string, string> _approximations = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<Face>> _systemFaces = new(StringComparer.OrdinalIgnoreCase);
    private bool _systemFonts;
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
        // metric-compatible families (and the CSS generic families) always use the standard fonts
        foreach (var a in new[] { "sans-serif", "arial", "helvetica neue", "liberation sans", "arimo", "nimbus sans", "nimbus sans l" })
            _aliases.TryAdd(a, "helvetica");
        foreach (var a in new[] { "serif", "times new roman", "liberation serif", "tinos", "nimbus roman", "nimbus roman no9 l" })
            _aliases.TryAdd(a, "times");
        foreach (var a in new[] { "monospace", "courier new", "liberation mono", "cousine", "nimbus mono", "nimbus mono ps" })
            _aliases.TryAdd(a, "courier");
        // other common families: the installed font when system fonts are enabled, else the closest standard font
        foreach (var a in new[] { "verdana", "tahoma", "segoe ui", "system-ui", "-apple-system", "roboto", "open sans", "calibri", "dejavu sans", "trebuchet ms" })
            _approximations.TryAdd(a, "helvetica");
        foreach (var a in new[] { "georgia", "cambria", "garamond", "dejavu serif", "palatino linotype", "book antiqua" })
            _approximations.TryAdd(a, "times");
        foreach (var a in new[] { "consolas", "menlo", "monaco", "lucida console", "dejavu sans mono", "ui-monospace" })
            _approximations.TryAdd(a, "courier");
        return this;
    }

    /// <summary>
    /// Lets CSS font-family names find the fonts installed on the machine (Windows, macOS and Linux font folders),
    /// like a browser: "Khmer OS Muol Light" works when that font is installed. Only the font names are read
    /// up front; a font file is loaded when a family asks for it. Registered fonts win over installed ones, and
    /// installed fonts are not used as automatic fallbacks.
    /// </summary>
    public FontProvider AddSystemFonts() { _systemFonts = true; return this; }

    /// <summary>Registers a font file. The family/style come from the font, or from the arguments.</summary>
    public FontProvider AddFont(string path, string? family = null, bool? bold = null, bool? italic = null) =>
        AddFont(File.ReadAllBytes(path), family, bold, italic, path);

    public FontProvider AddFont(byte[] data, string? family = null, bool? bold = null, bool? italic = null, string? path = null)
    {
        // a collection (.ttc) registers all of its fonts
        int count = data.Length > 12 && data[0] == 't' && data[1] == 't' && data[2] == 'c' && data[3] == 'f'
            ? (data[8] << 24) | (data[9] << 16) | (data[10] << 8) | data[11] : 1;
        for (int i = 0; i < NetCompat.Clamp(count, 1, 256); i++) AddFace(data, i, family, bold, italic, path);
        return this;
    }

    private void AddFace(byte[] data, int index, string? family, bool? bold, bool? italic, string? path)
    {
        var ttf = new TrueTypeFont(data, index);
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
            Stretch = ttf.WidthClass,
            Data = data, Path = path, Index = index
        };
        if (face.Bold && face.Weight < 600) face.Weight = 700;
        _faces.Add(face);
        // also reachable by PostScript name and by its plain family name (e.g. "AIA Everest Medium")
        _aliases.TryAdd(ttf.PostScriptName.ToLowerInvariant(), face.Family);
        if (ttf.FamilyName.Length > 0 && !ttf.FamilyName.Equals(face.Family, StringComparison.OrdinalIgnoreCase))
            _aliases.TryAdd(ttf.FamilyName.ToLowerInvariant(), face.Family);
    }

    /// <summary>Registers every .ttf/.otf/.ttc file of a folder (recursively).</summary>
    public FontProvider AddDirectory(string dir)
    {
        if (!Directory.Exists(dir)) return this;
        // sorted by path so the registration order (which decides ties between fallback fonts) does not depend on the file system
        foreach (var f in Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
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
        if (f.Standard) f.Font = PdfFontFactory.CreateFont(f.StandardName!);
        else
        {
            f.Data ??= File.ReadAllBytes(f.Path!);
            f.Font = PdfFontFactory.CreateTtcFont(f.Data, f.Index);
        }
        return f.Font;
    }

    private List<Face> Registered(string family, out string resolved)
    {
        var fam = family;
        for (int guard = 0; guard < 4 && !_faces.Any(f => f.Family == fam) && _aliases.TryGetValue(fam, out var target); guard++) fam = target;
        resolved = fam;
        var faces = _faces.Where(f => f.Family == fam).ToList();
        // "AIA Everest" also finds faces registered as "AIA Everest Medium", "AIA Everest Bold" ... (fonts without name ID 16)
        if (faces.Count == 0) faces = _faces.Where(f => f.Family.StartsWith(fam + " ", StringComparison.Ordinal)).ToList();
        return faces;
    }

    private List<Face> Installed(string fam)
    {
        if (!_systemFonts) return new List<Face>();
        if (!_systemFaces.TryGetValue(fam, out var faces))
            _systemFaces[fam] = faces = SystemFonts.Find(fam).Select(e => new Face
            {
                Family = fam, Path = e.Path, Index = e.Index, Weight = e.Weight, Stretch = e.Stretch, Bold = e.Weight >= 600, Italic = e.Italic
            }).ToList();
        return faces;
    }

    /// <summary>Finds the best face of a family; tells whether bold / italic must be simulated.</summary>
    public PdfFont? Find(string family, bool bold, bool italic, out bool simulateBold, out bool simulateItalic)
    {
        simulateBold = simulateItalic = false;
        var fam = family.Trim().Trim('"', '\'').ToLowerInvariant();
        // registered fonts (and metric-compatible standard fonts), then installed fonts, then approximations
        var faces = Registered(fam, out var resolved);
        if (faces.Count == 0) faces = Installed(fam);
        if (faces.Count == 0 && resolved != fam) faces = Installed(resolved);
        if (faces.Count == 0 && _approximations.TryGetValue(fam, out var approx)) faces = Registered(approx, out _);
        if (faces.Count == 0) return null;
        // CSS font matching (font-stretch: normal first): "AIA Everest" picks Regular, not Condensed, when both are installed
        int stretch = faces.Min(f => StretchDistance(f.Stretch));
        faces = faces.Where(f => StretchDistance(f.Stretch) == stretch).ToList();
        var styled = faces.Where(f => f.Italic == italic).ToList();
        if (styled.Count == 0) styled = faces;
        var pick = styled.OrderBy(f => WeightDistance(f.Weight, bold ? 700 : 400)).First();
        simulateBold = bold && pick.Weight < 600;
        simulateItalic = italic && !pick.Italic;
        return Load(pick);
    }

    /// <summary>CSS font-stretch matching for "normal": narrower widths first (4, 3, ..), then wider ones.</summary>
    private static int StretchDistance(int have) => have <= 5 ? 5 - have : 10 + have;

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
            .Select(g => g.OrderBy(f => StretchDistance(f.Stretch)).ToList())
            .Select(g => Load(g.FirstOrDefault(f => f.Bold == bold && !f.Italic) ?? g.FirstOrDefault(f => !f.Italic) ?? g.First()));

    /// <summary>
    /// pdfHTML fallback order: all registered faces ranked like iText's <c>FontSelector</c> for the last font family –
    /// weight equal +1 / 300 or more apart -1, bold wanted ±5 (an unwanted bold face -3), italic likewise – ties keep the
    /// registration order. Faces of the listed families come first (in the order of the list).
    /// </summary>
    internal IEnumerable<PdfFont> RankedFallbacks(IList<string> families, int weight, bool italic)
    {
        bool wantBold = weight > 500;
        int Score(Face f)
        {
            int w = f.Weight, s = 0;
            bool fb = f.Bold || w > 500;
            if (w == weight) s += 1; else if (Math.Abs(w - weight) >= 300) s -= 1;
            s += wantBold ? (fb ? 5 : -5) : (fb ? -3 : 0);
            s += italic ? (f.Italic ? 5 : -5) : (f.Italic ? -3 : 0);
            return s;
        }
        var listed = new List<Face>();
        foreach (var fam in families)
            foreach (var f in Registered(fam.Trim().Trim('"', '\'').ToLowerInvariant(), out _).OrderByDescending(Score))
                if (!listed.Contains(f)) listed.Add(f);
        // OrderByDescending is stable: equal scores keep the registration order
        return listed.Concat(_faces.Where(f => !listed.Contains(f)).OrderByDescending(Score)).Select(Load);
    }

    private readonly Dictionary<int, PdfFont?> _lastResort = new();

    /// <summary>Families tried first for characters no registered font has (symbols, arrows, other scripts), like a browser.</summary>
    private static readonly string[] PreferredLastResort =
    {
        "segoe ui symbol", "segoe ui emoji", "dejavu sans", "noto sans symbols", "noto sans symbols 2", "noto sans", "arial unicode ms",
        "symbola", "liberation sans", "freesans", "segoe ui", "arial", "noto sans cjk sc", "microsoft yahei", "simsun", "ms gothic"
    };

    /// <summary>
    /// An installed font that has a glyph for <paramref name="cp"/> when no registered font has one (browsers fall back to
    /// any system font): regular faces of well-known Unicode fonts first, then any face. Null when system fonts are off.
    /// </summary>
    internal PdfFont? LastResort(int cp)
    {
        if (!_systemFonts) return null;
        lock (_lastResort)
        {
            if (_lastResort.TryGetValue(cp, out var cached)) return cached;
            SystemFonts.Entry? pick = null;
            foreach (var fam in PreferredLastResort)
            {
                pick = SystemFonts.Find(fam).OrderBy(e => e.Italic ? 1 : 0).ThenBy(e => Math.Abs(e.Weight - 400)).FirstOrDefault(e => SystemFonts.Covers(e, cp));
                if (pick != null) break;
            }
            pick ??= SystemFonts.All().Where(e => !e.Italic).OrderBy(e => Math.Abs(e.Weight - 400)).FirstOrDefault(e => SystemFonts.Covers(e, cp));
            PdfFont? font = null;
            if (pick != null)
            {
                var face = new Face { Family = pick.Families.First(), Path = pick.Path, Index = pick.Index, Weight = pick.Weight, Italic = pick.Italic };
                var same = _lastResortFaces.FirstOrDefault(f => f.Path == face.Path && f.Index == face.Index);
                if (same == null) { _lastResortFaces.Add(face); same = face; }
                try { font = Load(same); } catch (Exception) { font = null; }
            }
            _lastResort[cp] = font;
            return font;
        }
    }

    private readonly List<Face> _lastResortFaces = new();

    internal IEnumerable<PdfFont> StandardFallbacks() =>
        _faces.Where(f => f.Standard && !f.Bold && !f.Italic).Select(Load);
}

/// <summary>
/// A provider with the standard PDF fonts and, like a browser, the fonts installed on the machine
/// (found by CSS family name, see <see cref="FontProvider.AddSystemFonts"/>).
/// </summary>
public class DefaultFontProvider : FontProvider
{
    public DefaultFontProvider(bool registerStandardPdfFonts = true, bool registerShippedFonts = false, bool registerSystemFonts = true)
    {
        if (registerStandardPdfFonts) AddStandardPdfFonts();
        if (registerSystemFonts) AddSystemFonts();
    }
}
