using System.IO.Compression;

namespace AIAPdfEngine.Kernel.Font;

/// <summary>
/// A Brotli decompressor (RFC 7932) for WOFF2 fonts – .NET Standard 2.0 has no BrotliDecoder. Written from the RFC;
/// the static dictionary and constant tables come from the reference implementation (MIT License).
/// </summary>
internal static partial class BrotliDecoder
{
    private static byte[]? _dictionary;

    private static byte[] Dictionary
    {
        get
        {
            if (_dictionary != null) return _dictionary;
            using var s = typeof(BrotliDecoder).Assembly.GetManifestResourceStream("AIAPdfEngine.Resources.brotli-dictionary.bin.gz")
                ?? throw new InvalidOperationException("Brotli dictionary resource missing");
            using var gz = new GZipStream(s, CompressionMode.Decompress);
            using var ms = new MemoryStream();
            gz.CopyTo(ms);
            return _dictionary = ms.ToArray();
        }
    }

    // dictionary: number of words per length = 1 << NDBITS[length], word offsets per length
    private static readonly int[] NDBits = { 0, 0, 0, 0, 10, 10, 11, 11, 10, 10, 10, 10, 10, 9, 9, 8, 7, 7, 8, 7, 7, 6, 6, 5, 5 };
    private static readonly int[] DOffset = BuildOffsets();

    private static int[] BuildOffsets()
    {
        var o = new int[25];
        for (int len = 4; len < 24; len++) o[len + 1] = o[len] + (len << NDBits[len]);
        return o;
    }

    private static readonly int[] InsertBase = { 0, 1, 2, 3, 4, 5, 6, 8, 10, 14, 18, 26, 34, 50, 66, 98, 130, 194, 322, 578, 1090, 2114, 6210, 22594 };
    private static readonly int[] InsertExtra = { 0, 0, 0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 7, 8, 9, 10, 12, 14, 24 };
    private static readonly int[] CopyBase = { 2, 3, 4, 5, 6, 7, 8, 9, 10, 12, 14, 18, 22, 30, 38, 54, 70, 102, 134, 198, 326, 582, 1094, 2118 };
    private static readonly int[] CopyExtra = { 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 7, 8, 9, 10, 24 };
    private static readonly int[] BlockLenBase = { 1, 5, 9, 13, 17, 25, 33, 41, 49, 65, 81, 97, 113, 145, 177, 209, 241, 305, 369, 497, 753, 1265, 2289, 4337, 8433, 16625 };
    private static readonly int[] BlockLenExtra = { 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 6, 6, 7, 8, 9, 10, 11, 12, 13, 24 };
    // insert-and-copy cells (RFC 7932 5): insert code base and copy code base of the 11 cells of 64 codes
    private static readonly int[] CellInsert = { 0, 0, 0, 0, 8, 8, 0, 16, 8, 16, 16 };
    private static readonly int[] CellCopy = { 0, 8, 0, 8, 0, 8, 16, 0, 16, 8, 16 };
    private static readonly int[] CodeLengthOrder = { 1, 2, 3, 4, 0, 5, 17, 6, 16, 7, 8, 9, 10, 11, 12, 13, 14, 15 };
    private static readonly int[] CodeLengthPrefixLength = { 2, 2, 2, 3, 2, 2, 2, 4, 2, 2, 2, 3, 2, 2, 2, 4 };
    private static readonly int[] CodeLengthPrefixValue = { 0, 4, 3, 2, 0, 4, 3, 1, 0, 4, 3, 2, 0, 4, 3, 5 };

    /// <summary>Decompresses a complete Brotli stream.</summary>
    public static byte[] Decompress(byte[] input) => new State(input).Run();

    private sealed class BitReader
    {
        private readonly byte[] _d;
        private int _pos;      // next byte
        private ulong _bits;   // buffered bits, LSB first
        private int _count;

        public BitReader(byte[] d) => _d = d;

        private void Fill(int n)
        {
            while (_count < n)
            {
                ulong b = _pos < _d.Length ? _d[_pos] : 0UL;
                if (_pos >= _d.Length + 8) throw new InvalidDataException("Brotli stream truncated");
                _pos++;
                _bits |= b << _count;
                _count += 8;
            }
        }

        public int Read(int n)
        {
            if (n == 0) return 0;
            if (n > 24) { int lo = Read(16); return lo | (Read(n - 16) << 16); }
            Fill(n);
            int v = (int)(_bits & ((1UL << n) - 1));
            _bits >>= n;
            _count -= n;
            return v;
        }

