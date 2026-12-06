using AIAPdfEngine.Kernel.Colors;
using AIAPdfEngine.Kernel.Geom;

namespace AIAPdfEngine.Kernel.Events
{
    using AIAPdfEngine.Kernel.Pdf;

    public interface IEventHandler
    {
        void HandleEvent(Event currentEvent);
    }

    public abstract class Event
    {
        protected readonly string type;
        protected Event(string type) => this.type = type;
        public string GetEventType() => type;
    }

    public class PdfDocumentEvent : Event
    {
        public const string START_PAGE = "StartPdfPage";
        public const string END_PAGE = "EndPdfPage";
        public const string INSERT_PAGE = "InsertPdfPage";
        public const string END_DOCUMENT = "EndDocument";

        private readonly PdfDocument _doc;
        private readonly PdfPage? _page;
        public PdfDocumentEvent(string type, PdfDocument doc, PdfPage? page) : base(type) { _doc = doc; _page = page; }
        public PdfDocument GetDocument() => _doc;
        public PdfPage GetPage() => _page ?? throw new InvalidOperationException("This event has no page.");
    }

    internal sealed class DelegateEventHandler : IEventHandler
    {
        private readonly Action<PdfDocumentEvent> _a;
        public DelegateEventHandler(Action<PdfDocumentEvent> a) => _a = a;
        public void HandleEvent(Event e) => _a((PdfDocumentEvent)e);
    }
}

namespace AIAPdfEngine.Kernel.Pdf.Navigation
{
    public abstract class PdfDestination
    {
        public abstract PdfObject GetPdfObject();
    }

    /// <summary>Destination pointing directly to a page ([page /XYZ left top zoom], [page /Fit], ...).</summary>
    public class PdfExplicitDestination : PdfDestination
    {
        private readonly PdfArray _array;
        private PdfExplicitDestination(PdfArray a) => _array = a;
        public override PdfObject GetPdfObject() => _array;

        public static PdfExplicitDestination CreateFit(PdfPage page) =>
            new(new PdfArray().Add(page.GetPdfObject()).Add(new PdfName("Fit")));
        public static PdfExplicitDestination CreateFitH(PdfPage page, float top) =>
            new(new PdfArray().Add(page.GetPdfObject()).Add(new PdfName("FitH")).Add(new PdfNumber(top)));
        public static PdfExplicitDestination CreateXYZ(PdfPage page, float left, float top, float zoom) =>
            new(new PdfArray().Add(page.GetPdfObject()).Add(new PdfName("XYZ")).Add(new PdfNumber(left)).Add(new PdfNumber(top)).Add(new PdfNumber(zoom)));
        public static PdfExplicitDestination CreateFitR(PdfPage page, float left, float bottom, float right, float top) =>
            new(new PdfArray().Add(page.GetPdfObject()).Add(new PdfName("FitR")).Add(new PdfNumber(left)).Add(new PdfNumber(bottom)).Add(new PdfNumber(right)).Add(new PdfNumber(top)));
    }

    /// <summary>Named destination (resolved through the document's /Dests name tree).</summary>
    public class PdfStringDestination : PdfDestination
    {
        private readonly string _name;
        public PdfStringDestination(string name) => _name = name;
        public override PdfObject GetPdfObject() => new PdfString(_name);
    }

    public class PdfAction
    {
        private readonly PdfDictionary _dict;
        private PdfAction(PdfDictionary d) => _dict = d;
        public PdfDictionary GetPdfObject() => _dict;

        public static PdfAction CreateURI(string uri) =>
            new(new PdfDictionary().Put(PdfName.Type, new PdfName("Action")).Put(PdfName.S, PdfName.URI).Put(PdfName.URI, new PdfString(System.Text.Encoding.ASCII.GetBytes(uri))));
        public static PdfAction CreateGoTo(PdfDestination dest) =>
            new(new PdfDictionary().Put(PdfName.Type, new PdfName("Action")).Put(PdfName.S, PdfName.GoTo).Put("D", dest.GetPdfObject()));
        public static PdfAction CreateGoTo(string namedDestination) => CreateGoTo(new PdfStringDestination(namedDestination));
        public static PdfAction CreateJavaScript(string js) =>
            new(new PdfDictionary().Put(PdfName.Type, new PdfName("Action")).Put(PdfName.S, new PdfName("JavaScript")).Put(new PdfName("JS"), new PdfString(js)));
        public static PdfAction CreateNamed(string name) =>
            new(new PdfDictionary().Put(PdfName.Type, new PdfName("Action")).Put(PdfName.S, new PdfName("Named")).Put(PdfName.N, new PdfName(name)));
        public static PdfAction CreateLaunch(string file) =>
            new(new PdfDictionary().Put(PdfName.Type, new PdfName("Action")).Put(PdfName.S, new PdfName("Launch")).Put(new PdfName("F"), new PdfString(file)));
    }

