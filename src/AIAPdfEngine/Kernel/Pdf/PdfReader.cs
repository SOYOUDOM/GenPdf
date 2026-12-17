using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AIAPdfEngine.Kernel.Crypto;
using AIAPdfEngine.Kernel.Exceptions;

namespace AIAPdfEngine.Kernel.Pdf;

public class ReaderProperties
{
    internal byte[]? Password;
    /// <summary>Internal (security scan): load encrypted files whose method is not enabled without decrypting them.</summary>
    internal bool SkipUnsupportedDecryption;
    public ReaderProperties SetPassword(byte[] password) { Password = password; return this; }
    public ReaderProperties SetPassword(string password) { Password = Encoding.UTF8.GetBytes(password); return this; }
}

/// <summary>
/// Reads an existing PDF: classic and stream cross-reference tables, object streams, incremental updates,
/// standard-security decryption (RC4 / AES-128 / AES-256) and best-effort recovery of damaged files.
/// </summary>
public class PdfReader : IDisposable
{
    private readonly byte[] _data;
    private readonly ReaderProperties _props;
    private readonly Dictionary<int, (int type, long a, int b)> _xref = new();
    private readonly Dictionary<int, PdfObject> _objects = new();
    private PdfDictionary _trailer = new();
    private bool _loaded;
    private Decryptor? _decryptor;
    public bool Rebuilt { get; private set; }
    /// <summary>True when the file was loaded without decrypting it (see ReaderProperties.SkipUnsupportedDecryption).</summary>
    internal bool StructureOnly { get; private set; }

    internal PdfDictionary Catalog { get; private set; } = new();
    internal PdfDictionary? Info { get; private set; }

    public PdfReader(string path, ReaderProperties? props = null) : this(File.ReadAllBytes(path), props) { }
    public PdfReader(Stream s, ReaderProperties? props = null) : this(ReadAll(s), props) { }
    public PdfReader(byte[] data, ReaderProperties? props = null) { _data = data; _props = props ?? new ReaderProperties(); }

    /// <summary>Per-stream decode limit, as in iText's MemoryLimitsAwareHandler: 100 × the file size, at least
    /// int.MaxValue / 100 (about 21 MB), at most the largest byte array.</summary>
    internal long MaxDecodedStreamLength => Math.Min(0x7FFFFFC7L, Math.Max(int.MaxValue / 100, (long)_data.Length * 100));

    /// <summary>
    /// iText compatibility: allows reading documents whose owner password restricts permissions. AIAPdfEngine never
    /// enforces permission flags when reading (a document that opens with the user password is always readable), so this
    /// only records the setting.
    /// </summary>
    public PdfReader SetUnethicalReading(bool unethicalReading) { _unethicalReading = unethicalReading; return this; }
    public bool IsUnethicalReading() => _unethicalReading;
    private bool _unethicalReading;

    private static byte[] ReadAll(Stream s) { using var ms = new MemoryStream(); s.CopyTo(ms); return ms.ToArray(); }

    public PdfDictionary GetTrailer() { Load(); return _trailer; }
    public bool IsEncrypted() { Load(); return _decryptor != null; }
    /// <summary>
    /// iText compatibility: true when the document is not encrypted, was opened with its owner password, or
    /// <see cref="SetUnethicalReading"/> is on. (AIAPdfEngine itself never enforces permissions.)
    /// </summary>
    public bool IsOpenedWithFullPermission()
    {
        Load();
        if (_unethicalReading) return true;
        if (StructureOnly) return false;
        return _decryptor == null || _decryptor.OwnerAuthenticated;
    }
    /// <summary>True when the data starts (within its first 1024 bytes) with a "%PDF-" header.</summary>
    internal bool HasHeader()
    {
        int n = Math.Min(1024, _data.Length) - 5;
        for (int i = 0; i <= n; i++)
            if (_data[i] == '%' && _data[i + 1] == 'P' && _data[i + 2] == 'D' && _data[i + 3] == 'F' && _data[i + 4] == '-') return true;
        return false;
    }

