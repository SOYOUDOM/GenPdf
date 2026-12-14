using System.Text.RegularExpressions;

namespace PdfCompare;

/// <summary>0 = match (≤ 0.5pt), 1 = review (0.5–2pt), 2 = confirmed difference (&gt; 2pt).</summary>
sealed record Finding(int Severity, string Title, string Text, bool Sub = false);

/// <summary>A difference to mark on a page picture (points from the top-left corner).</summary>
sealed record Mark(float X0, float Top, float X1, float Bottom, int Severity);

/// <summary>An automatic guess at the root cause of differences, with the engine code to look at first.</summary>
sealed record Cause(int Severity, string What, string Where);

sealed class PageResult
{
    public List<Finding> Findings = new();
    public List<Cause> Causes = new();
    public List<Mark> NewMarks = new(), RefMarks = new();
    public int Worst => Findings.Count == 0 ? 0 : Findings.Max(f => f.Severity);
}

static class Compare
{
    static int Sev(float v) => Math.Abs(v) > 2 ? 2 : Math.Abs(v) > 0.5f ? 1 : 0;

    /// <summary>Text for the findings panel: Khmer runs become "[Khmer]" unless the panel font can draw Khmer.</summary>
    public static bool PanelHasKhmer;
    public static string Short(string t, int n = 38)
    {
        if (!PanelHasKhmer) t = Regex.Replace(t, @"[ក-៿᧠-᧿​-‍◌]+", "[Khmer]");
        t = Regex.Replace(t, @"(\[Khmer\]\s*)+", "[Khmer] ").Trim();
        return t.Length <= n ? t : t.Substring(0, n - 1) + "…";
    }

    /// <summary>Longest common subsequence of two key lists (pairs of indexes), like difflib's matching in order.</summary>
    internal static List<(int a, int b)> Lcs(IList<string> a, IList<string> b)
    {
        var L = new int[a.Count + 1, b.Count + 1];
        for (int i = a.Count - 1; i >= 0; i--)
            for (int j = b.Count - 1; j >= 0; j--)
                L[i, j] = a[i] == b[j] ? L[i + 1, j + 1] + 1 : Math.Max(L[i + 1, j], L[i, j + 1]);
        var res = new List<(int, int)>();
        for (int i = 0, j = 0; i < a.Count && j < b.Count;)
        {
            if (a[i] == b[j]) { res.Add((i, j)); i++; j++; }
            else if (L[i + 1, j] >= L[i, j + 1]) i++; else j++;
        }
        return res;
    }

    static Mark M(TextLine l, int s) => new(l.X0, l.Baseline - l.Size * 0.85f, l.X1, l.Baseline + l.Size * 0.25f, s);
    static Mark M(Box b, int s, float pad = 1) => new(b.X0, b.Top - pad, b.X1, b.Bottom + pad, s);

    public static PageResult Page(PageData? a, PageData? b, string newName, string refName)
    {
        var r = new PageResult();
        if (a == null || b == null)
        {
            var other = a ?? b!;
            r.Findings.Add(new(2, "Page missing", $"{(a == null ? newName : refName)} has no page here; the other PDF continues onto it " +
                $"({other.Lines.Count(l => l.Key.Length > 0)} text lines on it). Pagination differs."));
            r.Causes.Add(Diagnose.Pagination);
            return r;
        }
        Text(a, b, r, newName, refName);
        TextStyle(a, b, r, newName, refName);
        Rules(a, b, r, newName, refName);
        Images(a, b, r, newName, refName);
        Diagnose.Page(a, b, r);
        return r;
    }

