using AIAPdfEngine.Kernel.Colors;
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
        BORDER_COLLAPSE, HORIZONTAL_BORDER_SPACING, VERTICAL_BORDER_SPACING, ORPHANS_CONTROL, WIDOWS_CONTROL
    }

    internal static class PropertyInfo
    {
        private static readonly HashSet<Property> Inherited = new()
        {
            Property.FONT, Property.FONT_SIZE, Property.FONT_COLOR, Property.FONT_OPACITY, Property.TEXT_ALIGNMENT, Property.LEADING,
            Property.CHARACTER_SPACING, Property.WORD_SPACING, Property.BOLD_SIMULATION, Property.ITALIC_SIMULATION,
            Property.UNDERLINE, Property.LINE_THROUGH, Property.HORIZONTAL_SCALING, Property.TEXT_RENDERING_MODE,
            Property.STROKE_COLOR, Property.STROKE_WIDTH, Property.BASE_DIRECTION, Property.FONT_FALLBACK,
            Property.ORPHANS_CONTROL, Property.WIDOWS_CONTROL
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