    public string GetPdfVersion()
    {
        var m = Regex.Match(Encoding.ASCII.GetString(_data, 0, Math.Min(1024, _data.Length)), @"%PDF-(\d\.\d)");
        return m.Success ? m.Groups[1].Value : "1.4";
    }

    internal void Load()
    {
        if (_loaded) return;
        _loaded = true;
        try { ReadXrefChain(); }
        catch { _xref.Clear(); }
        if (_xref.Count == 0 || !_trailer.ContainsKey(PdfName.Root)) RebuildXref();

        if (_trailer.Get(PdfName.Encrypt) is PdfIndirectReference er) _encryptObjNum = er.ObjNumber;
        var encObj = _trailer.Get(PdfName.Encrypt);
        if (encObj != null)
        {
            var enc = (encObj is PdfIndirectReference r ? LoadRaw(r.ObjNumber) : encObj) as PdfDictionary;
            if (enc != null)
            {
                var ids = _trailer.GetAsArray(PdfName.ID);
                var id0 = ids != null && ids.Size() > 0 && ids.Get(0) is PdfString s ? s.GetValueBytes() : Array.Empty<byte>();
                try { _decryptor = new Decryptor(enc, id0, _props.Password ?? Array.Empty<byte>()); }
                catch (BadPasswordException) when (_props.Password is { Length: > 0 })
                {
                    // Viewers open files whose user password is empty even when another password is supplied.
                    _decryptor = new Decryptor(enc, id0, Array.Empty<byte>());
                }
                catch (UnsupportedEncryptionException) when (_props.SkipUnsupportedDecryption)
                {
                    // structure-only reading: dictionaries, names and numbers are never encrypted (strings/streams stay encrypted)
                    _decryptor = null;
                    StructureOnly = true;
                }
            }
        }

        foreach (var num in _xref.Keys.ToList()) LoadObject(num);
        foreach (var o in _objects.Values.ToList()) ResolveChildren(o);
        ResolveChildren(_trailer);
        Catalog = _trailer.GetAsDictionary(PdfName.Root) ?? throw new InvalidDataException("PDF has no catalog.");
        Info = _trailer.GetAsDictionary(PdfName.Info);
        Catalog.MakeIndirect();
        Info?.MakeIndirect();
    }

    private int _encryptObjNum = -1;

    // ---- cross reference ----------------------------------------------------------------------------

    private void ReadXrefChain()
    {
        var t = new PdfTokenizer(_data);
        int sx = t.LastIndexOf("startxref", _data.Length - 1);
        if (sx < 0) throw new InvalidDataException("startxref not found");
        t.Pos = sx + 9;
        if (!t.TryReadInt(out int offset)) throw new InvalidDataException("bad startxref");
        var visited = new HashSet<long>();
        bool first = true;
        long next = offset;
        while (next > 0 && next < _data.Length && visited.Add(next))
        {
            var trailer = ReadXrefSection(next);
            if (first) { _trailer = trailer; first = false; }
            if (trailer.GetAsInt(new PdfName("XRefStm")) is int xs && visited.Add(xs)) ReadXrefSection(xs);
            next = trailer.GetAsInt(PdfName.Prev) ?? -1;
        }
    }

