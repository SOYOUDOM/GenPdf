using System.Text;
using AIAPdfEngine.Kernel.Colors;
using AIAPdfEngine.Kernel.Font;
using AIAPdfEngine.Kernel.Geom;
using AIAPdfEngine.Kernel.Pdf;
using AIAPdfEngine.Kernel.Pdf.Canvas;

namespace AIAPdfEngine.Barcodes;

/// <summary>Common settings for 1D barcodes.</summary>
public abstract class Barcode1D
{
    protected string code = "";
    protected float x = 0.8f;          // narrow bar width
    protected float barHeight = 40;
    protected float textSize = 9;
    protected float baseline = 9;      // distance between bars and text baseline
    protected PdfFont? font = PdfFontFactory.CreateFont(StandardFonts.HELVETICA);
    protected string? altText;

    public void SetCode(string c) => code = c;
    public string GetCode() => code;
    public void SetX(float v) => x = v;
    public void SetBarHeight(float h) => barHeight = h;
    public void SetSize(float s) => textSize = s;
    public void SetBaseline(float b) => baseline = b;
    /// <summary>Font for the human-readable text; null hides the text.</summary>
    public void SetFont(PdfFont? f) => font = f;
    public void SetAltText(string t) => altText = t;

    /// <summary>Draws the barcode with its lower-left corner at the current origin; returns its size.</summary>
    public abstract Rectangle PlaceBarcode(PdfCanvas canvas, Color? barColor, Color? textColor);

    public PdfFormXObject CreateFormXObject(Color? barColor, Color? textColor, PdfDocument document)
    {
        var size = GetBarcodeSize();
        var xo = new PdfFormXObject(new Rectangle(0, 0, size.GetWidth(), size.GetHeight()));
        var c = new PdfCanvas(xo, document);
        PlaceBarcode(c, barColor, textColor);
        return xo;
    }

    public abstract Rectangle GetBarcodeSize();

    protected void DrawModules(PdfCanvas c, IList<bool> modules, float offsetX, float bottom, float height, Color? color)
    {
        c.SetFillColor(color ?? ColorConstants.BLACK);
        int i = 0;
        while (i < modules.Count)
        {
            if (!modules[i]) { i++; continue; }
            int j = i;
            while (j < modules.Count && modules[j]) j++;
            c.Rectangle(offsetX + i * x, bottom, (j - i) * x, height);
            i = j;
        }
        c.Fill();
    }
}

/// <summary>Code 128 (automatic switching between code sets B and C).</summary>
public class Barcode128 : Barcode1D
{
    private static readonly string[] Patterns =
    {
        "212222","222122","222221","121223","121322","131222","122213","122312","132212","221213","221312","231212","112232","122132","122231","113222",
        "123122","123221","223211","221132","221231","213212","223112","312131","311222","321122","321221","312212","322112","322211","212123","212321",
        "232121","111323","131123","131321","112313","132113","132311","211313","231113","231311","112133","112331","132131","113123","113321","133121",
        "313121","211331","231131","213113","213311","213131","311123","311321","331121","312113","312311","332111","314111","221411","431111","111224",
        "111422","121124","121421","141122","141221","112214","112412","122114","122411","142112","142211","241211","221114","413111","241112","134111",
        "111242","121142","121241","114212","124112","124211","411212","421112","421211","212141","214121","412121","111143","111341","131141","114113",
        "114311","411113","411311","113141","114131","311141","411131","211412","211214","211232","2331112"
    };
    private const int StartB = 104, StartC = 105, CodeB = 100, CodeC = 99, Stop = 106;

    public Barcode128(PdfDocument? document = null) { }