    /// <summary>How the text is drawn, independent of positions: characters drawn with an outline stroke (synthetic bold,
    /// outlined text) and the share of each font face. A heavier or different face does not move anything, so the position
    /// checks cannot see it.</summary>
    static void TextStyle(PageData a, PageData b, PageResult r, string newName, string refName)
    {
        int sa = a.StrokedChars.Values.Sum(), sb = b.StrokedChars.Values.Sum();
        if (sa != sb)
        {
            string Where(PageData d) => d.StrokedChars.Count == 0 ? "none" :
                string.Join(", ", d.StrokedChars.OrderByDescending(k => k.Value).Select(k => $"{k.Key} {k.Value}"));
            r.Findings.Add(new(Math.Abs(sa - sb) > 2 ? 2 : 1, "Text weight",
                $"Characters drawn with an outline stroke (synthetic bold / outlined text): {newName} {sa} ({Where(a)}), " +
                $"{refName} {sb} ({Where(b)}). Such text looks heavier than the font although nothing moves."));
            r.Causes.Add(Diagnose.Stroke);
        }
        int ta = Math.Max(1, a.CharsPerFont.Values.Sum()), tb = Math.Max(1, b.CharsPerFont.Values.Sum());
        var faces = a.CharsPerFont.Keys.Union(b.CharsPerFont.Keys)
            .Select(f => (f, na: a.CharsPerFont.GetValueOrDefault(f), nb: b.CharsPerFont.GetValueOrDefault(f)))
            // a face missing on one side, or its share of the page's characters changed by more than 2 points and 5 characters
            .Where(x => Math.Abs(x.na - x.nb) > 5 && (x.na == 0 || x.nb == 0 || Math.Abs(100f * x.na / ta - 100f * x.nb / tb) > 2))
            .OrderByDescending(x => Math.Abs(x.na - x.nb)).ToList();
        var notes = faces.Take(4).Select(x => $"{x.f} {x.na} / {x.nb} characters").ToList();
        foreach (var f in a.KhmerFonts.Except(b.KhmerFonts)) notes.Add($"Khmer in {f} only in {newName}");
        foreach (var f in b.KhmerFonts.Except(a.KhmerFonts)) notes.Add($"Khmer in {f} only in {refName}");
        if (notes.Count > 0)
            r.Findings.Add(new(1, "Font faces", "Text drawn in other font faces (" + newName + " / " + refName + "): " +
                string.Join(", ", notes) + ". Text may be drawn in another face or weight."));
    }

    static void Text(PageData a, PageData b, PageResult r, string newName, string refName)
    {
        var la = a.Lines.Where(l => l.Key.Length > 0).ToList();
        var lb = b.Lines.Where(l => l.Key.Length > 0).ToList();
        var pairs = Lcs(la.Select(l => l.Key).ToList(), lb.Select(l => l.Key).ToList());
        var groups = new List<(float dy, float dx, int n, string first, string last, int s, float top)>();
        foreach (var (i, j) in pairs)
        {
            var x = la[i]; var y = lb[j];
            float dy = x.Baseline - y.Baseline, dx = x.X0 - y.X0;
            int s = Math.Max(Sev(dy), Sev(dx));
            if (s == 0) continue;
            r.NewMarks.Add(M(x, s)); r.RefMarks.Add(M(y, s));
            if (groups.Count > 0 && Math.Abs(groups[^1].dy - dy) < 0.6f && Math.Abs(groups[^1].dx - dx) < 0.6f)
            {
                var g = groups[^1];
                groups[^1] = (g.dy, g.dx, g.n + 1, g.first, y.Text, Math.Max(g.s, s), g.top);
            }
            else groups.Add((dy, dx, 1, y.Text, y.Text, s, y.Baseline));
        }
        int off = groups.Sum(g => g.n);
        if (groups.Count == 0)
            r.Findings.Add(new(0, "Text position", $"All {pairs.Count} matched text lines within 0.5 pt of {refName} (baseline and left edge)."));
        else
        {
            r.Findings.Add(new(groups.Max(g => g.s), "Text position", $"{off} of {pairs.Count} matched text lines differ by more than 0.5 pt."));
            foreach (var g in groups.OrderByDescending(g => g.s).ThenBy(g => g.top).Take(4))
            {
                string where = $"\"{Short(g.first)}\"" + (g.n > 1 ? $" … \"{Short(g.last, 24)}\" ({g.n} lines)" : "");
                var parts = new List<string>();
                if (Sev(g.dy) > 0) parts.Add($"{Math.Abs(g.dy):0.00} pt {(g.dy > 0 ? "lower" : "higher")}");
                if (Sev(g.dx) > 0) parts.Add($"{Math.Abs(g.dx):0.00} pt {(g.dx > 0 ? "further right" : "further left")}");
                r.Findings.Add(new(g.s, $"at {g.top:0.0} pt", $"{where}: {newName} is {string.Join(" and ", parts)} than {refName}.", true));
            }
        }
        var onlyB = lb.Where((l, j) => !pairs.Any(p => p.b == j)).ToList();
        var onlyA = la.Where((l, i) => !pairs.Any(p => p.a == i)).ToList();
        if (onlyA.Count + onlyB.Count > 0)
        {
            var txt = new List<string>();
            if (onlyB.Count > 0) txt.Add($"only in {refName} ({onlyB.Count}): " + string.Join("; ", onlyB.Take(3).Select(l => $"\"{Short(l.Text, 28)}\"")));
            if (onlyA.Count > 0) txt.Add($"only in {newName} ({onlyA.Count}): " + string.Join("; ", onlyA.Take(3).Select(l => $"\"{Short(l.Text, 28)}\"")));
            foreach (var l in onlyB) r.RefMarks.Add(M(l, 2));
            foreach (var l in onlyA) r.NewMarks.Add(M(l, 2));
            r.Findings.Add(new(onlyA.Count + onlyB.Count > 2 ? 2 : 1, "Text on this page", "Lines not found on the other page – " + string.Join(" / ", txt) + "."));
        }
    }

