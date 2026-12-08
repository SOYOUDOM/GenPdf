using System.Security.Cryptography;
using System.Text;
using AIAPdfEngine.Kernel.Crypto;

namespace AIAPdfEngine.Kernel.Pdf;

public enum PdfVersion { PDF_1_4, PDF_1_5, PDF_1_6, PDF_1_7, PDF_2_0 }

/// <summary>Options for <see cref="PdfWriter"/>.</summary>
public class WriterProperties
{
    internal PdfVersion Version = PdfVersion.PDF_1_7;
    internal bool FullCompression;
    internal bool Compress = true;
    internal byte[]? UserPassword, OwnerPassword;
    internal int Permissions, EncryptionType = -1;

    public WriterProperties SetPdfVersion(PdfVersion v) { Version = v; return this; }
    /// <summary>Use cross-reference streams and object streams (PDF 1.5+) for smaller files.</summary>
    public WriterProperties SetFullCompressionMode(bool on) { FullCompression = on; return this; }
    /// <summary>Compression of content streams (default on).</summary>
    public WriterProperties SetCompressionLevel(int level) { Compress = level != 0; return this; }
    public WriterProperties SetStandardEncryption(byte[]? userPassword, byte[]? ownerPassword, int permissions, int encryptionAlgorithm)
    {
        UserPassword = userPassword; OwnerPassword = ownerPassword; Permissions = permissions; EncryptionType = encryptionAlgorithm;
        return this;
    }
    public WriterProperties SetStandardEncryption(string? userPassword, string? ownerPassword, int permissions, int encryptionAlgorithm) =>
        SetStandardEncryption(userPassword == null ? null : Encoding.UTF8.GetBytes(userPassword),
            ownerPassword == null ? null : Encoding.UTF8.GetBytes(ownerPassword), permissions, encryptionAlgorithm);
}

/// <summary>Writes a <see cref="PdfDocument"/> to a stream or file.</summary>
public class PdfWriter : IDisposable
{
    private readonly Stream _stream;
    private bool _ownsStream;
    internal WriterProperties Properties { get; }

    public PdfWriter(string path, WriterProperties? properties = null)
        : this(new FileStream(path, FileMode.Create, FileAccess.Write), properties, true) { }

    public PdfWriter(Stream stream, WriterProperties? properties = null) : this(stream, properties, false) { }

    private PdfWriter(Stream stream, WriterProperties? properties, bool owns)
    {
        _stream = stream;
        _ownsStream = owns;
        Properties = properties ?? new WriterProperties();
    }

    /// <summary>
    /// iText compatibility: whether closing the document also closes the output stream. Default: a writer created from a
    /// file path closes its file; a writer created from a stream leaves it open (only flushes it), so a MemoryStream can
    /// still be read afterwards. <c>SetCloseStream(false)</c>, as used with iText, is therefore already the behaviour.
    /// </summary>
    public void SetCloseStream(bool closeStream) => _ownsStream = closeStream;
    public bool IsCloseStream() => _ownsStream;

    internal bool CompressContent => Properties.Compress;

