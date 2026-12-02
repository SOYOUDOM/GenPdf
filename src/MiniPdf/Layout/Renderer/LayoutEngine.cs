using System.Globalization;
using MiniPdf.Kernel.Colors;
using MiniPdf.Kernel.Font;
using MiniPdf.Kernel.Geom;
using MiniPdf.Kernel.Pdf.Canvas;
using MiniPdf.Kernel.Pdf.Navigation;
using MiniPdf.Layout.Borders;
using MiniPdf.Layout.Element;
using MiniPdf.Layout.Properties;

namespace MiniPdf.Layout.Renderer;

/// <summary>Property resolution: own → style → parent (for inherited properties) → element default.</summary>
internal sealed class Ctx
{
    public readonly IPropertyContainer El;
    public readonly Ctx? Parent;
    public Ctx(IPropertyContainer el, Ctx? parent) { El = el; Parent = parent; }
    public Ctx Child(IPropertyContainer el) => new(el, this);

    public object? Get(Property p)
    {
        var v = El.GetOwnProperty(p);
        if (v != null) return v;
        if (PropertyInfo.IsInherited(p) && Parent != null)
        {
            v = Parent.Get(p);
            if (v != null) return v;
        }
        return (El as IHasDefaults)?.GetDefaultProperty(p);
    }

    public T Get<T>(Property p, T def) => Get(p) is T t ? t : def;
    public float F(Property p, float def = 0) => Get(p) switch { float f => f, double d => (float)d, int i => i, _ => def };
    public bool B(Property p) => Get(p) is true;
    /// <summary>Non-inherited lookup (own + defaults only).</summary>
    public object? Own(Property p) => El.GetOwnProperty(p) ?? (El as IHasDefaults)?.GetDefaultProperty(p);
    public float OwnF(Property p, float def = 0) => Own(p) switch { float f => f, double d => (float)d, int i => i, _ => def };
}

internal static class LayoutEngine
{
    // ================================================================ dispatch

    public static List<LItem> LayoutBlock(IElement el, Ctx parent, float x, float width)
    {
        var c = parent.Child(el);
        return el switch
        {
            Paragraph p => LayoutParagraph(p, c, x, width),
            Table t => LayoutTable(t, c, x, width),
            List l => LayoutList(l, c, x, width),
            Div d => Frame(c, x, width, (ix, iw) => LayoutChildren(d.Children, c, ix, iw)),
            Image i => LayoutImage(i, c, x, width),
            LineSeparator ls => LayoutLineSeparator(ls, c, x, width),
            AreaBreak ab => new List<LItem> { new LPageBreak { Size = ab.PageSize, ToLast = ab.Type == AreaBreakType.LAST_PAGE } },
            Cell cell => Frame(c, x, width, (ix, iw) => LayoutChildren(cell.Children, c, ix, iw)),
            _ => new List<LItem>()
        };
    }

    private static List<LItem> LayoutChildren(IEnumerable<IElement> children, Ctx c, float x, float w)
    {
        var all = new List<LItem>();
        foreach (var ch in children) all.AddRange(LayoutBlock(ch, c, x, w));
        return all;
    }

    // ================================================================ generic block frame

    /// <summary>Wraps content with margins, borders, padding, background, width/height and alignment.</summary>
    internal static List<LItem> Frame(Ctx c, float x, float avail, Func<float, float, List<LItem>> content, bool useOwnWidth = true, float? forcedWidth = null)
    {
        float mt = c.OwnF(Property.MARGIN_TOP), mb = c.OwnF(Property.MARGIN_BOTTOM), ml = c.OwnF(Property.MARGIN_LEFT), mr = c.OwnF(Property.MARGIN_RIGHT);
        float pt = c.OwnF(Property.PADDING_TOP), pb = c.OwnF(Property.PADDING_BOTTOM), pl = c.OwnF(Property.PADDING_LEFT), pr = c.OwnF(Property.PADDING_RIGHT);
        var bt = c.Own(Property.BORDER_TOP) as Border; var bb = c.Own(Property.BORDER_BOTTOM) as Border;
        var bl = c.Own(Property.BORDER_LEFT) as Border; var br = c.Own(Property.BORDER_RIGHT) as Border;
        float wt = bt?.GetWidth() ?? 0, wb = bb?.GetWidth() ?? 0, wl = bl?.GetWidth() ?? 0, wr = br?.GetWidth() ?? 0;

        float boxAvail = Math.Max(1, avail - ml - mr);
        float boxW = boxAvail;
        if (forcedWidth.HasValue) boxW = forcedWidth.Value;
        else if (useOwnWidth && c.Own(Property.WIDTH) is UnitValue uw) boxW = Math.Min(uw.Resolve(boxAvail), uw.IsPercentValue() ? boxAvail : float.MaxValue);
        float boxX = x + ml;
        if (boxW < boxAvail - 0.01f)
        {
            var ha = c.Own(Property.HORIZONTAL_ALIGNMENT) is HorizontalAlignment h ? h : HorizontalAlignment.LEFT;
            if (ha == HorizontalAlignment.CENTER) boxX += (boxAvail - boxW) / 2;
            else if (ha == HorizontalAlignment.RIGHT) boxX += boxAvail - boxW;
        }
        float innerX = boxX + wl + pl, innerW = Math.Max(1, boxW - wl - pl - pr - wr);
        var inner = content(innerX, innerW);

        float contentH = Height(inner);
        float frameH = wt + pt + contentH + pb + wb;
        float minH = Math.Max(c.OwnF(Property.MIN_HEIGHT), c.OwnF(Property.HEIGHT));
        float filler = minH > frameH ? minH - frameH : 0;

        var deco = new Deco { X = boxX, Width = boxW, Bg = c.Own(Property.BACKGROUND) as Background, Top = bt, Bottom = bb, Left = bl, Right = br,
            Radius = (c.Own(Property.BORDER_RADIUS) as BorderRadius)?.Radius ?? 0 };
        var start = new LBlockStart { Deco = deco.IsEmpty ? null : deco, KeepTogether = c.Own(Property.KEEP_TOGETHER) is true,
            Destination = c.Own(Property.DESTINATION) as string, X = boxX };
        var items = new List<LItem>();
        if (mt > 0) items.Add(LRow.Space(mt, true));
        items.Add(start);
        if (wt + pt > 0) items.Add(LRow.Space(wt + pt));
        items.AddRange(inner);
        if (filler > 0) items.Add(LRow.Space(filler));
        if (wb + pb > 0) items.Add(LRow.Space(wb + pb));
        items.Add(new LBlockEnd { Start = start });
        if (mb > 0) items.Add(LRow.Space(mb, true));
        ComputeTotals(items);
        return items;
    }

    internal static float Height(IEnumerable<LItem> items) => items.OfType<LRow>().Sum(r => r.Height);

    /// <summary>Fills LBlockStart.Total for every block in the list.</summary>
    internal static void ComputeTotals(List<LItem> items)
    {
        var stack = new Stack<(LBlockStart s, float acc)>();
        float running = 0;
        foreach (var it in items)
        {
            if (it is LBlockStart s) stack.Push((s, running));
            else if (it is LRow r) running += r.Height;
            else if (it is LBlockEnd e && stack.Count > 0)
            {
                var (st, acc) = stack.Pop();
                st.Total = running - acc;
            }
        }
    }

    // ================================================================ paragraphs / text

    internal sealed class Run
    {
        public string Text = "";
        public PdfFont Font = null!;
        public float Size, CharSpacing, WordSpacing, Rise, HScale = 100, Opacity = 1;
        public Color Color = ColorConstants.BLACK;
        public bool BoldSim, ItalicSim;
        public List<Underline>? Underlines;
        public Background? Bg;
        public PdfAction? Action;
        public string? Destination;
        public int? RenderMode;
        public Color? StrokeColor;
        public float? StrokeWidth;
        public Image? Img;
        public float ImgW, ImgH;
        public float ImgMT, ImgMR, ImgMB, ImgML;    // margins of an inline image (negative ones too): its margin box sits on the line
        public VerticalAlignment? ImgVAlign;        // CSS vertical-align top / middle / bottom of an inline image (null = baseline)
        public bool IsTab;
        /// <summary>The font the style asked for when <see cref="Font"/> is a fallback (both count for line-height: normal).</summary>
        public PdfFont? Primary;
        public Run Clone() => (Run)MemberwiseClone();

