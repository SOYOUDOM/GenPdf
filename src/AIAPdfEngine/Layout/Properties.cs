using AIAPdfEngine.Kernel.Colors;
using AIAPdfEngine.Kernel.Geom;
using AIAPdfEngine.Kernel.Pdf.Canvas;

namespace AIAPdfEngine.Layout.Properties
{
    public enum TextAlignment { LEFT, CENTER, RIGHT, JUSTIFIED, JUSTIFIED_ALL }
    public enum HorizontalAlignment { LEFT, CENTER, RIGHT }
    public enum VerticalAlignment { TOP, MIDDLE, BOTTOM }
    public enum AreaBreakType { NEXT_PAGE, LAST_PAGE }
    public enum ListNumberingType { DECIMAL, DECIMAL_LEADING_ZERO, ROMAN_LOWER, ROMAN_UPPER, ENGLISH_LOWER, ENGLISH_UPPER, GREEK_LOWER, GREEK_UPPER }
    public enum BaseDirection { NO_BIDI, LEFT_TO_RIGHT }
    /// <summary>Table border model: collapsed (neighbouring cells share one border line) or separate (CSS <c>border-collapse</c>).</summary>
    public enum BorderCollapsePropertyValue { COLLAPSE, SEPARATE }

    public enum Property
    {
        FONT, FONT_SIZE, FONT_COLOR, FONT_OPACITY, TEXT_ALIGNMENT, LEADING, CHARACTER_SPACING, WORD_SPACING,
        BOLD_SIMULATION, ITALIC_SIMULATION, UNDERLINE, LINE_THROUGH, TEXT_BACKGROUND, TEXT_RISE, HORIZONTAL_SCALING,
        TEXT_RENDERING_MODE, STROKE_COLOR, STROKE_WIDTH,
        MARGIN_TOP, MARGIN_RIGHT, MARGIN_BOTTOM, MARGIN_LEFT,
        PADDING_TOP, PADDING_RIGHT, PADDING_BOTTOM, PADDING_LEFT,
        BORDER_TOP, BORDER_RIGHT, BORDER_BOTTOM, BORDER_LEFT, BORDER_RADIUS,
        BACKGROUND, WIDTH, HEIGHT, MIN_HEIGHT, MAX_HEIGHT, HORIZONTAL_ALIGNMENT, VERTICAL_ALIGNMENT,
        KEEP_TOGETHER, KEEP_WITH_NEXT, FIRST_LINE_INDENT, DESTINATION, ACTION, OPACITY, FIXED_POSITION, ROTATION_ANGLE,
        SPLIT_CHARACTERS, BASE_DIRECTION, FONT_FALLBACK,
        BORDER_COLLAPSE, HORIZONTAL_BORDER_SPACING, VERTICAL_BORDER_SPACING, ORPHANS_CONTROL, WIDOWS_CONTROL,
        /// <summary>Space before / after a <see cref="Element.Text"/> on its line (the start / end margin + border + padding of an inline box, e.g. an HTML span).</summary>
        INLINE_START_SPACING, INLINE_END_SPACING,
        /// <summary>The text asks for a bold weight: every part of it drawn in a font without a bold weight (also a fallback
        /// font, e.g. the Khmer font next to bold Latin text) is emboldened like browsers do (CSS font-synthesis-weight: auto).</summary>
        FONT_SYNTHESIS_BOLD,
        /// <summary>No-break spaces (U+00A0) of the text are measured and drawn with the font's space glyph (U+0020) – they
        /// stay non-breaking for line breaking. Browsers shape U+00A0 as a space (Blink); legacy fonts such as Khmer MEF1 map
        /// U+00A0 to an unrelated glyph ("icircumflex") that would otherwise be drawn.</summary>
        NBSP_AS_SPACE,
        /// <summary>A <see cref="BackgroundImage"/> drawn over the background colour of a block or cell.</summary>
        BACKGROUND_IMAGE,
        /// <summary>A <see cref="Properties.Transform"/> applied to the element's box (CSS <c>transform</c>).</summary>
        TRANSFORM,
        /// <summary><see cref="OverflowPropertyValue"/>: HIDDEN clips the content to the padding box (CSS <c>overflow</c>).</summary>
        OVERFLOW_X, OVERFLOW_Y,
        /// <summary>An array of <see cref="BoxShadow"/>, painted below the background (CSS <c>box-shadow</c>).</summary>
        BOX_SHADOW,
        /// <summary><see cref="LayoutPosition"/> constant (int) with the offsets <see cref="TOP"/>/<see cref="LEFT"/>/<see cref="RIGHT"/>/<see cref="BOTTOM"/> (float points).</summary>
        POSITION, TOP, LEFT, RIGHT, BOTTOM,
        /// <summary>Stacking order of positioned elements (int, CSS <c>z-index</c>).</summary>
        Z_INDEX,
        /// <summary><see cref="FloatPropertyValue"/>: the block floats to the left/right and following content wraps around it.</summary>
        FLOAT,
        /// <summary><see cref="ClearPropertyValue"/>: the block moves below earlier floats.</summary>
        CLEAR
    }

