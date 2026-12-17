using System.Globalization;
using System.Text;

namespace AIAPdfEngine.Kernel.Pdf;

/// <summary>Lexer + object parser for PDF syntax (also used for content streams).</summary>
internal sealed class PdfTokenizer
{
    private readonly byte[] _d;
    public int Pos;
    public int Length => _d.Length;
    public byte[] Bytes => _d;

    public PdfTokenizer(byte[] data, int pos = 0) { _d = data; Pos = pos; }

    public static bool IsWhite(int c) => c == 0 || c == 9 || c == 10 || c == 12 || c == 13 || c == 32;
    public static bool IsDelim(int c) => c == '(' || c == ')' || c == '<' || c == '>' || c == '[' || c == ']' || c == '{' || c == '}' || c == '/' || c == '%';

    public void SkipWhite()
    {
        while (Pos < _d.Length)
        {
            int c = _d[Pos];
            if (IsWhite(c)) Pos++;
            else if (c == '%') { while (Pos < _d.Length && _d[Pos] != '\n' && _d[Pos] != '\r') Pos++; }
            else break;
        }
    }

    public int Peek() { SkipWhite(); return Pos < _d.Length ? _d[Pos] : -1; }

    /// <summary>Reads a regular token (keyword or number) without consuming delimiters.</summary>
    public string ReadWord()
    {
        SkipWhite();
        int s = Pos;
        while (Pos < _d.Length && !IsWhite(_d[Pos]) && !IsDelim(_d[Pos])) Pos++;
        return NetCompat.Latin1.GetString(_d, s, Pos - s);
    }

