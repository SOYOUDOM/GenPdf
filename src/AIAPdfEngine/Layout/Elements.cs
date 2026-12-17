using AIAPdfEngine.IO.Image;
using AIAPdfEngine.Kernel.Colors;
using AIAPdfEngine.Kernel.Geom;
using AIAPdfEngine.Kernel.Pdf.Canvas;
using AIAPdfEngine.Kernel.Pdf.Canvas.Draw;
using AIAPdfEngine.Kernel.Pdf.Navigation;
using AIAPdfEngine.Layout.Borders;
using AIAPdfEngine.Layout.Properties;

namespace AIAPdfEngine.Layout.Element;

public interface IElement : IPropertyContainer { }
public interface IBlockElement : IElement { }
public interface ILeafElement : IElement { }

internal interface IHasDefaults
{
    object? GetDefaultProperty(Property p);
}

public abstract class AbstractElement<T> : ElementPropertyContainer<T>, IElement, IHasDefaults where T : AbstractElement<T>
{
    internal readonly List<IElement> Children = new();
    public IList<IElement> GetChildren() => Children;
    public bool IsEmpty() => Children.Count == 0;
    public virtual object? GetDefaultProperty(Property p) => null;
}

public abstract class BlockElement<T> : AbstractElement<T>, IBlockElement where T : BlockElement<T> { }

/// <summary>A run of text with its own style. Add it to a <see cref="Paragraph"/>.</summary>
public class Text : AbstractElement<Text>, ILeafElement
{
    protected string text;
    public Text(string text) => this.text = text ?? "";
    public string GetText() => text;
    public void SetText(string t) => text = t;
    /// <summary>Raises (positive) or lowers (negative) the text, e.g. for super/subscript.</summary>
    public Text SetTextRise(float rise) => SetProperty(Property.TEXT_RISE, rise);
    /// <summary>Background behind the text run.</summary>
    public new Text SetBackgroundColor(Color c) => SetProperty(Property.TEXT_BACKGROUND, new Background(c));
    public new Text SetBackgroundColor(Color c, float opacity) => SetProperty(Property.TEXT_BACKGROUND, new Background(c, opacity));
    public new Text SetBackgroundColor(Color c, float extraLeft, float extraTop, float extraRight, float extraBottom) =>
        SetProperty(Property.TEXT_BACKGROUND, new Background(c, 1, extraLeft, extraTop, extraRight, extraBottom));
}

/// <summary>Clickable text.</summary>
public class Link : Text
{
    public Link(string text, PdfAction action) : base(text) { SetAction(action); }
    public Link(string text, PdfDestination destination) : base(text) { SetAction(PdfAction.CreateGoTo(destination)); }
    public PdfAction? GetLinkAction() => GetOwnProperty(Property.ACTION) as PdfAction;
}

/// <summary>Moves the following text to the next tab stop (every <see cref="Paragraph.TabWidth"/> points).</summary>
public class Tab : AbstractElement<Tab>, ILeafElement { }

public class Paragraph : BlockElement<Paragraph>
{
    internal float TabWidth = 36;

    public Paragraph() { }
    public Paragraph(string text) { Add(text); }
    public Paragraph(Text text) { Add(text); }

    public Paragraph Add(string text) { Children.Add(new Text(text)); return this; }
    public Paragraph Add(ILeafElement element) { Children.Add(element); return this; }
    /// <summary>Adds an inline image (sits on the baseline).</summary>
    public Paragraph Add(Image image) { Children.Add(image); return this; }
    public Paragraph AddAll(IEnumerable<ILeafElement> elements) { foreach (var e in elements) Children.Add(e); return this; }
    public Paragraph AddTabStops(float defaultTabWidth) { TabWidth = defaultTabWidth; return this; }

    public Paragraph SetFirstLineIndent(float indent) => SetProperty(Property.FIRST_LINE_INDENT, indent);
    /// <summary>Keeps at least this many lines at the bottom of a page when the paragraph breaks (else it moves to the next page).</summary>
    public Paragraph SetOrphansControl(ParagraphOrphansControl control) => SetProperty(Property.ORPHANS_CONTROL, control);
    /// <summary>Carries at least this many lines to the next page when the paragraph breaks.</summary>
    public Paragraph SetWidowsControl(ParagraphWidowsControl control) => SetProperty(Property.WIDOWS_CONTROL, control);
    public Paragraph SetFixedLeading(float leading) => SetProperty(Property.LEADING, new Leading(Leading.FIXED, leading));
    public Paragraph SetMultipliedLeading(float leading) => SetProperty(Property.LEADING, new Leading(Leading.MULTIPLIED, leading));