    /// <summary>Symbol values (start, data, checksum, stop).</summary>
    internal List<int> Encode()
    {
        var vals = new List<int>();
        string s = code;
        int i = 0;
        bool IsDigitRun(int from, int len) => from + len <= s.Length && s.Substring(from, len).All(char.IsDigit);
        bool useC = IsDigitRun(0, Math.Min(4, s.Length)) && s.Length >= 2 && (s.Length >= 4 || s.All(char.IsDigit));
        if (useC && !IsDigitRun(0, 2)) useC = false;
        vals.Add(useC ? StartC : StartB);
        bool inC = useC;
        while (i < s.Length)
        {
            if (inC)
            {
                if (IsDigitRun(i, 2)) { vals.Add(int.Parse(s.Substring(i, 2))); i += 2; continue; }
                vals.Add(CodeB); inC = false;
                continue;
            }
            int run = 0;
            while (i + run < s.Length && char.IsDigit(s[i + run])) run++;
            if (run >= 6 || (run >= 4 && i + run == s.Length))
            {
                if (run % 2 == 1) { vals.Add(s[i] - 32); i++; }
                vals.Add(CodeC); inC = true;
                continue;
            }
            char ch = s[i++];
            if (ch < 32 || ch > 127) ch = '?';
            vals.Add(ch - 32);
        }
        int sum = vals[0];
        for (int k = 1; k < vals.Count; k++) sum += k * vals[k];
        vals.Add(sum % 103);
        vals.Add(Stop);
        return vals;
    }

    private List<bool> Modules()
    {
        var m = new List<bool>();
        foreach (var v in Encode())
        {
            bool bar = true;
            foreach (var w in Patterns[v]) { for (int k = 0; k < w - '0'; k++) m.Add(bar); bar = !bar; }
        }
        return m;
    }

    private string Human => altText ?? code;
    public override Rectangle GetBarcodeSize()
    {
        float w = (Modules().Count + 20) * x;
        float h = barHeight + (font != null ? baseline + textSize * 0.3f : 0);
        return new Rectangle(w, h);
    }

    public override Rectangle PlaceBarcode(PdfCanvas c, Color? barColor, Color? textColor)
    {
        var size = GetBarcodeSize();
        var modules = Modules();
        float textH = font != null ? baseline + textSize * 0.3f : 0;
        c.SaveState();
        DrawModules(c, modules, 10 * x, textH, barHeight, barColor);
        if (font != null)
        {
            float tw = font.GetWidth(Human, textSize);
            c.BeginText().SetFontAndSize(font, textSize).SetFillColor(textColor ?? ColorConstants.BLACK)
                .MoveText((size.GetWidth() - tw) / 2, textSize * 0.3f).ShowText(Human).EndText();
        }
        c.RestoreState();
        return size;
    }
}

/// <summary>
/// EAN-13 product code. The code is 12 digits (the check digit is computed) or 13 digits whose last digit is the correct
/// check digit. Anything else – letters, other lengths, a wrong check digit – throws <see cref="ArgumentException"/> when
/// the barcode is drawn, so an invalid number never prints as a different, scannable product code.
/// </summary>
public class BarcodeEAN : Barcode1D
{
    private static readonly string[] L = { "0001101", "0011001", "0010011", "0111101", "0100011", "0110001", "0101111", "0111011", "0110111", "0001011" };
    private static readonly string[] G = { "0100111", "0110011", "0011011", "0100001", "0011101", "0111001", "0000101", "0010001", "0001001", "0010111" };
    private static readonly string[] R = { "1110010", "1100110", "1101100", "1000010", "1011100", "1001110", "1010000", "1000100", "1001000", "1110100" };
    private static readonly string[] Parity = { "LLLLLL", "LLGLGG", "LLGGLG", "LLGGGL", "LGLLGG", "LGGLLG", "LGGGLL", "LGLGLG", "LGLGGL", "LGGLGL" };

    public BarcodeEAN(PdfDocument? document = null) { x = 0.9f; barHeight = 50; }

    public static int CalculateEANParity(string code12)
    {
        int sum = 0;
        for (int i = 0; i < 12; i++) sum += (code12[i] - '0') * (i % 2 == 0 ? 1 : 3);
        return (10 - sum % 10) % 10;
    }