        public int Peek(int n)
        {
            Fill(n);
            return (int)(_bits & ((1UL << n) - 1));
        }

        public void Skip(int n) { Fill(n); _bits >>= n; _count -= n; }

        /// <summary>Drops the bits up to the next byte boundary (they must be zero).</summary>
        public void Align()
        {
            int r = _count & 7;
            if (r > 0) Read(r);
        }

        public byte ReadAlignedByte() => (byte)Read(8);
    }

    /// <summary>A canonical prefix code: a lookup table for short codes, then per-length counts for longer ones.</summary>
    private sealed class Huffman
    {
        private const int TableBits = 8;
        private readonly int[] _count = new int[16];
        private readonly int[] _symbols;
        private readonly short[] _fastSym = new short[1 << TableBits];
        private readonly byte[] _fastLen = new byte[1 << TableBits];
        private readonly int _single = -1;

        public Huffman(int[] lengths, int alphabet)
        {
            var syms = new List<int>();
            int nonzero = 0, last = 0;
            for (int s = 0; s < alphabet && s < lengths.Length; s++) if (lengths[s] > 0) { _count[lengths[s]]++; nonzero++; last = s; }
            if (nonzero == 1) { _single = last; _symbols = new[] { last }; return; }
            var offs = new int[16];
            for (int l = 1; l < 16; l++) offs[l] = offs[l - 1] + _count[l - 1];
            _symbols = new int[nonzero];
            var pos = (int[])offs.Clone();
            for (int s = 0; s < alphabet && s < lengths.Length; s++) if (lengths[s] > 0) _symbols[pos[lengths[s]]++ - _count[0]] = s;
            // fast table: codes of up to TableBits bits, indexed by the next bits of the stream (bit-reversed code)
            int code = 0, idx = 0;
            for (int l = 1; l <= TableBits; l++)
            {
                for (int k = 0; k < _count[l]; k++, idx++, code++)
                {
                    int rev = Reverse(code, l);
                    for (int fill = rev; fill < 1 << TableBits; fill += 1 << l) { _fastSym[fill] = (short)_symbols[idx]; _fastLen[fill] = (byte)l; }
                }
                code <<= 1;
            }
        }

        private static int Reverse(int v, int n)
        {
            int r = 0;
            for (int i = 0; i < n; i++) { r = (r << 1) | (v & 1); v >>= 1; }
            return r;
        }

        public int Decode(BitReader br)
        {
            if (_single >= 0) return _single;
            int peek = br.Peek(TableBits);
            if (_fastLen[peek] != 0) { br.Skip(_fastLen[peek]); return _fastSym[peek]; }
            // canonical decoding bit by bit (codes are stored most significant bit first)
            int code = 0, first = 0, index = 0;
            for (int len = 1; len < 16; len++)
            {
                code |= br.Read(1);
                int count = _count[len];
                if (code - count < first) return _symbols[index + (code - first)];
                index += count;
                first += count;
                first <<= 1;
                code <<= 1;
            }
            throw new InvalidDataException("Brotli: invalid prefix code");
        }
    }

    private sealed class State
    {
        private readonly BitReader _br;
        private byte[] _out = new byte[1 << 16];
        private int _pos;
        private readonly int[] _dist = { 16, 15, 11, 4 }; // ring buffer of the last distances; _dist[_distIdx & 3] = last
        private int _distIdx = 3;
        private int _maxBackward;

        public State(byte[] input) => _br = new BitReader(input);

        private void Put(byte b)
        {
            if (_pos == _out.Length) Array.Resize(ref _out, _out.Length * 2);
            _out[_pos++] = b;
        }

