using System.IO.Compression;

namespace AIAPdfEngine.Kernel.Pdf;

/// <summary>Stream filter implementations (Flate, LZW, ASCIIHex, ASCII85, RunLength + PNG/TIFF predictors).</summary>
public static class Filters
{
    public static byte[] FlateEncode(byte[] data)
    {
        return NetCompat.ZlibCompress(data);
    }

    public static byte[] FlateDecode(byte[] data) => FlateDecode(data, long.MaxValue);

    /// <summary>Inflates at most <paramref name="limit"/> bytes; more output (a decompression bomb) throws
    /// <see cref="Exceptions.PdfException"/> instead of exhausting memory.</summary>
    internal static byte[] FlateDecode(byte[] data, long limit, bool truncate = false)
    {
        if (data.Length < 2) return Array.Empty<byte>();
        // Skip the 2 byte zlib header and inflate raw data; tolerant of bad Adler checksums / truncation.
        int start = (data[0] & 0x0F) == 8 ? 2 : 0;
        using var input = new MemoryStream(data, start, data.Length - start);
        using var d = new DeflateStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        var buf = new byte[16384];
        try
        {
            int n;
            while ((n = d.Read(buf, 0, buf.Length)) > 0)
            {
                // truncate: keep only the first limit bytes (e.g. PNG data beyond the image size)
                if (truncate && output.Length + n >= limit) { output.Write(buf, 0, (int)(limit - output.Length)); break; }
                CheckLimit(output.Length + n, limit);
                output.Write(buf, 0, n);
            }
        }
        catch (InvalidDataException) { /* return what we have */ }
        return output.ToArray();
    }

    internal static void CheckLimit(long size, long limit)
    {
        if (size > limit)
            throw new Exceptions.PdfException($"Decoded stream is larger than the allowed {limit} bytes (possible decompression bomb).");
    }

    internal static byte[] Decode(byte[] data, PdfDictionary dict) => Decode(data, dict, long.MaxValue);

    /// <summary>Applies the stream's filters; the decoded data of every step may be at most <paramref name="limit"/> bytes.</summary>
    internal static byte[] Decode(byte[] data, PdfDictionary dict, long limit)
    {
        var filter = dict.Get(PdfName.Filter);
        if (filter == null) return data;
        var filters = filter is PdfArray fa ? fa.Items.OfType<PdfName>().ToList() : new List<PdfName> { (PdfName)filter };
        var parmsObj = dict.Get(PdfName.DecodeParms);
        for (int i = 0; i < filters.Count; i++)
        {
            PdfDictionary? parms = parmsObj is PdfArray pa ? (i < pa.Size() ? pa.Get(i) as PdfDictionary : null) : parmsObj as PdfDictionary;
            switch (filters[i].Value)
            {
                case "FlateDecode": case "Fl": data = ApplyPredictor(FlateDecode(data, limit), parms); break;
                case "LZWDecode": case "LZW": data = ApplyPredictor(LzwDecode(data, parms?.GetAsInt(new PdfName("EarlyChange")) ?? 1, limit), parms); break;
                case "ASCIIHexDecode": case "AHx": data = AsciiHexDecode(data); break;
                case "ASCII85Decode": case "A85": data = Ascii85Decode(data); CheckLimit(data.Length, limit); break;
                case "RunLengthDecode": case "RL": data = RunLengthDecode(data); CheckLimit(data.Length, limit); break;
                default: return data; // image codecs (DCT, JPX, CCITT, JBIG2) are left encoded
            }
        }
        return data;
    }

    internal static byte[] ApplyPredictor(byte[] data, PdfDictionary? parms)
    {
        if (parms == null) return data;
        int predictor = parms.GetAsInt(new PdfName("Predictor")) ?? 1;
        if (predictor < 2) return data;
        int colors = parms.GetAsInt(new PdfName("Colors")) ?? 1;
        int bpc = parms.GetAsInt(new PdfName("BitsPerComponent")) ?? 8;
        int columns = parms.GetAsInt(new PdfName("Columns")) ?? 1;
        // Non-positive values take the defaults (ISO 32000-1 Table 8; pdf.js does the same).
        if (colors < 1) colors = 1;
        if (bpc < 1) bpc = 8;
        if (columns < 1) columns = 1;
        long rowLenL = ((long)colors * bpc * columns + 7) / 8;
        if (rowLenL > int.MaxValue || (long)colors * bpc > 8L * int.MaxValue)
            throw new InvalidDataException($"Predictor row of {rowLenL} bytes is too long.");
        int bpp = (int)Math.Max(1, Math.Min(int.MaxValue, (long)colors * bpc / 8));
        int rowLen = (int)rowLenL;
        if (predictor == 2) // TIFF
        {
            if (bpc != 8) return data;
            var r = (byte[])data.Clone();
            for (int row = 0; row + rowLen <= r.Length; row += rowLen)
                for (int i = bpp; i < rowLen; i++) r[row + i] = (byte)(r[row + i] + r[row + i - bpp]);
            return r;
        }
        // A row never holds more bytes than the data: a larger declared row is one partial row (no huge buffers).
        return PngUnfilter(data, Math.Max(1, Math.Min(rowLen, data.Length)), bpp, true);
    }