    private PdfDictionary ReadXrefSection(long offset)
    {
        var t = new PdfTokenizer(_data, (int)offset);
        t.SkipWhite();
        if (t.Pos + 4 <= _data.Length && Encoding.ASCII.GetString(_data, t.Pos, 4) == "xref")
        {
            t.Pos += 4;
            while (true)
            {
                int save = t.Pos;
                if (!t.TryReadInt(out int start)) { t.Pos = save; break; }
                if (!t.TryReadInt(out int count)) throw new InvalidDataException("bad xref subsection");
                for (int i = 0; i < count; i++)
                {
                    var off = t.ReadWord(); var gen = t.ReadWord(); var kind = t.ReadWord();
                    int num = start + i;
                    if (_xref.ContainsKey(num)) continue;
                    if (kind == "n" && long.TryParse(off, out var o) && o > 0) _xref[num] = (1, o, 0);
                    else _xref[num] = (0, 0, 0);
                }
            }
            var kw = t.ReadWord();
            if (kw != "trailer") throw new InvalidDataException("trailer expected");
            return (PdfDictionary)t.ReadObject()!;
        }
        // xref stream
        var (_, obj) = ParseIndirectAt(offset, null);
        if (obj is not PdfStream xs) throw new InvalidDataException("xref stream expected");
        var w = xs.GetAsArray(new PdfName("W"))!.ToFloatArray().Select(f => (int)f).ToArray();
        int size = xs.GetAsInt(PdfName.Size) ?? 0;
        var index = xs.GetAsArray(new PdfName("Index"))?.ToFloatArray().Select(f => (int)f).ToArray() ?? new[] { 0, size };
        var data = xs.GetBytes();
        int rowLen = w.Sum(), p = 0;
        for (int k = 0; k + 1 < index.Length; k += 2)
        {
            for (int i = 0; i < index[k + 1] && p + rowLen <= data.Length; i++, p += rowLen)
            {
                long Field(int f, long def)
                {
                    if (w[f] == 0) return def;
                    int s = p + w.Take(f).Sum();
                    long v = 0;
                    for (int j = 0; j < w[f]; j++) v = (v << 8) | data[s + j];
                    return v;
                }
                int num = index[k] + i;
                if (_xref.ContainsKey(num)) continue;
                long type = Field(0, 1), f2 = Field(1, 0), f3 = Field(2, 0);
                _xref[num] = ((int)type, f2, (int)f3);
            }
        }
        return xs;
    }

    private void RebuildXref()
    {
        Rebuilt = true;
        _xref.Clear();
        var text = NetCompat.Latin1.GetString(_data);
        foreach (Match m in Regex.Matches(text, @"(?<![0-9])(\d+)\s+(\d+)\s+obj\b"))
            _xref[int.Parse(m.Groups[1].Value)] = (1, m.Index, 0);
        // trailer: last "trailer" dictionary, or a catalog search
        var t = new PdfTokenizer(_data);
        int tp = t.LastIndexOf("trailer", _data.Length - 1);
        _trailer = new PdfDictionary();
        if (tp >= 0) { t.Pos = tp + 7; if (t.ReadObject() is PdfDictionary td) _trailer = td; }
        if (!_trailer.ContainsKey(PdfName.Root))
        {
            foreach (var num in _xref.Keys.OrderByDescending(k => k))
            {
                if (LoadRaw(num) is PdfDictionary d)
                {
                    if (d.GetAsName(PdfName.Type)?.Value == "Catalog") { _trailer.Put(PdfName.Root, new PdfIndirectReference(num, 0)); }
                    if (d.GetAsName(PdfName.Type)?.Value == "XRef" && d.Get(PdfName.Root) is { } root && !_trailer.ContainsKey(PdfName.Root)) _trailer.Put(PdfName.Root, root);
                }
                if (_trailer.ContainsKey(PdfName.Root)) break;
            }
        }
    }

    // ---- objects --------------------------------------------------------------------------------------

    private readonly Dictionary<int, PdfObject> _raw = new();
    private readonly HashSet<int> _decrypted = new(); // objects already decrypted in place
    private readonly Dictionary<int, (List<(int num, int off)> index, byte[] data)> _objStreams = new();