    static void Rules(PageData a, PageData b, PageResult r, string newName, string refName)
    {
        if (a.Rules.Count + b.Rules.Count == 0) return;
        var pairs = new List<(Box a, Box b)>(); var ua = new List<Box>(); var ub = new List<Box>();
        int i = 0, j = 0;
        while (i < a.Rules.Count || j < b.Rules.Count)
        {
            if (i < a.Rules.Count && j < b.Rules.Count && Math.Abs(a.Rules[i].Mid - b.Rules[j].Mid) <= 8 && Math.Abs(a.Rules[i].X0 - b.Rules[j].X0) < 40)
            { pairs.Add((a.Rules[i], b.Rules[j])); i++; j++; }
            else if (j >= b.Rules.Count || (i < a.Rules.Count && a.Rules[i].Mid < b.Rules[j].Mid)) ua.Add(a.Rules[i++]);
            else ub.Add(b.Rules[j++]);
        }
        if (pairs.Count > 0)
        {
            var d = pairs.Select(p => p.a.Mid - p.b.Mid).ToList();
            float m = d.OrderByDescending(Math.Abs).First();
            r.Findings.Add(new(Sev(m), "Table rules", $"{pairs.Count} horizontal rules matched. First {pairs[0].b.Mid:0.00} vs {pairs[0].a.Mid:0.00} pt ({d[0]:+0.00;-0.00}), " +
                $"last {pairs[^1].b.Mid:0.00} vs {pairs[^1].a.Mid:0.00} ({d[^1]:+0.00;-0.00}); largest shift {m:+0.00;-0.00} pt."));
            for (int k = 0; k < pairs.Count; k++)
                if (Sev(d[k]) > 0) { r.NewMarks.Add(M(pairs[k].a, Sev(d[k]))); r.RefMarks.Add(M(pairs[k].b, Sev(d[k]))); }
        }
        if (ua.Count + ub.Count > 0)
        {
            var txt = new List<string>();
            if (ub.Count > 0) txt.Add($"{ub.Count} only in {refName} (at {string.Join(", ", ub.Take(4).Select(x => x.Mid.ToString("0.0")))} pt)");
            if (ua.Count > 0) txt.Add($"{ua.Count} only in {newName} (at {string.Join(", ", ua.Take(4).Select(x => x.Mid.ToString("0.0")))} pt)");
            r.Findings.Add(new(2, "Rules without a partner", string.Join("; ", txt) + "."));
            foreach (var x in ua) r.NewMarks.Add(M(x, 2));
            foreach (var x in ub) r.RefMarks.Add(M(x, 2));
        }
    }

    static void Images(PageData a, PageData b, PageResult r, string newName, string refName)
    {
        if (a.Images.Count + b.Images.Count == 0) return;
        if (a.Images.Count != b.Images.Count)
        {
            r.Findings.Add(new(2, "Images", $"{b.Images.Count} images in {refName}, {a.Images.Count} in {newName}."));
            foreach (var x in a.Images) r.NewMarks.Add(M(x, 2, 0));
            foreach (var x in b.Images) r.RefMarks.Add(M(x, 2, 0));
            return;
        }
        int worst = 0; var msg = new List<string>();
        foreach (var (x, y) in a.Images.Zip(b.Images, (x, y) => (x, y)))
        {
            int s = new[] { Sev(x.X0 - y.X0), Sev(x.Top - y.Top), Sev(x.X1 - x.X0 - (y.X1 - y.X0)), Sev(x.Bottom - x.Top - (y.Bottom - y.Top)) }.Max();
            worst = Math.Max(worst, s);
            if (s == 0) continue;
            msg.Add($"{y.X1 - y.X0:0}×{y.Bottom - y.Top:0} pt image at ({y.X0:0.0}, {y.Top:0.0}): {newName} at ({x.X0:0.0}, {x.Top:0.0}), {x.X1 - x.X0:0}×{x.Bottom - x.Top:0} pt");
            r.NewMarks.Add(M(x, s, 0)); r.RefMarks.Add(M(y, s, 0));
        }
        r.Findings.Add(new(worst, "Images", msg.Count == 0 ? $"{a.Images.Count} images, same position and size (within 0.5 pt)." : string.Join("; ", msg.Take(3)) + "."));
    }
}
