namespace MiniPdf.Layout;

public enum KhmerLineBreakMode
{
    /// <summary>Lines may break between Khmer syllables (default; Khmer is usually written without spaces between words).</summary>
    SyllableBoundaries,
    /// <summary>Lines break only at spaces and ZERO WIDTH SPACE (U+200B) – use when the text marks word boundaries with U+200B.</summary>
    SpacesOnly
}

/// <summary>Global line-breaking options of the layout engine.</summary>
public static class TextBreaking
{
    public static KhmerLineBreakMode KhmerLineBreaking { get; set; } = KhmerLineBreakMode.SyllableBoundaries;
}