        public float Measure(string s)
        {
            if (Img != null) return ImgML + ImgW + ImgMR;
            float w = Font.GetWidth(s, Size);
            int n = s.Length;
            if (CharSpacing != 0) w += CharSpacing * n;
            if (WordSpacing != 0) w += WordSpacing * s.Count(ch => ch == ' ');
            return w * HScale / 100f;
        }
        public float Ascent => Img != null ? ImgMT + ImgH + ImgMB : Font.GetAscent(Size) + Rise;
        public float Descent => Img != null ? 0 : Font.GetDescent(Size) + Rise;
    }

    private static readonly Dictionary<string, PdfFont> StdVariants = new();

    internal static PdfFont ResolveFont(Ctx c, out bool boldSim, out bool italicSim)
    {
        var font = c.Get(Property.FONT) as PdfFont ?? DefaultFont;
        boldSim = c.B(Property.BOLD_SIMULATION);
        italicSim = c.B(Property.ITALIC_SIMULATION);
        if ((boldSim || italicSim) && font is PdfType1Font t1)
        {
            string n = t1.GetFontName();
            string family = n.StartsWith("Times") ? "Times" : n.StartsWith("Courier") ? "Courier" : n.StartsWith("Helvetica") ? "Helvetica" : "";
            if (family.Length > 0)
            {
                bool bold = boldSim || t1.IsBold(), italic = italicSim || t1.IsItalic();
                string name = family switch
                {
                    "Times" => bold && italic ? "Times-BoldItalic" : bold ? "Times-Bold" : italic ? "Times-Italic" : "Times-Roman",
                    _ => family + (bold && italic ? "-BoldOblique" : bold ? "-Bold" : italic ? "-Oblique" : "")
                };
                lock (StdVariants)
                {
                    if (!StdVariants.TryGetValue(name, out var f)) StdVariants[name] = f = PdfFontFactory.CreateFont(name);
                    font = f;
                }
                boldSim = italicSim = false;
            }
        }
        return font;
    }

    internal static PdfFont DefaultFont
    {
        get
        {
            lock (StdVariants)
            {
                if (!StdVariants.TryGetValue(StandardFonts.HELVETICA, out var f)) StdVariants[StandardFonts.HELVETICA] = f = PdfFontFactory.CreateFont(StandardFonts.HELVETICA);
                return f;
            }
        }
    }

    internal static Run MakeRun(Ctx c, string text)
    {
        var r = new Run { Text = text };
        r.Font = ResolveFont(c, out r.BoldSim, out r.ItalicSim);
        r.Size = c.F(Property.FONT_SIZE, 12);
        r.Color = c.Get(Property.FONT_COLOR) as Color ?? ColorConstants.BLACK;
        r.Opacity = c.F(Property.FONT_OPACITY, 1) * c.OwnF(Property.OPACITY, 1);
        r.CharSpacing = c.F(Property.CHARACTER_SPACING);
        r.WordSpacing = c.F(Property.WORD_SPACING);
        r.HScale = c.F(Property.HORIZONTAL_SCALING, 1) * 100;
        r.Rise = c.OwnF(Property.TEXT_RISE);
        r.Underlines = c.Get(Property.UNDERLINE) as List<Underline>;
        r.Bg = c.El.GetOwnProperty(Property.TEXT_BACKGROUND) as Background;
        r.Action = c.Own(Property.ACTION) as PdfAction;
        r.Destination = c.El is Text ? c.Own(Property.DESTINATION) as string : null;
        r.RenderMode = c.Get(Property.TEXT_RENDERING_MODE) as int?;
        r.StrokeColor = c.Get(Property.STROKE_COLOR) as Color;
        r.StrokeWidth = c.Get(Property.STROKE_WIDTH) as float?;
        return r;
    }

    /// <summary>Uses the FONT_FALLBACK fonts for characters the primary font cannot display.</summary>
    private static IEnumerable<Run> SplitByFontCoverage(Run run, Ctx c)
    {
        if (c.Get(Property.FONT_FALLBACK) is not PdfFont[] fallbacks || fallbacks.Length == 0 || run.Text.Length == 0)
        {
            yield return run;
            yield break;
        }
        PdfFont Pick(int cp)
        {
            if (cp < 0x20 || cp == 0x200B || cp == 0x200C || cp == 0x200D || run.Font.ContainsGlyph(cp)) return run.Font;
            foreach (var f in fallbacks) if (f.ContainsGlyph(cp)) return f;
            return run.Font;
        }
        var text = run.Text;
        var sb = new System.Text.StringBuilder();
        PdfFont? current = null;
        for (int i = 0; i < text.Length; i++)
        {
            int cp = char.IsHighSurrogate(text[i]) && i + 1 < text.Length ? char.ConvertToUtf32(text[i], text[i + 1]) : text[i];
            int len = cp > 0xFFFF ? 2 : 1;
            // combining marks and Khmer signs stay with their base character's font
            bool attach = current != null && (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(cp) is System.Globalization.UnicodeCategory.NonSpacingMark
                or System.Globalization.UnicodeCategory.SpacingCombiningMark or System.Globalization.UnicodeCategory.EnclosingMark || cp == 0x17D2 || (cp == ' ' && sb.Length > 0));
            var f = attach ? current! : Pick(cp);
            if (current != null && f != current && sb.Length > 0)
            {
                yield return CloneRun(run, sb.ToString(), current);
                sb.Clear();
            }
            current = f;
            sb.Append(text, i, len);
            i += len - 1;
        }
        if (sb.Length > 0) yield return CloneRun(run, sb.ToString(), current!);
    }

    private static Run CloneRun(Run r, string text, PdfFont font)
    {
        var n = r.Clone();
        n.Text = text;
        if (font != r.Font) n.Primary = r.Primary ?? r.Font;
        n.Font = font;
        return n;
    }

    internal static List<Run> BuildRuns(Paragraph p, Ctx pc, float avail)
    {
        var runs = new List<Run>();
        foreach (var child in p.Children)
        {
            var cc = pc.Child(child);
            switch (child)
            {
                case Text t:
                    runs.AddRange(SplitByFontCoverage(MakeRun(cc, t.GetText().Replace("\r\n", "\n").Replace('\r', '\n')), cc));
                    break;
                case Tab:
                {
                    var r = MakeRun(cc, " ");
                    r.IsTab = true;
                    runs.Add(r);
                    break;
                }
                case Image img:
                {
                    var r = MakeRun(cc, "￼");
                    var (w, h) = ImageSize(img, avail, float.MaxValue);
                    r.Img = img; r.ImgW = w; r.ImgH = h;
                    r.ImgMT = cc.OwnF(Property.MARGIN_TOP); r.ImgMR = cc.OwnF(Property.MARGIN_RIGHT);
                    r.ImgMB = cc.OwnF(Property.MARGIN_BOTTOM); r.ImgML = cc.OwnF(Property.MARGIN_LEFT);
                    r.ImgVAlign = cc.Own(Property.VERTICAL_ALIGNMENT) as VerticalAlignment?;
                    runs.Add(r);
                    break;
                }
            }
        }
        return runs;
    }

    internal sealed class Atom
    {
        public Run R = null!;
        public string Text = "";
        public float Width;
        public bool Space, Newline;
        public float YOff;     // images: bottom of the margin box relative to the baseline (vertical-align)
    }

    internal sealed class Line
    {
        public readonly List<Atom> Atoms = new();
        public float Width, Ascent, Descent, Height, Baseline;
        public bool HardBreak, IsLast;
        public float Indent;
    }

    private static bool IsCjk(char ch) => (ch >= 0x2E80 && ch <= 0x9FFF) || (ch >= 0xAC00 && ch <= 0xD7AF) || (ch >= 0xF900 && ch <= 0xFAFF) || (ch >= 0xFF00 && ch <= 0xFFEF);

