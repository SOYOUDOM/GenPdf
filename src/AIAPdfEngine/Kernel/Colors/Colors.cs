namespace AIAPdfEngine.Kernel.Colors;

/// <summary>Base color type. Components are in the range 0..1.</summary>
public abstract class Color
{
    protected readonly float[] colorValue;
    protected Color(params float[] values) => colorValue = values;
    public float[] GetColorValue() => (float[])colorValue.Clone();
    internal abstract string FillOperator { get; }
    internal abstract string StrokeOperator { get; }

    internal string ToFillOp() => string.Join(" ", colorValue.Select(v => Pdf.PdfNumber.Format(v))) + " " + FillOperator;
    internal string ToStrokeOp() => string.Join(" ", colorValue.Select(v => Pdf.PdfNumber.Format(v))) + " " + StrokeOperator;

    /// <summary>Converts to RGB (0..1) for places that need a uniform model (e.g. form appearance /MK).</summary>
    public abstract (float r, float g, float b) ToRgb();

    public override bool Equals(object? obj) => obj is Color c && c.GetType() == GetType() && c.colorValue.SequenceEqual(colorValue);
    public override int GetHashCode() => colorValue.Aggregate(GetType().GetHashCode(), (h, v) => h * 31 + v.GetHashCode());
}

public class DeviceRgb : Color
{
    public DeviceRgb(int r, int g, int b) : base(Clamp(r / 255f), Clamp(g / 255f), Clamp(b / 255f)) { }
    public DeviceRgb(float r, float g, float b) : base(Clamp(r), Clamp(g), Clamp(b)) { }
    public DeviceRgb() : this(0f, 0f, 0f) { }
    internal override string FillOperator => "rg";
    internal override string StrokeOperator => "RG";
    public override (float r, float g, float b) ToRgb() => (colorValue[0], colorValue[1], colorValue[2]);

    /// <summary>Parses "#RRGGBB" or "RRGGBB".</summary>
    public static DeviceRgb FromHex(string hex)
    {
        hex = hex.TrimStart('#');
        if (hex.Length == 3) hex = string.Concat(hex.Select(c => $"{c}{c}"));
        int v = Convert.ToInt32(hex, 16);
        return new DeviceRgb((v >> 16) & 255, (v >> 8) & 255, v & 255);
    }
    internal static float Clamp(float v) => v < 0 ? 0 : v > 1 ? 1 : v;
}

public class DeviceCmyk : Color
{
    public DeviceCmyk(int c, int m, int y, int k) : base(c / 100f, m / 100f, y / 100f, k / 100f) { }
    public DeviceCmyk(float c, float m, float y, float k) : base(DeviceRgb.Clamp(c), DeviceRgb.Clamp(m), DeviceRgb.Clamp(y), DeviceRgb.Clamp(k)) { }
    internal override string FillOperator => "k";
    internal override string StrokeOperator => "K";
    public override (float r, float g, float b) ToRgb()
    {
        float k = colorValue[3];
        return ((1 - colorValue[0]) * (1 - k), (1 - colorValue[1]) * (1 - k), (1 - colorValue[2]) * (1 - k));
    }
    public static readonly DeviceCmyk CYAN = new(100, 0, 0, 0), MAGENTA = new(0, 100, 0, 0), YELLOW = new(0, 0, 100, 0), BLACK = new(0, 0, 0, 100);
}

public class DeviceGray : Color
{
    public DeviceGray(float value) : base(DeviceRgb.Clamp(value)) { }
    public DeviceGray() : this(0f) { }
    internal override string FillOperator => "g";
    internal override string StrokeOperator => "G";
    public override (float r, float g, float b) ToRgb() => (colorValue[0], colorValue[0], colorValue[0]);
    public static readonly DeviceGray WHITE = new(1f), GRAY = new(0.5f), BLACK = new(0f);
}

public static class ColorConstants
{
    public static readonly Color BLACK = new DeviceRgb(0, 0, 0);
    public static readonly Color WHITE = new DeviceRgb(255, 255, 255);
    public static readonly Color RED = new DeviceRgb(255, 0, 0);
    public static readonly Color GREEN = new DeviceRgb(0, 255, 0);
    public static readonly Color BLUE = new DeviceRgb(0, 0, 255);
    public static readonly Color YELLOW = new DeviceRgb(255, 255, 0);
    public static readonly Color CYAN = new DeviceRgb(0, 255, 255);
    public static readonly Color MAGENTA = new DeviceRgb(255, 0, 255);
    public static readonly Color ORANGE = new DeviceRgb(255, 200, 0);
    public static readonly Color PINK = new DeviceRgb(255, 175, 175);
    public static readonly Color GRAY = new DeviceRgb(128, 128, 128);
    public static readonly Color LIGHT_GRAY = new DeviceRgb(192, 192, 192);
    public static readonly Color DARK_GRAY = new DeviceRgb(64, 64, 64);
}