        public byte[] Run()
        {
            int wbits = WindowBits();
            _maxBackward = (1 << wbits) - 16;
            while (true)
            {
                bool last = _br.Read(1) == 1;
                if (last && _br.Read(1) == 1) break; // ISLASTEMPTY
                int nibbles = _br.Read(2) switch { 0 => 4, 1 => 5, 2 => 6, _ => 0 };
                if (nibbles == 0)
                {
                    // metadata block
                    if (_br.Read(1) != 0) throw new InvalidDataException("Brotli: reserved bit");
                    int skipBytes = _br.Read(2), skipLen = 0;
                    for (int i = 0; i < skipBytes; i++) skipLen |= _br.Read(8) << (8 * i);
                    if (skipBytes > 0) skipLen++;
                    _br.Align();
                    for (int i = 0; i < skipLen; i++) _br.ReadAlignedByte();
                    if (last) break;
                    continue;
                }
                int mlen = _br.Read(nibbles * 4) + 1;
                if (!last && _br.Read(1) == 1)
                {
                    _br.Align();
                    for (int i = 0; i < mlen; i++) Put(_br.ReadAlignedByte());
                    continue;
                }
                MetaBlock(mlen);
                if (last) break;
            }
            var r = new byte[_pos];
            Buffer.BlockCopy(_out, 0, r, 0, _pos);
            return r;
        }

        private int WindowBits()
        {
            if (_br.Read(1) == 0) return 16;
            int n = _br.Read(3);
            if (n != 0) return 17 + n;
            n = _br.Read(3);
            if (n == 1) throw new InvalidDataException("Brotli: large window not supported");
            return n == 0 ? 17 : 8 + n;
        }

        private int VarLen256()
        {
            if (_br.Read(1) == 0) return 1;
            int n = _br.Read(3);
            return (1 << n) + _br.Read(n) + 1;
        }

        private Huffman ReadPrefixCode(int alphabet)
        {
            var lengths = new int[alphabet];
            int hskip = _br.Read(2);
            if (hskip == 1)
            {
                // simple prefix code
                int nsym = _br.Read(2) + 1;
                int bits = 0;
                while ((1 << bits) < alphabet) bits++;
                var syms = new int[nsym];
                for (int i = 0; i < nsym; i++)
                {
                    syms[i] = _br.Read(bits);
                    if (syms[i] >= alphabet) throw new InvalidDataException("Brotli: symbol out of range");
                }
                switch (nsym)
                {
                    case 1: lengths[syms[0]] = 1; return new Huffman(lengths, alphabet);
                    case 2: lengths[syms[0]] = 1; lengths[syms[1]] = 1; break;
                    case 3: lengths[syms[0]] = 1; lengths[syms[1]] = 2; lengths[syms[2]] = 2; break;
                    default:
                        if (_br.Read(1) == 0) { foreach (var s in syms) lengths[s] = 2; }
                        else { lengths[syms[0]] = 1; lengths[syms[1]] = 2; lengths[syms[2]] = 3; lengths[syms[3]] = 3; }
                        break;
                }
                return new Huffman(lengths, alphabet);
            }
            // complex prefix code: code lengths of the code length alphabet, then the symbol code lengths
            var clens = new int[18];
            int space = 32, num = 0;
            for (int i = hskip; i < 18 && space > 0; i++)
            {
                int peek = _br.Peek(4);
                _br.Skip(CodeLengthPrefixLength[peek]);
                int v = CodeLengthPrefixValue[peek];
                clens[CodeLengthOrder[i]] = v;
                if (v != 0) { space -= 32 >> v; num++; }
            }
            if (num != 1 && space != 0) throw new InvalidDataException("Brotli: invalid code length code");
            var clCode = new Huffman(clens, 18);
            int symbol = 0, prevLen = 8, repeat = 0, repeatLen = 0;
            space = 32768;
            while (symbol < alphabet && space > 0)
            {
                int c = clCode.Decode(_br);
                if (c < 16)
                {
                    repeat = 0;
                    lengths[symbol++] = c;
                    if (c != 0) { prevLen = c; space -= 32768 >> c; }
                    continue;
                }
                int extraBits = c == 16 ? 2 : 3;
                int newLen = c == 16 ? prevLen : 0;
                if (repeatLen != newLen) { repeat = 0; repeatLen = newLen; }
                int old = repeat;
                if (repeat > 0) repeat = (repeat - 2) << extraBits;
                repeat += _br.Read(extraBits) + 3;
                int delta = repeat - old;
                if (symbol + delta > alphabet) throw new InvalidDataException("Brotli: code lengths overflow");
                for (int k = 0; k < delta; k++) lengths[symbol++] = repeatLen;
                if (repeatLen != 0) space -= delta * (32768 >> repeatLen);
            }
            if (space != 0) throw new InvalidDataException("Brotli: incomplete prefix code");
            return new Huffman(lengths, alphabet);
        }

        private int ReadBlockLength(Huffman h)
        {
            int code = h.Decode(_br);
            return BlockLenBase[code] + _br.Read(BlockLenExtra[code]);
        }