    public override object? GetDefaultProperty(Property p) => p switch
    {
        Property.LEADING => new Leading(Leading.MULTIPLIED, 1.35f),
        Property.MARGIN_TOP or Property.MARGIN_BOTTOM => 4f,
        _ => null
    };
}

/// <summary>Generic block container.</summary>
public class Div : BlockElement<Div>
{
    /// <summary>
    /// pdfHTML mode, CSS <c>position: absolute</c> without offsets: laid out at its static position with the container's
    /// width, but takes no space in the flow and does not count for the container's intrinsic width (iText positioned renderers).
    /// </summary>
    internal bool OutOfFlow;
    /// <summary>Called with the page and the border box (page coordinates) once the box is drawn (HTML form fields).</summary>
    internal Action<AIAPdfEngine.Layout.Renderer.PlacedBox>? OnPlaced;
    /// <summary>CSS position: absolute (or fixed) with its offsets: laid out against the nearest containing block.</summary>
    internal AbsPosition? Abs;
    /// <summary>A positioned box (CSS position other than static): the containing block of absolutely positioned descendants.</summary>
    internal bool ContainingBlock;
    /// <summary>CSS display: flow-root (or another reason to start a block formatting context).</summary>
    internal bool FlowRoot;
    /// <summary>CSS multi-column layout (columns, column-gap, column-rule).</summary>
    internal ColumnSettings? Columns;
    public Div Add(IBlockElement element) { Children.Add(element); return this; }
    public Div Add(Image image) { Children.Add(image); return this; }
    public Div Add(AreaBreak areaBreak) { Children.Add(areaBreak); return this; }
    public Div SetFillAvailableArea(bool fill) => this;
}

/// <summary>Offsets of an absolutely positioned box (null = auto); percentages refer to the containing block.</summary>
internal sealed class AbsPosition
{
    public UnitValue? Top, Right, Bottom, Left;
    public int Z;
    /// <summary>pdfHTML: the static position is the top of the containing block's padding box and an auto width fills it.</summary>
    public bool PdfHtml;
    /// <summary>No positioned ancestor: the containing block is the initial one (the page area), even inside a table cell.</summary>
    public bool Initial;
}

public class ListItem : Div
{
    internal object? Symbol;
    public ListItem() { }
    public ListItem(string text) { Add(new Paragraph(text).SetMargin(0)); }
    public ListItem(Image image) { Add(image); }
    public ListItem SetListSymbol(string symbol) { Symbol = symbol; return this; }
    public ListItem SetListSymbol(Text symbol) { Symbol = symbol; return this; }
    public ListItem SetListSymbol(ListNumberingType type) { Symbol = type; return this; }
}

/// <summary>Ordered or unordered list.</summary>
public class List : BlockElement<List>
{
    internal object Symbol = "•";
    internal float? SymbolIndent;
    internal int StartIndex = 1;
    internal string PreSymbol = "", PostSymbol = ".";
    internal HorizontalAlignment SymbolAlignment = HorizontalAlignment.LEFT;
    /// <summary>Right-aligned symbols end one space (of the symbol font) before the item box, like CSS outside markers; else 6pt.</summary>
    internal bool SymbolGapIsSpace;
    /// <summary>CSS <c>disc</c>, <c>circle</c> or <c>square</c>: right-aligned markers are painted as that shape, sized like Chrome.</summary>
    internal string? MarkerShape;

    public List() { }
    public List(ListNumberingType type) { Symbol = type; }

    public List Add(ListItem item) { Children.Add(item); return this; }
    public List Add(string text) => Add(new ListItem(text));
    public List SetListSymbol(string symbol) { Symbol = symbol; return this; }
    public List SetListSymbol(Text symbol) { Symbol = symbol; return this; }
    public List SetListSymbol(ListNumberingType type) { Symbol = type; return this; }
    public List SetSymbolIndent(float indent) { SymbolIndent = indent; return this; }
    public List SetItemStartIndex(int start) { StartIndex = start; return this; }
    public List SetPreSymbolText(string text) { PreSymbol = text; return this; }
    public List SetPostSymbolText(string text) { PostSymbol = text; return this; }
    public List SetListSymbolAlignment(HorizontalAlignment a) { SymbolAlignment = a; return this; }

