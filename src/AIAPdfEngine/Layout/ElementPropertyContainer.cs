using AIAPdfEngine.Kernel.Colors;
using AIAPdfEngine.Kernel.Font;
using AIAPdfEngine.Kernel.Pdf.Navigation;
using AIAPdfEngine.Layout.Borders;
using AIAPdfEngine.Layout.Properties;

namespace AIAPdfEngine.Layout;

public interface IPropertyContainer
{
    bool HasOwnProperty(Property p);
    object? GetOwnProperty(Property p);
    void SetProperty(Property p, object? value);
    void DeleteOwnProperty(Property p);
}

/// <summary>Fluent property setters shared by every layout element, the Document and Style.</summary>
public abstract class ElementPropertyContainer<T> : IPropertyContainer where T : ElementPropertyContainer<T>
{
    internal readonly Dictionary<Property, object?> Props = new();
    internal readonly List<Style> Styles = new();

    public bool HasOwnProperty(Property p) => Props.ContainsKey(p) || Styles.Any(s => s.HasOwnProperty(p));
    public object? GetOwnProperty(Property p)
    {
        if (Props.TryGetValue(p, out var v)) return v;
        for (int i = Styles.Count - 1; i >= 0; i--) if (Styles[i].Props.TryGetValue(p, out v)) return v;
        return null;
    }
    void IPropertyContainer.SetProperty(Property p, object? value) => Props[p] = value;
    public T SetProperty(Property p, object? value) { Props[p] = value; return (T)this; }
    public void DeleteOwnProperty(Property p) => Props.Remove(p);
    public TV? GetProperty<TV>(Property p) => GetOwnProperty(p) is TV v ? v : default;

    /// <summary>Applies a reusable <see cref="Style"/>; the element's own properties take precedence.</summary>
    public T AddStyle(Style style) { Styles.Add(style); return (T)this; }

    // ---- text --------------------------------------------------------------------------------------
    public T SetFont(PdfFont font) => SetProperty(Property.FONT, font);
    /// <summary>
    /// Fonts used, in order, for characters the main font has no glyph for (e.g. Latin text in Helvetica
    /// with a Khmer font as fallback). Inherited by child elements.
    /// </summary>
    public T SetFontFallback(params PdfFont[] fallbacks) => SetProperty(Property.FONT_FALLBACK, fallbacks);
    public T SetFontSize(float size) => SetProperty(Property.FONT_SIZE, size);
    public T SetFontColor(Color color) => SetProperty(Property.FONT_COLOR, color);
    public T SetFontColor(Color color, float opacity) { SetProperty(Property.FONT_OPACITY, opacity); return SetProperty(Property.FONT_COLOR, color); }
    public T SetOpacity(float opacity) => SetProperty(Property.OPACITY, opacity);
    public T SetTextAlignment(TextAlignment a) => SetProperty(Property.TEXT_ALIGNMENT, a);
    public T SetCharacterSpacing(float s) => SetProperty(Property.CHARACTER_SPACING, s);
    public T SetWordSpacing(float s) => SetProperty(Property.WORD_SPACING, s);
    public T SetHorizontalScaling(float scale) => SetProperty(Property.HORIZONTAL_SCALING, scale);
    /// <summary>Uses the bold face for standard fonts, otherwise simulates bold by stroking the glyphs.</summary>
    public T SetBold() => SetProperty(Property.BOLD_SIMULATION, true);
    /// <summary>Uses the oblique/italic face for standard fonts, otherwise simulates italic with a skew.</summary>
    public T SetItalic() => SetProperty(Property.ITALIC_SIMULATION, true);
    public T SetUnderline() => SetUnderline(0.75f, -3);
    public T SetUnderline(float thickness, float yPosition) => SetUnderline(null, thickness, 0, yPosition, 0);
    public T SetUnderline(Color? color, float thickness, float thicknessMul, float yPosition, float yPositionMul)
    {
        var list = GetOwnProperty(Property.UNDERLINE) as List<Underline> ?? new List<Underline>();
        list.Add(new Underline(color, thickness, thicknessMul, yPosition, yPositionMul));
        return SetProperty(Property.UNDERLINE, list);
    }
    public T SetLineThrough() => SetUnderline(null, 0.75f, 0, 0, 0.3f);
    public T SetTextRenderingMode(int mode) => SetProperty(Property.TEXT_RENDERING_MODE, mode);
    public T SetStrokeColor(Color c) => SetProperty(Property.STROKE_COLOR, c);
    public T SetStrokeWidth(float w) => SetProperty(Property.STROKE_WIDTH, w);
    public T SetBaseDirection(BaseDirection d) => SetProperty(Property.BASE_DIRECTION, d);
    public T SetSplitCharacters(Func<string, int, bool> isSplitAfter) => SetProperty(Property.SPLIT_CHARACTERS, isSplitAfter);

    // ---- box ---------------------------------------------------------------------------------------
    public T SetBackgroundColor(Color color) => SetProperty(Property.BACKGROUND, new Background(color));
    /// <summary>An image painted behind the content (over the background colour), like CSS <c>background-image</c>.</summary>
    public T SetBackgroundImage(BackgroundImage image) => SetProperty(Property.BACKGROUND_IMAGE, image);
    public T SetBackgroundColor(Color color, float opacity) => SetProperty(Property.BACKGROUND, new Background(color, opacity));
    public T SetBackgroundColor(Color color, float extraLeft, float extraTop, float extraRight, float extraBottom) =>
        SetProperty(Property.BACKGROUND, new Background(color, 1, extraLeft, extraTop, extraRight, extraBottom));