    private string Full
    {
        get
        {
            var c = code ?? "";
            // ASCII digits only: char.IsDigit would also accept Khmer, Arabic-Indic… digits
            if (c.Length is not (12 or 13) || c.Any(ch => ch < '0' || ch > '9'))
                throw new ArgumentException($"An EAN-13 code is 12 digits, or 13 digits ending with the check digit; got \"{c}\".");
            int check = CalculateEANParity(c.Substring(0, 12));
            if (c.Length == 13 && c[12] - '0' != check)
                throw new ArgumentException($"Wrong EAN-13 check digit in \"{c}\": the check digit for {c.Substring(0, 12)} is {check}.");
            return c.Substring(0, 12) + check;
        }
    }

    private (List<bool> modules, HashSet<int> guards) Build()
    {
        var full = Full;
        var sb = new StringBuilder("101");
        var guards = new HashSet<int> { 0, 1, 2 };
        string parity = Parity[full[0] - '0'];
        for (int i = 1; i <= 6; i++) sb.Append(parity[i - 1] == 'L' ? L[full[i] - '0'] : G[full[i] - '0']);
        int mid = sb.Length;
        sb.Append("01010");
        for (int k = 0; k < 5; k++) guards.Add(mid + k);
        for (int i = 7; i <= 12; i++) sb.Append(R[full[i] - '0']);
        int end = sb.Length;
        sb.Append("101");
        for (int k = 0; k < 3; k++) guards.Add(end + k);
        return (sb.ToString().Select(ch => ch == '1').ToList(), guards);
    }

    public override Rectangle GetBarcodeSize() => new((95 + 18) * x, barHeight + (font != null ? textSize : 0));

    public override Rectangle PlaceBarcode(PdfCanvas c, Color? barColor, Color? textColor)
    {
        var (modules, guards) = Build();
        float left = 11 * x;
        float textH = font != null ? textSize : 0;
        c.SaveState().SetFillColor(barColor ?? ColorConstants.BLACK);
        for (int i = 0; i < modules.Count; i++)
        {
            if (!modules[i]) continue;
            bool guard = guards.Contains(i);
            float bottom = guard ? textH - textSize * 0.5f : textH;
            c.Rectangle(left + i * x, Math.Max(0, bottom), x, barHeight + (textH - Math.Max(0, bottom)));
        }
        c.Fill();
        if (font != null)
        {
            var full = Full;
            c.SetFillColor(textColor ?? ColorConstants.BLACK);
            void Txt(string t, float cx) { float w = font.GetWidth(t, textSize); c.BeginText().SetFontAndSize(font, textSize).MoveText(cx - w / 2, 1).ShowText(t).EndText(); }
            Txt(full[..1], left - 5 * x);
            Txt(full.Substring(1, 6), left + (3 + 21) * x);
            Txt(full.Substring(7, 6), left + (50 + 21) * x);
        }
        c.RestoreState();
        return GetBarcodeSize();
    }
}

public enum ErrorCorrectionLevel { L, M, Q, H }

/// <summary>QR Code (ISO/IEC 18004) – numeric, alphanumeric or byte (UTF-8) mode, versions 1–40.</summary>
public class BarcodeQRCode
{
    private string _content;
    private ErrorCorrectionLevel _ecl;
    private int _quietZone = 4;
    private bool[,]? _matrix;

    public BarcodeQRCode(string content, ErrorCorrectionLevel ecl = ErrorCorrectionLevel.M) { _content = content; _ecl = ecl; }

    public void SetCode(string content) { _content = content; _matrix = null; }
    public string GetCode() => _content;
    public void SetErrorCorrectionLevel(ErrorCorrectionLevel ecl) { _ecl = ecl; _matrix = null; }
    public void SetQuietZone(int modules) => _quietZone = modules;