    internal static List<Atom> Tokenize(List<Run> runs)
    {
        var atoms = new List<Atom>();
        foreach (var r in runs)
        {
            if (r.Img != null || r.IsTab) { atoms.Add(new Atom { R = r, Text = r.Text, Width = r.IsTab ? 0 : r.Measure(r.Text) }); continue; }
            var word = new System.Text.StringBuilder();
            void Flush()
            {
                if (word.Length == 0) return;
                var s = word.ToString();
                atoms.Add(new Atom { R = r, Text = s, Width = r.Measure(s) });
                word.Clear();
            }
            var khmerBreaks = TextBreaking.KhmerLineBreaking == KhmerLineBreakMode.SyllableBoundaries
                ? Kernel.Font.Shaping.KhmerShaper.SyllableBreakOpportunities(r.Text) : null;
            for (int ci = 0; ci < r.Text.Length; ci++)
            {
                char ch0 = r.Text[ci];
                char ch = ch0 == '\t' ? ' ' : ch0;
                if (khmerBreaks != null && khmerBreaks[ci]) Flush();
                if (ch == '\u200B') { Flush(); atoms.Add(new Atom { R = r, Text = "\u200B", Width = 0, Space = true }); }
                else if (ch == '\n') { Flush(); atoms.Add(new Atom { R = r, Newline = true }); }
                else if (ch == ' ') { Flush(); atoms.Add(new Atom { R = r, Text = " ", Width = r.Measure(" "), Space = true }); }
                else if (IsCjk(ch)) { Flush(); word.Append(ch); Flush(); }
                else if (ch == '-' || ch == '–' || ch == '/' || ch == '­') { word.Append(ch); Flush(); }
                else if (ch is ',' or ';' or ')' or ']' or '}' && ci + 1 < r.Text.Length && r.Text[ci + 1] is '(' or '[' or '{') { word.Append(ch); Flush(); }
                else word.Append(ch);
            }
            Flush();
        }
        return atoms;
    }

    /// <summary>Rounds a length (in points) to whole CSS pixels, as browsers do with font metrics.</summary>
    private static float RoundPx(float pt) => MathF.Floor(pt / 0.75f + 0.5f) * 0.75f;
    private static float FloorPx(float pt) => MathF.Floor(pt / 0.75f + 0.001f) * 0.75f;
    /// <summary>A length in points truncated to Blink's LayoutUnit precision (1/64 CSS px).</summary>
    private static float LayoutUnit(float pt) => MathF.Floor(pt / 0.75f * 64 + 0.001f) / 64 * 0.75f;

    internal static List<Line> BreakLines(List<Atom> atoms, float width, float firstIndent, float tabWidth, Leading leading, float defaultSize, Run? defaultRun)
    {
        var lines = new List<Line>();
        var line = new Line { Indent = firstIndent };
        float avail = width - firstIndent;

        void Finish(bool hard)
        {
            while (line.Atoms.Count > 0 && line.Atoms[^1].Space) { line.Width -= line.Atoms[^1].Width; line.Atoms.RemoveAt(line.Atoms.Count - 1); }
            line.HardBreak = hard;
            lines.Add(line);
            line = new Line();
            avail = width;
        }

        foreach (var a0 in atoms)
        {
            var a = a0;
            if (a.Newline)
            {
                if (line.Atoms.Count == 0) line.Atoms.Add(new Atom { R = a.R, Text = "", Width = 0 });
                Finish(true);
                continue;
            }
            if (a.R.IsTab)
            {
                float pos = line.Width;
                float next = (float)(Math.Floor(pos / tabWidth) + 1) * tabWidth;
                a = new Atom { R = a.R, Text = "", Width = next - pos, Space = true };
                if (next > avail) { Finish(false); continue; }
            }
            if (a.Space && line.Atoms.Count == 0 && lines.Count > 0 && !lines[^1].HardBreak) continue; // no leading spaces after a soft wrap
            if (line.Width + a.Width <= avail + 0.001f || a.Space)
            {
                line.Atoms.Add(a); line.Width += a.Width;
                continue;
            }
            if (line.Atoms.Any(x => !x.Space)) Finish(false);
            if (a.Width <= avail + 0.001f) { line.Atoms.Add(a); line.Width += a.Width; continue; }
            // word longer than a whole line: split by characters
            if (a.R.Img != null) { line.Atoms.Add(a); line.Width += a.Width; Finish(false); continue; }
            var sb = new System.Text.StringBuilder();
            var elements = System.Globalization.StringInfo.GetTextElementEnumerator(a.Text);
            while (elements.MoveNext())
            {
                var te = (string)elements.Current;
                float w = a.R.Measure(sb + te);
                if (w > avail - line.Width && sb.Length > 0)
                {
                    var s = sb.ToString();
                    var part = new Atom { R = a.R, Text = s, Width = a.R.Measure(s) };
                    line.Atoms.Add(part); line.Width += part.Width;
                    Finish(false);
                    sb.Clear();
                }
                sb.Append(te);
            }
            if (sb.Length > 0) { var s = sb.ToString(); var part = new Atom { R = a.R, Text = s, Width = a.R.Measure(s) }; line.Atoms.Add(part); line.Width += part.Width; }
        }
        if (line.Atoms.Count > 0 || lines.Count == 0) Finish(false);
        if (lines.Count > 0) lines[^1].IsLast = true;

        foreach (var l in lines)
        {
            float asc = 0, desc = 0, maxSize = 0;
            var used = l.Atoms.Count > 0 ? l.Atoms.Select(x => x.R).Distinct() : (defaultRun != null ? new[] { defaultRun } : Array.Empty<Run>());
            foreach (var r in used)
            {
                asc = Math.Max(asc, r.Ascent);
                desc = Math.Min(desc, r.Descent);
                maxSize = Math.Max(maxSize, r.Img != null ? 0 : r.Size);
            }
            if (maxSize == 0) maxSize = defaultSize;
            if (leading.Type == Leading.NORMAL || leading.Css)
            {
                // CSS line box (Blink): the strut and every inline box are line-height tall, with the font's rounded
                // ascent A and descent D inside and the half-leading above them floored to whole px; line-height: normal
                // is A + D + line gap of each font used on the line (fallback fonts included), else only the box's
                // primary font counts. The line box spans the highest and the lowest of these boxes.
                float up = 0, down = 0;
                void Add(float u, float d) { up = Math.Max(up, u); down = Math.Max(down, d); }
                void AddFont(PdfFont f, float size, float rise)
                {
                    var (a, d, g) = f.GetLineMetrics();
                    float A = RoundPx(a * size), D = RoundPx(d * size);
                    // a factor applies to the font size as a LayoutUnit (1/64 px, truncated) and truncates again (Blink)
                    float lh = leading.Type switch { Leading.NORMAL => A + D + RoundPx(g * size), Leading.FIXED => leading.Value, _ => LayoutUnit(leading.Value * LayoutUnit(size)) };
                    float above = A + FloorPx((lh - A - D) / 2);
                    Add(above + rise, lh - above - rise);
                }
                if (defaultRun != null && defaultRun.Img == null) AddFont(defaultRun.Font, defaultRun.Size, 0);
                float xMid = defaultRun != null && defaultRun.Img == null ? defaultRun.Font.GetXHeightRatio() * defaultRun.Size / 2 : 0;
                foreach (var r in used)
                {
                    if (r.Img != null)
                    {
                        float ih = r.Ascent;
                        if (r.ImgVAlign == VerticalAlignment.MIDDLE) Add(ih / 2 + xMid, ih / 2 - xMid);
                        else if (r.ImgVAlign == null) Add(ih + r.Rise, -r.Rise);
                        continue;
                    }
                    if (leading.Type != Leading.NORMAL) { AddFont(r.Primary ?? r.Font, r.Size, r.Rise); continue; }
                    AddFont(r.Font, r.Size, r.Rise);
                    if (r.Primary != null) AddFont(r.Primary, r.Size, r.Rise);
                }
                // boxes aligned to the line box (vertical-align top / bottom) only grow it when taller than the rest
                foreach (var r in used)
                    if (r.Img != null && r.ImgVAlign is VerticalAlignment.TOP or VerticalAlignment.BOTTOM && r.Ascent > up + down)
                    {
                        if (r.ImgVAlign == VerticalAlignment.TOP) down = r.Ascent - up; else up = r.Ascent - down;
                    }
                foreach (var a in l.Atoms)
                    if (a.R.Img is not null)
                        a.YOff = a.R.ImgVAlign switch
                        {
                            VerticalAlignment.TOP => up - a.R.Ascent,
                            VerticalAlignment.BOTTOM => -down,
                            VerticalAlignment.MIDDLE => xMid - a.R.Ascent / 2,
                            _ => a.R.Rise
                        };
                l.Ascent = asc; l.Descent = desc; l.Height = up + down; l.Baseline = up;
                continue;
            }
            bool hasImage = l.Atoms.Any(x => x.R.Img != null);
            float h = leading.Type == Leading.FIXED ? leading.Value : leading.Value * maxSize;
            if (hasImage) h = Math.Max(h, asc - desc + maxSize * (leading.Value - 1));
            l.Ascent = asc; l.Descent = desc; l.Height = h;
            l.Baseline = (h - (asc - desc)) / 2 + asc;
        }
        return lines;
    }

