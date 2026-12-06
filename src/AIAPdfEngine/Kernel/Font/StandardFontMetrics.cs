using System.Globalization;
using System.Text;

namespace AIAPdfEngine.Kernel.Font;

public static class StandardFonts
{
    public const string COURIER = "Courier", COURIER_BOLD = "Courier-Bold", COURIER_OBLIQUE = "Courier-Oblique", COURIER_BOLDOBLIQUE = "Courier-BoldOblique";
    public const string HELVETICA = "Helvetica", HELVETICA_BOLD = "Helvetica-Bold", HELVETICA_OBLIQUE = "Helvetica-Oblique", HELVETICA_BOLDOBLIQUE = "Helvetica-BoldOblique";
    public const string TIMES_ROMAN = "Times-Roman", TIMES_BOLD = "Times-Bold", TIMES_ITALIC = "Times-Italic", TIMES_BOLDITALIC = "Times-BoldItalic";
    public const string ZAPFDINGBATS = "ZapfDingbats";

    internal static readonly string[] All =
    {
        COURIER, COURIER_BOLD, COURIER_OBLIQUE, COURIER_BOLDOBLIQUE, HELVETICA, HELVETICA_BOLD, HELVETICA_OBLIQUE, HELVETICA_BOLDOBLIQUE,
        TIMES_ROMAN, TIMES_BOLD, TIMES_ITALIC, TIMES_BOLDITALIC, ZAPFDINGBATS
    };

    public static bool IsStandardFont(string name) => All.Contains(name);
}

/// <summary>AFM metrics (WinAnsi range 32..126 plus derived values) for the standard 14 fonts.</summary>
internal sealed class StandardFontMetrics
{
    public string Name = "";
    public int[] Ascii = new int[95];   // widths for 32..126
    public int Ascent, Descent, CapHeight, XHeight, StemV, ItalicAngle;
    public int[] BBox = new int[4];
    public bool Fixed, Bold, Italic, Serif, Symbolic;
    public int SingleQuote, DoubleQuote, DigitWidth;

    private static readonly Dictionary<string, StandardFontMetrics> Cache = new();