    public T SetBorder(Border border)
    {
        SetProperty(Property.BORDER_TOP, border); SetProperty(Property.BORDER_RIGHT, border);
        SetProperty(Property.BORDER_BOTTOM, border); return SetProperty(Property.BORDER_LEFT, border);
    }
    public T SetBorderTop(Border b) => SetProperty(Property.BORDER_TOP, b);
    public T SetBorderRight(Border b) => SetProperty(Property.BORDER_RIGHT, b);
    public T SetBorderBottom(Border b) => SetProperty(Property.BORDER_BOTTOM, b);
    public T SetBorderLeft(Border b) => SetProperty(Property.BORDER_LEFT, b);
    public T SetBorderRadius(BorderRadius r) => SetProperty(Property.BORDER_RADIUS, r);
    public T SetBorderRadius(float r) => SetProperty(Property.BORDER_RADIUS, new BorderRadius(r));

    public T SetMargin(float m) => SetMargins(m, m, m, m);
    public T SetMargins(float top, float right, float bottom, float left)
    {
        SetProperty(Property.MARGIN_TOP, top); SetProperty(Property.MARGIN_RIGHT, right);
        SetProperty(Property.MARGIN_BOTTOM, bottom); return SetProperty(Property.MARGIN_LEFT, left);
    }
    public T SetMarginTop(float v) => SetProperty(Property.MARGIN_TOP, v);
    public T SetMarginRight(float v) => SetProperty(Property.MARGIN_RIGHT, v);
    public T SetMarginBottom(float v) => SetProperty(Property.MARGIN_BOTTOM, v);
    public T SetMarginLeft(float v) => SetProperty(Property.MARGIN_LEFT, v);

    public T SetPadding(float p) => SetPaddings(p, p, p, p);
    public T SetPaddings(float top, float right, float bottom, float left)
    {
        SetProperty(Property.PADDING_TOP, top); SetProperty(Property.PADDING_RIGHT, right);
        SetProperty(Property.PADDING_BOTTOM, bottom); return SetProperty(Property.PADDING_LEFT, left);
    }
    public T SetPaddingTop(float v) => SetProperty(Property.PADDING_TOP, v);
    public T SetPaddingRight(float v) => SetProperty(Property.PADDING_RIGHT, v);
    public T SetPaddingBottom(float v) => SetProperty(Property.PADDING_BOTTOM, v);
    public T SetPaddingLeft(float v) => SetProperty(Property.PADDING_LEFT, v);

    public T SetWidth(float w) => SetProperty(Property.WIDTH, UnitValue.CreatePointValue(w));
    public T SetWidth(UnitValue w) => SetProperty(Property.WIDTH, w);
    public T SetHeight(float h) => SetProperty(Property.HEIGHT, h);
    public T SetMinHeight(float h) => SetProperty(Property.MIN_HEIGHT, h);
    public T SetMaxHeight(float h) => SetProperty(Property.MAX_HEIGHT, h);
    public T SetHorizontalAlignment(HorizontalAlignment a) => SetProperty(Property.HORIZONTAL_ALIGNMENT, a);
    public T SetVerticalAlignment(VerticalAlignment a) => SetProperty(Property.VERTICAL_ALIGNMENT, a);
    public T SetKeepTogether(bool keep) => SetProperty(Property.KEEP_TOGETHER, keep);
    public T SetKeepWithNext(bool keep) => SetProperty(Property.KEEP_WITH_NEXT, keep);
    public T SetRotationAngle(double radians) => SetProperty(Property.ROTATION_ANGLE, radians);

    // ---- navigation & positioning -------------------------------------------------------------------
    /// <summary>Creates a named destination at this element (target of <see cref="PdfAction.CreateGoTo(string)"/>).</summary>
    public T SetDestination(string name) => SetProperty(Property.DESTINATION, name);
    public T SetAction(PdfAction action) => SetProperty(Property.ACTION, action);
    /// <summary>Places the element at an absolute position on the given page (bottom-left corner).</summary>
    public T SetFixedPosition(int pageNumber, float left, float bottom, float width) =>
        SetProperty(Property.FIXED_POSITION, new FixedPosition(pageNumber, left, bottom, UnitValue.CreatePointValue(width)));
    public T SetFixedPosition(float left, float bottom, float width) => SetFixedPosition(0, left, bottom, width);
    public T SetFixedPosition(int pageNumber, float left, float bottom, UnitValue width) =>
        SetProperty(Property.FIXED_POSITION, new FixedPosition(pageNumber, left, bottom, width));
    /// <summary>
    /// CSS <c>position: relative</c>: the element is drawn shifted by the offsets (left/top win over right/bottom)
    /// without changing the layout of anything else.
    /// </summary>
    public T SetRelativePosition(float left, float top, float right, float bottom)
    {
        SetProperty(Property.POSITION, LayoutPosition.RELATIVE);
        SetProperty(Property.LEFT, left); SetProperty(Property.TOP, top); SetProperty(Property.RIGHT, right);
        return SetProperty(Property.BOTTOM, bottom);
    }
    /// <summary>Transforms the element's box when it is drawn (rotation, scale, skew, translation – CSS <c>transform</c>).</summary>
    public T SetTransform(Transform transform) => SetProperty(Property.TRANSFORM, transform);
    /// <summary>Clips content that does not fit the padding box (HIDDEN) – CSS <c>overflow</c>.</summary>
    public T SetOverflow(OverflowPropertyValue overflow) { SetProperty(Property.OVERFLOW_X, overflow); return SetProperty(Property.OVERFLOW_Y, overflow); }
    /// <summary>Shadows painted below the box (CSS <c>box-shadow</c>).</summary>
    public T SetBoxShadow(params BoxShadow[] shadows) => SetProperty(Property.BOX_SHADOW, shadows);
}

/// <summary>A reusable set of properties, applied with AddStyle().</summary>
public class Style : ElementPropertyContainer<Style> { }