    /// <summary>The module matrix ([row, column], true = dark).</summary>
    public bool[,] GetMatrix() => _matrix ??= QrEncoder.Encode(_content, _ecl);
    public int GetVersion() => (GetMatrix().GetLength(0) - 17) / 4;

    public Rectangle GetBarcodeSize(float moduleSize = 1)
    {
        int n = GetMatrix().GetLength(0) + 2 * _quietZone;
        return new Rectangle(n * moduleSize, n * moduleSize);
    }

    public Rectangle PlaceBarcode(PdfCanvas canvas, Color? color, float moduleSize = 1)
    {
        var m = GetMatrix();
        int n = m.GetLength(0);
        canvas.SaveState().SetFillColor(color ?? ColorConstants.BLACK);
        for (int y = 0; y < n; y++)
        {
            int x = 0;
            while (x < n)
            {
                if (!m[y, x]) { x++; continue; }
                int x2 = x;
                while (x2 < n && m[y, x2]) x2++;
                canvas.Rectangle((x + _quietZone) * moduleSize, (n - 1 - y + _quietZone) * moduleSize, (x2 - x) * moduleSize, moduleSize);
                x = x2;
            }
        }
        canvas.Fill().RestoreState();
        return GetBarcodeSize(moduleSize);
    }

    public PdfFormXObject CreateFormXObject(Color? color, PdfDocument document) => CreateFormXObject(color, 1, document);

    public PdfFormXObject CreateFormXObject(Color? color, float moduleSize, PdfDocument document)
    {
        var xo = new PdfFormXObject(GetBarcodeSize(moduleSize));
        PlaceBarcode(new PdfCanvas(xo, document), color, moduleSize);
        return xo;
    }
}

internal static class QrEncoder
{
    private static readonly int[,] EccPerBlock =
    {
        { -1, 7, 10, 15, 20, 26, 18, 20, 24, 30, 18, 20, 24, 26, 30, 22, 24, 28, 30, 28, 28, 28, 28, 30, 30, 26, 28, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30 },
        { -1, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24, 24, 28, 28, 26, 26, 26, 26, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28 },
        { -1, 13, 22, 18, 26, 18, 24, 18, 22, 20, 24, 28, 26, 24, 20, 30, 24, 28, 28, 26, 30, 28, 30, 30, 30, 30, 28, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30 },
        { -1, 17, 28, 22, 16, 22, 28, 26, 26, 24, 28, 24, 28, 22, 24, 24, 30, 28, 28, 26, 28, 30, 24, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30 },
    };
    private static readonly int[,] NumBlocks =
    {
        { -1, 1, 1, 1, 1, 1, 2, 2, 2, 2, 4, 4, 4, 4, 4, 6, 6, 6, 6, 7, 8, 8, 9, 9, 10, 12, 12, 12, 13, 14, 15, 16, 17, 18, 19, 19, 20, 21, 22, 24, 25 },
        { -1, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9, 10, 10, 11, 13, 14, 16, 17, 17, 18, 20, 21, 23, 25, 26, 28, 29, 31, 33, 35, 37, 38, 40, 43, 45, 47, 49 },
        { -1, 1, 1, 2, 2, 4, 4, 6, 6, 8, 8, 8, 10, 12, 16, 12, 17, 16, 18, 21, 20, 23, 23, 25, 27, 29, 34, 34, 35, 38, 40, 43, 45, 48, 51, 53, 56, 59, 62, 65, 68 },
        { -1, 1, 1, 2, 4, 4, 4, 5, 6, 8, 8, 11, 11, 16, 16, 18, 16, 19, 21, 25, 25, 25, 34, 30, 32, 35, 37, 40, 42, 45, 48, 51, 54, 57, 60, 63, 66, 70, 74, 77, 81 },
    };
    private const string Alnum = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ $%*+-./:";