    // CSS Counter Styles 3: roman numerals exist for 1-3999 and alphabetic styles for 1 and up; other values use the
    // fallback style, decimal (without it, a huge counter printed thousands of "M"s and 0 printed nothing)
    internal static string Number(ListNumberingType t, int n) => t switch
    {
        ListNumberingType.DECIMAL_LEADING_ZERO => n.ToString("00", System.Globalization.CultureInfo.InvariantCulture),
        ListNumberingType.ROMAN_LOWER when n is >= 1 and <= 3999 => Roman(n).ToLowerInvariant(),
        ListNumberingType.ROMAN_UPPER when n is >= 1 and <= 3999 => Roman(n),
        ListNumberingType.ENGLISH_LOWER when n >= 1 => Alpha(n, 'a'),
        ListNumberingType.ENGLISH_UPPER when n >= 1 => Alpha(n, 'A'),
        ListNumberingType.GREEK_LOWER when n >= 1 => Greek(n, 'α'),
        ListNumberingType.GREEK_UPPER when n >= 1 => Greek(n, 'Α'),
        _ => n.ToString(System.Globalization.CultureInfo.InvariantCulture)
    };

    private static string Roman(int n)
    {
        var vals = new[] { 1000, 900, 500, 400, 100, 90, 50, 40, 10, 9, 5, 4, 1 };
        var syms = new[] { "M", "CM", "D", "CD", "C", "XC", "L", "XL", "X", "IX", "V", "IV", "I" };
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < vals.Length; i++) while (n >= vals[i]) { sb.Append(syms[i]); n -= vals[i]; }
        return sb.ToString();
    }
    private static string Alpha(int n, char a)
    {
        var s = "";
        while (n > 0) { n--; s = (char)(a + n % 26) + s; n /= 26; }
        return s;
    }
    private static string Greek(int n, char alpha)
    {
        var s = "";
        while (n > 0) { n--; int k = n % 24; char c = (char)(alpha + k + (k >= 17 ? 1 : 0)); s = c + s; n /= 24; }
        return s;
    }
}

/// <summary>An image element (block when added to a document/div, inline when added to a paragraph).</summary>
/// <summary>
/// An inline-level block box (CSS <c>display: inline-block</c>): its block is laid out at its shrink-to-fit width and
/// placed on the line like an inline image (the bottom of its margin box on the baseline, or vertical-align top / middle / bottom).
/// </summary>
internal sealed class InlineBox : AbstractElement<InlineBox>, ILeafElement
{
    internal readonly IBlockElement Box;
    /// <summary>Distance of the box's baseline above its bottom edge (0: the bottom sits on the line's baseline).</summary>
    internal float Baseline;
    /// <summary>Last measured height: (width, measuring pass, overflow limit) → height. A paragraph is laid out more than
    /// once (measure, then draw), so without it nested inline-blocks re-measured their whole subtree at every level.</summary>
    internal float MeasuredW = float.NaN, MeasuredH;
    internal object? MeasuredProbe;
    internal float? MeasuredLimit;
    /// <summary>Min/max-content of the box, cached per layout pass (same reason).</summary>
    internal (float min, float max)? Intrinsic;
    internal object? IntrinsicProbe;
    internal float? IntrinsicLimit;
    public InlineBox(IBlockElement box) { Box = box; }
}

public class Image : AbstractElement<Image>, ILeafElement, IBlockElement
{
    internal readonly PdfXObject XObject;
    internal float? ScaledW, ScaledH;
    internal bool AutoScaleW, AutoScaleH;
    /// <summary>HTML images: true when the CSS width or max-width is a percentage (min-content 0 in a table cell), false for
    /// a fixed CSS size (min-content = its width); null for images not created from HTML.</summary>
    internal bool? CssCompressible;
    /// <summary>The image keeps its size when it is wider than its container and overflows it (pdfHTML: an HTML image is
    /// never scaled down to fit; only a percentage width or max-width depends on the container).</summary>
    internal bool NoShrink;

    public Image(ImageData data) => XObject = PdfImageXObject.For(data);
    public Image(PdfImageXObject xobject) => XObject = xobject;
    public Image(PdfFormXObject xobject) => XObject = xobject;
    public Image(ImageData data, float left, float bottom) : this(data) { SetFixedPosition(left, bottom, NaturalWidth); }

