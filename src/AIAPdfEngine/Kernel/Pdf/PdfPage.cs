using AIAPdfEngine.Kernel.Geom;
using AIAPdfEngine.Kernel.Pdf.Annot;

namespace AIAPdfEngine.Kernel.Pdf;

/// <summary>A single page of a <see cref="PdfDocument"/>.</summary>
public class PdfPage
{
    private readonly PdfDocument _doc;
    private readonly bool _fromReader;
    private bool _wrappedOriginal;
    internal PdfDictionary Dictionary { get; }
    internal readonly List<(PdfStream stream, MemoryStream buffer)> PendingStreams = new();

    internal PdfPage(PdfDocument doc, PdfDictionary dict, bool fromReader)
    {
        _doc = doc;
        Dictionary = dict;
        _fromReader = fromReader;
    }

    public PdfDictionary GetPdfObject() => Dictionary;
    public PdfDocument GetDocument() => _doc;

    public Rectangle GetMediaBox() => Dictionary.GetAsArray(PdfName.MediaBox)?.ToRectangle() ?? PageSize.A4;
    public Rectangle GetCropBox() => Dictionary.GetAsArray(PdfName.CropBox)?.ToRectangle() ?? GetMediaBox();
    public PdfPage SetMediaBox(Rectangle r) { Dictionary.Put(PdfName.MediaBox, new PdfArray(r)); return this; }
    public PdfPage SetCropBox(Rectangle r) { Dictionary.Put(PdfName.CropBox, new PdfArray(r)); return this; }

    /// <summary>The visible page area (crop box).</summary>
    public Rectangle GetPageSize() => GetCropBox();

    public Rectangle GetPageSizeWithRotation()
    {
        var r = GetPageSize();
        int rot = GetRotation();
        return rot % 180 == 0 ? r : new Rectangle(r.GetY(), r.GetX(), r.GetHeight(), r.GetWidth());
    }

    public int GetRotation()
    {
        int r = Dictionary.GetAsInt(PdfName.Rotate) ?? 0;
        r %= 360;
        return r < 0 ? r + 360 : r;
    }
    public PdfPage SetRotation(int degrees) { Dictionary.Put(PdfName.Rotate, new PdfNumber(degrees)); return this; }

    public PdfResources GetResources()
    {
        var res = Dictionary.GetAsDictionary(PdfName.Resources);
        if (res == null) { res = new PdfDictionary(); Dictionary.Put(PdfName.Resources, res); }
        return new PdfResources(res);
    }

    /// <summary>Creates a new content stream drawn after (on top of) the existing content.</summary>
    public PdfStream NewContentStreamAfter() => NewContentStream(after: true);
    /// <summary>Creates a new content stream drawn before (under) the existing content.</summary>
    public PdfStream NewContentStreamBefore() => NewContentStream(after: false);

    internal MemoryStream GetBuffer(PdfStream s) => PendingStreams.First(p => ReferenceEquals(p.stream, s)).buffer;

    private PdfStream NewContentStream(bool after)
    {
        var contents = Dictionary.Get(PdfName.Contents);
        PdfArray arr;
        if (contents is PdfArray a) arr = a;
        else
        {
            arr = new PdfArray();
            if (contents is PdfStream single) arr.Add(single);
            Dictionary.Put(PdfName.Contents, arr);
        }
        if (_fromReader && !_wrappedOriginal && arr.Size() > 0)
        {
            // Protect new content from graphics state left over by the original content.
            _wrappedOriginal = true;
            var q = new PdfStream(System.Text.Encoding.ASCII.GetBytes("q\n"), false).MakeIndirect();
            var bigQ = new PdfStream(System.Text.Encoding.ASCII.GetBytes("\nQ\n"), false).MakeIndirect();
            arr.Add(0, q);
            arr.Add(bigQ);
        }
        var s = new PdfStream().MakeIndirect();
        if (after) arr.Add(s); else arr.Add(0, s);
        PendingStreams.Add((s, new MemoryStream()));
        return s;
    }

    /// <summary>Returns the decoded, concatenated content stream bytes of the page.</summary>
    public byte[] GetContentBytes()
    {
        var ms = new MemoryStream();
        var contents = Dictionary.Get(PdfName.Contents);
        IEnumerable<PdfStream> streams = contents is PdfArray a ? a.Items.OfType<PdfStream>() : contents is PdfStream s ? new[] { s } : Array.Empty<PdfStream>();
        foreach (var st in streams)
        {
            var pending = PendingStreams.FirstOrDefault(p => ReferenceEquals(p.stream, st));
            var b = pending.buffer != null ? pending.buffer.ToArray() : st.GetBytes();
            ms.Write(b);
            ms.WriteByte((byte)'\n');
        }
        return ms.ToArray();
    }