    /// <summary>Loads an object without resolving references.</summary>
    private PdfObject? LoadRaw(int num)
    {
        if (_raw.TryGetValue(num, out var r)) return r;
        if (!_xref.TryGetValue(num, out var e)) return null;
        PdfObject? obj = null;
        try
        {
            if (e.type == 1) obj = ParseIndirectAt(e.a, num).obj;
            else if (e.type == 2) obj = LoadFromObjectStream((int)e.a, num, e.b);
        }
        catch { obj = null; }
        if (obj != null) _raw[num] = obj;
        return obj;
    }

    private void LoadObject(int num)
    {
        if (_objects.ContainsKey(num)) return;
        var o = LoadRaw(num);
        if (o == null || o is PdfKeyword) return;
        if (_decryptor != null && num != _encryptObjNum && _xref[num].type == 1 && _decrypted.Add(num)) Decrypt(o, num, _xref[num].b, top: true);
        o.IndirectFlag = true;
        _objects[num] = o;
    }

    private void Decrypt(PdfObject o, int num, int gen, bool top)
    {
        switch (o)
        {
            case PdfString s: s.SetValueBytes(_decryptor!.DecryptString(s.GetValueBytes(), num, gen)); break;
            case PdfStream st:
                var type = st.GetAsName(PdfName.Type)?.Value;
                if (type == "XRef") break; // cross-reference streams are never encrypted
                foreach (var kv in st.EntrySet()) Decrypt(kv.Value, num, gen, false);
                if (!(type == "Metadata" && !_decryptor!.EncryptMetadata))
                    st.SetEncodedBytes(_decryptor!.DecryptStream(st.GetEncodedBytes(), num, gen));
                break;
            case PdfDictionary d: foreach (var kv in d.EntrySet()) Decrypt(kv.Value, num, gen, false); break;
            case PdfArray a: foreach (var it in a) Decrypt(it, num, gen, false); break;
        }
    }

    private PdfObject? LoadFromObjectStream(int stmNum, int num, int index)
    {
        if (!_objStreams.TryGetValue(stmNum, out var os))
        {
            if (LoadRaw(stmNum) is not PdfStream stm) return null;
            // decrypt once: the object stream may already have been loaded (and decrypted) as an object of its own
            if (_decryptor != null && _decrypted.Add(stmNum)) Decrypt(stm, stmNum, _xref.TryGetValue(stmNum, out var se) ? se.b : 0, top: true);
            var data = stm.GetBytes();
            int n = stm.GetAsInt(PdfName.N) ?? 0, first = stm.GetAsInt(PdfName.First) ?? 0;
            var t = new PdfTokenizer(data);
            var idx = new List<(int, int)>();
            for (int i = 0; i < n; i++)
            {
                if (!t.TryReadInt(out int on) || !t.TryReadInt(out int off)) break;
                idx.Add((on, first + off));
            }
            os = (idx, data);
            _objStreams[stmNum] = os;
        }
        var entry = os.index.FirstOrDefault(x => x.num == num);
        if (entry.num != num) return null;
        return new PdfTokenizer(os.data, entry.off).ReadObject();
    }

    private (int num, PdfObject? obj) ParseIndirectAt(long offset, int? expected)
    {
        var t = new PdfTokenizer(_data, (int)offset);
        if (!t.TryReadInt(out int num) || !t.TryReadInt(out _) || t.ReadWord() != "obj") throw new InvalidDataException("obj expected");
        var obj = t.ReadObject();
        if (obj is PdfDictionary dict)
        {
            int save = t.Pos;
            if (t.ReadWord() == "stream")
            {
                // stream keyword is followed by CRLF or LF
                if (t.Pos < _data.Length && _data[t.Pos] == '\r') t.Pos++;
                if (t.Pos < _data.Length && _data[t.Pos] == '\n') t.Pos++;
                int start = t.Pos;
                int length = -1;
                var lenObj = dict.Get(PdfName.Length);
                if (lenObj is PdfNumber ln) length = ln.IntValue();
                else if (lenObj is PdfIndirectReference lr && lr.ObjNumber != num && LoadRaw(lr.ObjNumber) is PdfNumber lrn) length = lrn.IntValue();
                bool ok = length >= 0 && start + length <= _data.Length && EndstreamFollows(start + length);
                if (!ok)
                {
                    int end = t.IndexOf("endstream", start);
                    if (end < 0) end = _data.Length;
                    length = end - start;
                    while (length > 0 && (_data[start + length - 1] == '\n' || _data[start + length - 1] == '\r')) length--;
                }
                var stream = new PdfStream { MaxDecodedLength = MaxDecodedStreamLength };
                foreach (var kv in dict.EntrySet()) stream.Put(kv.Key, kv.Value);
                stream.SetEncodedBytes(_data.SubArray(start, length));
                obj = stream;
            }
            else t.Pos = save;
        }
        return (num, obj);
    }