    private static int RawModules(int ver)
    {
        int r = (16 * ver + 128) * ver + 64;
        if (ver >= 2) { int na = ver / 7 + 2; r -= (25 * na - 10) * na - 55; if (ver >= 7) r -= 36; }
        return r;
    }
    private static int DataCodewords(int ver, int e) => RawModules(ver) / 8 - EccPerBlock[e, ver] * NumBlocks[e, ver];

    public static bool[,] Encode(string text, ErrorCorrectionLevel level)
    {
        int e = (int)level;
        // ---- segment
        int mode; byte[] bytes = Array.Empty<byte>();
        if (text.Length > 0 && text.All(NetCompat.IsAsciiDigit)) mode = 1;
        else if (text.All(c => Alnum.IndexOf(c) >= 0)) mode = 2;
        else { mode = 4; bytes = Encoding.UTF8.GetBytes(text); }
        int charCount = mode == 4 ? bytes.Length : text.Length;
        var dataBits = new List<bool>();
        void Append(int val, int len) { for (int i = len - 1; i >= 0; i--) dataBits.Add(((val >> i) & 1) != 0); }
        if (mode == 1)
            for (int i = 0; i < text.Length; i += 3) { int n = Math.Min(3, text.Length - i); Append(int.Parse(text.Substring(i, n)), n * 3 + 1); }
        else if (mode == 2)
        {
            int i = 0;
            for (; i + 1 < text.Length; i += 2) Append(Alnum.IndexOf(text[i]) * 45 + Alnum.IndexOf(text[i + 1]), 11);
            if (i < text.Length) Append(Alnum.IndexOf(text[i]), 6);
        }
        else foreach (var b in bytes) Append(b, 8);

        int CcBits(int ver) => mode switch
        {
            1 => ver <= 9 ? 10 : ver <= 26 ? 12 : 14,
            2 => ver <= 9 ? 9 : ver <= 26 ? 11 : 13,
            _ => ver <= 9 ? 8 : 16
        };
        int version = 0;
        for (int v = 1; v <= 40; v++)
        {
            int used = 4 + CcBits(v) + dataBits.Count;
            if (used <= DataCodewords(v, e) * 8 && charCount < (1 << CcBits(v))) { version = v; break; }
        }
        if (version == 0) throw new ArgumentException("Data too long for a QR code.");

        var bits = new List<bool>();
        void Add(int val, int len) { for (int i = len - 1; i >= 0; i--) bits.Add(((val >> i) & 1) != 0); }
        Add(mode, 4);
        Add(charCount, CcBits(version));
        bits.AddRange(dataBits);
        int capacity = DataCodewords(version, e) * 8;
        Add(0, Math.Min(4, capacity - bits.Count));
        Add(0, (8 - bits.Count % 8) % 8);
        for (int pad = 0xEC; bits.Count < capacity; pad ^= 0xEC ^ 0x11) Add(pad, 8);
        var data = new byte[bits.Count / 8];
        for (int i = 0; i < bits.Count; i++) if (bits[i]) data[i >> 3] |= (byte)(1 << (7 - (i & 7)));

        var codewords = AddEccAndInterleave(data, version, e);

        // ---- matrix
        int size = version * 4 + 17;
        var modules = new bool[size, size];
        var isFunc = new bool[size, size];
        void SetF(int x, int y, bool dark) { modules[y, x] = dark; isFunc[y, x] = true; }

        for (int i = 0; i < size; i++) { SetF(6, i, i % 2 == 0); SetF(i, 6, i % 2 == 0); }
        void Finder(int cx, int cy)
        {
            for (int dy = -4; dy <= 4; dy++)
                for (int dx = -4; dx <= 4; dx++)
                {
                    int d = Math.Max(Math.Abs(dx), Math.Abs(dy)), xx = cx + dx, yy = cy + dy;
                    if (xx >= 0 && xx < size && yy >= 0 && yy < size) SetF(xx, yy, d != 2 && d != 4);
                }
        }
        Finder(3, 3); Finder(size - 4, 3); Finder(3, size - 4);
        var align = AlignmentPositions(version, size);
        for (int i = 0; i < align.Length; i++)
            for (int j = 0; j < align.Length; j++)
            {
                if ((i == 0 && j == 0) || (i == 0 && j == align.Length - 1) || (i == align.Length - 1 && j == 0)) continue;
                for (int dy = -2; dy <= 2; dy++)
                    for (int dx = -2; dx <= 2; dx++) SetF(align[i] + dx, align[j] + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
            }
        DrawFormat(0);
        if (version >= 7)
        {
            int rem = version;
            for (int i = 0; i < 12; i++) rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
            int vbits = version << 12 | rem;
            for (int i = 0; i < 18; i++)
            {
                bool bit = ((vbits >> i) & 1) != 0;
                int a = size - 11 + i % 3, b = i / 3;
                SetF(a, b, bit); SetF(b, a, bit);
            }
        }

        void DrawFormat(int mask)
        {
            int fb = new[] { 1, 0, 3, 2 }[e];
            int d = fb << 3 | mask, rem = d;
            for (int i = 0; i < 10; i++) rem = (rem << 1) ^ ((rem >> 9) * 0x537);
            int f = (d << 10 | rem) ^ 0x5412;
            bool Bit(int i) => ((f >> i) & 1) != 0;
            for (int i = 0; i <= 5; i++) SetF(8, i, Bit(i));
            SetF(8, 7, Bit(6)); SetF(8, 8, Bit(7)); SetF(7, 8, Bit(8));
            for (int i = 9; i < 15; i++) SetF(14 - i, 8, Bit(i));
            for (int i = 0; i < 8; i++) SetF(size - 1 - i, 8, Bit(i));
            for (int i = 8; i < 15; i++) SetF(8, size - 15 + i, Bit(i));
            SetF(8, size - 8, true);
        }

        // data placement (zig-zag)
        int bitIndex = 0;
        for (int right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (int vert = 0; vert < size; vert++)
                for (int j = 0; j < 2; j++)
                {
                    int x = right - j;
                    bool upward = ((right + 1) & 2) == 0;
                    int y = upward ? size - 1 - vert : vert;
                    if (!isFunc[y, x] && bitIndex < codewords.Length * 8)
                    {
                        modules[y, x] = ((codewords[bitIndex >> 3] >> (7 - (bitIndex & 7))) & 1) != 0;
                        bitIndex++;
                    }
                }
        }

        // choose the mask with the lowest penalty
        int best = 0; long bestScore = long.MaxValue;
        for (int m = 0; m < 8; m++)
        {
            ApplyMask(m); DrawFormat(m);
            long score = Penalty(modules, size);
            if (score < bestScore) { bestScore = score; best = m; }
            ApplyMask(m);
        }
        ApplyMask(best); DrawFormat(best);
        return modules;

        void ApplyMask(int m)
        {
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    if (isFunc[y, x]) continue;
                    bool inv = m switch
                    {
                        0 => (x + y) % 2 == 0,
                        1 => y % 2 == 0,
                        2 => x % 3 == 0,
                        3 => (x + y) % 3 == 0,
                        4 => (x / 3 + y / 2) % 2 == 0,
                        5 => x * y % 2 + x * y % 3 == 0,
                        6 => (x * y % 2 + x * y % 3) % 2 == 0,
                        _ => ((x + y) % 2 + x * y % 3) % 2 == 0
                    };
                    if (inv) modules[y, x] = !modules[y, x];
                }
        }
    }