    public bool TryReadInt(out int v)
    {
        int save = Pos;
        var w = ReadWord();
        if (int.TryParse(w, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) return true;
        Pos = save;
        return false;
    }

    /// <summary>Parses the next object. Returns null at end of data. Keywords are returned as <see cref="PdfKeyword"/>.</summary>
    /// <summary>Deepest array/dictionary nesting accepted. Deeper input is malformed or hostile (each level recurses,
    /// and a stack overflow would kill the process); real files nest a few levels. pdf.js and qpdf use similar limits.</summary>
    internal const int MaxNesting = 1000;
    private int _depth;

    public PdfObject? ReadObject(bool allowRefs = true)
    {
        int c = Peek();
        if ((c == '[' || (c == '<' && Pos + 1 < _d.Length && _d[Pos + 1] == '<')) && _depth >= MaxNesting)
            throw new InvalidDataException($"PDF object nesting deeper than {MaxNesting} levels at offset {Pos}.");
        _depth++;
        try { return ReadObjectCore(c, allowRefs); }
        finally { _depth--; }
    }

    private PdfObject? ReadObjectCore(int c, bool allowRefs)
    {
        if (c < 0) return null;
        switch (c)
        {
            case '/': return ReadName();
            case '(': return ReadLiteralString();
            case '[':
            {
                Pos++;
                var a = new PdfArray();
                while (true)
                {
                    int p = Peek();
                    if (p < 0) break;
                    if (p == ']') { Pos++; break; }
                    var o = ReadObject(allowRefs);
                    if (o == null) break;
                    if (o is PdfKeyword) continue;
                    a.Add(o);
                }
                return a;
            }
            case '<':
                if (Pos + 1 < _d.Length && _d[Pos + 1] == '<')
                {
                    Pos += 2;
                    var d = new PdfDictionary();
                    while (true)
                    {
                        int p = Peek();
                        if (p < 0) break;
                        if (p == '>') { Pos += 2; break; }
                        if (p != '/') { var junk = ReadObject(allowRefs); if (junk == null) break; continue; }
                        var key = ReadName();
                        var val = ReadObject(allowRefs);
                        if (val == null) break;
                        if (val is PdfKeyword k && k.Value == ">>") break;
                        if (val is PdfKeyword) continue;
                        d.Put(key, val);
                    }
                    return d;
                }
                return ReadHexString();
            case ']': Pos++; return new PdfKeyword("]");
            case '>': Pos += Pos + 1 < _d.Length && _d[Pos + 1] == '>' ? 2 : 1; return new PdfKeyword(">>");
            case ')': case '{': case '}': Pos++; return new PdfKeyword(((char)c).ToString());
        }
        var word = ReadWord();
        if (word.Length == 0) { Pos++; return new PdfKeyword(""); }
        if (IsNumber(word))
        {
            double v = ParseNumber(word);
            if (allowRefs && IsInteger(word))
            {
                int save = Pos;
                var w2 = ReadWord();
                if (IsInteger(w2))
                {
                    var w3 = ReadWord();
                    if (w3 == "R") return new PdfIndirectReference((int)v, int.Parse(w2, CultureInfo.InvariantCulture));
                }
                Pos = save;
            }
            return new PdfNumber(v);
        }
        return word switch
        {
            "true" => PdfBoolean.True,
            "false" => PdfBoolean.False,
            "null" => PdfNull.Instance,
            _ => new PdfKeyword(word)
        };
    }

    private static bool IsInteger(string w) => w.Length > 0 && w.All(ch => char.IsDigit(ch) || ch == '-' || ch == '+') && w.Any(char.IsDigit);
    private static bool IsNumber(string w)
    {
        if (w.Length == 0) return false;
        bool digit = false;
        for (int i = 0; i < w.Length; i++)
        {
            char ch = w[i];
            if (char.IsDigit(ch)) digit = true;
            else if (ch == '.' || ((ch == '-' || ch == '+') && i == 0)) continue;
            else if (ch == '-' && i > 0) continue; // tolerate "0-1" style garbage
            else return false;
        }
        return digit;
    }
    private static double ParseNumber(string w)
    {
        int dash = w.IndexOf('-', 1);
        if (dash > 0) w = w[..dash];
        if (w.StartsWith("--")) w = w[1..];
        return double.TryParse(w, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
    }

    public PdfName ReadName()
    {
        SkipWhite();
        Pos++; // '/'
        var bytes = new List<byte>();
        while (Pos < _d.Length && !IsWhite(_d[Pos]) && !IsDelim(_d[Pos]))
        {
            if (_d[Pos] == '#' && Pos + 2 < _d.Length && Uri.IsHexDigit((char)_d[Pos + 1]) && Uri.IsHexDigit((char)_d[Pos + 2]))
            {
                bytes.Add(Convert.ToByte(Encoding.ASCII.GetString(_d, Pos + 1, 2), 16));
                Pos += 3;
            }
            else bytes.Add(_d[Pos++]);
        }
        var arr = bytes.ToArray();
        string s;
        try { s = new UTF8Encoding(false, true).GetString(arr); } catch { s = NetCompat.Latin1.GetString(arr); }
        return new PdfName(s);
    }

    private PdfString ReadHexString()
    {
        Pos++;
        int s = Pos;
        while (Pos < _d.Length && _d[Pos] != '>') Pos++;
        var data = Filters.AsciiHexDecode(_d.SubArray(s, Pos - s));
        Pos++;
        return new PdfString(data, true);
    }

    private PdfString ReadLiteralString()
    {
        Pos++;
        var o = new List<byte>();
        int depth = 1;
        while (Pos < _d.Length)
        {
            byte c = _d[Pos++];
            if (c == '\\')
            {
                if (Pos >= _d.Length) break;
                byte e = _d[Pos++];
                switch (e)
                {
                    case (byte)'n': o.Add(10); break;
                    case (byte)'r': o.Add(13); break;
                    case (byte)'t': o.Add(9); break;
                    case (byte)'b': o.Add(8); break;
                    case (byte)'f': o.Add(12); break;
                    case (byte)'\r': if (Pos < _d.Length && _d[Pos] == '\n') Pos++; break;
                    case (byte)'\n': break;
                    default:
                        if (e >= '0' && e <= '7')
                        {
                            int v = e - '0';
                            for (int i = 0; i < 2 && Pos < _d.Length && _d[Pos] >= '0' && _d[Pos] <= '7'; i++) v = v * 8 + (_d[Pos++] - '0');
                            o.Add((byte)v);
                        }
                        else o.Add(e);
                        break;
                }
            }
            else if (c == '(') { depth++; o.Add(c); }
            else if (c == ')') { if (--depth == 0) break; o.Add(c); }
            else o.Add(c);
        }
        return new PdfString(o.ToArray());
    }

    /// <summary>Finds the last occurrence of <paramref name="token"/> before position <paramref name="before"/>.</summary>
    public int LastIndexOf(string token, int before)
    {
        var t = Encoding.ASCII.GetBytes(token);
        for (int i = Math.Min(before, _d.Length - t.Length); i >= 0; i--)
        {
            int j = 0;
            while (j < t.Length && _d[i + j] == t[j]) j++;
            if (j == t.Length) return i;
        }
        return -1;
    }

    public int IndexOf(string token, int from)
    {
        var t = Encoding.ASCII.GetBytes(token);
        for (int i = from; i <= _d.Length - t.Length; i++)
        {
            int j = 0;
            while (j < t.Length && _d[i + j] == t[j]) j++;
            if (j == t.Length) return i;
        }
        return -1;
    }
}

/// <summary>Operator / keyword token (only appears while parsing).</summary>
internal sealed class PdfKeyword : PdfObject
{
    public string Value { get; }
    public PdfKeyword(string v) => Value = v;
    internal override void WriteTo(PdfOutput o) => o.WriteAscii(Value);
}
