namespace AIAPdfEngine.Kernel.Font;

/// <summary>
/// Synthetic bold as real outlines: grows every TrueType glyph outline by a fixed distance on each side (the method of
/// FreeType's FT_Outline_EmboldenXY - every point moves along the bisector of its two edges so that both edges move
/// outwards by the same distance). Advances stay unchanged, like browsers' fake bold. The emboldened glyphs are drawn
/// as ordinary text, so PDF viewers anti-alias them exactly like regular text (a clip or stroke based fake bold is
/// rasterized differently by many viewers and looks much heavier on screen).
/// </summary>
internal static class GlyphEmbolden
{
    /// <summary>Emboldens one 'glyf' entry by <paramref name="strength"/> font units on each side. Instructions are dropped
    /// (the hinting programs no longer fit the changed outlines).</summary>
    public static byte[] Glyph(byte[] g, double strength)
    {
        if (g.Length < 10) return g;
        int contours = (short)(g[0] << 8 | g[1]);
        return contours >= 0 ? Simple(g, contours, strength) : Composite(g, strength);
    }

    private static int U16(byte[] d, int p) => d[p] << 8 | d[p + 1];

    private static byte[] Simple(byte[] g, int nContours, double s)
    {
        if (nContours == 0) return g;
        int p = 10;
        var ends = new int[nContours];
        for (int i = 0; i < nContours; i++) { ends[i] = U16(g, p); p += 2; }
        int nPts = ends[nContours - 1] + 1;
        int insLen = U16(g, p); p += 2 + insLen;
        var flags = new byte[nPts];
        for (int i = 0; i < nPts;)
        {
            byte f = g[p++];
            flags[i++] = f;
            if ((f & 8) != 0) { int rep = g[p++]; while (rep-- > 0 && i < nPts) flags[i++] = f; }
        }
        var x = new int[nPts];
        var y = new int[nPts];
        int v = 0;
        for (int i = 0; i < nPts; i++)
        {
            byte f = flags[i];
            if ((f & 2) != 0) { int d = g[p++]; v += (f & 16) != 0 ? d : -d; }
            else if ((f & 16) == 0) { v += (short)U16(g, p); p += 2; }
            x[i] = v;
        }
        v = 0;
        for (int i = 0; i < nPts; i++)
        {
            byte f = flags[i];
            if ((f & 4) != 0) { int d = g[p++]; v += (f & 32) != 0 ? d : -d; }
            else if ((f & 32) == 0) { v += (short)U16(g, p); p += 2; }
            y[i] = v;
        }

        // orientation of the whole outline: TrueType draws outer contours clockwise (negative area, y up)
        double area = 0;
        for (int c = 0, first = 0; c < nContours; first = ends[c] + 1, c++)
            for (int i = first; i <= ends[c]; i++)
            {
                int j = i == ends[c] ? first : i + 1;
                area += (double)x[i] * y[j] - (double)x[j] * y[i];
            }
        bool clockwise = area < 0;

        var nx = new int[nPts];
        var ny = new int[nPts];
        for (int c = 0, first = 0; c < nContours; first = ends[c] + 1, c++)
        {
            int last = ends[c], n = last - first + 1;
            for (int i = first; i <= last; i++)
            {
                nx[i] = x[i]; ny[i] = y[i];
                if (n < 2) continue;
                // previous and next points that are not at the same position
                int pi = i, ni = i;
                for (int k = 0; k < n; k++) { pi = pi == first ? last : pi - 1; if (x[pi] != x[i] || y[pi] != y[i]) break; }
                for (int k = 0; k < n; k++) { ni = ni == last ? first : ni + 1; if (x[ni] != x[i] || y[ni] != y[i]) break; }
                double ix = x[i] - x[pi], iy = y[i] - y[pi], ox = x[ni] - x[i], oy = y[ni] - y[i];
                double li = Math.Sqrt(ix * ix + iy * iy), lo = Math.Sqrt(ox * ox + oy * oy);
                if (li == 0 || lo == 0) continue;
                ix /= li; iy /= li; ox /= lo; oy /= lo;
                double d = ix * ox + iy * oy;              // cosine of the turn
                if (d <= -0.9375) continue;                // (almost) reversing direction: leave the point
                d += 1;
                // outward normals of both edges: left of the direction for clockwise contours, right otherwise
                double sx = clockwise ? -(iy + oy) : iy + oy, sy = clockwise ? ix + ox : -(ix + ox);
                double q = ix * oy - iy * ox;              // sine of the turn, positive = towards the inside
                if (!clockwise) q = -q;
                double l = Math.Min(li, lo);
                double k2 = s * q <= l * d ? s / d : l / q; // limit the shift where short edges would collapse
                nx[i] = (int)Math.Round(x[i] + sx * k2);
                ny[i] = (int)Math.Round(y[i] + sy * k2);
            }
        }

        // write the glyph back: header, contours, no instructions, compact flags/coordinates
        var o = new List<byte>(g.Length + 16);
        void W16(int val) { o.Add((byte)(val >> 8)); o.Add((byte)val); }
        W16(nContours);
        W16(nx.Min()); W16(ny.Min()); W16(nx.Max()); W16(ny.Max());
        foreach (var e in ends) W16(e);
        W16(0);
        var xs = new List<byte>(); var ys = new List<byte>();
        int px = 0, py = 0;
        for (int i = 0; i < nPts; i++)
        {
            byte f = (byte)(flags[i] & 1);
            int dx = nx[i] - px, dy = ny[i] - py;
            px = nx[i]; py = ny[i];
            if (dx == 0) f |= 16;
            else if (dx > -256 && dx < 256) { f |= 2; if (dx > 0) f |= 16; xs.Add((byte)Math.Abs(dx)); }
            else { xs.Add((byte)(dx >> 8)); xs.Add((byte)dx); }
            if (dy == 0) f |= 32;
            else if (dy > -256 && dy < 256) { f |= 4; if (dy > 0) f |= 32; ys.Add((byte)Math.Abs(dy)); }
            else { ys.Add((byte)(dy >> 8)); ys.Add((byte)dy); }
            o.Add(f);
        }
        o.AddRange(xs); o.AddRange(ys);
        return o.ToArray();
    }

    /// <summary>A composite glyph refers to its (emboldened) components: only its bounding box grows and its instructions go.</summary>
    private static byte[] Composite(byte[] g, double s)
    {
        var o = (byte[])g.Clone();
        int grow = (int)Math.Ceiling(s);
        void Put(int pos, int val) { o[pos] = (byte)(val >> 8); o[pos + 1] = (byte)val; }
        Put(2, (short)U16(g, 2) - grow); Put(4, (short)U16(g, 4) - grow);
        Put(6, (short)U16(g, 6) + grow); Put(8, (short)U16(g, 8) + grow);
        int p = 10;
        while (p + 4 <= o.Length)
        {
            int flags = U16(o, p);
            Put(p, flags & ~0x100);                     // WE_HAVE_INSTRUCTIONS off
            p += 4 + ((flags & 1) != 0 ? 4 : 2);
            if ((flags & 8) != 0) p += 2; else if ((flags & 0x40) != 0) p += 4; else if ((flags & 0x80) != 0) p += 8;
            if ((flags & 0x20) == 0) break;
        }
        return o.Take(Math.Min(p, o.Length)).ToArray();
    }
}
