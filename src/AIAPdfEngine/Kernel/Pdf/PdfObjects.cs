using System.Globalization;
using System.Text;

namespace AIAPdfEngine.Kernel.Pdf;

/// <summary>Base class of every PDF object (ISO 32000-1, section 7.3).</summary>
public abstract class PdfObject
{
    internal bool IndirectFlag;

    /// <summary>True when this object is written as an indirect object ("n 0 obj").</summary>
    public bool IsIndirect() => IndirectFlag;

    internal abstract void WriteTo(PdfOutput output);

    public override string ToString()
    {
        var ms = new MemoryStream();
        var o = new PdfOutput(ms, null);
        WriteTo(o);
        return NetCompat.Latin1.GetString(ms.ToArray());
    }
}

public static class PdfObjectExtensions
{
    /// <summary>Marks the object as indirect. The document argument mirrors the iText signature.</summary>
    public static T MakeIndirect<T>(this T obj, PdfDocument? document = null) where T : PdfObject
    {
        obj.IndirectFlag = true;
        return obj;
    }
}

public sealed class PdfNull : PdfObject
{
    public static readonly PdfNull Instance = new();
    internal override void WriteTo(PdfOutput o) => o.WriteAscii("null");
}

public sealed class PdfBoolean : PdfObject
{
    public static readonly PdfBoolean True = new(true);
    public static readonly PdfBoolean False = new(false);
    public bool Value { get; }
    public PdfBoolean(bool value) => Value = value;
    public bool GetValue() => Value;
    internal override void WriteTo(PdfOutput o) => o.WriteAscii(Value ? "true" : "false");
}

public sealed class PdfNumber : PdfObject
{
    public double Value { get; private set; }
    public PdfNumber(double value) => Value = value;
    public PdfNumber(int value) => Value = value;
    public double DoubleValue() => Value;
    public float FloatValue() => (float)Value;
    public int IntValue() => (int)Value;
    public void SetValue(double v) => Value = v;
    internal override void WriteTo(PdfOutput o) => o.WriteAscii(Format(Value));

    internal static string Format(double v)
    {
        if (double.IsNaN(v) || double.IsInfinity(v)) v = 0;
        if (Math.Abs(v) < 0.00005) return "0";
        if (Math.Abs(v - Math.Round(v)) < 0.00005 && Math.Abs(v) < 2e9) return ((long)Math.Round(v)).ToString(CultureInfo.InvariantCulture);
        return v.ToString("0.####", CultureInfo.InvariantCulture);
    }
}

public sealed class PdfName : PdfObject, IEquatable<PdfName>
{
    public string Value { get; }
    public PdfName(string value) => Value = value;
    public string GetValue() => Value;

    public bool Equals(PdfName? other) => other is not null && other.Value == Value;
    public override bool Equals(object? obj) => obj is PdfName n && n.Value == Value;
    public override int GetHashCode() => Value.GetHashCode();
    public static bool operator ==(PdfName? a, PdfName? b) => a is null ? b is null : a.Equals(b);
    public static bool operator !=(PdfName? a, PdfName? b) => !(a == b);
    public static implicit operator PdfName(string s) => new(s);

    internal override void WriteTo(PdfOutput o)
    {
        var sb = new StringBuilder("/");
        foreach (var b in Encoding.UTF8.GetBytes(Value))
        {
            char c = (char)b;
            if (b < 0x21 || b > 0x7E || "#()<>[]{}/%".IndexOf(c) >= 0) sb.Append('#').Append(b.ToString("X2"));
            else sb.Append(c);
        }
        o.WriteAscii(sb.ToString());
    }