    internal void Write(PdfDictionary catalog, PdfDictionary? info)
    {
        var id = NetCompat.RandomBytes(16); // file identifier (PDF 14.4): only has to be unique
        StandardSecurityHandler? security = null;
        if (Properties.EncryptionType >= 0)
            security = new StandardSecurityHandler(Properties.UserPassword, Properties.OwnerPassword, Properties.Permissions, Properties.EncryptionType, id);

        var version = Properties.Version;
        if (security != null && (Properties.EncryptionType & 7) == EncryptionConstants.ENCRYPTION_AES_256 && version < PdfVersion.PDF_1_7) version = PdfVersion.PDF_1_7;
        if (security != null && (Properties.EncryptionType & 7) == EncryptionConstants.ENCRYPTION_AES_128 && version < PdfVersion.PDF_1_6) version = PdfVersion.PDF_1_6;
        if (Properties.FullCompression && version < PdfVersion.PDF_1_5) version = PdfVersion.PDF_1_5;

        // ---- 1. number every reachable indirect object (breadth first) --------------------------
        var numbers = new Dictionary<PdfObject, int>(ReferenceEqualityComparer.Instance);
        var ordered = new List<PdfObject>();
        var queue = new Queue<PdfObject>();
        void Register(PdfObject o)
        {
            if (numbers.ContainsKey(o)) return;
            o.IndirectFlag = true;
            numbers[o] = ordered.Count + 1;
            ordered.Add(o);
            queue.Enqueue(o);
        }
        void Walk(PdfObject o)
        {
            IEnumerable<PdfObject> children = o switch
            {
                PdfDictionary d => d.EntrySet().Select(e => e.Value),
                PdfArray a => a.Items,
                _ => Array.Empty<PdfObject>()
            };
            foreach (var c in children)
            {
                if (c.IndirectFlag || c is PdfStream) Register(c);
                else if (c is PdfDictionary || c is PdfArray) Walk(c);
            }
        }
        Register(catalog);
        if (info != null) Register(info);
        if (security != null) Register(security.EncryptDictionary);
        while (queue.Count > 0) Walk(queue.Dequeue());

        // ---- 2. serialize ---------------------------------------------------------------------
        var output = new PdfOutput(_stream, numbers);
        string v = version switch
        {
            PdfVersion.PDF_1_4 => "1.4", PdfVersion.PDF_1_5 => "1.5", PdfVersion.PDF_1_6 => "1.6", PdfVersion.PDF_2_0 => "2.0", _ => "1.7"
        };
        output.WriteAscii($"%PDF-{v}\n");
        output.WriteBytes(new byte[] { (byte)'%', 0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n' });

        int total = ordered.Count;
        var offsets = new long[total + 2];
        var inObjStm = new (int stm, int idx)[total + 2];
        var trailerIdArray = new PdfArray().Add(new PdfString(id, true)).Add(new PdfString(id, true));
        PdfObject? encryptDict = security?.EncryptDictionary;

        if (!Properties.FullCompression)
        {
            for (int i = 0; i < total; i++) WriteIndirect(output, ordered[i], i + 1, offsets, security, encryptDict);
            long xref = output.Position;
            var sb = new StringBuilder();
            sb.Append("xref\n0 ").Append(total + 1).Append('\n').Append("0000000000 65535 f\r\n");
            for (int i = 1; i <= total; i++) sb.Append(offsets[i].ToString("D10")).Append(" 00000 n\r\n");
            sb.Append("trailer\n");
            output.WriteAscii(sb.ToString());
            var trailer = new PdfDictionary();
            trailer.Put(PdfName.Size, new PdfNumber(total + 1));
            trailer.Put(PdfName.Root, catalog);
            if (info != null) trailer.Put(PdfName.Info, info);
            if (encryptDict != null) trailer.Put(PdfName.Encrypt, encryptDict);
            trailer.Put(PdfName.ID, trailerIdArray);
            output.SuppressEncryption = true;
            trailer.WriteTo(output);
            output.WriteAscii($"\nstartxref\n{xref}\n%%EOF\n");
        }
        else
        {
            // Objects that can live in object streams: non-stream objects, except the encryption dictionary.
            var packable = new List<int>();
            for (int i = 0; i < total; i++)
            {
                var o = ordered[i];
                if (o is PdfStream || ReferenceEquals(o, encryptDict)) WriteIndirect(output, o, i + 1, offsets, security, encryptDict);
                else packable.Add(i + 1);
            }
            int nextNum = total + 1;
            var stmNumbers = new List<int>();
            for (int start = 0; start < packable.Count; start += 100)
            {
                var chunk = packable.Skip(start).Take(100).ToList();
                var header = new StringBuilder();
                var body = new MemoryStream();
                var bodyOut = new PdfOutput(body, numbers) { SuppressEncryption = true };
                for (int k = 0; k < chunk.Count; k++)
                {
                    header.Append(chunk[k]).Append(' ').Append(body.Length).Append(' ');
                    ordered[chunk[k] - 1].WriteTo(bodyOut);
                    bodyOut.WriteAscii("\n");
                    inObjStm[chunk[k]] = (nextNum, k);
                }
                var headerBytes = Encoding.ASCII.GetBytes(header.ToString());
                var all = new byte[headerBytes.Length + body.Length];
                headerBytes.CopyTo(all, 0);
                body.ToArray().CopyTo(all, headerBytes.Length);
                var objStm = new PdfStream(all, true);
                objStm.Put(PdfName.Type, new PdfName("ObjStm"));
                objStm.Put(PdfName.N, new PdfNumber(chunk.Count));
                objStm.Put(PdfName.First, new PdfNumber(headerBytes.Length));
                Array.Resize(ref offsets, Math.Max(offsets.Length, nextNum + 2));
                Array.Resize(ref inObjStm, Math.Max(inObjStm.Length, nextNum + 2));
                WriteIndirect(output, objStm, nextNum, offsets, security, encryptDict);
                stmNumbers.Add(nextNum);
                nextNum++;
            }
            int xrefNum = nextNum;
            Array.Resize(ref offsets, xrefNum + 2);
            Array.Resize(ref inObjStm, xrefNum + 2);
            long xrefOffset = output.Position;
            offsets[xrefNum] = xrefOffset;
            var rows = new MemoryStream();
            void Row(int type, long f2, int f3)
            {
                rows.WriteByte((byte)type);
                rows.WriteByte((byte)(f2 >> 24)); rows.WriteByte((byte)(f2 >> 16)); rows.WriteByte((byte)(f2 >> 8)); rows.WriteByte((byte)f2);
                rows.WriteByte((byte)(f3 >> 8)); rows.WriteByte((byte)f3);
            }
            Row(0, 0, 65535);
            for (int n = 1; n <= xrefNum; n++)
            {
                if (inObjStm[n].stm > 0) Row(2, inObjStm[n].stm, inObjStm[n].idx);
                else Row(1, offsets[n], 0);
            }
            var xs = new PdfStream(rows.ToArray(), true);
            xs.Put(PdfName.Type, new PdfName("XRef"));
            xs.Put(PdfName.Size, new PdfNumber(xrefNum + 1));
            xs.Put(new PdfName("W"), new PdfArray(1, 4, 2));
            xs.Put(PdfName.Root, catalog);
            if (info != null) xs.Put(PdfName.Info, info);
            if (encryptDict != null) xs.Put(PdfName.Encrypt, encryptDict);
            xs.Put(PdfName.ID, trailerIdArray);
            output.WriteAscii($"{xrefNum} 0 obj\n");
            output.SuppressEncryption = true;
            xs.WriteTo(output);
            output.SuppressEncryption = false;
            output.WriteAscii($"\nendobj\nstartxref\n{xrefOffset}\n%%EOF\n");
        }
        _stream.Flush();
    }

    private static void WriteIndirect(PdfOutput output, PdfObject o, int num, long[] offsets, StandardSecurityHandler? security, PdfObject? encryptDict)
    {
        offsets[num] = output.Position;
        output.WriteAscii($"{num} 0 obj\n");
        output.Security = security;
        output.CurrentObjNum = num;
        bool isXRefLike = o is PdfStream s && s.GetAsName(PdfName.Type)?.Value == "XRef";
        output.SuppressEncryption = ReferenceEquals(o, encryptDict) || isXRefLike;
        o.WriteTo(output);
        output.SuppressEncryption = false;
        output.WriteAscii("\nendobj\n");
    }

    public void Close()
    {
        if (_ownsStream) _stream.Dispose();
        else _stream.Flush();
    }

    public void Dispose() => Close();
}