    // ---- annotations ------------------------------------------------------------------------------

    public PdfPage AddAnnotation(PdfAnnotation annotation)
    {
        var annots = Dictionary.GetAsArray(PdfName.Annots);
        if (annots == null) { annots = new PdfArray(); Dictionary.Put(PdfName.Annots, annots); }
        var obj = annotation.GetPdfObject();
        obj.MakeIndirect();
        obj.Put(PdfName.P, Dictionary);
        annots.Add(obj);
        return this;
    }

    public IList<PdfDictionary> GetAnnotations() =>
        Dictionary.GetAsArray(PdfName.Annots)?.Items.OfType<PdfDictionary>().ToList() ?? new List<PdfDictionary>();

    /// <summary>Copies this page into another document and appends it there.</summary>
    public PdfPage CopyTo(PdfDocument target) => target.AddPageDictionary(new ObjectCopier().CopyPage(Dictionary));

    /// <summary>
    /// Copies the page's content and resources into a form XObject that can be drawn on a page of another (or the same)
    /// document, like iText's <c>CopyAsFormXObject</c>. The form's bounding box is the page's crop box; annotations are
    /// not copied.
    /// </summary>
    public Canvas.PdfFormXObject CopyAsFormXObject(PdfDocument toDocument)
    {
        var copier = new ObjectCopier();
        var form = new PdfStream(GetContentBytes());
        form.Put(PdfName.Type, PdfName.XObject);
        form.Put(PdfName.Subtype, PdfName.Form);
        form.Put(PdfName.BBox, new PdfArray(GetCropBox()));
        // resources may be inherited from the page tree
        PdfDictionary? res = null;
        for (var d = Dictionary; d != null && res == null; d = d.GetAsDictionary(PdfName.Parent)) res = d.GetAsDictionary(PdfName.Resources);
        form.Put(PdfName.Resources, res == null ? new PdfDictionary() : copier.Copy(res));
        return new Canvas.PdfFormXObject(form);
    }

    internal void FinishForWrite()
    {
        bool compress = _doc.GetWriter()?.CompressContent ?? true;
        foreach (var (stream, buffer) in PendingStreams) stream.SetData(buffer.ToArray(), compress);
        PendingStreams.Clear();
        if (!Dictionary.ContainsKey(PdfName.Contents)) Dictionary.Put(PdfName.Contents, new PdfStream(Array.Empty<byte>(), false).MakeIndirect());
    }
}

/// <summary>Wrapper around a page / form XObject resource dictionary.</summary>
public class PdfResources
{
    private readonly PdfDictionary _dict;
    public PdfResources(PdfDictionary dict) => _dict = dict;
    public PdfDictionary GetPdfObject() => _dict;

    internal PdfName AddResource(PdfName category, string prefix, PdfObject obj)
    {
        var cat = _dict.GetAsDictionary(category);
        if (cat == null) { cat = new PdfDictionary(); _dict.Put(category, cat); }
        foreach (var kv in cat.EntrySet())
            if (ReferenceEquals(kv.Value, obj)) return kv.Key;
        int i = cat.Size() + 1;
        while (cat.ContainsKey(new PdfName(prefix + i))) i++;
        var name = new PdfName(prefix + i);
        cat.Put(name, obj);
        return name;
    }

    public PdfName AddFont(PdfDocument doc, Font.PdfFont font) => AddResource(PdfName.Font, "F", font.GetPdfObject(doc));
    public PdfName AddImage(Canvas.PdfImageXObject image) => AddResource(PdfName.XObject, "Im", image.GetPdfObject());
    public PdfName AddForm(Canvas.PdfFormXObject form) => AddResource(PdfName.XObject, "Fm", form.GetPdfObject());
    public PdfName AddExtGState(Canvas.PdfExtGState gs) => AddResource(PdfName.ExtGState, "Gs", gs.GetPdfObject());
    public PdfName AddPattern(PdfObject pattern) => AddResource(new PdfName("Pattern"), "P", pattern);
    public PdfName AddShading(PdfObject shading) => AddResource(new PdfName("Shading"), "Sh", shading);
}

/// <summary>Document information dictionary (Title, Author, ...).</summary>
public class PdfDocumentInfo
{
    private readonly PdfDictionary _dict;
    internal PdfDocumentInfo(PdfDictionary dict) => _dict = dict;
    public PdfDictionary GetPdfObject() => _dict;

    private PdfDocumentInfo Set(string key, string value) { _dict.Put(key, new PdfString(value)); return this; }
    private string? Get(string key) => _dict.GetAsString(key)?.GetValue();