    /// <summary>CSS <c>float</c>.</summary>
    public enum FloatPropertyValue { NONE, LEFT, RIGHT }
    /// <summary>CSS <c>clear</c>.</summary>
    public enum ClearPropertyValue { NONE, LEFT, RIGHT, BOTH }

    /// <summary>Positioning schemes (iText <c>LayoutPosition</c>).</summary>
    public static class LayoutPosition
    {
        public const int STATIC = 1, RELATIVE = 2, ABSOLUTE = 3, FIXED = 4;
    }

    /// <summary>What happens to content that does not fit the box (CSS <c>overflow</c>).</summary>
    public enum OverflowPropertyValue { FIT, VISIBLE, HIDDEN }

    /// <summary>
    /// A 2D transform of an element's box (CSS <c>transform</c>): a list of single transforms applied right to left like
    /// CSS, around <see cref="SetOrigin"/> (default the centre of the border box). Coordinates are CSS-like (y down).
    /// </summary>
    public sealed class Transform
    {
        internal readonly List<SingleTransform> Items = new();
        internal UnitValue OriginX { get; private set; } = UnitValue.CreatePercentValue(50);
        internal UnitValue OriginY { get; private set; } = UnitValue.CreatePercentValue(50);
        public Transform(int length) { }
        public Transform() { }
        public void AddSingleTransform(SingleTransform t) => Items.Add(t);
        public IList<SingleTransform> GetMultipleTransform() => Items;
        /// <summary>The fixed point of the transform, relative to the top left of the border box (CSS <c>transform-origin</c>).</summary>
        public Transform SetOrigin(UnitValue x, UnitValue y) { OriginX = x; OriginY = y; return this; }

        /// <summary>Matrix in y-down coordinates relative to the origin, for a box of the given size.</summary>
        internal AffineTransform Matrix(float w, float h)
        {
            var m = AffineTransform.Identity;
            // CSS: transform: f1 f2 = f1 * f2 applied to points, i.e. f2 first
            for (int i = Items.Count - 1; i >= 0; i--)
            {
                var t = Items[i];
                m = m.Multiply(new AffineTransform(t.A, t.B, t.C, t.D, t.Tx.Resolve(w), t.Ty.Resolve(h)));
            }
            return m;
        }

        public sealed class SingleTransform
        {
            internal float A, B, C, D;
            internal UnitValue Tx, Ty;
            public SingleTransform() : this(1, 0, 0, 1, UnitValue.CreatePointValue(0), UnitValue.CreatePointValue(0)) { }
            /// <summary>Matrix [a b c d tx ty] like CSS <c>matrix()</c>; percentages of tx/ty refer to the box width/height.</summary>
            public SingleTransform(float a, float b, float c, float d, UnitValue tx, UnitValue ty) { A = a; B = b; C = c; D = d; Tx = tx; Ty = ty; }
            public float[] GetFloats() => new[] { A, B, C, D };
            public UnitValue[] GetUnitValues() => new[] { Tx, Ty };
        }
    }