    private static int[] AlignmentPositions(int ver, int size)
    {
        if (ver == 1) return Array.Empty<int>();
        int na = ver / 7 + 2;
        int step = ver == 32 ? 26 : (ver * 4 + na * 2 + 1) / (na * 2 - 2) * 2;
        var r = new int[na];
        r[0] = 6;
        for (int i = na - 1, pos = size - 7; i >= 1; i--, pos -= step) r[i] = pos;
        return r;
    }

    private static byte[] AddEccAndInterleave(byte[] data, int ver, int e)
    {
        int numBlocks = NumBlocks[e, ver], eccLen = EccPerBlock[e, ver];
        int raw = RawModules(ver) / 8;
        int numShort = numBlocks - raw % numBlocks;
        int shortLen = raw / numBlocks;
        var divisor = RsDivisor(eccLen);
        var blocks = new List<byte[]>();
        for (int i = 0, k = 0; i < numBlocks; i++)
        {
            int len = shortLen - eccLen + (i < numShort ? 0 : 1);
            var dat = data.Skip(k).Take(len).ToArray();
            k += len;
            var ecc = RsRemainder(dat, divisor);
            var block = new byte[shortLen + 1];
            dat.CopyTo(block, 0);
            // short blocks get a padding byte before the ECC (skipped during interleaving)
            ecc.CopyTo(block, i < numShort ? len + 1 : len);
            blocks.Add(block);
        }
        var result = new List<byte>(raw);
        for (int i = 0; i < blocks[0].Length; i++)
            for (int j = 0; j < blocks.Count; j++)
                if (i != shortLen - eccLen || j >= numShort) result.Add(blocks[j][i]);
        return result.ToArray();
    }