    // Common names
    public static readonly PdfName Type = new("Type"), Subtype = new("Subtype"), Pages = new("Pages"), Page = new("Page"),
        Kids = new("Kids"), Count = new("Count"), Parent = new("Parent"), MediaBox = new("MediaBox"), CropBox = new("CropBox"),
        Resources = new("Resources"), Contents = new("Contents"), Catalog = new("Catalog"), Font = new("Font"),
        XObject = new("XObject"), ExtGState = new("ExtGState"), Length = new("Length"), Filter = new("Filter"),
        FlateDecode = new("FlateDecode"), DecodeParms = new("DecodeParms"), Root = new("Root"), Info = new("Info"),
        Size = new("Size"), Prev = new("Prev"), ID = new("ID"), Encrypt = new("Encrypt"), Annots = new("Annots"),
        Rotate = new("Rotate"), Width = new("Width"), Height = new("Height"), BBox = new("BBox"), Form = new("Form"),
        Image = new("Image"), Outlines = new("Outlines"), Names = new("Names"), Dests = new("Dests"), AcroForm = new("AcroForm"),
        Fields = new("Fields"), Rect = new("Rect"), P = new("P"), Dest = new("Dest"), A = new("A"), S = new("S"), URI = new("URI"),
        GoTo = new("GoTo"), Link = new("Link"), Annot = new("Annot"), Border = new("Border"), Title = new("Title"),
        First = new("First"), Last = new("Last"), Next = new("Next"), Matrix = new("Matrix"), N = new("N"), AP = new("AP"),
        DecodeParms2 = new("DP"), ColorSpace = new("ColorSpace"), BitsPerComponent = new("BitsPerComponent"),
        PageMode = new("PageMode"), PageLayout = new("PageLayout"),
        OpenAction = new("OpenAction"), AA = new("AA"), JavaScript = new("JavaScript"), JS = new("JS"), Launch = new("Launch");
}

public sealed class PdfString : PdfObject
{
    private byte[] _bytes;
    public bool Hex { get; set; }

    public PdfString(string text)
    {
        _bytes = EncodeText(text);
    }

    public PdfString(byte[] bytes, bool hex = false)
    {
        _bytes = bytes;
        Hex = hex;
    }

    public byte[] GetValueBytes() => _bytes;
    internal void SetValueBytes(byte[] b) => _bytes = b;

    /// <summary>Decodes a PDF text string (UTF-16BE with BOM, UTF-8 with BOM, otherwise PDFDocEncoding approximated by Latin-1).</summary>
    public string GetValue() => DecodeText(_bytes);
    public string ToUnicodeString() => GetValue();

    internal static byte[] EncodeText(string text)
    {
        bool latin = text.All(c => c < 0x80 || (c >= 0xA0 && c <= 0xFF));
        if (latin) return NetCompat.Latin1.GetBytes(text);
        var b = Encoding.BigEndianUnicode.GetBytes(text);
        var r = new byte[b.Length + 2];
        r[0] = 0xFE; r[1] = 0xFF;
        Buffer.BlockCopy(b, 0, r, 2, b.Length);
        return r;
    }

    internal static string DecodeText(byte[] b)
    {
        if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(b, 2, b.Length - 2);
        if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return Encoding.UTF8.GetString(b, 3, b.Length - 3);
        return NetCompat.Latin1.GetString(b);
    }

    internal override void WriteTo(PdfOutput o)
    {
        var data = o.EncryptString(_bytes);
        o.WriteBytes(SerializeBytes(data, Hex || o.IsEncrypting));
    }