        private sealed class BlockCategory
        {
            public int NTypes = 1, Type, PrevType = 1, Remaining = 1 << 28;
            public Huffman? TypeCode, LenCode;
        }

        private BlockCategory ReadCategory()
        {
            var c = new BlockCategory { NTypes = VarLen256() };
            if (c.NTypes >= 2)
            {
                c.TypeCode = ReadPrefixCode(c.NTypes + 2);
                c.LenCode = ReadPrefixCode(26);
                c.Remaining = ReadBlockLength(c.LenCode);
            }
            return c;
        }

        private void Switch(BlockCategory c)
        {
            int code = c.TypeCode!.Decode(_br);
            int t = code == 0 ? c.PrevType : code == 1 ? c.Type + 1 : code - 2;
            if (t >= c.NTypes) t -= c.NTypes;
            c.PrevType = c.Type;
            c.Type = t;
            c.Remaining = ReadBlockLength(c.LenCode!);
        }

        private byte[] ReadContextMap(int size, int ntrees)
        {
            var map = new byte[size];
            if (ntrees < 2) return map;
            int rleMax = _br.Read(1) == 1 ? _br.Read(4) + 1 : 0;
            var code = ReadPrefixCode(ntrees + rleMax);
            for (int i = 0; i < size;)
            {
                int s = code.Decode(_br);
                if (s == 0) { map[i++] = 0; continue; }
                if (s <= rleMax)
                {
                    int run = (1 << s) + _br.Read(s);
                    if (i + run > size) throw new InvalidDataException("Brotli: context map overflow");
                    for (int k = 0; k < run; k++) map[i++] = 0;
                    continue;
                }
                map[i++] = (byte)(s - rleMax);
            }
            if (_br.Read(1) == 1)
            {
                // inverse move-to-front
                var mtf = new byte[256];
                for (int k = 0; k < 256; k++) mtf[k] = (byte)k;
                for (int i = 0; i < size; i++)
                {
                    int idx = map[i];
                    byte v = mtf[idx];
                    map[i] = v;
                    for (int k = idx; k > 0; k--) mtf[k] = mtf[k - 1];
                    mtf[0] = v;
                }
            }
            return map;
        }

        private void MetaBlock(int mlen)
        {
            var lit = ReadCategory();
            var cmd = ReadCategory();
            var dst = ReadCategory();
            int npostfix = _br.Read(2);
            int ndirect = _br.Read(4) << npostfix;
            var modes = new int[lit.NTypes];
            for (int i = 0; i < lit.NTypes; i++) modes[i] = _br.Read(2);
            int ntreesL = VarLen256();
            var cmapL = ReadContextMap(64 * lit.NTypes, ntreesL);
            int ntreesD = VarLen256();
            var cmapD = ReadContextMap(4 * dst.NTypes, ntreesD);
            var treesL = new Huffman[ntreesL];
            for (int i = 0; i < ntreesL; i++) treesL[i] = ReadPrefixCode(256);
            var treesI = new Huffman[cmd.NTypes];
            for (int i = 0; i < cmd.NTypes; i++) treesI[i] = ReadPrefixCode(704);
            int distAlphabet = 16 + ndirect + (48 << npostfix);
            var treesD = new Huffman[ntreesD];
            for (int i = 0; i < ntreesD; i++) treesD[i] = ReadPrefixCode(distAlphabet);
            int postfixMask = (1 << npostfix) - 1;

            while (mlen > 0)
            {
                if (cmd.Remaining == 0) Switch(cmd);
                cmd.Remaining--;
                int code = treesI[cmd.Type].Decode(_br);
                int cell = code >> 6;
                int insCode = CellInsert[cell] + ((code >> 3) & 7), copyCode = CellCopy[cell] + (code & 7);
                bool implicitZero = cell < 2;
                int insert = InsertBase[insCode] + _br.Read(InsertExtra[insCode]);
                int copy = CopyBase[copyCode] + _br.Read(CopyExtra[copyCode]);
                for (int k = 0; k < insert; k++)
                {
                    if (lit.Remaining == 0) Switch(lit);
                    lit.Remaining--;
                    int p1 = _pos > 0 ? _out[_pos - 1] : 0, p2 = _pos > 1 ? _out[_pos - 2] : 0;
                    int mode = modes[lit.Type];
                    int ctx = ContextLookup[(mode << 9) | p1] | ContextLookup[(mode << 9) | 256 | p2];
                    Put((byte)treesL[cmapL[64 * lit.Type + ctx]].Decode(_br));
                }
                mlen -= insert;
                if (mlen <= 0) break;
                int distance;
                int dcode = 0;
                if (implicitZero) distance = _dist[_distIdx & 3];
                else
                {
                    if (dst.Remaining == 0) Switch(dst);
                    dst.Remaining--;
                    int dctx = copy > 4 ? 3 : copy - 2;
                    dcode = treesD[cmapD[4 * dst.Type + dctx]].Decode(_br);
                    distance = Distance(dcode, ndirect, npostfix, postfixMask);
                }
                int maxDist = Math.Min(_maxBackward, _pos);
                if (distance > maxDist)
                {
                    // static dictionary reference
                    if (copy < 4 || copy > 24) throw new InvalidDataException("Brotli: invalid dictionary reference");
                    int wordId = distance - maxDist - 1;
                    int nbits = NDBits[copy];
                    int index = wordId & ((1 << nbits) - 1), transform = wordId >> nbits;
                    if (transform >= 121) throw new InvalidDataException("Brotli: invalid transform");
                    int written = TransformWord(DOffset[copy] + index * copy, copy, transform);
                    mlen -= written;
                    continue;
                }
                if (!implicitZero && dcode != 0)
                {
                    _distIdx++;
                    _dist[_distIdx & 3] = distance;
                }
                for (int k = 0; k < copy; k++) Put(_out[_pos - distance]);
                mlen -= copy;
            }
            if (mlen < 0) throw new InvalidDataException("Brotli: meta-block length mismatch");
        }