    private static List<LItem> LayoutParagraph(Paragraph p, Ctx c, float x, float width)
    {
        return Frame(c, x, width, (ix, iw) =>
        {
            var runs = BuildRuns(p, c, iw);
            var defaultRun = MakeRun(c, "");
            var lead = c.Get(Property.LEADING) as Leading ?? new Leading(Leading.MULTIPLIED, 1.35f);
            var lines = BreakLines(Tokenize(runs), iw, c.OwnF(Property.FIRST_LINE_INDENT), p.TabWidth, lead, defaultRun.Size, defaultRun);
            var align = c.Get(Property.TEXT_ALIGNMENT) is TextAlignment ta ? ta : TextAlignment.LEFT;
            var rows = new List<LItem>();
            int orphans = (c.Get(Property.ORPHANS_CONTROL) as ParagraphOrphansControl)?.GetMinOrphans() ?? 1;
            var widowsControl = c.Get(Property.WIDOWS_CONTROL) as ParagraphWidowsControl;
            int widows = widowsControl?.GetMinWidows() ?? 1;
            var group = lines.Count > 1 && (orphans > 1 || widows > 1)
                ? new LineGroup { Orphans = orphans, Widows = widows, MaxMove = widowsControl?.GetMaxLinesToMove() ?? int.MaxValue } : null;
            foreach (var line in lines)
            {
                var l = line;
                var row = new LRow { Height = l.Height, Baseline = l.Baseline, Draw = (ctx, top) => DrawLine(ctx, l, ix, iw, top - l.Baseline, align) };
                if (group != null) { row.Group = group; row.LineIndex = group.Lines.Count; group.Lines.Add(row); }
                rows.Add(row);
            }
            return rows;
        });
    }

    private sealed class Segment
    {
        public Run R = null!;
        public string Text = "";
        public float X, Width, YOff;
    }

    internal static void DrawLine(DrawContext ctx, Line line, float x, float width, float baseline, TextAlignment align)
    {
        float rawBaseline = baseline;
        baseline = ctx.SnapY(baseline);
        float free = width - line.Indent - line.Width;
        float startX = x + line.Indent;
        float extraPerSpace = 0;
        bool justify = (align == TextAlignment.JUSTIFIED && !line.IsLast && !line.HardBreak) || align == TextAlignment.JUSTIFIED_ALL;
        if (align == TextAlignment.CENTER) startX += free / 2;
        else if (align == TextAlignment.RIGHT) startX += free;
        else if (justify && free > 0)
        {
            int spaces = line.Atoms.Count(a => a.Space);
            if (spaces > 0) extraPerSpace = free / spaces;
        }

        // Merge atoms into segments drawn with a single Tj.
        var segs = new List<Segment>();
        float cx = startX;
        Segment? cur = null;
        foreach (var a in line.Atoms)
        {
            float w = a.Width + (a.Space ? extraPerSpace : 0);
            bool breakSeg = cur == null || cur.R != a.R || a.R.Img != null || a.R.IsTab || ((extraPerSpace != 0 || a.R.WordSpacing != 0) && (a.Space || cur.Text.EndsWith(' ')));
            if (a.Space && (extraPerSpace != 0 || a.R.IsTab))
            {
                // spaces are only advanced, but keep underline / background continuous
                if (a.R.Underlines != null || a.R.Bg != null || a.R.Action != null) segs.Add(new Segment { R = a.R, Text = "", X = cx, Width = w });
                cx += w; cur = null; continue;
            }
            if (breakSeg) { cur = new Segment { R = a.R, Text = a.Text, X = cx, Width = w, YOff = a.YOff }; segs.Add(cur); }
            else { cur!.Text += a.Text; cur.Width += w; }
            cx += w;
        }

        var c = ctx.Canvas;
        foreach (var s in segs)
        {
            var r = s.R;
            float asc = r.Img != null ? r.Ascent : r.Font.GetAscent(r.Size), desc = r.Img != null ? 0 : r.Font.GetDescent(r.Size);
            if (r.Bg != null)
            {
                c.SaveState();
                if (r.Bg.Opacity < 1) c.SetExtGState(new PdfExtGState().SetFillOpacity(r.Bg.Opacity));
                c.SetFillColor(r.Bg.Color).Rectangle(s.X - r.Bg.ExtraLeft, baseline + r.Rise + desc - r.Bg.ExtraBottom,
                    s.Width + r.Bg.ExtraLeft + r.Bg.ExtraRight, asc - desc + r.Bg.ExtraTop + r.Bg.ExtraBottom).Fill().RestoreState();
            }
            if (r.Img != null)
            {
                // images are boxes: their top edge is snapped on its own, not moved with the text baseline
                float imgTop = ctx.SnapY(rawBaseline + s.YOff + r.ImgMB + r.ImgH);
                c.AddXObjectFittedIntoRectangle(r.Img.XObject, new Rectangle(s.X + r.ImgML, imgTop - r.ImgH, r.ImgW, r.ImgH));
            }
            else if (s.Text.Length > 0)
            {
                c.SaveState();
                if (r.Opacity < 1) c.SetExtGState(new PdfExtGState().SetFillOpacity(r.Opacity).SetStrokeOpacity(r.Opacity));
                c.SetFillColor(r.Color);
                c.BeginText().SetFontAndSize(r.Font, r.Size);
                if (r.CharSpacing != 0) c.SetCharacterSpacing(r.CharSpacing);
                if (r.WordSpacing != 0 && r.Font is PdfType1Font) c.SetWordSpacing(r.WordSpacing);
                if (Math.Abs(r.HScale - 100) > 0.01) c.SetHorizontalScaling(r.HScale);
                if (r.Rise != 0) c.SetTextRise(r.Rise);
                if (r.BoldSim)
                {
                    c.SetTextRenderingMode(TextRenderingMode.FILL_STROKE).SetStrokeColor(r.StrokeColor ?? r.Color).SetLineWidth(r.StrokeWidth ?? r.Size / 30f);
                }
                else if (r.RenderMode.HasValue)
                {
                    c.SetTextRenderingMode(r.RenderMode.Value);
                    if (r.StrokeColor != null) c.SetStrokeColor(r.StrokeColor);
                    if (r.StrokeWidth.HasValue) c.SetLineWidth(r.StrokeWidth.Value);
                }
                if (r.ItalicSim) c.SetTextMatrix(1, 0, 0.21, 1, s.X, baseline); else c.SetTextMatrix(s.X, baseline);
                c.ShowText(s.Text);
                c.EndText().RestoreState();
            }
            if (r.Underlines != null)
                foreach (var u in r.Underlines)
                {
                    float th = u.Thickness + u.ThicknessMul * r.Size;
                    float uy = baseline + r.Rise + u.YPosition + u.YPositionMul * r.Size;
                    c.SaveState().SetStrokeColor(u.Color ?? r.Color).SetLineWidth(th).MoveTo(s.X, uy).LineTo(s.X + s.Width, uy).Stroke().RestoreState();
                }
            if (r.Action != null) ctx.AddLink(new Rectangle(s.X, baseline + desc, s.Width, asc - desc), r.Action);
            if (r.Destination != null) ctx.AddDestination(r.Destination, s.X, baseline + asc);
        }
    }

