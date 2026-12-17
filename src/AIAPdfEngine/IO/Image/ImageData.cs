using System.Text;
using AIAPdfEngine.Kernel.Pdf;

namespace AIAPdfEngine.IO.Image;

public enum ImageType { JPEG, PNG, BMP, RAW }

/// <summary>Decoded/parsed image ready to be written as an image XObject.</summary>
public class ImageData
{
    public int Width { get; internal set; }
    public int Height { get; internal set; }
    public int BitsPerComponent { get; internal set; } = 8;
    public ImageType OriginalType { get; internal set; }
    public float DpiX { get; internal set; }
    public float DpiY { get; internal set; }
    internal PdfObject ColorSpace = new PdfName("DeviceRGB");
    internal byte[] Data = Array.Empty<byte>();
    internal bool IsDct;              // JPEG passthrough
    internal PdfArray? Decode;
    internal byte[]? Alpha;           // 8-bit soft mask, width*height
    internal PdfArray? ColorKeyMask;

    public float GetWidth() => Width;
    public float GetHeight() => Height;
    public int GetBpc() => BitsPerComponent;
    public bool HasAlpha() => Alpha != null;
}

public static class ImageDataFactory
{
    public static ImageData Create(string path) => Create(File.ReadAllBytes(path));

    public static ImageData Create(byte[] bytes)
    {
        if (bytes.Length > 3 && bytes[0] == 0xFF && bytes[1] == 0xD8) return JpegParser.Parse(bytes);
        if (bytes.Length > 8 && bytes[0] == 0x89 && bytes[1] == 'P' && bytes[2] == 'N' && bytes[3] == 'G') return PngDecoder.Decode(bytes);
        if (bytes.Length > 2 && bytes[0] == 'B' && bytes[1] == 'M') return BmpDecoder.Decode(bytes);
        throw new NotSupportedException("Unsupported image format (supported: JPEG, PNG, BMP).");
    }

    /// <summary>Creates an image from raw 8-bit RGB (3 bytes per pixel) or gray (1 byte per pixel) samples.</summary>
    public static ImageData CreateRawImage(byte[] samples, int width, int height, int components, byte[]? alpha = null)
    {
        if (components != 1 && components != 3 && components != 4) throw new ArgumentException("components must be 1, 3 or 4");
        return new ImageData
        {
            Width = width, Height = height, Data = samples, Alpha = alpha, OriginalType = ImageType.RAW,
            ColorSpace = new PdfName(components == 1 ? "DeviceGray" : components == 3 ? "DeviceRGB" : "DeviceCMYK")
        };
    }

    public static bool IsSupportedType(byte[] bytes) =>
        bytes.Length > 3 && ((bytes[0] == 0xFF && bytes[1] == 0xD8) || (bytes[0] == 0x89 && bytes[1] == 'P') || (bytes[0] == 'B' && bytes[1] == 'M'));
}

internal static class JpegParser
{
    public static ImageData Parse(byte[] b)
    {
        var img = new ImageData { Data = b, IsDct = true, OriginalType = ImageType.JPEG };
        int p = 2;
        bool adobe = false;
        int components = 3;
        while (p + 4 < b.Length)
        {
            if (b[p] != 0xFF) { p++; continue; }
            int marker = b[p + 1];
            if (marker == 0xFF) { p++; continue; }
            if (marker == 0xD8 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) { p += 2; continue; }
            int len = (b[p + 2] << 8) | b[p + 3];
            if (marker == 0xE0 && len >= 14 && p + 16 <= b.Length && Encoding.ASCII.GetString(b, p + 4, 4) == "JFIF")
            {
                int units = b[p + 11];
                int dx = (b[p + 12] << 8) | b[p + 13], dy = (b[p + 14] << 8) | b[p + 15];
                if (units == 1) { img.DpiX = dx; img.DpiY = dy; }
                else if (units == 2) { img.DpiX = dx * 2.54f; img.DpiY = dy * 2.54f; }
            }
            if (marker == 0xEE && len >= 12 && p + 9 <= b.Length && Encoding.ASCII.GetString(b, p + 4, 5) == "Adobe") adobe = true;
            if (marker is >= 0xC0 and <= 0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC)
            {
                if (p + 10 > b.Length) break;
                img.BitsPerComponent = b[p + 4];
                img.Height = (b[p + 5] << 8) | b[p + 6];
                img.Width = (b[p + 7] << 8) | b[p + 8];
                components = b[p + 9];
                break;
            }
            p += 2 + len;
        }
        if (img.Width == 0) throw new InvalidDataException("Invalid JPEG: no SOF marker.");
        img.ColorSpace = new PdfName(components switch { 1 => "DeviceGray", 4 => "DeviceCMYK", _ => "DeviceRGB" });
        if (components == 4 && adobe) img.Decode = new PdfArray(1, 0, 1, 0, 1, 0, 1, 0);
        return img;
    }
}