    internal float NaturalWidth => XObject is PdfImageXObject i ? PdfImageXObject.NaturalSize(i.GetImageData()).w : XObject.GetWidth();
    internal float NaturalHeight => XObject is PdfImageXObject i ? PdfImageXObject.NaturalSize(i.GetImageData()).h : XObject.GetHeight();

    public float GetImageWidth() => NaturalWidth;
    public float GetImageHeight() => NaturalHeight;
    public float GetImageScaledWidth() => ScaledW ?? NaturalWidth;
    public float GetImageScaledHeight() => ScaledH ?? NaturalHeight;
    public PdfXObject GetXObject() => XObject;

    public Image ScaleAbsolute(float w, float h) { ScaledW = w; ScaledH = h; return this; }
    public Image Scale(float sx, float sy) { ScaledW = NaturalWidth * sx; ScaledH = NaturalHeight * sy; return this; }
    /// <summary>Scales proportionally so the image fits inside w × h.</summary>
    public Image ScaleToFit(float w, float h)
    {
        float f = Math.Min(w / NaturalWidth, h / NaturalHeight);
        return Scale(f, f);
    }
    /// <summary>Scales the image to the available width (and height) of the containing area.</summary>
    public Image SetAutoScale(bool auto) { AutoScaleW = AutoScaleH = auto; return this; }
    public Image SetAutoScaleWidth(bool auto) { AutoScaleW = auto; return this; }
    public Image SetAutoScaleHeight(bool auto) { AutoScaleH = auto; return this; }
}

/// <summary>A horizontal rule.</summary>
public class LineSeparator : BlockElement<LineSeparator>
{
    internal readonly ILineDrawer Drawer;
    public LineSeparator(ILineDrawer drawer) => Drawer = drawer;
    public new LineSeparator SetStrokeColor(Color c) { Drawer.SetColor(c); return this; }
}

/// <summary>Forces a page break.</summary>
public class AreaBreak : AbstractElement<AreaBreak>, IBlockElement
{
    internal readonly PageSize? PageSize;
    internal readonly AreaBreakType Type;
    public AreaBreak() : this(AreaBreakType.NEXT_PAGE) { }
    public AreaBreak(AreaBreakType type) => Type = type;
    public AreaBreak(PageSize pageSize) { Type = AreaBreakType.NEXT_PAGE; PageSize = pageSize; }
}

public class Cell : BlockElement<Cell>
{
    private readonly int _rowspan, _colspan;
    internal int Row = -1, Col = -1;
    /// <summary>pdfHTML: the CSS width of the cell's content box (point or percent), used by iText's column algorithm.</summary>
    internal UnitValue? CssWidth;
    /// <summary>HTML: an empty slot that pads a short row (no cell in the source).</summary>
    internal bool Filler;
    /// <summary>HTML (Chrome): an absolutely positioned cell keeps its column slot but gives the column no width.</summary>
    internal bool NoWidth;
    /// <summary>Minimum height of the cell's content box (pdfHTML: CSS height without padding and borders).</summary>
    internal float ContentMinHeight;

    public Cell() : this(1, 1) { }
    public Cell(int rowspan, int colspan) { _rowspan = Math.Max(1, rowspan); _colspan = Math.Max(1, colspan); }

    public Cell Add(IBlockElement element) { Children.Add(element); return this; }
    public Cell Add(Image image) { Children.Add(image); return this; }
    public Cell Add(string text) { Children.Add(new Paragraph(text).SetMargin(0)); return this; }
    public int GetRowspan() => _rowspan;
    public int GetColspan() => _colspan;
    public int GetRow() => Row;
    public int GetCol() => Col;

    public override object? GetDefaultProperty(Property p) => p switch
    {
        Property.PADDING_TOP or Property.PADDING_RIGHT or Property.PADDING_BOTTOM or Property.PADDING_LEFT => 2f,
        Property.BORDER_TOP or Property.BORDER_RIGHT or Property.BORDER_BOTTOM or Property.BORDER_LEFT => DefaultBorder,
        _ => null
    };
    internal static readonly Border DefaultBorder = new SolidBorder(ColorConstants.BLACK, 0.5f);
}