    /// <summary>Width of the paragraph's text without wrapping (longest hard line).</summary>
    internal static float UnwrappedWidth(Paragraph p, Ctx c)
    {
        var runs = BuildRuns(p, c, 100000);
        float best = 0, cur = 0;
        foreach (var a in Tokenize(runs))
        {
            if (a.Newline) { best = Math.Max(best, cur); cur = 0; continue; }
            cur += a.R.IsTab ? p.TabWidth : a.Width;
        }
        return Math.Max(best, cur);
    }

    /// <summary>Widest unbreakable word (minimum content width).</summary>
    internal static float MinWordWidth(Paragraph p, Ctx c)
    {
        var runs = BuildRuns(p, c, 100000);
        return Tokenize(runs).Where(a => !a.Space && !a.Newline).Select(a => a.Width).DefaultIfEmpty(0).Max();
    }

    // ================================================================ images & separators

    internal static (float w, float h) ImageSize(Image img, float availW, float availH)
    {
        float w = img.ScaledW ?? img.NaturalWidth, h = img.ScaledH ?? img.NaturalHeight;
        if (img.GetOwnProperty(Property.WIDTH) is UnitValue uw)
        {
            float nw = uw.Resolve(availW);
            if (img.GetOwnProperty(Property.HEIGHT) is not float) h = h * nw / w;
            w = nw;
        }
        if (img.GetOwnProperty(Property.HEIGHT) is float fh)
        {
            if (img.GetOwnProperty(Property.WIDTH) is not UnitValue) w = w * fh / h;
            h = fh;
        }
        if (img.AutoScaleW || img.AutoScaleH)
        {
            float f = img.AutoScaleW ? availW / w : float.MaxValue;
            if (img.AutoScaleH && availH < float.MaxValue / 2) f = Math.Min(f, availH / h);
            if (img.AutoScaleW && !img.AutoScaleH) f = availW / w;
            w *= f; h *= f;
        }
        else if (w > availW)
        {
            // MiniPdf shrinks images that would overflow the available width.
            h *= availW / w; w = availW;
        }
        return (w, h);
    }

    private static List<LItem> LayoutImage(Image img, Ctx c, float x, float width)
    {
        return Frame(c, x, width, (ix, iw) =>
        {
            var (w, h) = ImageSize(img, iw, 700);
            double angle = img.GetOwnProperty(Property.ROTATION_ANGLE) is double a ? a : 0;
            float bw = w, bh = h;
            if (angle != 0)
            {
                bw = (float)(Math.Abs(w * Math.Cos(angle)) + Math.Abs(h * Math.Sin(angle)));
                bh = (float)(Math.Abs(w * Math.Sin(angle)) + Math.Abs(h * Math.Cos(angle)));
            }
            float ox = 0;
            var ha = img.GetOwnProperty(Property.HORIZONTAL_ALIGNMENT) is HorizontalAlignment hal ? hal : HorizontalAlignment.LEFT;
            if (ha == HorizontalAlignment.CENTER) ox = (iw - bw) / 2; else if (ha == HorizontalAlignment.RIGHT) ox = iw - bw;
            var action = img.GetOwnProperty(Property.ACTION) as PdfAction;
            float opacity = c.OwnF(Property.OPACITY, 1);
            return new List<LItem>
            {
                new LRow
                {
                    Height = bh,
                    Draw = (ctx, top) =>
                    {
                        float left = ix + ox, bottom = top - bh;
                        var cv = ctx.Canvas;
                        cv.SaveState();
                        if (opacity < 1) cv.SetExtGState(new PdfExtGState().SetFillOpacity(opacity));
                        if (angle != 0)
                        {
                            float cx = left + bw / 2, cy = bottom + bh / 2;
                            cv.ConcatMatrix(1, 0, 0, 1, cx, cy).ConcatMatrix(Math.Cos(angle), Math.Sin(angle), -Math.Sin(angle), Math.Cos(angle), 0, 0);
                            cv.AddXObjectFittedIntoRectangle(img.XObject, new Rectangle(-w / 2, -h / 2, w, h));
                        }
                        else cv.AddXObjectFittedIntoRectangle(img.XObject, new Rectangle(left, bottom, w, h));
                        cv.RestoreState();
                        if (action != null) ctx.AddLink(new Rectangle(left, bottom, bw, bh), action);
                    }
                }
            };
        }, useOwnWidth: false);
    }

    private static List<LItem> LayoutLineSeparator(LineSeparator ls, Ctx c, float x, float width)
    {
        return Frame(c, x, width, (ix, iw) =>
        {
            float lw = ls.Drawer.GetLineWidth();
            return new List<LItem> { new LRow { Height = lw, Draw = (ctx, top) => ls.Drawer.Draw(ctx.Canvas, ix, ix + iw, top - lw / 2) } };
        });
    }

    // ================================================================ lists

    private static List<LItem> LayoutList(List list, Ctx c, float x, float width)
    {
        return Frame(c, x, width, (ix, iw) =>
        {
            var items = list.Children.OfType<ListItem>().ToList();
            var symbols = new List<(string text, Ctx ctx)>();
            int n = list.StartIndex;
            foreach (var it in items)
            {
                var ic = c.Child(it);
                object sym = it.Symbol ?? list.Symbol;
                string text = sym switch
                {
                    ListNumberingType t => list.PreSymbol + List.Number(t, n) + list.PostSymbol,
                    Text tx => tx.GetText(),
                    string s => s,
                    _ => "•"
                };
                symbols.Add((text, sym is Text st ? ic.Child(st) : ic));
                n++;
            }
            var symRuns = symbols.Select(s => SplitByFontCoverage(MakeRun(s.ctx, s.text), s.ctx).First()).ToList();
            // a symbol the font cannot show (e.g. a bullet in a Khmer font) uses the first fallback font that can
            foreach (var r in symRuns)
                if (r.Text.Length > 0 && !r.Font.ContainsGlyph(r.Text[0]) && c.Get(Property.FONT_FALLBACK) is PdfFont[] fb)
                    r.Font = fb.FirstOrDefault(f => f.ContainsGlyph(r.Text[0])) ?? r.Font;
            float indent = list.SymbolIndent ?? (symRuns.Count == 0 ? 12 : symRuns.Max(r => r.Measure(r.Text)) + 6);
            var result = new List<LItem>();
            for (int i = 0; i < items.Count; i++)
            {
                var itemItems = LayoutBlock(items[i], c, ix + indent, Math.Max(1, iw - indent));
                var run = symRuns[i];
                var first = itemItems.OfType<LRow>().FirstOrDefault(r => !r.Spacer);
                if (first != null)
                {
                    var orig = first.Draw;
                    float baseOff = first.Baseline >= 0 ? first.Baseline : run.Font.GetAscent(run.Size);
                    float symW = run.Measure(run.Text);
                    float itemLeft = ix + indent + c.Child(items[i]).OwnF(Property.MARGIN_LEFT);
                    if (list.MarkerShape != null && items[i].Symbol == null && list.SymbolAlignment == HorizontalAlignment.RIGHT)
                    {
                        // CSS disc/circle/square markers are painted as shapes like Chrome does (Blink ListMarker:
                        // InlineMarginsForOutside + RelativeSymbolMarkerRect): with the primary font's ascent a in whole px,
                        // offset = 2a/3, the bullet is (offset + 1) / 2 px square, starts offset + 7 px before the text and
                        // 3(a - offset)/2 px below the top of the line's text box (baseline - a)
                        var primary = MakeRun(c.Child(items[i]), "");
                        float px = primary.Size / 0.75f;
                        int ascent = (int)MathF.Round(primary.Font.GetLineMetrics().Ascent * px), offset = ascent * 2 / 3;
                        float bullet = (offset + 1) / 2 * 0.75f, bx = itemLeft - (offset + 7) * 0.75f, down = 3 * (ascent - offset) / 2 * 0.75f;
                        float topOff = first.Baseline >= 0 ? first.Baseline - ascent * 0.75f : 0;
                        string shape = list.MarkerShape;
                        var color = primary.Color;
                        float opacity = primary.Opacity;
                        first.Draw = (ctx, top) =>
                        {
                            orig?.Invoke(ctx, top);
                            var cv = ctx.Canvas;
                            float y = ctx.SnapY(top - topOff - down) - bullet; // bottom of the bullet box, top edge on a whole px
                            cv.SaveState();
                            if (opacity < 1) cv.SetExtGState(new PdfExtGState().SetFillOpacity(opacity).SetStrokeOpacity(opacity));
                            if (shape == "circle")
                                cv.SetStrokeColor(color).SetLineWidth(0.75f).Ellipse(bx, y, bx + bullet, y + bullet).Stroke();
                            else if (shape == "square")
                                cv.SetFillColor(color).Rectangle(bx, y, bullet, bullet).Fill();
                            else
                                cv.SetFillColor(color).Ellipse(bx, y, bx + bullet, y + bullet).Fill();
                            cv.RestoreState();
                        };
                    }
                    else
                    {
                        float sx = list.SymbolAlignment != HorizontalAlignment.RIGHT ? ix
                            : itemLeft - (list.SymbolGapIsSpace ? run.Measure(" ") : 6) - symW; // "1. ": one space before the text like CSS markers
                        var line = new Line { Width = symW, IsLast = true };
                        line.Atoms.Add(new Atom { R = run, Text = run.Text, Width = symW });
                        first.Draw = (ctx, top) =>
                        {
                            orig?.Invoke(ctx, top);
                            DrawLine(ctx, line, sx, symW + 1, top - baseOff, TextAlignment.LEFT);
                        };
                    }
                }
                result.AddRange(itemItems);
            }
            return result;
        });
    }