    /// <summary>A CSS <c>box-shadow</c>.</summary>
    public sealed class BoxShadow
    {
        public Color Color { get; }
        public float Opacity { get; }
        public float OffsetX { get; }
        public float OffsetY { get; }
        public float Blur { get; }
        public float Spread { get; }
        public bool Inset { get; }
        /// <param name="offsetY">positive = down (CSS)</param>
        public BoxShadow(Color color, float offsetX, float offsetY, float blur = 0, float spread = 0, bool inset = false, float opacity = 1)
        {
            Color = color; OffsetX = offsetX; OffsetY = offsetY; Blur = Math.Max(0, blur); Spread = spread; Inset = inset; Opacity = opacity;
        }
    }

    internal static class PropertyInfo
    {
        private static readonly HashSet<Property> Inherited = new()
        {
            Property.FONT, Property.FONT_SIZE, Property.FONT_COLOR, Property.FONT_OPACITY, Property.TEXT_ALIGNMENT, Property.LEADING,
            Property.CHARACTER_SPACING, Property.WORD_SPACING, Property.BOLD_SIMULATION, Property.ITALIC_SIMULATION,
            Property.UNDERLINE, Property.LINE_THROUGH, Property.HORIZONTAL_SCALING, Property.TEXT_RENDERING_MODE,
            Property.STROKE_COLOR, Property.STROKE_WIDTH, Property.BASE_DIRECTION, Property.FONT_FALLBACK,
            Property.ORPHANS_CONTROL, Property.WIDOWS_CONTROL, Property.FONT_SYNTHESIS_BOLD
        };
        public static bool IsInherited(Property p) => Inherited.Contains(p);
    }

    /// <summary>A length in points or a percentage of the available space.</summary>
    public sealed class UnitValue
    {
        public const int POINT = 1, PERCENT = 2;
        private readonly int _unit;
        private readonly float _value;
        public UnitValue(int unit, float value) { _unit = unit; _value = value; }
        public static UnitValue CreatePointValue(float v) => new(POINT, v);
        public static UnitValue CreatePercentValue(float v) => new(PERCENT, v);
        public static UnitValue[] CreatePercentArray(params float[] columnWidths)
        {
            float sum = columnWidths.Sum();
            return columnWidths.Select(w => CreatePercentValue(sum == 0 ? 0 : w * 100f / sum)).ToArray();
        }
        public static UnitValue[] CreatePercentArray(int columns) => Enumerable.Range(0, columns).Select(_ => CreatePercentValue(100f / columns)).ToArray();
        public static UnitValue[] CreatePointArray(params float[] widths) => widths.Select(CreatePointValue).ToArray();
        public bool IsPercentValue() => _unit == PERCENT;
        public bool IsPointValue() => _unit == POINT;
        public float GetValue() => _value;
        public int GetUnitType() => _unit;
        public float Resolve(float available) => _unit == PERCENT ? available * _value / 100f : _value;
        public override string ToString() => _unit == PERCENT ? $"{_value}%" : $"{_value}pt";
    }

    public sealed class Leading
    {
        public const int FIXED = 1, MULTIPLIED = 2;
        /// <summary>Line height from the fonts' ascent, descent and line gap, like CSS <c>line-height: normal</c> (value ignored).</summary>
        public const int NORMAL = 3;
        public int Type { get; }
        public float Value { get; }
        public Leading(int type, float value) { Type = type; Value = value; }
        /// <summary>CSS line box geometry (HTML): rounded px ascent/descent, half-leading floored to whole px (Blink).</summary>
        internal bool Css { get; init; }
        /// <summary>
        /// iText pdfHTML line boxes: every text chunk (fallback fonts included) and the strut are line-height tall with
        /// symmetric, unrounded half-leading; <c>normal</c> = max(1.15 × font size, ascent + descent).
        /// </summary>
        internal bool PdfHtml { get; init; }
        public int GetLeadingType() => Type;
        public float GetValue() => Value;
    }