    /// <summary>A bookmark. The root is obtained with <see cref="PdfDocument.GetOutlines"/>.</summary>
    public class PdfOutline
    {
        private readonly PdfDocument _doc;
        private readonly List<PdfOutline> _children = new();
        private PdfObject? _dest, _action;
        private Color? _color;
        private int _style;
        private bool _open = true;
        public string Title { get; private set; }
        public PdfOutline? Parent { get; private set; }

        internal PdfOutline(PdfDocument doc, string title = "Outlines", PdfOutline? parent = null)
        {
            _doc = doc; Title = title; Parent = parent;
        }

        public PdfOutline AddOutline(string title, int position = -1)
        {
            var o = new PdfOutline(_doc, title, this);
            if (position < 0 || position > _children.Count) _children.Add(o); else _children.Insert(position, o);
            return o;
        }

        public PdfOutline AddDestination(PdfDestination dest) { _dest = dest.GetPdfObject(); return this; }
        public PdfOutline AddAction(PdfAction action) { _action = action.GetPdfObject(); return this; }
        public PdfOutline SetColor(Color c) { _color = c; return this; }
        /// <summary>Style flags: 1 = italic, 2 = bold.</summary>
        public PdfOutline SetStyle(int style) { _style = style; return this; }
        public PdfOutline SetOpen(bool open) { _open = open; return this; }
        public PdfOutline SetTitle(string t) { Title = t; return this; }
        public IList<PdfOutline> GetAllChildren() => _children;
        internal PdfObject? RawDestination => _dest ?? (_action as PdfDictionary)?.Get("D");
        public bool HasChildren() => _children.Count > 0;
        public void RemoveOutline() => Parent?._children.Remove(this);

        public const int FLAG_ITALIC = 1, FLAG_BOLD = 2;

        internal void LoadExisting(PdfDictionary root)
        {
            var item = root.GetAsDictionary(PdfName.First);
            var guard = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
            while (item != null && guard.Add(item))
            {
                var child = AddOutline(item.GetAsString(PdfName.Title)?.GetValue() ?? "");
                child._dest = item.Get(PdfName.Dest);
                child._action = item.Get(PdfName.A);
                child._style = item.GetAsInt(new PdfName("F")) ?? 0;
                child._open = (item.GetAsInt(PdfName.Count) ?? 0) >= 0;
                child.LoadExisting(item);
                item = item.GetAsDictionary(PdfName.Next);
            }
        }

        internal PdfDictionary Build()
        {
            var d = new PdfDictionary().MakeIndirect();
            d.Put(PdfName.Type, PdfName.Outlines);
            BuildChildren(d);
            return d;
        }

        private int BuildChildren(PdfDictionary self)
        {
            if (_children.Count == 0) return 0;
            var dicts = _children.Select(_ => new PdfDictionary().MakeIndirect()).ToList();
            int visible = 0;
            for (int i = 0; i < _children.Count; i++)
            {
                var c = _children[i];
                var cd = dicts[i];
                cd.Put(PdfName.Title, new PdfString(c.Title));
                cd.Put(PdfName.Parent, self);
                if (i > 0) cd.Put(PdfName.Prev, dicts[i - 1]);
                if (i < dicts.Count - 1) cd.Put(PdfName.Next, dicts[i + 1]);
                if (c._dest != null) cd.Put(PdfName.Dest, c._dest);
                if (c._action != null) cd.Put(PdfName.A, c._action);
                if (c._color != null) { var (r, g, b) = c._color.ToRgb(); cd.Put("C", new PdfArray(r, g, b)); }
                if (c._style != 0) cd.Put("F", new PdfNumber(c._style));
                int sub = c.BuildChildren(cd);
                if (sub > 0) cd.Put(PdfName.Count, new PdfNumber(c._open ? sub : -sub));
                visible += 1 + (c._open ? sub : 0);
            }
            self.Put(PdfName.First, dicts[0]);
            self.Put(PdfName.Last, dicts[^1]);
            if (Parent == null) self.Put(PdfName.Count, new PdfNumber(visible));
            return visible;
        }
    }
}

namespace AIAPdfEngine.Kernel.Pdf.Annot
{
    using AIAPdfEngine.Kernel.Pdf.Navigation;

