namespace AIAPdfEngine.Layout;

public enum KhmerLineBreakMode
{
    /// <summary>
    /// Lines break between Khmer words found with ICU's Khmer dictionary – like Chrome and iText (default). A word wider
    /// than the line is split between syllables.
    /// </summary>
    Dictionary,
    /// <summary>Lines may break between any two Khmer syllables (fills lines more, but splits words).</summary>
    SyllableBoundaries,
    /// <summary>Lines break only at spaces and ZERO WIDTH SPACE (U+200B) – use when the text marks word boundaries with U+200B.</summary>
    SpacesOnly
}

/// <summary>Global line-breaking options of the layout engine.</summary>
public static class TextBreaking
{
    public static KhmerLineBreakMode KhmerLineBreaking { get; set; } = KhmerLineBreakMode.Dictionary;
}
