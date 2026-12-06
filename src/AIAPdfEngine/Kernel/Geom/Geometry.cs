namespace AIAPdfEngine.Kernel.Geom;

/// <summary>Axis aligned rectangle in PDF user space (origin bottom-left).</summary>
public class Rectangle
{
    protected float x, y, width, height;

    public Rectangle(float x, float y, float width, float height)
    {
        this.x = x; this.y = y; this.width = width; this.height = height;
    }
    public Rectangle(float width, float height) : this(0, 0, width, height) { }
    public Rectangle(Rectangle r) : this(r.x, r.y, r.width, r.height) { }

    public float GetX() => x;
    public float GetY() => y;
    public float GetWidth() => width;
    public float GetHeight() => height;
    public float GetLeft() => x;
    public float GetBottom() => y;
    public float GetRight() => x + width;
    public float GetTop() => y + height;
    public Rectangle SetX(float v) { x = v; return this; }
    public Rectangle SetY(float v) { y = v; return this; }
    public Rectangle SetWidth(float v) { width = v; return this; }
    public Rectangle SetHeight(float v) { height = v; return this; }
    public Rectangle MoveRight(float d) { x += d; return this; }
    public Rectangle MoveUp(float d) { y += d; return this; }
    public Rectangle MoveDown(float d) { y -= d; return this; }
    public Rectangle MoveLeft(float d) { x -= d; return this; }
    public Rectangle ApplyMargins(float top, float right, float bottom, float left, bool reverse = false)
    {
        float s = reverse ? -1 : 1;
        x += left * s; y += bottom * s; width -= (left + right) * s; height -= (top + bottom) * s;
        return this;
    }
    public bool Contains(float px, float py) => px >= x && px <= x + width && py >= y && py <= y + height;
    public Rectangle Clone() => new(this);
    public override string ToString() => $"Rectangle({x}, {y}, {width}, {height})";
}

/// <summary>Standard page sizes in points (1/72 inch).</summary>
public class PageSize : Rectangle
{
    public static readonly PageSize A0 = new(2384, 3370), A1 = new(1684, 2384), A2 = new(1190, 1684), A3 = new(842, 1190),
        A4 = new(595, 842), A5 = new(420, 595), A6 = new(298, 420), A7 = new(210, 298), A8 = new(148, 210),
        B4 = new(709, 1001), B5 = new(499, 709), LETTER = new(612, 792), LEGAL = new(612, 1008),
        TABLOID = new(792, 1224), LEDGER = new(1224, 792), EXECUTIVE = new(522, 756);

    public static PageSize Default => A4;

    public PageSize(float width, float height) : base(0, 0, width, height) { }
    public PageSize(Rectangle r) : base(r.GetX(), r.GetY(), r.GetWidth(), r.GetHeight()) { }

    /// <summary>Returns a landscape copy (width and height swapped).</summary>
    public PageSize Rotate() => new(height, width);
}

/// <summary>Affine transformation matrix [a b c d e f].</summary>
public readonly record struct AffineTransform(double A, double B, double C, double D, double E, double F)
{
    public static AffineTransform Identity => new(1, 0, 0, 1, 0, 0);
    public static AffineTransform Translate(double x, double y) => new(1, 0, 0, 1, x, y);
    public static AffineTransform Scale(double sx, double sy) => new(sx, 0, 0, sy, 0, 0);
    public static AffineTransform Rotation(double radians)
    {
        double c = Math.Cos(radians), s = Math.Sin(radians);
        return new(c, s, -s, c, 0, 0);
    }
    /// <summary>this * other (apply this first, then other).</summary>
    public AffineTransform Multiply(AffineTransform o) => new(
        A * o.A + B * o.C, A * o.B + B * o.D,
        C * o.A + D * o.C, C * o.B + D * o.D,
        E * o.A + F * o.C + o.E, E * o.B + F * o.D + o.F);
    public (double x, double y) Transform(double x, double y) => (A * x + C * y + E, B * x + D * y + F);
}