internal static class PngDecoder
{
    private static readonly (int, int, int, int)[] Adam7 =
        { (0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2) };

    public static ImageData Decode(byte[] b)
    {
        int p = 8;
        int width = 0, height = 0, depth = 8, colorType = 0, interlace = 0;
        byte[]? palette = null, trns = null;
        var idat = new MemoryStream();
        float dpiX = 0, dpiY = 0;
        while (p + 8 <= b.Length)
        {
            int len = (int)((uint)(b[p] << 24) | (uint)(b[p + 1] << 16) | (uint)(b[p + 2] << 8) | b[p + 3]);
            string type = Encoding.ASCII.GetString(b, p + 4, 4);
            int d = p + 8;
            if (len < 0 || len > b.Length - d)
            {
                // truncated file: keep the image data that is there (browsers draw what they can), ignore the rest
                if (type == "IDAT" && d < b.Length) idat.Write(b, d, b.Length - d);
                break;
            }
            switch (type)
            {
                case "IHDR":
                    if (len < 13) throw new InvalidDataException("Invalid PNG: IHDR chunk too short.");
                    width = (b[d] << 24) | (b[d + 1] << 16) | (b[d + 2] << 8) | b[d + 3];
                    height = (b[d + 4] << 24) | (b[d + 5] << 16) | (b[d + 6] << 8) | b[d + 7];
                    depth = b[d + 8]; colorType = b[d + 9]; interlace = b[d + 12];
                    break;
                case "PLTE": palette = b.SubArray(d, len); break;
                case "tRNS": trns = b.SubArray(d, len); break;
                case "IDAT": idat.Write(b, d, len); break;
                case "pHYs":
                    if (len >= 9 && b[d + 8] == 1)
                    {
                        dpiX = (float)Math.Round(((b[d] << 24) | (b[d + 1] << 16) | (b[d + 2] << 8) | b[d + 3]) * 0.0254);
                        dpiY = (float)Math.Round(((b[d + 4] << 24) | (b[d + 5] << 16) | (b[d + 6] << 8) | b[d + 7]) * 0.0254);
                    }
                    break;
            }
            if (type == "IEND") break;
            p += 12 + len;
        }
        int channels = colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => throw new InvalidDataException("Bad PNG color type") };
        // PNG spec 11.2.2: width and height 1..2^31-1; allowed bit depths per colour type; interlace 0 or 1
        bool depthOk = colorType switch
        {
            0 => depth is 1 or 2 or 4 or 8 or 16, 3 => depth is 1 or 2 or 4 or 8, _ => depth is 8 or 16
        };
        if (width <= 0 || height <= 0 || !depthOk || interlace > 1)
            throw new InvalidDataException($"Invalid PNG header (size {width} x {height}, bit depth {depth}, colour type {colorType}).");
        // width * height < 2^62 cannot overflow; the pixel count is checked before it is multiplied further
        if ((long)width * height > 0x7FFFFFC7L / channels)
            throw new InvalidDataException($"Invalid PNG: {width} x {height} pixels are too many.");
        long sampleCount = (long)width * height * channels;
        // the filtered image data that the header promises (all interlace passes)
        long expected = 0;
        foreach (var (xs, ys, dx, dy) in interlace == 1 ? Adam7 : new[] { (0, 0, 1, 1) })
        {
            long pw = (width - xs + dx - 1L) / dx, ph = (height - ys + dy - 1L) / dy;
            if (pw > 0 && ph > 0) expected += ((pw * channels * depth + 7) / 8 + 1) * ph;
        }
        // deflate cannot compress more than 1032:1 (RFC 1951): a header promising far more than the data can hold is
        // a corrupt or hostile file, refused before the pixel buffers are allocated
        if (sampleCount > 0x7FFFFFC7L || expected > 0x7FFFFFC7L || expected > idat.Length * 1032L + 1024)
            throw new InvalidDataException($"Invalid PNG: {width} x {height} pixels do not fit the image data.");
        var raw = Filters.FlateDecode(idat.ToArray(), expected, truncate: true);