    private bool EndstreamFollows(int pos)
    {
        var t = new PdfTokenizer(_data, pos);
        t.SkipWhite();
        return t.Pos + 9 <= _data.Length && Encoding.ASCII.GetString(_data, t.Pos, 9) == "endstream";
    }

    private void ResolveChildren(PdfObject o)
    {
        switch (o)
        {
            case PdfDictionary d:
                foreach (var kv in d.EntrySet().ToList())
                    if (kv.Value is PdfIndirectReference r) d.Put(kv.Key, Resolve(r));
                    else if (kv.Value is PdfDictionary or PdfArray && !kv.Value.IndirectFlag) ResolveChildren(kv.Value);
                break;
            case PdfArray a:
                for (int i = 0; i < a.Size(); i++)
                    if (a.Get(i) is PdfIndirectReference r) a.Set(i, Resolve(r));
                    else if (a.Get(i) is PdfDictionary or PdfArray && !a.Get(i).IndirectFlag) ResolveChildren(a.Get(i));
                break;
        }
    }

    private PdfObject Resolve(PdfIndirectReference r)
    {
        if (!_objects.TryGetValue(r.ObjNumber, out var o))
        {
            LoadObject(r.ObjNumber);
            if (!_objects.TryGetValue(r.ObjNumber, out o)) return PdfNull.Instance;
            ResolveChildren(o);
        }
        return o is PdfNull ? PdfNull.Instance : o;
    }

    /// <summary>Returns a loaded object by number (for low level inspection).</summary>
    public PdfObject? GetPdfObject(int num) { Load(); return _objects.GetValueOrDefault(num); }
    public int GetNumberOfObjects() { Load(); return _objects.Count; }

    // ---- page tree ------------------------------------------------------------------------------------

    internal List<PdfDictionary> CollectPages()
    {
        var result = new List<PdfDictionary>();
        var visited = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        void Walk(PdfDictionary node, PdfObject? res, PdfObject? media, PdfObject? crop, PdfObject? rotate)
        {
            if (!visited.Add(node)) return;
            res = node.Get(PdfName.Resources) ?? res;
            media = node.Get(PdfName.MediaBox) ?? media;
            crop = node.Get(PdfName.CropBox) ?? crop;
            rotate = node.Get(PdfName.Rotate) ?? rotate;
            var kids = node.GetAsArray(PdfName.Kids);
            bool isPage = node.GetAsName(PdfName.Type)?.Value == "Page" || (kids == null && node.ContainsKey(PdfName.Contents));
            if (isPage || kids == null)
            {
                if (!node.ContainsKey(PdfName.Resources)) node.Put(PdfName.Resources, res ?? new PdfDictionary());
                if (!node.ContainsKey(PdfName.MediaBox)) node.Put(PdfName.MediaBox, media ?? new PdfArray(0, 0, 595, 842));
                if (crop != null && !node.ContainsKey(PdfName.CropBox)) node.Put(PdfName.CropBox, crop);
                if (rotate != null && !node.ContainsKey(PdfName.Rotate)) node.Put(PdfName.Rotate, rotate);
                node.MakeIndirect();
                result.Add(node);
                return;
            }
            foreach (var k in kids.OfType<PdfDictionary>()) Walk(k, res, media, crop, rotate);
        }
        if (Catalog.GetAsDictionary(PdfName.Pages) is { } root) Walk(root, null, null, null, null);
        return result;
    }