    private static int[] Parse(string s) => s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => int.Parse(x, CultureInfo.InvariantCulture)).ToArray();

    private const string HelveticaW =
        "278 278 355 556 556 889 667 191 333 333 389 584 278 333 278 278 556 556 556 556 556 556 556 556 556 556 278 278 584 584 584 556 1015 " +
        "667 667 722 722 667 611 778 722 278 500 667 556 833 722 778 667 778 722 667 611 722 667 944 667 667 611 278 278 278 469 556 333 " +
        "556 556 500 556 556 278 556 556 222 222 500 222 833 556 556 556 556 333 500 278 556 500 722 500 500 500 334 260 334 584";
    private const string HelveticaBoldW =
        "278 333 474 556 556 889 722 238 333 333 389 584 278 333 278 278 556 556 556 556 556 556 556 556 556 556 333 333 584 584 584 611 975 " +
        "722 722 722 722 667 611 778 722 278 556 722 611 833 722 778 667 778 722 667 611 722 667 944 667 667 611 333 278 333 584 556 333 " +
        "556 611 556 611 556 333 611 611 278 278 556 278 889 611 611 611 611 389 556 333 611 556 778 556 556 500 389 280 389 584";
    private const string TimesW =
        "250 333 408 500 500 833 778 180 333 333 500 564 250 333 250 278 500 500 500 500 500 500 500 500 500 500 278 278 564 564 564 444 921 " +
        "722 667 667 722 611 556 722 722 333 389 722 611 889 722 722 556 722 667 556 611 722 722 944 722 722 611 333 278 333 469 500 333 " +
        "444 500 444 500 444 333 500 500 278 278 500 278 778 500 500 500 500 333 389 278 500 500 722 500 500 444 480 200 480 541";
    private const string TimesBoldW =
        "250 333 555 500 500 1000 833 278 333 333 500 570 250 333 250 278 500 500 500 500 500 500 500 500 500 500 333 333 570 570 570 500 930 " +
        "722 667 722 722 667 611 778 778 389 500 778 667 944 722 778 611 778 722 556 667 722 722 1000 722 722 667 333 278 333 581 500 333 " +
        "500 556 444 556 444 333 500 556 278 333 556 278 833 556 500 556 556 444 389 333 556 500 722 500 500 444 394 220 394 520";
    private const string TimesItalicW =
        "250 333 420 500 500 833 778 214 333 333 500 675 250 333 250 278 500 500 500 500 500 500 500 500 500 500 333 333 675 675 675 500 920 " +
        "611 611 667 722 611 611 722 722 333 444 667 556 833 667 722 611 722 611 500 556 722 611 833 611 556 556 389 278 389 422 500 333 " +
        "500 500 444 500 444 278 500 500 278 278 444 278 722 500 500 500 500 389 389 278 500 444 667 444 444 389 400 275 400 541";
    private const string TimesBoldItalicW =
        "250 389 555 500 500 833 778 278 333 333 500 570 250 333 250 278 500 500 500 500 500 500 500 500 500 500 333 333 570 570 570 500 832 " +
        "667 667 667 722 667 667 722 778 389 500 667 611 889 722 722 611 722 667 556 611 722 667 889 667 611 611 333 278 333 570 500 333 " +
        "500 500 444 500 444 333 500 556 278 278 500 278 778 556 500 500 500 389 389 278 556 444 667 500 444 389 348 220 348 570";

    public static StandardFontMetrics Get(string name)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(name, out var m)) return m;
            m = Create(name);
            Cache[name] = m;
            return m;
        }
    }

    private static StandardFontMetrics Create(string name)
    {
        var m = new StandardFontMetrics { Name = name };
        bool bold = name.Contains("Bold"), italic = name.Contains("Oblique") || name.Contains("Italic");
        m.Bold = bold; m.Italic = italic;
        if (name.StartsWith("Helvetica"))
        {
            m.Ascii = Parse(bold ? HelveticaBoldW : HelveticaW);
            m.Ascent = 718; m.Descent = -207; m.CapHeight = 718; m.XHeight = bold ? 532 : 523; m.StemV = bold ? 140 : 88;
            m.BBox = bold ? new[] { -170, -228, 1003, 962 } : new[] { -166, -225, 1000, 931 };
            m.ItalicAngle = italic ? -12 : 0;
            m.SingleQuote = bold ? 278 : 222; m.DoubleQuote = bold ? 500 : 333; m.DigitWidth = 556;
        }
        else if (name.StartsWith("Times"))
        {
            m.Ascii = Parse(bold ? (italic ? TimesBoldItalicW : TimesBoldW) : (italic ? TimesItalicW : TimesW));
            m.Ascent = 683; m.Descent = -217; m.CapHeight = bold ? 676 : 662; m.XHeight = bold ? 461 : 450; m.StemV = bold ? 139 : 84;
            m.BBox = new[] { -168, -218, 1000, 898 };
            m.ItalicAngle = italic ? -15 : 0; m.Serif = true;
            m.SingleQuote = 333; m.DoubleQuote = bold ? 500 : (italic ? 556 : 444); m.DigitWidth = 500;
        }
        else if (name.StartsWith("Courier"))
        {
            m.Ascii = Enumerable.Repeat(600, 95).ToArray();
            m.Ascent = 629; m.Descent = -157; m.CapHeight = 562; m.XHeight = 426; m.StemV = bold ? 106 : 51;
            m.BBox = new[] { -23, -250, 715, 805 };
            m.ItalicAngle = italic ? -12 : 0; m.Fixed = true; m.Serif = true;
            m.SingleQuote = 600; m.DoubleQuote = 600; m.DigitWidth = 600;
        }
        else // ZapfDingbats
        {
            m.Ascii = Enumerable.Repeat(788, 95).ToArray();
            m.Ascii[0] = 278; m.Ascii['4' - 32] = 760; m.Ascii['l' - 32] = 791; m.Ascii['n' - 32] = 761; m.Ascii['u' - 32] = 759; m.Ascii['8' - 32] = 776;
            m.Ascent = 820; m.Descent = -143; m.CapHeight = 820; m.StemV = 90; m.Symbolic = true;
            m.BBox = new[] { -1, -143, 981, 820 };
            m.DigitWidth = 788;
        }
        return m;
    }

    /// <summary>Width (1/1000 em) of a WinAnsi byte value.</summary>
    public int GetWidth(int code)
    {
        if (code >= 32 && code <= 126) return Ascii[code - 32];
        if (Symbolic) return 788;
        if (Fixed) return 600;
        char ch = WinAnsi.ToUnicode(code);
        switch (ch)
        {
            case ' ': return Ascii[0];
            case '•': return 350;
            case '–': return DigitWidth;
            case '—': case '…': case '‰': case '™': return 1000;
            case '‘': case '’': case '‚': case '‹': case '›': return SingleQuote;
            case '“': case '”': case '„': return DoubleQuote;
            case '¡': return Ascii['!' - 32];
            case '¿': return Ascii['?' - 32];
            case '©': case '®': return Serif ? 760 : 737;
            case '°': return 400;
            case '±': case '×': case '÷': case '¬': return Ascii['+' - 32];
            case 'ß': return Serif ? 500 : 611;
            case 'æ': return Serif ? 667 : 889;
            case 'Æ': return Serif ? 889 : 1000;
            case 'ø': return Ascii['o' - 32];
            case 'Ø': return Ascii['O' - 32];
            case 'Þ': return Ascii['P' - 32];
            case 'þ': return Ascii['p' - 32];
            case 'Ð': return Ascii['D' - 32];
            case 'ð': return Ascii['o' - 32];
            case '¹': case '²': case '³': return Serif ? 300 : 333;
            case '¼': case '½': case '¾': return Serif ? 750 : 834;
            case 'Œ': return Serif ? 889 : 1000;
            case 'œ': return Serif ? 722 : 944;
        }
        var decomposed = ch.ToString().Normalize(NormalizationForm.FormD);
        if (decomposed.Length > 0 && decomposed[0] >= 32 && decomposed[0] <= 126 && decomposed[0] != ch) return Ascii[decomposed[0] - 32];
        return DigitWidth;
    }
}