        // Decode every sample into an int array (original precision).
        var samples = new int[sampleCount];
        int bitsPerPixel = channels * depth;
        int bpp = Math.Max(1, bitsPerPixel / 8);
        int pos = 0;
        void DecodePass(int xs, int ys, int dx, int dy)
        {
            int pw = (width - xs + dx - 1) / dx, ph = (height - ys + dy - 1) / dy;
            if (pw <= 0 || ph <= 0) return;
            int rowLen = (pw * bitsPerPixel + 7) / 8;
            int size = (rowLen + 1) * ph;
            var chunk = raw.SubArray(pos, Math.Min(size, raw.Length - pos));
            pos += size;
            var rows = Filters.PngUnfilter(chunk, rowLen, bpp, true);
            for (int y = 0; y < ph; y++)
            {
                int rowStart = y * rowLen;
                for (int x = 0; x < pw; x++)
                {
                    int dst = (((ys + y * dy) * width) + xs + x * dx) * channels;
                    for (int c = 0; c < channels; c++)
                    {
                        int sampleIndex = x * channels + c;
                        int v;
                        if (depth == 8) v = Get(rows, rowStart + sampleIndex);
                        else if (depth == 16) v = (Get(rows, rowStart + sampleIndex * 2) << 8) | Get(rows, rowStart + sampleIndex * 2 + 1);
                        else
                        {
                            int bit = sampleIndex * depth;
                            int byt = Get(rows, rowStart + bit / 8);
                            v = (byt >> (8 - depth - bit % 8)) & ((1 << depth) - 1);
                        }
                        samples[dst + c] = v;
                    }
                }
            }
        }
        static int Get(byte[] a, int i) => i < a.Length ? a[i] : 0;
        if (interlace == 1) foreach (var (xs, ys, dx, dy) in Adam7) DecodePass(xs, ys, dx, dy);
        else DecodePass(0, 0, 1, 1);

        int max = (1 << depth) - 1;
        byte To8(int v) => depth == 16 ? (byte)(v >> 8) : depth == 8 ? (byte)v : (byte)(v * 255 / max);

        var img = new ImageData { Width = width, Height = height, BitsPerComponent = 8, OriginalType = ImageType.PNG, DpiX = dpiX, DpiY = dpiY };
        int n = width * height;
        int colorChannels = colorType == 4 ? 1 : colorType == 6 ? 3 : channels;
        var color = new byte[n * colorChannels];
        byte[]? alpha = null;
        if (colorType == 3)
        {
            for (int i = 0; i < n; i++) color[i] = (byte)samples[i];
            int entries = (palette?.Length ?? 3) / 3;
            img.ColorSpace = new PdfArray().Add(new PdfName("Indexed")).Add(new PdfName("DeviceRGB")).Add(new PdfNumber(entries - 1))
                .Add(new PdfString(palette ?? new byte[3], true));
            if (trns != null)
            {
                alpha = new byte[n];
                for (int i = 0; i < n; i++) alpha[i] = samples[i] < trns.Length ? trns[samples[i]] : (byte)255;
            }
        }
        else
        {
            for (int i = 0; i < n; i++)
                for (int c = 0; c < colorChannels; c++) color[i * colorChannels + c] = To8(samples[i * channels + c]);
            if (colorType == 4 || colorType == 6)
            {
                alpha = new byte[n];
                for (int i = 0; i < n; i++) alpha[i] = To8(samples[i * channels + channels - 1]);
            }
            img.ColorSpace = new PdfName(colorChannels == 1 ? "DeviceGray" : "DeviceRGB");
            if (trns != null && (colorType == 0 || colorType == 2))
            {
                var mask = new PdfArray();
                for (int c = 0; c < colorChannels && c * 2 + 1 < trns.Length; c++)
                {
                    int v = To8((trns[c * 2] << 8) | trns[c * 2 + 1]);
                    mask.Add(new PdfNumber(v)).Add(new PdfNumber(v));
                }
                img.ColorKeyMask = mask;
            }
        }
        if (alpha != null && alpha.All(a => a == 255)) alpha = null;
        img.Data = color;
        img.Alpha = alpha;
        return img;
    }
}