    public void Close() { }
    public void Dispose() => Close();

    // ---- decryption -------------------------------------------------------------------------------------

    private sealed class Decryptor
    {
        private readonly byte[] _key;
        private readonly string _strMethod, _stmMethod;
        private readonly int _r;
        public bool EncryptMetadata { get; }
        /// <summary>True when the password given was the owner password (full permissions).</summary>
        public bool OwnerAuthenticated { get; }
        private static readonly byte[] Pad =
        {
            0x28, 0xBF, 0x4E, 0x5E, 0x4E, 0x75, 0x8A, 0x41, 0x64, 0x00, 0x4E, 0x56, 0xFF, 0xFA, 0x01, 0x08,
            0x2E, 0x2E, 0x00, 0xB6, 0xD0, 0x68, 0x3E, 0x80, 0x2F, 0x0C, 0xA9, 0xFE, 0x64, 0x53, 0x69, 0x7A
        };

        public Decryptor(PdfDictionary enc, byte[] id0, byte[] password)
        {
            if (enc.GetAsName(PdfName.Filter)?.Value != "Standard") throw new NotSupportedException("Only the Standard security handler is supported.");
            int v = enc.GetAsInt("V") ?? 0;
            _r = enc.GetAsInt("R") ?? 2;
            EncryptMetadata = enc.GetAsBoolean("EncryptMetadata")?.Value ?? true;
            string Method(string key)
            {
                if (v < 4) return "V2";
                var cfName = enc.GetAsName(key)?.Value ?? "Identity";
                if (cfName == "Identity") return "Identity";
                return enc.GetAsDictionary("CF")?.GetAsDictionary(cfName)?.GetAsName("CFM")?.Value ?? "V2";
            }
            _strMethod = Method("StrF");
            _stmMethod = Method("StmF");
            var o = enc.GetAsString("O")!.GetValueBytes();
            var u = enc.GetAsString("U")!.GetValueBytes();
            int p = enc.GetAsInt("P") ?? -1;

            if (_r >= 5)
            {
                var pw = password.Length > 127 ? password.Take(127).ToArray() : password;
                byte[] H(byte[] salt, byte[] udata) => _r == 5 ? NetCompat.Sha256(StandardSecurityHandler.Concat(pw, salt, udata)) : StandardSecurityHandler.Hash2B(pw, salt, udata);
                var u48 = u.Take(48).ToArray();
                if (H(o.Skip(32).Take(8).ToArray(), u48).SequenceEqual(o.Take(32)))
                {
                    _key = AesDecryptNoPad(H(o.Skip(40).Take(8).ToArray(), u48), enc.GetAsString("OE")!.GetValueBytes());
                    OwnerAuthenticated = true;
                }
                else if (H(u.Skip(32).Take(8).ToArray(), Array.Empty<byte>()).SequenceEqual(u.Take(32)))
                    _key = AesDecryptNoPad(H(u.Skip(40).Take(8).ToArray(), Array.Empty<byte>()), enc.GetAsString("UE")!.GetValueBytes());
                else throw new BadPasswordException("Bad user or owner password.");
                return;
            }

            LegacyEncryption.EnsureEnabled(); // revisions 2-4: MD5/RC4, not in this library (throws)
            int len = _r == 2 ? 5 : (enc.GetAsInt("Length") ?? 40) / 8;
            byte[] KeyFromUserPad(byte[] userPad)
            {
                var buf = StandardSecurityHandler.Concat(userPad, o, BitConverter.GetBytes(p), id0,
                    _r >= 4 && !EncryptMetadata ? new byte[] { 0xFF, 0xFF, 0xFF, 0xFF } : Array.Empty<byte>());
                var k = LegacyEncryption.Md5(buf);
                if (_r >= 3) for (int i = 0; i < 50; i++) k = LegacyEncryption.Md5(k.Take(len).ToArray());
                return k.Take(len).ToArray();
            }
            bool CheckUser(byte[] key)
            {
                if (_r == 2) return LegacyEncryption.Rc4(key, Pad).SequenceEqual(u.Take(32));
                var x = LegacyEncryption.Rc4(key, LegacyEncryption.Md5(StandardSecurityHandler.Concat(Pad, id0)));
                for (int i = 1; i <= 19; i++) x = LegacyEncryption.Rc4(key.Select(b => (byte)(b ^ i)).ToArray(), x);
                return x.SequenceEqual(u.Take(16));
            }
            var padded = PadPw(password);
            var candidate = KeyFromUserPad(padded);
            if (CheckUser(candidate)) { _key = candidate; return; }
            // Try as owner password
            var oh = LegacyEncryption.Md5(padded);
            if (_r >= 3) for (int i = 0; i < 50; i++) oh = LegacyEncryption.Md5(oh);
            var okey = oh.Take(len).ToArray();
            byte[] up;
            if (_r == 2) up = LegacyEncryption.Rc4(okey, o.Take(32).ToArray());
            else
            {
                up = o.Take(32).ToArray();
                for (int i = 19; i >= 0; i--) up = LegacyEncryption.Rc4(okey.Select(b => (byte)(b ^ i)).ToArray(), up);
            }
            candidate = KeyFromUserPad(up);
            if (!CheckUser(candidate)) throw new BadPasswordException("Bad user or owner password.");
            _key = candidate;
            OwnerAuthenticated = true;
        }

