using System.Text;
using AIAPdfEngine.Kernel.Crypto;

namespace AIAPdfEngine.Kernel.Pdf;

/// <summary>Low level serializer used by the writer.</summary>
internal sealed class PdfOutput
{
    private readonly Stream _s;
    private readonly Dictionary<PdfObject, int>? _numbers;
    public long Position { get; private set; }
    public StandardSecurityHandler? Security { get; set; }
    public int CurrentObjNum { get; set; }
    public bool SuppressEncryption { get; set; }
    public bool IsEncrypting => Security != null && !SuppressEncryption;

    public PdfOutput(Stream s, Dictionary<PdfObject, int>? numbers)
    {
        _s = s;
        _numbers = numbers;
    }

    public void WriteBytes(byte[] b) { _s.Write(b, 0, b.Length); Position += b.Length; }
    public void WriteAscii(string s) => WriteBytes(NetCompat.Latin1.GetBytes(s));

    public void WriteChild(PdfObject child)
    {
        if (_numbers != null && child.IndirectFlag && _numbers.TryGetValue(child, out var n))
        {
            WriteAscii(n + " 0 R");
            return;
        }
        if (child is PdfIndirectReference) { WriteAscii("null"); return; }
        child.WriteTo(this);
    }

    public byte[] EncryptString(byte[] data) => IsEncrypting ? Security!.Encrypt(data, CurrentObjNum, 0) : data;
    public byte[] EncryptStream(byte[] data) => IsEncrypting ? Security!.Encrypt(data, CurrentObjNum, 0) : data;
}