        private int Distance(int code, int ndirect, int npostfix, int postfixMask)
        {
            if (code < 16)
            {
                int last = _dist[_distIdx & 3], second = _dist[(_distIdx - 1) & 3];
                int d = code switch
                {
                    0 => last,
                    1 => second,
                    2 => _dist[(_distIdx - 2) & 3],
                    3 => _dist[(_distIdx - 3) & 3],
                    4 => last - 1, 5 => last + 1, 6 => last - 2, 7 => last + 2, 8 => last - 3, 9 => last + 3,
                    10 => second - 1, 11 => second + 1, 12 => second - 2, 13 => second + 2, 14 => second - 3, _ => second + 3,
                };
                if (d <= 0) throw new InvalidDataException("Brotli: invalid distance");
                return d;
            }
            if (code < 16 + ndirect) return code - 15;
            int dc = code - ndirect - 16;
            int ndistbits = 1 + (dc >> (npostfix + 1));
            int hcode = dc >> npostfix, lcode = dc & postfixMask;
            int offset = ((2 + (hcode & 1)) << ndistbits) - 4;
            return ((offset + _br.Read(ndistbits)) << npostfix) + lcode + ndirect + 1;
        }

        private int TransformWord(int offset, int len, int t)
        {
            var dict = Dictionary;
            int start = _pos;
            int prefix = PrefixSuffixMap[Transforms[t * 3]], type = Transforms[t * 3 + 1], suffix = PrefixSuffixMap[Transforms[t * 3 + 2]];
            for (int i = 0, n = PrefixSuffix[prefix]; i < n; i++) Put(PrefixSuffix[prefix + 1 + i]);
            int wordStart = offset, wordLen = len;
            if (type >= 1 && type <= 9) wordLen -= type;
            else if (type >= 12 && type <= 20) { int skip = type - 11; wordStart += skip; wordLen -= skip; }
            int body = _pos;
            for (int i = 0; i < wordLen; i++) Put(dict[wordStart + i]);
            if (type == 10) ToUpper(body);
            else if (type == 11)
                for (int p = body; p < _pos;) p += ToUpper(p);
            for (int i = 0, n = PrefixSuffix[suffix]; i < n; i++) Put(PrefixSuffix[suffix + 1 + i]);
            return _pos - start;
        }

        private int ToUpper(int p)
        {
            if (p >= _pos) return 1;
            byte b = _out[p];
            if (b < 0xC0)
            {
                if (b >= 'a' && b <= 'z') _out[p] ^= 32;
                return 1;
            }
            if (b < 0xE0)
            {
                if (p + 1 < _pos) _out[p + 1] ^= 32;
                return 2;
            }
            if (p + 2 < _pos) _out[p + 2] ^= 5;
            return 3;
        }
    }
}