    private static byte[] RsDivisor(int degree)
    {
        var r = new byte[degree];
        r[degree - 1] = 1;
        int root = 1;
        for (int i = 0; i < degree; i++)
        {
            for (int j = 0; j < degree; j++)
            {
                r[j] = Mul(r[j], root);
                if (j + 1 < degree) r[j] ^= r[j + 1];
            }
            root = Mul(root, 2);
        }
        return r;
    }

    private static byte[] RsRemainder(byte[] data, byte[] divisor)
    {
        var r = new byte[divisor.Length];
        foreach (var b in data)
        {
            int factor = b ^ r[0];
            Array.Copy(r, 1, r, 0, r.Length - 1);
            r[^1] = 0;
            for (int i = 0; i < r.Length; i++) r[i] ^= Mul(divisor[i], factor);
        }
        return r;
    }

    private static byte Mul(int x, int y)
    {
        int z = 0;
        for (int i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }
        return (byte)z;
    }

    private static long Penalty(bool[,] m, int n)
    {
        long score = 0;
        for (int pass = 0; pass < 2; pass++)
        {
            for (int a = 0; a < n; a++)
            {
                int run = 1;
                var line = new bool[n];
                for (int b = 0; b < n; b++) line[b] = pass == 0 ? m[a, b] : m[b, a];
                for (int b = 1; b < n; b++)
                {
                    if (line[b] == line[b - 1]) { run++; if (run == 5) score += 3; else if (run > 5) score++; }
                    else run = 1;
                }
                for (int b = 0; b + 10 < n; b++)
                {
                    bool p1 = line[b] && !line[b + 1] && line[b + 2] && line[b + 3] && line[b + 4] && !line[b + 5] && line[b + 6];
                    if (p1 && !line[b + 7] && !line[b + 8] && !line[b + 9] && !line[b + 10]) score += 40;
                    bool p2 = !line[b] && !line[b + 1] && !line[b + 2] && !line[b + 3] && line[b + 4] && !line[b + 5] && line[b + 6] && line[b + 7] && line[b + 8] && !line[b + 9] && line[b + 10];
                    if (p2) score += 40;
                }
            }
        }
        int dark = 0;
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                if (m[y, x]) dark++;
                if (y + 1 < n && x + 1 < n && m[y, x] == m[y, x + 1] && m[y, x] == m[y + 1, x] && m[y, x] == m[y + 1, x + 1]) score += 3;
            }
        int total = n * n;
        int k = (Math.Abs(dark * 20 - total * 10) + total - 1) / total - 1;
        score += Math.Max(0, k) * 10;
        return score;
    }
}