public class Table : BlockElement<Table>
{
    internal readonly UnitValue[]? ColumnWidths;
    internal readonly int NumColumns;
    internal bool UseAllWidth;
    /// <summary>CSS-style width hints per column (points or percent) used by the automatic layout as in browsers:
    /// hints are honoured where possible but a column never gets narrower than its widest unbreakable content.</summary>
    internal (float? pt, float? pct)[]? ColumnHints;
    /// <summary>pdfHTML compatibility: column widths follow iText's TableWidths (cell widths from <see cref="Cell.CssWidth"/>).</summary>
    internal bool ITextWidths;
    /// <summary>pdfHTML: <c>&lt;col&gt;</c> widths (null = auto) for <see cref="ITextWidths"/>.</summary>
    internal UnitValue?[]? ITextColumnWidths;
    /// <summary>pdfHTML: table-layout: fixed (with a table width).</summary>
    internal bool ITextFixedLayout;
    internal readonly List<Cell> Body = new(), Header = new(), Footer = new();
    private readonly Dictionary<List<Cell>, (int row, int col, List<bool[]> occ)> _cursor = new();
    internal bool SkipFirstHeader, SkipLastFooter;
    /// <summary>pdfHTML: the header rows are never split from each other or from the first body row; when they do not fit
    /// together below the content above, the table starts on the next page.</summary>
    internal bool KeepHeaderTogether;
    /// <summary>pdfHTML: a group of rows joined by row spans may break between its rows (else it moves as a whole).</summary>
    internal bool SplitRowspans;

    /// <summary>Columns with fixed widths in points.</summary>
    public Table(float[] pointColumnWidths) : this(UnitValue.CreatePointArray(pointColumnWidths)) { }
    /// <summary>Columns with point or percent widths (see <see cref="UnitValue.CreatePercentArray(float[])"/>).</summary>
    public Table(UnitValue[] columnWidths) { ColumnWidths = columnWidths; NumColumns = columnWidths.Length; }
    /// <summary>Columns sized automatically from their content.</summary>
    public Table(int numColumns) { NumColumns = numColumns; }
    public Table(float[] pointColumnWidths, bool largeTable) : this(pointColumnWidths) { }

    public Table UseAllAvailableWidth() { UseAllWidth = true; return this; }
    /// <summary>Border model: <see cref="BorderCollapsePropertyValue.COLLAPSE"/> (default; neighbouring cells share one line and
    /// a cell reserves half of each border) or <see cref="BorderCollapsePropertyValue.SEPARATE"/> (every cell draws its own
    /// borders inside its box, cells are separated by the border spacing).</summary>
    public Table SetBorderCollapse(BorderCollapsePropertyValue collapse) => SetProperty(Property.BORDER_COLLAPSE, collapse);
    /// <summary>Space between columns (and between the outer columns and the table edge) in the separate border model.</summary>
    public Table SetHorizontalBorderSpacing(float spacing) => SetProperty(Property.HORIZONTAL_BORDER_SPACING, spacing);
    /// <summary>Space between rows (and above the first / below the last row) in the separate border model.</summary>
    public Table SetVerticalBorderSpacing(float spacing) => SetProperty(Property.VERTICAL_BORDER_SPACING, spacing);
    public Table SetSkipFirstHeader(bool skip) { SkipFirstHeader = skip; return this; }
    public Table SetSkipLastFooter(bool skip) { SkipLastFooter = skip; return this; }
    public int GetNumberOfColumns() => NumColumns;
    public int GetNumberOfRows() => _cursor.TryGetValue(Body, out var c) ? c.occ.Count : 0;

    public Table AddCell(Cell cell) => Place(Body, cell);
    public Table AddCell(string text) => AddCell(new Cell().Add(text));
    public Table AddCell(IBlockElement element) => AddCell(new Cell().Add(element));
    public Table AddCell(Image image) => AddCell(new Cell().Add(image));
    public Table AddHeaderCell(Cell cell) => Place(Header, cell);
    public Table AddHeaderCell(string text) => AddHeaderCell(new Cell().Add(text));
    public Table AddHeaderCell(IBlockElement e) => AddHeaderCell(new Cell().Add(e));
    public Table AddFooterCell(Cell cell) => Place(Footer, cell);
    public Table AddFooterCell(string text) => AddFooterCell(new Cell().Add(text));
    public Table AddFooterCell(IBlockElement e) => AddFooterCell(new Cell().Add(e));