    /// <summary>Reverses PNG row filters. When <paramref name="hasFilterByte"/> each row starts with a filter type byte.</summary>
    internal static byte[] PngUnfilter(byte[] data, int rowLen, int bpp, bool hasFilterByte)
    {
        var output = new MemoryStream();
        var prev = new byte[rowLen];
        var cur = new byte[rowLen];
        int pos = 0;
        while (pos < data.Length)
        {
            int ft = data[pos++];
            int n = Math.Min(rowLen, data.Length - pos);
            Array.Clear(cur, 0, cur.Length);
            Array.Copy(data, pos, cur, 0, n);
            pos += rowLen;
            for (int i = 0; i < rowLen; i++)
            {
                int a = i >= bpp ? cur[i - bpp] : 0, b = prev[i], c = i >= bpp ? prev[i - bpp] : 0;
                switch (ft)
                {
                    case 1: cur[i] = (byte)(cur[i] + a); break;
                    case 2: cur[i] = (byte)(cur[i] + b); break;
                    case 3: cur[i] = (byte)(cur[i] + ((a + b) >> 1)); break;
                    case 4:
                        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
                        cur[i] = (byte)(cur[i] + (pa <= pb && pa <= pc ? a : pb <= pc ? b : c));
                        break;
                }
            }
            output.Write(cur, 0, rowLen);
            (prev, cur) = (cur, prev);
        }
        return output.ToArray();
    }

    public static byte[] AsciiHexDecode(byte[] data)
    {
        var o = new MemoryStream();
        int hi = -1;
        foreach (var b in data)
        {
            if (b == '>') break;
            int v = b >= '0' && b <= '9' ? b - '0' : b >= 'a' && b <= 'f' ? b - 'a' + 10 : b >= 'A' && b <= 'F' ? b - 'A' + 10 : -1;
            if (v < 0) continue;
            if (hi < 0) hi = v; else { o.WriteByte((byte)(hi * 16 + v)); hi = -1; }
        }
        if (hi >= 0) o.WriteByte((byte)(hi * 16));
        return o.ToArray();
    }

    public static byte[] Ascii85Decode(byte[] data)
    {
        var o = new MemoryStream();
        var tuple = new int[5];
        int k = 0;
        int start = 0;
        if (data.Length > 1 && data[0] == '<' && data[1] == '~') start = 2;
        for (int i = start; i < data.Length; i++)
        {
            byte b = data[i];
            if (b == '~') break;
            if (b <= 32) continue;
            if (b == 'z' && k == 0) { o.Write(new byte[4]); continue; }
            if (b < '!' || b > 'u') continue;
            tuple[k++] = b - '!';
            if (k == 5)
            {
                long v = 0;
                for (int j = 0; j < 5; j++) v = v * 85 + tuple[j];
                o.WriteByte((byte)(v >> 24)); o.WriteByte((byte)(v >> 16)); o.WriteByte((byte)(v >> 8)); o.WriteByte((byte)v);
                k = 0;
            }
        }
        if (k > 1)
        {
            for (int j = k; j < 5; j++) tuple[j] = 84;
            long v = 0;
            for (int j = 0; j < 5; j++) v = v * 85 + tuple[j];
            for (int j = 0; j < k - 1; j++) o.WriteByte((byte)(v >> (24 - 8 * j)));
        }
        return o.ToArray();
    }

    public static byte[] RunLengthDecode(byte[] data)
    {
        var o = new MemoryStream();
        int i = 0;
        while (i < data.Length)
        {
            int len = data[i++];
            if (len == 128) break;
            if (len < 128) { int n = Math.Min(len + 1, data.Length - i); o.Write(data, i, n); i += n; }
            else if (i < data.Length) { byte b = data[i++]; for (int j = 0; j < 257 - len; j++) o.WriteByte(b); }
        }
        return o.ToArray();
    }

    public static byte[] LzwDecode(byte[] data, int earlyChange = 1) => LzwDecode(data, earlyChange, long.MaxValue);

    internal static byte[] LzwDecode(byte[] data, int earlyChange, long limit)
    {
        var o = new MemoryStream();
        var table = new List<byte[]>(4096);
        void Reset() { table.Clear(); for (int i = 0; i < 256; i++) table.Add(new[] { (byte)i }); table.Add(Array.Empty<byte>()); table.Add(Array.Empty<byte>()); }
        Reset();
        int codeLen = 9, bitBuf = 0, bitCnt = 0;
        byte[]? prev = null;
        foreach (var b in data)
        {
            bitBuf = (bitBuf << 8) | b; bitCnt += 8;
            while (bitCnt >= codeLen)
            {
                int code = (bitBuf >> (bitCnt - codeLen)) & ((1 << codeLen) - 1);
                bitCnt -= codeLen;
                if (code == 256) { Reset(); codeLen = 9; prev = null; continue; }
                if (code == 257) return o.ToArray();
                byte[] entry;
                if (code < table.Count) entry = table[code];
                else if (prev != null) { entry = new byte[prev.Length + 1]; prev.CopyTo(entry, 0); entry[^1] = prev[0]; }
                else return o.ToArray();
                CheckLimit(o.Length + entry.Length, limit);
                o.Write(entry);
                if (prev != null)
                {
                    var ne = new byte[prev.Length + 1]; prev.CopyTo(ne, 0); ne[^1] = entry[0];
                    table.Add(ne);
                }
                prev = entry;
                int c = table.Count + earlyChange;
                codeLen = c >= 2048 ? 12 : c >= 1024 ? 11 : c >= 512 ? 10 : 9;
            }
        }
        return o.ToArray();
    }
}