    public PdfDocumentInfo SetTitle(string v) => Set("Title", v);
    public PdfDocumentInfo SetAuthor(string v) => Set("Author", v);
    public PdfDocumentInfo SetSubject(string v) => Set("Subject", v);
    public PdfDocumentInfo SetKeywords(string v) => Set("Keywords", v);
    public PdfDocumentInfo SetCreator(string v) => Set("Creator", v);
    public PdfDocumentInfo SetProducer(string v) => Set("Producer", v);
    public PdfDocumentInfo SetMoreInfo(string key, string value) => Set(key, value);
    public PdfDocumentInfo SetCreationDate(DateTime d) { _dict.Put("CreationDate", new PdfString(FormatDate(d))); return this; }
    public PdfDocumentInfo SetModDate(DateTime d) { _dict.Put("ModDate", new PdfString(FormatDate(d))); return this; }
    public string? GetTitle() => Get("Title");
    public string? GetAuthor() => Get("Author");
    public string? GetSubject() => Get("Subject");
    public string? GetKeywords() => Get("Keywords");
    public string? GetCreator() => Get("Creator");
    public string? GetProducer() => Get("Producer");
    public string? GetMoreInfo(string key) => Get(key);

    internal static string FormatDate(DateTime d)
    {
        var off = TimeZoneInfo.Local.GetUtcOffset(d);
        string sign = off < TimeSpan.Zero ? "-" : "+";
        off = off.Duration();
        return $"D:{d:yyyyMMddHHmmss}{sign}{off.Hours:D2}'{off.Minutes:D2}'";
    }
}

/// <summary>Deep-copies object graphs (used for page import / merging).</summary>
internal sealed class ObjectCopier
{
    private readonly Dictionary<PdfObject, PdfObject> _map = new(ReferenceEqualityComparer.Instance);

    public PdfDictionary CopyPage(PdfDictionary page)
    {
        var copy = new PdfDictionary().MakeIndirect();
        _map[page] = copy;
        foreach (var kv in page.EntrySet())
        {
            if (kv.Key.Value == "Parent" || kv.Key.Value == "StructParents" || kv.Key.Value == "B") continue;
            if (kv.Key.Value == "Annots" && kv.Value is PdfArray annots)
            {
                var na = new PdfArray();
                foreach (var a in annots.OfType<PdfDictionary>())
                {
                    // Drop links pointing inside the source document (their targets don't exist in the destination).
                    if (a.GetAsName(PdfName.Subtype)?.Value == "Link" && (a.ContainsKey(PdfName.Dest) || a.GetAsDictionary(PdfName.A)?.GetAsName(PdfName.S)?.Value == "GoTo")) continue;
                    if (a.GetAsName(PdfName.Subtype)?.Value == "Widget" || a.ContainsKey(new PdfName("FT"))) continue; // form fields are not merged
                    var ca = (PdfDictionary)Copy(a);
                    ca.Put(PdfName.P, copy);
                    na.Add(ca);
                }
                if (na.Size() > 0) copy.Put(kv.Key, na);
                continue;
            }
            copy.Put(kv.Key, Copy(kv.Value));
        }
        return copy;
    }

    public PdfObject Copy(PdfObject o)
    {
        if (_map.TryGetValue(o, out var existing)) return existing;
        PdfObject result;
        switch (o)
        {
            case PdfStream s:
            {
                var ns = new PdfStream();
                _map[o] = ns;
                foreach (var kv in s.EntrySet())
                {
                    if (kv.Key.Value == "Parent" || kv.Key.Value == "P") continue;
                    ns.Put(kv.Key, Copy(kv.Value));
                }
                ns.SetEncodedBytes(s.GetEncodedBytes());
                result = ns;
                break;
            }
            case PdfDictionary d:
            {
                if (d.GetAsName(PdfName.Type)?.Value is "Page" or "Pages") return PdfNull.Instance;
                var nd = new PdfDictionary();
                if (o.IndirectFlag) _map[o] = nd;
                foreach (var kv in d.EntrySet())
                {
                    if (kv.Key.Value == "Parent" || kv.Key.Value == "P") continue;
                    nd.Put(kv.Key, Copy(kv.Value));
                }
                result = nd;
                break;
            }
            case PdfArray a:
            {
                var na = new PdfArray();
                if (o.IndirectFlag) _map[o] = na;
                foreach (var it in a) na.Add(Copy(it));
                result = na;
                break;
            }
            default:
                return o.IndirectFlag ? Clone(o) : o; // immutable primitives can be shared
        }
        result.IndirectFlag = o.IndirectFlag;
        return result;
    }

    private static PdfObject Clone(PdfObject o) => o switch
    {
        PdfNumber n => new PdfNumber(n.Value) { IndirectFlag = true },
        PdfString s => new PdfString(s.GetValueBytes(), s.Hex) { IndirectFlag = true },
        _ => o
    };
}