    /// <summary>Starts a new row even if the current one is not full.</summary>
    public Table StartNewRow()
    {
        if (_cursor.TryGetValue(Body, out var c) && c.col > 0) _cursor[Body] = (c.row + 1, 0, c.occ);
        return this;
    }

    private Table Place(List<Cell> section, Cell cell)
    {
        if (!_cursor.TryGetValue(section, out var cur)) cur = (0, 0, new List<bool[]>());
        var (row, col, occ) = cur;
        bool[] Row(int r) { while (occ.Count <= r) occ.Add(new bool[NumColumns]); return occ[r]; }
        while (true)
        {
            if (col >= NumColumns) { row++; col = 0; }
            if (!Row(row)[col]) break;
            col++;
        }
        int colspan = Math.Min(cell.GetColspan(), NumColumns - col);
        for (int r = row; r < row + cell.GetRowspan(); r++)
            for (int c = col; c < col + colspan; c++) Row(r)[c] = true;
        cell.Row = row; cell.Col = col;
        EffectiveColspan[cell] = colspan;
        section.Add(cell);
        _cursor[section] = (row, col + colspan, occ);
        return this;
    }

    internal readonly Dictionary<Cell, int> EffectiveColspan = new(ReferenceEqualityComparer.Instance);
}

/// <summary>A flex item: a block box with its flex properties.</summary>
internal sealed class FlexItem
{
    public IBlockElement El = null!;
    public float Grow, Shrink = 1;
    /// <summary>flex-basis (null = auto: the item's width/height or its content size).</summary>
    public UnitValue? Basis;
    /// <summary>Padding and borders added to a percentage basis (content-box sizing).</summary>
    public float BasisExtra;
    public string? AlignSelf;
    public bool AutoStart, AutoEnd;   // margin auto on the main axis (start / end side)
    public int Order;
}

/// <summary>CSS flex container (display: flex): rows or columns of items, wrapping, growing and shrinking.</summary>
internal sealed class FlexContainer : BlockElement<FlexContainer>
{
    public readonly List<FlexItem> Items = new();
    public bool Column, Reverse, Wrap, WrapReverse;
    public string Justify = "flex-start", AlignItems = "stretch", AlignContent = "normal";
    public float RowGap, ColumnGap;
    public FlexContainer Add(FlexItem item) { Items.Add(item); Children.Add(item.El); return this; }
}

/// <summary>A grid track size: a length, a percentage, a fraction, or content based (auto / min-content / max-content), optionally minmax().</summary>
internal sealed class GridTrack
{
    public float? Length;      // points
    public float? Percent;
    public float Fr;
    public string? Keyword;    // auto, min-content, max-content
    public GridTrack? Min, Max; // minmax(min, max)
    public float? FitContent;
    public bool IsFlexible => Fr > 0 || Max?.Fr > 0;
}

/// <summary>A grid item and its placement (1-based lines; null = auto).</summary>
internal sealed class GridItem
{
    public IBlockElement El = null!;
    public int? ColStart, ColEnd, RowStart, RowEnd;
    public int ColSpan = 1, RowSpan = 1;
    public string? Area;
    public string? JustifySelf, AlignSelf;
}

/// <summary>CSS grid container (display: grid).</summary>
internal sealed class GridContainer : BlockElement<GridContainer>
{
    public readonly List<GridItem> Items = new();
    public readonly List<GridTrack> Columns = new(), Rows = new();
    /// <summary>repeat(auto-fill | auto-fit, track): repeated as often as it fits (inserted at <see cref="AutoRepeatAt"/>).</summary>
    public GridTrack? AutoRepeat;
    public int AutoRepeatAt;
    public GridTrack AutoRowTrack = new() { Keyword = "auto" };
    public List<string[]>? Areas;
    public bool FlowColumn;
    public float RowGap, ColumnGap;
    public string JustifyItems = "stretch", AlignItems = "stretch";
    public GridContainer Add(GridItem item) { Items.Add(item); Children.Add(item.El); return this; }
}

/// <summary>Multi-column layout of a block: column count and/or width, gap and rule.</summary>
internal sealed class ColumnSettings
{
    public int? Count;
    public float? Width;
    public float Gap;
    public Borders.Border? Rule;
    /// <summary>column-fill: balance (default) or auto (fill columns in order).</summary>
    public bool Balance = true;
    /// <summary>Margins at the top of a column are kept after a column break (pdfHTML).</summary>
    public bool KeepMargins;
}