    /// <summary>Minimum number of lines of a paragraph left at the bottom of a page before a page break (CSS <c>orphans</c>).</summary>
    public sealed class ParagraphOrphansControl
    {
        private readonly int _min;
        public ParagraphOrphansControl(int minOrphans) { _min = Math.Max(1, minOrphans); }
        public int GetMinOrphans() => _min;
    }

    /// <summary>Minimum number of lines of a paragraph carried over to the next page (CSS <c>widows</c>).</summary>
    public sealed class ParagraphWidowsControl
    {
        private readonly int _min, _maxMove;
        private readonly bool _overflow;
        /// <param name="minWidows">lines that must start the next page</param>
        /// <param name="maxLinesToMove">at most this many extra lines are moved to the next page to satisfy it</param>
        /// <param name="overflowParagraphOnViolation">kept for API compatibility; a paragraph is never clipped</param>
        public ParagraphWidowsControl(int minWidows, int maxLinesToMove, bool overflowParagraphOnViolation)
        { _min = Math.Max(1, minWidows); _maxMove = Math.Max(0, maxLinesToMove); _overflow = overflowParagraphOnViolation; }
        public int GetMinWidows() => _min;
        public int GetMaxLinesToMove() => _maxMove;
        public bool IsOverflowOnWidowsViolation() => _overflow;
    }

    public sealed class Underline
    {
        public Color? Color { get; }
        public float Thickness { get; }
        public float ThicknessMul { get; }
        public float YPosition { get; }
        public float YPositionMul { get; }
        public Underline(Color? color, float thickness, float thicknessMul, float yPosition, float yPositionMul)
        {
            Color = color; Thickness = thickness; ThicknessMul = thicknessMul; YPosition = yPosition; YPositionMul = yPositionMul;
        }
    }

    /// <summary>How a <see cref="BackgroundImage"/> is sized (CSS <c>background-size</c>).</summary>
    public enum BackgroundSizeType { AUTO, CONTAIN, COVER, EXPLICIT }

    /// <summary>
    /// An image painted behind the content of a block or cell (CSS <c>background-image</c>). It is positioned in the padding
    /// box (<c>background-origin: padding-box</c>) and clipped to the border box. Default: natural size at 96 dpi, repeated,
    /// anchored at the top left.
    /// </summary>
    public sealed class BackgroundImage
    {
        internal AIAPdfEngine.IO.Image.ImageData Image { get; }
        internal BackgroundSizeType SizeType { get; private set; } = BackgroundSizeType.AUTO;
        internal UnitValue? Width { get; private set; }
        internal UnitValue? Height { get; private set; }
        internal bool RepeatX { get; private set; } = true;
        internal bool RepeatY { get; private set; } = true;
        internal UnitValue PositionX { get; private set; } = UnitValue.CreatePointValue(0);
        internal UnitValue PositionY { get; private set; } = UnitValue.CreatePointValue(0);

        public BackgroundImage(AIAPdfEngine.IO.Image.ImageData image) { Image = image; }

        /// <summary>CSS contain / cover / auto.</summary>
        public BackgroundImage SetBackgroundSize(BackgroundSizeType type) { SizeType = type; return this; }
        /// <summary>An explicit size; a null side keeps the aspect ratio (CSS <c>background-size: 50% auto</c>).</summary>
        public BackgroundImage SetBackgroundSize(UnitValue? width, UnitValue? height) { SizeType = BackgroundSizeType.EXPLICIT; Width = width; Height = height; return this; }
        public BackgroundImage SetBackgroundRepeat(bool repeatX, bool repeatY) { RepeatX = repeatX; RepeatY = repeatY; return this; }
        /// <summary>Offset of the image from the top left of the padding box; percentages align that point of the image with that point of the box (CSS).</summary>
        public BackgroundImage SetBackgroundPosition(UnitValue x, UnitValue y) { PositionX = x; PositionY = y; return this; }