    public abstract class PdfAnnotation
    {
        protected readonly PdfDictionary dict;
        protected PdfAnnotation(PdfName subtype, Rectangle rect)
        {
            dict = new PdfDictionary();
            dict.Put(PdfName.Type, PdfName.Annot);
            dict.Put(PdfName.Subtype, subtype);
            dict.Put(PdfName.Rect, new PdfArray(rect));
        }
        protected PdfAnnotation(PdfDictionary d) => dict = d;
        public PdfDictionary GetPdfObject() => dict;
        public PdfAnnotation SetContents(string text) { dict.Put(PdfName.Contents, new PdfString(text)); return this; }
        public PdfAnnotation SetColor(Color c) { var (r, g, b) = c.ToRgb(); dict.Put("C", new PdfArray(r, g, b)); return this; }
        public PdfAnnotation SetFlags(int flags) { dict.Put("F", new PdfNumber(flags)); return this; }
        public PdfAnnotation SetTitle(string title) { dict.Put("T", new PdfString(title)); return this; }
        /// <summary>Sets a [hRadius vRadius width] border; [0 0 0] hides it.</summary>
        public PdfAnnotation SetBorder(float width) { dict.Put(PdfName.Border, new PdfArray(0, 0, width)); return this; }
        public PdfAnnotation SetNormalAppearance(PdfStream appearance) { dict.Put(PdfName.AP, new PdfDictionary().Put(PdfName.N, appearance)); return this; }

        public const int PRINT = 4, HIDDEN = 2, NO_ZOOM = 8, NO_ROTATE = 16, READ_ONLY = 64, LOCKED = 128;
    }

    public class PdfLinkAnnotation : PdfAnnotation
    {
        public PdfLinkAnnotation(Rectangle rect) : base(PdfName.Link, rect) { SetBorder(0); }
        public PdfLinkAnnotation SetAction(PdfAction action) { dict.Put(PdfName.A, action.GetPdfObject()); return this; }
        public PdfLinkAnnotation SetDestination(PdfDestination dest) { dict.Put(PdfName.Dest, dest.GetPdfObject()); return this; }
        /// <summary>Highlight mode: N (none), I (invert), O (outline), P (push).</summary>
        public PdfLinkAnnotation SetHighlightMode(string mode) { dict.Put("H", new PdfName(mode)); return this; }
    }

    /// <summary>A "sticky note".</summary>
    public class PdfTextAnnotation : PdfAnnotation
    {
        public PdfTextAnnotation(Rectangle rect) : base(new PdfName("Text"), rect) { }
        public PdfTextAnnotation SetOpen(bool open) { dict.Put("Open", new PdfBoolean(open)); return this; }
        /// <summary>Icon: Comment, Key, Note, Help, NewParagraph, Paragraph, Insert.</summary>
        public PdfTextAnnotation SetIconName(string name) { dict.Put("Name", new PdfName(name)); return this; }
    }

    public class PdfFreeTextAnnotation : PdfAnnotation
    {
        public PdfFreeTextAnnotation(Rectangle rect, string contents) : base(new PdfName("FreeText"), rect)
        {
            SetContents(contents);
            dict.Put("DA", new PdfString("/Helv 12 Tf 0 g"));
        }
    }

    /// <summary>Square / Circle markup annotations.</summary>
    public class PdfSquareAnnotation : PdfAnnotation
    {
        public PdfSquareAnnotation(Rectangle rect, bool circle = false) : base(new PdfName(circle ? "Circle" : "Square"), rect) { }
        public PdfSquareAnnotation SetInteriorColor(Color c) { var (r, g, b) = c.ToRgb(); dict.Put("IC", new PdfArray(r, g, b)); return this; }
    }

    /// <summary>Highlight / Underline / StrikeOut / Squiggly text markup.</summary>
    public class PdfTextMarkupAnnotation : PdfAnnotation
    {
        private PdfTextMarkupAnnotation(string subtype, Rectangle rect, float[] quadPoints) : base(new PdfName(subtype), rect)
        {
            dict.Put("QuadPoints", new PdfArray(quadPoints));
        }
        public static PdfTextMarkupAnnotation CreateHighLight(Rectangle rect, float[] quadPoints) => new("Highlight", rect, quadPoints);
        public static PdfTextMarkupAnnotation CreateUnderline(Rectangle rect, float[] quadPoints) => new("Underline", rect, quadPoints);
        public static PdfTextMarkupAnnotation CreateStrikeout(Rectangle rect, float[] quadPoints) => new("StrikeOut", rect, quadPoints);
    }

    public class PdfWidgetAnnotation : PdfAnnotation
    {
        public PdfWidgetAnnotation(Rectangle rect) : base(new PdfName("Widget"), rect) { SetFlags(PRINT); }
        internal PdfWidgetAnnotation(PdfDictionary d) : base(d) { }
    }
}
