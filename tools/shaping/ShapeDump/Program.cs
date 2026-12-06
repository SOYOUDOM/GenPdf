// Prints AIAPdfEngine shaping output in the same format as hb.py: gid:xAdvance:xOffset:yOffset per glyph, one line per input line.
using AIAPdfEngine.Kernel.Font;
using AIAPdfEngine.Kernel.Font.Shaping;

if (args.Length < 2) { Console.Error.WriteLine("usage: ShapeDump <font.ttf> <lines.txt>"); return 1; }
var font = new TrueTypeFont(File.ReadAllBytes(args[0]));
var sb = new System.Text.StringBuilder();
foreach (var line in File.ReadAllText(args[1]).Split('\n'))
{
    if (line.Length == 0) continue;
    sb.AppendLine(string.Join(' ', TextShaper.Shape(font, line).Select(g => $"{g.Gid}:{g.XAdvance}:{g.XOffset}:{g.YOffset}")));
}
Console.Write(sb.ToString());
return 0;