    // ================================================================ tables

    private sealed class CellLayout
    {
        public Cell Cell = null!;
        public int Row, Col, RowSpan, ColSpan;
        public List<LItem> Content = new();
        public float ContentHeight, Height;
        public Ctx Ctx = null!;
        public float PT, PB, BT, BB, BL, BR, PL, PR;
        public bool Separate;
    }

    /// <summary>
    /// Border widths every cell reserves inside its box. Separate model: the cell's own borders. Collapsed model
    /// (CSS 2.1 17.6.2, iText): each edge is shared with the neighbouring cell, the wider border wins and both
    /// sides reserve half of it; at the table edge the other half lies in the table box.
    /// </summary>
    private static Dictionary<Cell, (float T, float R, float B, float L)> BorderInsets(Table t, Ctx c, bool separate)
    {
        var res = new Dictionary<Cell, (float T, float R, float B, float L)>();
        var placed = new List<(Cell cell, int row, int rowEnd, int col, int colEnd, float t, float r, float b, float l)>();
        int offset = 0;
        foreach (var sec in new[] { t.Header, t.Body, t.Footer })
        {
            if (sec.Count == 0) continue;
            foreach (var cell in sec)
            {
                var cc = c.Child(cell);
                float W(Property p) => (cc.Own(p) as Border)?.GetWidth() ?? 0;
                placed.Add((cell, offset + cell.Row, offset + cell.Row + cell.GetRowspan(), cell.Col, Math.Min(t.NumColumns, cell.Col + t.EffectiveColspan[cell]),
                    W(Property.BORDER_TOP), W(Property.BORDER_RIGHT), W(Property.BORDER_BOTTOM), W(Property.BORDER_LEFT)));
            }
            offset += sec.Max(cl => cl.Row + cl.GetRowspan());
        }
        if (separate)
        {
            foreach (var p in placed) res[p.cell] = (p.t, p.r, p.b, p.l);
            return res;
        }
        // occupancy grid for neighbour lookups (header, body and footer rows stacked)
        var grid = new int[offset, t.NumColumns];
        for (int i = 0; i < placed.Count; i++)
            for (int r = placed[i].row; r < placed[i].rowEnd && r < offset; r++)
                for (int k = placed[i].col; k < placed[i].colEnd; k++) grid[r, k] = i + 1;
        foreach (var p in placed)
        {
            float top = p.t, bottom = p.b, left = p.l, right = p.r;
            for (int k = p.col; k < p.colEnd; k++)
            {
                if (p.row > 0 && grid[p.row - 1, k] is int a and > 0) top = Math.Max(top, placed[a - 1].b);
                if (p.rowEnd < offset && grid[p.rowEnd, k] is int b and > 0) bottom = Math.Max(bottom, placed[b - 1].t);
            }
            for (int r = p.row; r < p.rowEnd && r < offset; r++)
            {
                if (p.col > 0 && grid[r, p.col - 1] is int a and > 0) left = Math.Max(left, placed[a - 1].r);
                if (p.colEnd < t.NumColumns && grid[r, p.colEnd] is int b and > 0) right = Math.Max(right, placed[b - 1].l);
            }
            res[p.cell] = (top / 2, right / 2, bottom / 2, left / 2);
        }
        return res;
    }

    private static List<LItem> LayoutTable(Table t, Ctx c, float x, float width)
    {
        float ml = c.OwnF(Property.MARGIN_LEFT), mr = c.OwnF(Property.MARGIN_RIGHT);
        float avail = Math.Max(1, width - ml - mr);
        int n = t.NumColumns;
        bool separate = c.Own(Property.BORDER_COLLAPSE) is BorderCollapsePropertyValue.SEPARATE;
        float hs = separate ? c.OwnF(Property.HORIZONTAL_BORDER_SPACING) : 0, vs = separate ? c.OwnF(Property.VERTICAL_BORDER_SPACING) : 0;
        // collapsed borders: the outer halves of the edge cells' borders lie inside the table box (CSS, iText)
        float outerT = 0, outerB = 0, outerL = 0, outerR = 0;
        if (!separate)
        {
            var sections = new[] { t.Header, t.Body, t.Footer }.Where(s => s.Count > 0).ToList();
            float Half(Cell cell, Property p) => ((c.Child(cell).Own(p) as Border)?.GetWidth() ?? 0) / 2;
            foreach (var cell in sections.SelectMany(s => s))
            {
                if (cell.Col == 0) outerL = Math.Max(outerL, Half(cell, Property.BORDER_LEFT));
                if (cell.Col + t.EffectiveColspan[cell] >= n) outerR = Math.Max(outerR, Half(cell, Property.BORDER_RIGHT));
            }
            if (sections.Count > 0)
            {
                foreach (var cell in sections[0].Where(cl => cl.Row == 0)) outerT = Math.Max(outerT, Half(cell, Property.BORDER_TOP));
                var lastSec = sections[^1];
                int lastRow = lastSec.Max(cl => cl.Row + cl.GetRowspan());
                foreach (var cell in lastSec.Where(cl => cl.Row + cl.GetRowspan() >= lastRow)) outerB = Math.Max(outerB, Half(cell, Property.BORDER_BOTTOM));
            }
        }
        // space inside the table box that belongs to no column; in the separate model (HTML) the table width is its border box
        float reserved = separate ? hs * (n + 1) : outerL + outerR;
        float inset = reserved + (separate ? FrameExtra(c) : 0);
        var insets = BorderInsets(t, c, separate);
        var widths = ResolveColumns(t, c, avail, inset, separate, insets);
        float colsW = widths.Sum();
        return Frame(c, x, width, (ix, iw) =>
        {
            float scale = colsW > 0 ? Math.Max(0, iw - reserved) / colsW : 1;
            float[] colL = new float[n], colR = new float[n];
            float cx = ix + (separate ? hs : outerL);
            for (int i = 0; i < n; i++) { colL[i] = cx; colR[i] = cx + widths[i] * scale; cx = colR[i] + hs; }

            var header = LayoutSection(t, t.Header, c, colL, colR, separate, vs, insets);
            var footer = LayoutSection(t, t.Footer, c, colL, colR, separate, vs, insets);
            var body = LayoutSection(t, t.Body, c, colL, colR, separate, vs, insets);
            float footerH = footer.Sum(r => r.Height);
            var rows = new List<LItem>();
            if (outerT > 0) rows.Add(LRow.Space(outerT));
            if (!t.SkipFirstHeader) rows.AddRange(header);
            foreach (var r in body)
            {
                if (header.Count > 0) r.Header = header;
                if (footer.Count > 0) { r.Footer = footer; r.FooterHeight = footerH; }
                rows.Add(r);
            }
            if (!t.SkipLastFooter) rows.AddRange(footer);
            if (vs + outerB > 0) rows.Add(LRow.Space(vs + outerB));
            return rows;
        }, forcedWidth: colsW + reserved + FrameExtra(c));
    }

