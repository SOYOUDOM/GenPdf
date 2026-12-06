using AIAPdfEngine.Kernel.Colors;
using AIAPdfEngine.Kernel.Pdf.Canvas;

namespace AIAPdfEngine.Layout.Borders
{
    /// <summary>Base class for element borders.</summary>
    public abstract class Border
    {
        /// <summary>Use to remove a border: element.SetBorder(Border.NO_BORDER).</summary>
        public static readonly Border NO_BORDER = new NoBorder();

        protected Color color;
        protected float width;
        protected float opacity = 1f;

        protected Border(Color color, float width, float opacity = 1f) { this.color = color; this.width = width; this.opacity = opacity; }

        public float GetWidth() => width;
        public Color GetColor() => color;
        public float GetOpacity() => opacity;
        public abstract int GetBorderType();

        public const int SOLID = 0, DASHED = 1, DOTTED = 2, DOUBLE = 3, ROUND_DOTS = 4, GROOVE = 5, INSET = 6;

        /// <summary>Draws the border along the line (x1,y1)-(x2,y2).</summary>
        internal virtual void DrawLine(PdfCanvas canvas, float x1, float y1, float x2, float y2)
        {
            if (width <= 0) return;
            canvas.SaveState();
            if (opacity < 1) canvas.SetExtGState(new PdfExtGState().SetStrokeOpacity(opacity));
            canvas.SetStrokeColor(color).SetLineWidth(width);
            ApplyStyle(canvas);
            canvas.MoveTo(x1, y1).LineTo(x2, y2).Stroke();
            canvas.RestoreState();
        }

        /// <summary>Draws the border as a rounded rectangle outline (used with border radius).</summary>
        internal virtual void DrawRoundRect(PdfCanvas canvas, float x, float y, float w, float h, float r)
        {
            if (width <= 0) return;
            canvas.SaveState();
            if (opacity < 1) canvas.SetExtGState(new PdfExtGState().SetStrokeOpacity(opacity));
            canvas.SetStrokeColor(color).SetLineWidth(width);
            ApplyStyle(canvas);
            canvas.RoundRectangle(x, y, w, h, r).Stroke();
            canvas.RestoreState();
        }

        protected virtual void ApplyStyle(PdfCanvas canvas) { }

        private sealed class NoBorder : Border
        {
            public NoBorder() : base(ColorConstants.BLACK, 0) { }
            public override int GetBorderType() => -1;
            internal override void DrawLine(PdfCanvas c, float x1, float y1, float x2, float y2) { }
            internal override void DrawRoundRect(PdfCanvas c, float x, float y, float w, float h, float r) { }
        }
    }

    public class SolidBorder : Border
    {
        public SolidBorder(float width) : base(ColorConstants.BLACK, width) { }
        public SolidBorder(Color color, float width, float opacity = 1f) : base(color, width, opacity) { }
        public override int GetBorderType() => SOLID;
    }

    public class DashedBorder : Border
    {
        public DashedBorder(float width) : base(ColorConstants.BLACK, width) { }
        public DashedBorder(Color color, float width, float opacity = 1f) : base(color, width, opacity) { }
        public override int GetBorderType() => DASHED;
        protected override void ApplyStyle(PdfCanvas c) => c.SetLineDash(width * 5, width * 3, 0);
    }

    public class DottedBorder : Border
    {
        public DottedBorder(float width) : base(ColorConstants.BLACK, width) { }
        public DottedBorder(Color color, float width, float opacity = 1f) : base(color, width, opacity) { }
        public override int GetBorderType() => DOTTED;
        protected override void ApplyStyle(PdfCanvas c) => c.SetLineDash(width, width, 0);
    }

    public class RoundDotsBorder : Border
    {
        public RoundDotsBorder(float width) : base(ColorConstants.BLACK, width) { }
        public RoundDotsBorder(Color color, float width, float opacity = 1f) : base(color, width, opacity) { }
        public override int GetBorderType() => ROUND_DOTS;
        protected override void ApplyStyle(PdfCanvas c) => c.SetLineCapStyle(LineCapStyle.ROUND).SetLineDash(new[] { 0f, width * 2 }, 0);
    }

    public class DoubleBorder : Border
    {
        public DoubleBorder(float width) : base(ColorConstants.BLACK, width) { }
        public DoubleBorder(Color color, float width, float opacity = 1f) : base(color, width, opacity) { }
        public override int GetBorderType() => DOUBLE;
        internal override void DrawLine(PdfCanvas canvas, float x1, float y1, float x2, float y2)
        {
            if (width <= 0) return;
            float t = width / 3f;
            double len = Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1));
            if (len == 0) return;
            float nx = (float)(-(y2 - y1) / len * t), ny = (float)((x2 - x1) / len * t);
            canvas.SaveState().SetStrokeColor(color).SetLineWidth(t);
            canvas.MoveTo(x1 + nx, y1 + ny).LineTo(x2 + nx, y2 + ny).Stroke();
            canvas.MoveTo(x1 - nx, y1 - ny).LineTo(x2 - nx, y2 - ny).Stroke();
            canvas.RestoreState();
        }
    }
}

namespace AIAPdfEngine.Kernel.Pdf.Canvas.Draw
{
    /// <summary>Strategy used by LineSeparator (and tab leaders) to draw a horizontal line.</summary>
    public interface ILineDrawer
    {
        float GetLineWidth();
        ILineDrawer SetLineWidth(float w);
        Color GetColor();
        ILineDrawer SetColor(Color c);
        void Draw(PdfCanvas canvas, float x1, float x2, float y);
    }

    public class SolidLine : ILineDrawer
    {
        protected float lineWidth = 1;
        protected Color color = ColorConstants.BLACK;
        public SolidLine() { }
        public SolidLine(float width) { lineWidth = width; }
        public float GetLineWidth() => lineWidth;
        public ILineDrawer SetLineWidth(float w) { lineWidth = w; return this; }
        public Color GetColor() => color;
        public ILineDrawer SetColor(Color c) { color = c; return this; }
        public virtual void Draw(PdfCanvas canvas, float x1, float x2, float y)
        {
            canvas.SaveState().SetStrokeColor(color).SetLineWidth(lineWidth);
            Style(canvas);
            canvas.MoveTo(x1, y).LineTo(x2, y).Stroke().RestoreState();
        }
        protected virtual void Style(PdfCanvas c) { }
    }

    public class DashedLine : SolidLine
    {
        public DashedLine() { }
        public DashedLine(float width) : base(width) { }
        protected override void Style(PdfCanvas c) => c.SetLineDash(2, 2, 0);
    }

    public class DottedLine : SolidLine
    {
        private readonly float _gap = 4;
        public DottedLine() { }
        public DottedLine(float width, float gap = 4) : base(width) { _gap = gap; }
        protected override void Style(PdfCanvas c) => c.SetLineCapStyle(LineCapStyle.ROUND).SetLineDash(new[] { 0f, _gap }, _gap / 2);
    }
}