        private static byte[] PadPw(byte[] pw)
        {
            var r = new byte[32];
            int n = Math.Min(32, pw.Length);
            Array.Copy(pw, r, n);
            Array.Copy(Pad, 0, r, n, 32 - n);
            return r;
        }

        private static byte[] AesDecryptNoPad(byte[] key, byte[] data)
        {
            using var aes = Aes.Create();
            aes.Key = key;
            return aes.DecryptCbc(data.Take(32).ToArray(), new byte[16], PaddingMode.None);
        }

        public byte[] DecryptString(byte[] d, int num, int gen) => Decrypt(d, num, gen, _strMethod);
        public byte[] DecryptStream(byte[] d, int num, int gen) => Decrypt(d, num, gen, _stmMethod);

        private byte[] Decrypt(byte[] data, int num, int gen, string method)
        {
            if (method == "Identity" || method == "None") return data;
            if (method == "AESV3") return AesCbc(_key, data);
            bool aes = method == "AESV2";
            var src = StandardSecurityHandler.Concat(_key, new[] { (byte)num, (byte)(num >> 8), (byte)(num >> 16), (byte)gen, (byte)(gen >> 8) },
                aes ? Encoding.ASCII.GetBytes("sAlT") : Array.Empty<byte>());
            var objKey = LegacyEncryption.Md5(src).Take(Math.Min(_key.Length + 5, 16)).ToArray();
            return aes ? AesCbc(objKey, data) : LegacyEncryption.Rc4(objKey, data);
        }

        private static byte[] AesCbc(byte[] key, byte[] data)
        {
            if (data.Length < 16) return Array.Empty<byte>();
            using var a = Aes.Create();
            a.Key = key;
            int len = (data.Length - 16) / 16 * 16;
            if (len == 0) return Array.Empty<byte>();
            try { return a.DecryptCbc(data.SubArray(16, len), data.SubArray(0, 16), PaddingMode.PKCS7); }
            catch (CryptographicException)
            {
                try { return a.DecryptCbc(data.SubArray(16, len), data.SubArray(0, 16), PaddingMode.None); }
                catch (CryptographicException) { return data; }
            }
        }
    }
}