    /// <summary>Horizontal border + padding of a block (added to a table's column sum).</summary>
    private static float FrameExtra(Ctx c) =>
        c.OwnF(Property.PADDING_LEFT) + c.OwnF(Property.PADDING_RIGHT) +
        ((c.Own(Property.BORDER_LEFT) as Border)?.GetWidth() ?? 0) + ((c.Own(Property.BORDER_RIGHT) as Border)?.GetWidth() ?? 0);

    /// <param name="inset">width inside the table box that is not available to columns (border spacing, outer half borders, ...)</param>
    private static float[] ResolveColumns(Table t, Ctx c, float avail, float inset, bool separate, Dictionary<Cell, (float T, float R, float B, float L)> insets)
    {
        int n = t.NumColumns;
        float? tableW = c.Own(Property.WIDTH) is UnitValue uw ? Math.Max(1, Math.Min(uw.Resolve(avail), avail * 4) - inset) : null;
        avail = Math.Max(1, avail - inset);
        float spanGap = separate ? c.OwnF(Property.HORIZONTAL_BORDER_SPACING) : 0;
        if (t.ColumnWidths != null)
        {
            bool anyPercent = t.ColumnWidths.Any(u => u.IsPercentValue());
            float total = tableW ?? (anyPercent || t.UseAllWidth ? avail : t.ColumnWidths.Sum(u => u.GetValue()));
            float pointSum = t.ColumnWidths.Where(u => u.IsPointValue()).Sum(u => u.GetValue());
            var w = t.ColumnWidths.Select(u => u.IsPercentValue() ? u.Resolve(total - (anyPercent ? 0 : 0)) : u.GetValue()).ToArray();
            if (anyPercent && pointSum > 0)
            {
                float pctTotal = Math.Max(0, total - pointSum);
                float pctSum = t.ColumnWidths.Where(u => u.IsPercentValue()).Sum(u => u.GetValue());
                for (int i = 0; i < n; i++) if (t.ColumnWidths[i].IsPercentValue()) w[i] = pctTotal * t.ColumnWidths[i].GetValue() / Math.Max(1, pctSum);
            }
            float s = w.Sum();
            if ((tableW.HasValue || t.UseAllWidth) && s > 0) w = w.Select(v => v * total / s).ToArray();
            return w;
        }
        // automatic layout from content
        var min = new float[n]; var max = new float[n];
        foreach (var cell in t.Header.Concat(t.Body).Concat(t.Footer))
        {
            if (t.EffectiveColspan[cell] != 1) continue;
            var cc = c.Child(cell);
            var bi = insets[cell];
            float pad = cc.OwnF(Property.PADDING_LEFT) + cc.OwnF(Property.PADDING_RIGHT) + bi.L + bi.R;
            float cmax = 0, cmin = 0;
            foreach (var ch in cell.Children)
            {
                var chc = cc.Child(ch);
                float extra = chc.OwnF(Property.MARGIN_LEFT) + chc.OwnF(Property.MARGIN_RIGHT) + chc.OwnF(Property.PADDING_LEFT) + chc.OwnF(Property.PADDING_RIGHT);
                switch (ch)
                {
                    case Paragraph p:
                        cmax = Math.Max(cmax, UnwrappedWidth(p, chc) + extra);
                        cmin = Math.Max(cmin, MinWordWidth(p, chc) + extra);
                        break;
                    case Image img:
                        cmax = Math.Max(cmax, img.GetImageScaledWidth()); cmin = Math.Max(cmin, Math.Min(img.GetImageScaledWidth(), 30));
                        break;
                    default:
                        cmax = Math.Max(cmax, avail / n); cmin = Math.Max(cmin, 20);
                        break;
                }
            }
            max[cell.Col] = Math.Max(max[cell.Col], cmax + pad + 0.5f);
            min[cell.Col] = Math.Max(min[cell.Col], cmin + pad + 0.5f);
        }
        for (int i = 0; i < n; i++) { if (max[i] <= 0) max[i] = 20; if (min[i] <= 0) min[i] = Math.Min(20, max[i]); }
        // cells spanning several columns: grow the spanned columns when they are too narrow
        foreach (var cell in t.Header.Concat(t.Body).Concat(t.Footer))
        {
            int span = t.EffectiveColspan[cell];
            if (span <= 1) continue;
            var cc = c.Child(cell);
            var bi = insets[cell];
            float pad = cc.OwnF(Property.PADDING_LEFT) + cc.OwnF(Property.PADDING_RIGHT) + bi.L + bi.R;
            float cmax = 0, cmin = 0;
            foreach (var ch in cell.Children.OfType<Paragraph>())
            {
                var chc = cc.Child(ch);
                cmax = Math.Max(cmax, UnwrappedWidth(ch, chc)); cmin = Math.Max(cmin, MinWordWidth(ch, chc));
            }
            float gaps = (span - 1) * spanGap; // spacing between the spanned columns belongs to the cell
            cmax += pad + 0.5f - gaps; cmin += pad + 0.5f - gaps;
            int from = cell.Col, to = Math.Min(n, cell.Col + span);
            float smax = 0, smin = 0;
            for (int k = from; k < to; k++) { smax += max[k]; smin += min[k]; }
            if (cmax > smax) for (int k = from; k < to; k++) max[k] += (cmax - smax) * (smax > 0 ? max[k] / smax : 1f / span);
            if (cmin > smin) for (int k = from; k < to; k++) min[k] += (cmin - smin) * (smin > 0 ? min[k] / smin : 1f / span);
        }
        if (t.ColumnHints is { } hints && hints.Length == n && hints.Any(h => h.pt != null || h.pct != null))
            return DistributeWithHints(hints, min, max, tableW, t.UseAllWidth, avail);
        float target = tableW ?? (t.UseAllWidth ? avail : Math.Min(avail, max.Sum()));
        float sumMax = max.Sum(), sumMin = min.Sum();
        var res = new float[n];
        if (sumMax <= target)
        {
            for (int i = 0; i < n; i++) res[i] = max[i] + (target - sumMax) * (max[i] / sumMax);
        }
        else if (sumMin <= target)
        {
            float flex = sumMax - sumMin;
            for (int i = 0; i < n; i++) res[i] = min[i] + (target - sumMin) * (flex > 0 ? (max[i] - min[i]) / flex : 1f / n);
        }
        else for (int i = 0; i < n; i++) res[i] = target * min[i] / sumMin;
        return res;
    }