    internal static byte[] SerializeBytes(byte[] data, bool hex)
    {
        if (hex)
        {
            var sb = new StringBuilder(data.Length * 2 + 2).Append('<');
            foreach (var x in data) sb.Append(x.ToString("X2"));
            return Encoding.ASCII.GetBytes(sb.Append('>').ToString());
        }
        var ms = new MemoryStream(data.Length + 2);
        ms.WriteByte((byte)'(');
        foreach (var x in data)
        {
            switch (x)
            {
                case (byte)'(': case (byte)')': case (byte)'\\': ms.WriteByte((byte)'\\'); ms.WriteByte(x); break;
                case (byte)'\n': ms.WriteByte((byte)'\\'); ms.WriteByte((byte)'n'); break;
                case (byte)'\r': ms.WriteByte((byte)'\\'); ms.WriteByte((byte)'r'); break;
                case (byte)'\t': ms.WriteByte((byte)'\\'); ms.WriteByte((byte)'t'); break;
                case (byte)'\b': ms.WriteByte((byte)'\\'); ms.WriteByte((byte)'b'); break;
                case (byte)'\f': ms.WriteByte((byte)'\\'); ms.WriteByte((byte)'f'); break;
                default: ms.WriteByte(x); break;
            }
        }
        ms.WriteByte((byte)')');
        return ms.ToArray();
    }
}

public class PdfArray : PdfObject, IEnumerable<PdfObject>
{
    private readonly List<PdfObject> _items = new();

    public PdfArray() { }
    public PdfArray(IEnumerable<PdfObject> items) => _items.AddRange(items);
    public PdfArray(params double[] values) { foreach (var v in values) _items.Add(new PdfNumber(v)); }
    public PdfArray(float[] values) { foreach (var v in values) _items.Add(new PdfNumber(v)); }
    public PdfArray(Geom.Rectangle r) : this(r.GetLeft(), r.GetBottom(), r.GetRight(), r.GetTop()) { }

    public int Size() => _items.Count;
    public int Count => _items.Count;
    public PdfArray Add(PdfObject o) { _items.Add(o); return this; }
    public void Add(int index, PdfObject o) => _items.Insert(index, o);
    public void Set(int index, PdfObject o) => _items[index] = o;
    public void Remove(int index) => _items.RemoveAt(index);
    public bool Remove(PdfObject o) => _items.Remove(o);
    public bool Contains(PdfObject o) => _items.Contains(o);
    public PdfObject Get(int index) => _items[index];
    public PdfDictionary? GetAsDictionary(int i) => _items[i] as PdfDictionary;
    public PdfArray? GetAsArray(int i) => _items[i] as PdfArray;
    public PdfNumber? GetAsNumber(int i) => _items[i] as PdfNumber;
    public PdfName? GetAsName(int i) => _items[i] as PdfName;
    public PdfString? GetAsString(int i) => _items[i] as PdfString;
    public PdfStream? GetAsStream(int i) => _items[i] as PdfStream;
    public float[] ToFloatArray() => _items.Select(x => x is PdfNumber n ? n.FloatValue() : 0f).ToArray();
    public Geom.Rectangle ToRectangle()
    {
        var f = ToFloatArray();
        float x1 = Math.Min(f[0], f[2]), y1 = Math.Min(f[1], f[3]), x2 = Math.Max(f[0], f[2]), y2 = Math.Max(f[1], f[3]);
        return new Geom.Rectangle(x1, y1, x2 - x1, y2 - y1);
    }

    internal List<PdfObject> Items => _items;
    public IEnumerator<PdfObject> GetEnumerator() => _items.GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

    internal override void WriteTo(PdfOutput o)
    {
        o.WriteAscii("[");
        for (int i = 0; i < _items.Count; i++)
        {
            if (i > 0) o.WriteAscii(" ");
            o.WriteChild(_items[i]);
        }
        o.WriteAscii("]");
    }
}

public class PdfDictionary : PdfObject
{
    private readonly Dictionary<string, PdfObject> _map = new();
    private readonly List<string> _order = new();

    public PdfDictionary() { }

    public PdfDictionary Put(PdfName key, PdfObject value)
    {
        if (!_map.ContainsKey(key.Value)) _order.Add(key.Value);
        _map[key.Value] = value;
        return this;
    }