        /// <summary>Paints the image into the positioning area (x, y = bottom left, w, h), clipped to the given clip box.</summary>
        internal void Draw(PdfCanvas c, float x, float y, float w, float h, float clipX, float clipY, float clipW, float clipH)
        {
            if (w <= 0 || h <= 0 || clipW <= 0 || clipH <= 0) return;
            float nw = Image.Width * 0.75f, nh = Image.Height * 0.75f;
            if (nw <= 0 || nh <= 0) return;
            float iw = nw, ih = nh;
            switch (SizeType)
            {
                case BackgroundSizeType.CONTAIN:
                case BackgroundSizeType.COVER:
                {
                    float k = SizeType == BackgroundSizeType.COVER ? Math.Max(w / nw, h / nh) : Math.Min(w / nw, h / nh);
                    iw = nw * k; ih = nh * k;
                    break;
                }
                case BackgroundSizeType.EXPLICIT:
                {
                    float? ew = Width?.Resolve(w), eh = Height?.Resolve(h);
                    if (ew != null && eh != null) { iw = ew.Value; ih = eh.Value; }
                    else if (ew != null) { iw = ew.Value; ih = nh * iw / nw; }
                    else if (eh != null) { ih = eh.Value; iw = nw * ih / nh; }
                    break;
                }
            }
            if (iw <= 0.01f || ih <= 0.01f) return;
            float ox = PositionX.IsPercentValue() ? (w - iw) * PositionX.GetValue() / 100f : PositionX.GetValue();
            float oy = PositionY.IsPercentValue() ? (h - ih) * PositionY.GetValue() / 100f : PositionY.GetValue();
            float left = x + ox, top = y + h - oy; // top left corner of the anchored tile
            c.SaveState();
            c.Rectangle(clipX, clipY, clipW, clipH).Clip().EndPath();
            float x0 = left, y0 = top;
            if (RepeatX) while (x0 > clipX) x0 -= iw;
            if (RepeatY) while (y0 < clipY + clipH) y0 += ih;
            int guard = 0;
            for (float ty = y0; ty > clipY && guard < 100000; ty -= ih)
            {
                for (float tx = x0; tx < clipX + clipW && guard < 100000; tx += iw)
                {
                    c.AddImageWithTransformationMatrix(Image, iw, 0, 0, ih, tx, ty - ih);
                    guard++;
                    if (!RepeatX) break;
                }
                if (!RepeatY) break;
            }
            c.RestoreState();
        }
    }

    public sealed class Background
    {
        public Color Color { get; }
        public float Opacity { get; }
        public float ExtraLeft { get; }
        public float ExtraTop { get; }
        public float ExtraRight { get; }
        public float ExtraBottom { get; }
        public Background(Color color, float opacity = 1f, float extraLeft = 0, float extraTop = 0, float extraRight = 0, float extraBottom = 0)
        {
            Color = color; Opacity = opacity; ExtraLeft = extraLeft; ExtraTop = extraTop; ExtraRight = extraRight; ExtraBottom = extraBottom;
        }
    }

    public sealed class FixedPosition
    {
        public int PageNumber { get; }
        public float Left { get; }
        public float Bottom { get; }
        public UnitValue? Width { get; }
        public FixedPosition(int page, float left, float bottom, UnitValue? width) { PageNumber = page; Left = left; Bottom = bottom; Width = width; }
    }

    public sealed class BorderRadius
    {
        public float Radius { get; }
        public BorderRadius(float r) => Radius = r;
    }
}