internal static class BmpDecoder
{
    public static ImageData Decode(byte[] b)
    {
        if (b.Length < 34) throw new InvalidDataException("Invalid BMP: header too short.");
        int dataOffset = BitConverter.ToInt32(b, 10);
        int headerSize = BitConverter.ToInt32(b, 14);
        int width = BitConverter.ToInt32(b, 18);
        int rawHeight = BitConverter.ToInt32(b, 22);
        int bpp = BitConverter.ToInt16(b, 28);
        int compression = BitConverter.ToInt32(b, 30);
        if (compression != 0 && compression != 3) throw new NotSupportedException("Compressed BMP files are not supported.");
        if (bpp != 1 && bpp != 4 && bpp != 8 && bpp != 24 && bpp != 32) throw new NotSupportedException($"{bpp}-bit BMP files are not supported.");
        bool topDown = rawHeight < 0;
        long heightL = Math.Abs((long)rawHeight);
        long strideL = ((width * (long)bpp + 31) / 32) * 4;
        // BMP pixels are stored uncompressed: the declared rows must be in the file
        if (width <= 0 || heightL <= 0 || dataOffset < 0 || headerSize < 0 || (long)width * heightL > 0x7FFFFFC7L / 3
            || dataOffset + strideL * heightL > b.Length)
            throw new InvalidDataException($"Invalid BMP: {width} x {rawHeight} pixels do not fit the file.");
        int stride = (int)strideL, height = (int)heightL;
        var rgb = new byte[width * height * 3];
        byte[]? alpha = bpp == 32 ? new byte[width * height] : null;
        int paletteOffset = 14 + headerSize;
        for (int y = 0; y < height; y++)
        {
            int srcRow = dataOffset + (topDown ? y : height - 1 - y) * stride;
            for (int x = 0; x < width; x++)
            {
                int dst = (y * width + x) * 3;
                if (bpp == 24 || bpp == 32)
                {
                    int s = srcRow + x * (bpp / 8);
                    rgb[dst] = b[s + 2]; rgb[dst + 1] = b[s + 1]; rgb[dst + 2] = b[s];
                    if (alpha != null) alpha[y * width + x] = b[s + 3];
                }
                else if (bpp == 8 || bpp == 4 || bpp == 1)
                {
                    int bit = x * bpp;
                    int idx = (b[srcRow + bit / 8] >> (8 - bpp - bit % 8)) & ((1 << bpp) - 1);
                    long pe = (long)paletteOffset + idx * 4;
                    if (pe < 0 || pe + 3 > b.Length) throw new InvalidDataException("Invalid BMP: palette outside the file.");
                    rgb[dst] = b[pe + 2]; rgb[dst + 1] = b[pe + 1]; rgb[dst + 2] = b[pe];
                }
                else throw new NotSupportedException($"{bpp}-bit BMP files are not supported.");
            }
        }
        if (alpha != null && (alpha.All(a => a == 0) || alpha.All(a => a == 255))) alpha = null;
        return new ImageData { Width = width, Height = height, Data = rgb, Alpha = alpha, OriginalType = ImageType.BMP };
    }
}