    public PdfObject? Get(PdfName key) => _map.TryGetValue(key.Value, out var v) ? v : null;
    public PdfObject? Remove(PdfName key)
    {
        if (_map.Remove(key.Value, out var v)) { _order.Remove(key.Value); return v; }
        return null;
    }
    public bool ContainsKey(PdfName key) => _map.ContainsKey(key.Value);
    public int Size() => _map.Count;
    public IEnumerable<PdfName> KeySet() => _order.Select(k => new PdfName(k));
    public IEnumerable<KeyValuePair<PdfName, PdfObject>> EntrySet() => _order.Select(k => new KeyValuePair<PdfName, PdfObject>(new PdfName(k), _map[k]));

    public PdfDictionary? GetAsDictionary(PdfName k) => Get(k) as PdfDictionary;
    public PdfArray? GetAsArray(PdfName k) => Get(k) as PdfArray;
    public PdfNumber? GetAsNumber(PdfName k) => Get(k) as PdfNumber;
    public PdfName? GetAsName(PdfName k) => Get(k) as PdfName;
    public PdfString? GetAsString(PdfName k) => Get(k) as PdfString;
    public PdfStream? GetAsStream(PdfName k) => Get(k) as PdfStream;
    public PdfBoolean? GetAsBoolean(PdfName k) => Get(k) as PdfBoolean;
    public int? GetAsInt(PdfName k) => (Get(k) as PdfNumber)?.IntValue();
    public float? GetAsFloat(PdfName k) => (Get(k) as PdfNumber)?.FloatValue();

    internal override void WriteTo(PdfOutput o)
    {
        o.WriteAscii("<<");
        foreach (var k in _order)
        {
            new PdfName(k).WriteTo(o);
            o.WriteAscii(" ");
            o.WriteChild(_map[k]);
        }
        o.WriteAscii(">>");
    }
}

/// <summary>A PDF stream. Bytes are stored in their encoded (filtered) form.</summary>
public class PdfStream : PdfDictionary
{
    private byte[] _encoded = Array.Empty<byte>();

    public PdfStream() { }

    /// <summary>Creates a stream from decoded bytes, Flate-compressing them when <paramref name="compress"/> is true.</summary>
    public PdfStream(byte[] decoded, bool compress = true) => SetData(decoded, compress);

    public void SetData(byte[] decoded, bool compress = true)
    {
        Remove(PdfName.DecodeParms);
        if (compress)
        {
            _encoded = Filters.FlateEncode(decoded);
            Put(PdfName.Filter, PdfName.FlateDecode);
        }
        else
        {
            _encoded = decoded;
            Remove(PdfName.Filter);
        }
    }

    /// <summary>Sets already-encoded bytes (the filters must already be described in the dictionary).</summary>
    public void SetEncodedBytes(byte[] encoded) => _encoded = encoded;
    public byte[] GetEncodedBytes() => _encoded;

    /// <summary>Returns the bytes, decoded through the supported filters when <paramref name="decoded"/> is true.</summary>
    public byte[] GetBytes(bool decoded = true) => decoded ? Filters.Decode(_encoded, this, MaxDecodedLength) : _encoded;

    /// <summary>Largest decoded size accepted by <see cref="GetBytes"/> (set by <see cref="PdfReader"/> for streams
    /// read from a file, like iText's MemoryLimitsAwareHandler); larger output throws instead of exhausting memory.</summary>
    internal long MaxDecodedLength = long.MaxValue;

    internal override void WriteTo(PdfOutput o)
    {
        var data = o.EncryptStream(_encoded);
        Put(PdfName.Length, new PdfNumber(data.Length));
        base.WriteTo(o);
        o.WriteAscii("\nstream\n");
        o.WriteBytes(data);
        o.WriteAscii("\nendstream");
    }
}

/// <summary>An unresolved reference produced by the parser. Resolved into real objects after loading.</summary>
public sealed class PdfIndirectReference : PdfObject
{
    public int ObjNumber { get; }
    public int GenNumber { get; }
    public PdfIndirectReference(int num, int gen) { ObjNumber = num; GenNumber = gen; }
    internal override void WriteTo(PdfOutput o) => o.WriteAscii("null");
}