/// <summary>WinAnsiEncoding (CP1252) conversion.</summary>
internal static class WinAnsi
{
    private static readonly char[] High =
    {
        '€', '\0', '‚', 'ƒ', '„', '…', '†', '‡', 'ˆ', '‰', 'Š', '‹', 'Œ', '\0', 'Ž', '\0',
        '\0', '‘', '’', '“', '”', '•', '–', '—', '˜', '™', 'š', '›', 'œ', '\0', 'ž', 'Ÿ'
    };
    private static readonly Dictionary<char, byte> Reverse = Build();

    private static Dictionary<char, byte> Build()
    {
        var d = new Dictionary<char, byte>();
        for (int i = 0; i < 32; i++) if (High[i] != '\0') d[High[i]] = (byte)(0x80 + i);
        return d;
    }

    public static char ToUnicode(int code) => code >= 0x80 && code < 0xA0 ? High[code - 0x80] : (char)code;

    /// <summary>Returns -1 when the character is not encodable.</summary>
    public static int FromUnicode(char c)
    {
        if (c < 0x80 || (c >= 0xA0 && c <= 0xFF)) return c;
        if (Reverse.TryGetValue(c, out var b)) return b;
        return c switch { '‐' or '‑' or '−' => '-', ' ' or ' ' or ' ' or ' ' => ' ', _ => -1 };
    }
}