    /// <summary>
    /// Browser-like automatic table layout with width hints (modelled on Blink's auto table layout):
    /// every column gets its min-content width, then percent columns their percentage, fixed columns their width,
    /// auto columns up to their max-content width; what is left goes to auto columns (else fixed, else percent ones).
    /// When the hints do not fit, auto, then fixed, then percent columns shrink back towards their minimum.
    /// </summary>
    internal static float[] DistributeWithHints((float? pt, float? pct)[] hints, float[] min, float[] max, float? tableW, bool useAll, float avail)
    {
        int n = min.Length;
        bool IsPct(int i) => hints[i].pct != null;
        bool IsFixed(int i) => hints[i].pct == null && hints[i].pt != null;
        bool IsAuto(int i) => hints[i].pct == null && hints[i].pt == null;
        float pctSum = Enumerable.Range(0, n).Where(IsPct).Sum(i => hints[i].pct!.Value);
        float pctScale = pctSum > 100 ? 100 / pctSum : 1;
        float Pct(int i) => hints[i].pct!.Value * pctScale;
        var effMax = new float[n];
        for (int i = 0; i < n; i++) effMax[i] = IsFixed(i) ? Math.Max(min[i], hints[i].pt!.Value) : Math.Max(min[i], max[i]);

        float W;
        if (tableW != null) W = tableW.Value;
        else if (useAll) W = avail;
        else
        {
            // shrink-to-fit width, enlarged so that percent columns can get their share
            float want = effMax.Sum();
            float nonPct = Enumerable.Range(0, n).Where(i => !IsPct(i)).Sum(i => effMax[i]);
            for (int i = 0; i < n; i++) if (IsPct(i) && Pct(i) > 0) want = Math.Max(want, effMax[i] * 100 / Pct(i));
            if (pctSum > 0 && pctSum * pctScale < 100) want = Math.Max(want, nonPct * 100 / (100 - pctSum * pctScale));
            else if (pctSum > 0 && nonPct > 0) want = avail;
            W = Math.Min(avail, want);
        }

        var calc = (float[])min.Clone();
        float available = W - min.Sum();
        if (available > 0)
            for (int i = 0; i < n; i++)
                if (IsPct(i)) { float w = Math.Max(min[i], Pct(i) * W / 100); available -= w - calc[i]; calc[i] = w; }
        if (available > 0)
            for (int i = 0; i < n; i++)
                if (IsFixed(i)) { float w = Math.Max(min[i], hints[i].pt!.Value); available -= w - calc[i]; calc[i] = w; }
        if (available > 0)
        {
            float need = Enumerable.Range(0, n).Where(IsAuto).Sum(i => Math.Max(0, max[i] - calc[i]));
            if (need > 0)
            {
                float f = Math.Min(1, available / need);
                for (int i = 0; i < n; i++) if (IsAuto(i)) { float add = Math.Max(0, max[i] - calc[i]) * f; calc[i] += add; available -= add; }
            }
        }
        if (available > 0.01f)
        {
            // expand: auto columns first (by max width), else fixed columns (by width), else percent columns (by percentage)
            Func<int, bool>? group = Enumerable.Range(0, n).Any(IsAuto) ? IsAuto : Enumerable.Range(0, n).Any(IsFixed) ? IsFixed : Enumerable.Range(0, n).Any(IsPct) ? IsPct : null;
            if (group != null)
            {
                var cols = Enumerable.Range(0, n).Where(group).ToList();
                float weight = cols.Sum(i => IsPct(i) ? Pct(i) : calc[i]);
                foreach (var i in cols) calc[i] += available * (weight > 0 ? (IsPct(i) ? Pct(i) : calc[i]) / weight : 1f / cols.Count);
                available = 0;
            }
        }
        else if (available < -0.01f)
        {
            // shrink: auto, then fixed, then percent columns, each towards its minimum
            foreach (Func<int, bool> group in new Func<int, bool>[] { IsAuto, IsFixed, IsPct })
            {
                if (available >= -0.01f) break;
                var cols = Enumerable.Range(0, n).Where(group).ToList();
                float slack = cols.Sum(i => calc[i] - min[i]);
                if (slack <= 0) continue;
                float take = Math.Min(slack, -available);
                foreach (var i in cols) calc[i] -= take * (calc[i] - min[i]) / slack;
                available += take;
            }
        }
        float total = calc.Sum();
        if (total > avail && total > 0) for (int i = 0; i < n; i++) calc[i] *= avail / total; // never wider than the page
        return calc;
    }

    private static List<LRow> LayoutSection(Table t, List<Cell> cells, Ctx tc, float[] colL, float[] colR, bool separate, float vs,
        Dictionary<Cell, (float T, float R, float B, float L)> insets)
    {
        var result = new List<LRow>();
        if (cells.Count == 0) return result;
        int rowCount = cells.Max(cl => cl.Row + cl.GetRowspan());
        int n = colL.Length;
        var layouts = new List<CellLayout>();
        foreach (var cell in cells)
        {
            var cc = tc.Child(cell);
            var L = new CellLayout { Cell = cell, Row = cell.Row, Col = cell.Col, RowSpan = cell.GetRowspan(), ColSpan = t.EffectiveColspan[cell], Ctx = cc, Separate = separate };
            L.PT = cc.OwnF(Property.PADDING_TOP); L.PB = cc.OwnF(Property.PADDING_BOTTOM); L.PL = cc.OwnF(Property.PADDING_LEFT); L.PR = cc.OwnF(Property.PADDING_RIGHT);
            (L.BT, L.BR, L.BB, L.BL) = insets[cell];
            float cx = colL[L.Col], cw = colR[Math.Min(n - 1, L.Col + L.ColSpan - 1)] - cx;
            float innerX = cx + L.BL + L.PL, innerW = Math.Max(1, cw - L.BL - L.BR - L.PL - L.PR);
            foreach (var ch in cell.Children) L.Content.AddRange(LayoutBlock(ch, cc, innerX, innerW));
            ComputeTotals(L.Content);
            L.ContentHeight = Height(L.Content);
            L.Height = Math.Max(L.ContentHeight + L.PT + L.PB + L.BT + L.BB, Math.Max(cc.OwnF(Property.MIN_HEIGHT), cc.OwnF(Property.HEIGHT)));
            layouts.Add(L);
        }
        var heights = new float[rowCount];
        foreach (var L in layouts.Where(l => l.RowSpan == 1)) heights[L.Row] = Math.Max(heights[L.Row], L.Height);
        foreach (var L in layouts.Where(l => l.RowSpan > 1).OrderBy(l => l.RowSpan))
        {
            int last = Math.Min(rowCount, L.Row + L.RowSpan) - 1;
            float sum = (last - L.Row) * vs;
            for (int r = L.Row; r <= last; r++) sum += heights[r];
            if (L.Height > sum) heights[last] += L.Height - sum;
        }
        for (int r = 0; r < rowCount; r++) if (heights[r] <= 0) heights[r] = 0.01f;

        // group rows connected by row spans into unbreakable units
        int gStart = 0;
        while (gStart < rowCount)
        {
            int gEnd = gStart;
            bool grew = true;
            while (grew)
            {
                grew = false;
                foreach (var L in layouts)
                    if (L.Row >= gStart && L.Row <= gEnd && L.Row + L.RowSpan - 1 > gEnd) { gEnd = Math.Min(rowCount - 1, L.Row + L.RowSpan - 1); grew = true; }
            }
            int s0 = gStart, e0 = gEnd;
            var groupCells = layouts.Where(l => l.Row >= s0 && l.Row <= e0).ToList();
            // every row is preceded by the vertical border spacing (separate model)
            var rowTop = new float[e0 - s0 + 1];
            var rowBottom = new float[e0 - s0 + 1];
            float gh = 0;
            for (int r = s0; r <= e0; r++) { gh += vs; rowTop[r - s0] = gh; gh += heights[r]; rowBottom[r - s0] = gh; }
            result.Add(new LRow
            {
                Height = gh,
                Draw = (ctx, top) =>
                {
                    foreach (var L in groupCells)
                    {
                        float cTop = top - rowTop[L.Row - s0];
                        int lastRow = Math.Min(e0, L.Row + L.RowSpan - 1);
                        float cBottom = top - rowBottom[lastRow - s0];
                        float cx = colL[L.Col], cw = colR[Math.Min(n - 1, L.Col + L.ColSpan - 1)] - cx;
                        DrawCell(ctx, L, cx, cw, cTop, cBottom);
                    }
                }
            });
            gStart = gEnd + 1;
        }
        return result;
    }

    private static void DrawCell(DrawContext ctx, CellLayout L, float x, float w, float top, float bottom)
    {
        var c = L.Ctx;
        var bg = c.Own(Property.BACKGROUND) as Background;
        var deco = new Deco { X = x, Width = w, Bg = bg, Top = c.Own(Property.BORDER_TOP) as Border, Bottom = c.Own(Property.BORDER_BOTTOM) as Border,
            Left = c.Own(Property.BORDER_LEFT) as Border, Right = c.Own(Property.BORDER_RIGHT) as Border,
            Radius = (c.Own(Property.BORDER_RADIUS) as BorderRadius)?.Radius ?? 0 };
        deco.DrawBackground(ctx.Canvas, top, bottom);
        float innerH = top - bottom - L.PT - L.PB - L.BT - L.BB;
        float offset = 0;
        var va = c.Own(Property.VERTICAL_ALIGNMENT) is VerticalAlignment v ? v : VerticalAlignment.TOP;
        if (va == VerticalAlignment.MIDDLE) offset = (innerH - L.ContentHeight) / 2;
        else if (va == VerticalAlignment.BOTTOM) offset = innerH - L.ContentHeight;
        var pg = new Paginator(ctx, top - L.BT - L.PT - Math.Max(0, offset), bottom, null);
        pg.Place(L.Content);
        if (L.Separate) deco.DrawBorders(ctx.Canvas, top, bottom, true, true);
        else deco.DrawCollapsedBorders(ctx.Canvas, top, bottom);
    }
}
