using AIAPdfEngine.Kernel.Events;
using AIAPdfEngine.Kernel.Font;
using AIAPdfEngine.Kernel.Geom;
using AIAPdfEngine.Kernel.Pdf.Navigation;

namespace AIAPdfEngine.Kernel.Pdf;

/// <summary>
/// Main entry point of the kernel: a PDF document that is being created (with a <see cref="PdfWriter"/>),
/// read (with a <see cref="PdfReader"/>) or modified (reader + writer, "stamping mode").
/// </summary>
public class PdfDocument : IDisposable
{
    private readonly PdfWriter? _writer;
    private readonly PdfReader? _reader;
    private readonly PdfDictionary _catalog;
    private readonly PdfDictionary _pagesRoot;
    private readonly List<PdfPage> _pages = new();
    private readonly PdfDocumentInfo _info;
    private readonly Dictionary<string, List<IEventHandler>> _handlers = new();
    private readonly SortedDictionary<string, PdfObject> _namedDestinations = new(StringComparer.Ordinal);
    private PdfOutline? _outlines;
    private bool _closed;
    internal readonly List<PdfFont> Fonts = new();
    internal readonly List<Action> CloseHooks = new();
    private PageSize _defaultPageSize = PageSize.A4;

    public PdfDocument(PdfWriter writer)
    {
        _writer = writer;
        _catalog = new PdfDictionary().MakeIndirect();
        _catalog.Put(PdfName.Type, PdfName.Catalog);
        _pagesRoot = new PdfDictionary().MakeIndirect();
        _pagesRoot.Put(PdfName.Type, PdfName.Pages);
        _catalog.Put(PdfName.Pages, _pagesRoot);
        _info = new PdfDocumentInfo(new PdfDictionary().MakeIndirect());
        _info.SetProducer("AIAPdfEngine 1.0 (.NET)");
        _info.SetCreationDate(DateTime.Now);
    }

    public PdfDocument(PdfReader reader) : this(reader, null) { }

    public PdfDocument(PdfReader reader, PdfWriter? writer)
    {
        _reader = reader;
        _writer = writer;
        reader.Load();
        // iText: stamping an encrypted file needs its owner password (or SetUnethicalReading(true)); otherwise the
        // user password alone would yield a copy with the protection removed
        if (writer != null && reader.IsEncrypted() && !reader.IsOpenedWithFullPermission())
            throw new Exceptions.BadPasswordException("PdfReader is not opened with owner password");
        _catalog = reader.Catalog;
        _pagesRoot = new PdfDictionary().MakeIndirect();
        _pagesRoot.Put(PdfName.Type, PdfName.Pages);
        foreach (var pd in reader.CollectPages()) _pages.Add(new PdfPage(this, pd, fromReader: true));
        _catalog.Put(PdfName.Pages, _pagesRoot);
        _info = new PdfDocumentInfo(reader.Info ?? new PdfDictionary().MakeIndirect());
        if (writer != null)
        {
            _info.SetProducer("AIAPdfEngine 1.0 (.NET)");
            _info.SetModDate(DateTime.Now);
            // Existing outlines are kept as raw objects (they are re-written untouched).
            foreach (var p in _pages) p.Dictionary.Put(PdfName.Parent, _pagesRoot);
        }
        if (_catalog.GetAsDictionary(PdfName.Names)?.GetAsDictionary(PdfName.Dests) is { } existing) CollectNameTree(existing);
        _catalog.GetAsDictionary(PdfName.Names)?.Remove(PdfName.Dests);
    }

    private void CollectNameTree(PdfDictionary node)
    {
        if (node.GetAsArray(PdfName.Names) is { } names)
            for (int i = 0; i + 1 < names.Size(); i += 2)
                if (names.Get(i) is PdfString s) _namedDestinations[s.GetValue()] = names.Get(i + 1);
        if (node.GetAsArray(PdfName.Kids) is { } kids)
            foreach (var k in kids.OfType<PdfDictionary>()) CollectNameTree(k);
    }

    // ---- pages ------------------------------------------------------------------------------------

    public void SetDefaultPageSize(PageSize size) => _defaultPageSize = size;
    public PageSize GetDefaultPageSize() => _defaultPageSize;

    public PdfPage AddNewPage() => AddNewPage(_defaultPageSize);
    public PdfPage AddNewPage(PageSize size) => AddNewPage(_pages.Count + 1, size);

    public PdfPage AddNewPage(int index, PageSize size)
    {
        var dict = new PdfDictionary().MakeIndirect();
        dict.Put(PdfName.Type, PdfName.Page);
        dict.Put(PdfName.MediaBox, new PdfArray(size));
        dict.Put(PdfName.Resources, new PdfDictionary());
        dict.Put(PdfName.Parent, _pagesRoot);
        var page = new PdfPage(this, dict, fromReader: false);
        _pages.Insert(index - 1, page);
        Dispatch(new PdfDocumentEvent(PdfDocumentEvent.START_PAGE, this, page));
        return page;
    }

    /// <summary>Inserts a page object (used when copying pages between documents).</summary>
    internal PdfPage AddPageDictionary(PdfDictionary dict, int index = -1)
    {
        dict.MakeIndirect();
        dict.Put(PdfName.Parent, _pagesRoot);
        var page = new PdfPage(this, dict, fromReader: true);
        if (index < 0) _pages.Add(page); else _pages.Insert(index - 1, page);
        return page;
    }

    public void RemovePage(int pageNum) => _pages.RemoveAt(pageNum - 1);
    public void MovePage(int pageNum, int insertBefore)
    {
        var p = _pages[pageNum - 1];
        _pages.RemoveAt(pageNum - 1);
        _pages.Insert(Math.Min(insertBefore - 1 - (insertBefore > pageNum ? 1 : 0), _pages.Count), p);
    }
    public int GetNumberOfPages() => _pages.Count;
    public PdfPage GetPage(int pageNum) => _pages[pageNum - 1];
    public PdfPage GetFirstPage() => _pages[0];
    public PdfPage GetLastPage() => _pages[^1];
    public int GetPageNumber(PdfPage page) => _pages.IndexOf(page) + 1;
    public int GetPageNumber(PdfDictionary pageDict) => _pages.FindIndex(p => ReferenceEquals(p.Dictionary, pageDict)) + 1;

    /// <summary>Copies pages [from..to] into <paramref name="target"/>; returns the new pages.</summary>
    public IList<PdfPage> CopyPagesTo(int from, int to, PdfDocument target, int insertAt = -1) =>
        CopyPagesTo(Enumerable.Range(from, to - from + 1).ToList(), target, insertAt);

    /// <summary>Copies the given pages (1-based numbers) into <paramref name="target"/>, sharing copied resources.</summary>
    public IList<PdfPage> CopyPagesTo(IList<int> pageNumbers, PdfDocument target, int insertAt = -1)
    {
        var copier = new ObjectCopier();
        var result = new List<PdfPage>();
        for (int k = 0; k < pageNumbers.Count; k++)
        {
            var copy = copier.CopyPage(GetPage(pageNumbers[k]).Dictionary);
            result.Add(target.AddPageDictionary(copy, insertAt < 0 ? -1 : insertAt + k));
        }
        return result;
    }

    // ---- catalog level features --------------------------------------------------------------

    /// <summary>The document catalog (root dictionary); <c>GetCatalog().GetPdfObject()</c> gives the raw dictionary, as in iText.</summary>
    public PdfCatalog GetCatalog() => _catalogWrapper ??= new PdfCatalog(_catalog);
    private PdfCatalog? _catalogWrapper;
    public PdfDocumentInfo GetDocumentInfo() => _info;
    public PdfReader? GetReader() => _reader;
    public PdfWriter? GetWriter() => _writer;
    public bool IsClosed() => _closed;

    /// <summary>Returns the root of the bookmarks (outline) tree.</summary>
    public PdfOutline GetOutlines(bool updateOutlines = false)
    {
        if (_outlines == null)
        {
            _outlines = new PdfOutline(this);
            if (_catalog.GetAsDictionary(PdfName.Outlines) is { } existing) _outlines.LoadExisting(existing);
        }
        return _outlines;
    }

    public void AddNamedDestination(string name, PdfObject destination) => _namedDestinations[name] = destination;
    internal IReadOnlyDictionary<string, PdfObject> NamedDestinations => _namedDestinations;

    public void SetPageMode(string mode) => _catalog.Put(PdfName.PageMode, new PdfName(mode));
    public void SetPageLayout(string layout) => _catalog.Put(PdfName.PageLayout, new PdfName(layout));
    public void SetOpenAction(PdfDestination dest) => _catalog.Put(PdfName.OpenAction, dest.GetPdfObject());
    /// <summary>Runs <paramref name="action"/> when the document is opened (catalog /OpenAction).</summary>
    public void SetOpenAction(PdfAction action) => _catalog.Put(PdfName.OpenAction, action.GetPdfObject());
    public PdfDocument SetViewerPreferences(bool displayDocTitle = true, bool fitWindow = false, bool hideToolbar = false)
    {
        var vp = new PdfDictionary();
        vp.Put("DisplayDocTitle", new PdfBoolean(displayDocTitle));
        vp.Put("FitWindow", new PdfBoolean(fitWindow));
        vp.Put("HideToolbar", new PdfBoolean(hideToolbar));
        _catalog.Put("ViewerPreferences", vp);
        return this;
    }

    // ---- events -----------------------------------------------------------------------------------

    public void AddEventHandler(string type, IEventHandler handler)
    {
        if (!_handlers.TryGetValue(type, out var l)) _handlers[type] = l = new List<IEventHandler>();
        l.Add(handler);
    }
    public void AddEventHandler(string type, Action<PdfDocumentEvent> handler) => AddEventHandler(type, new DelegateEventHandler(handler));
    public void RemoveAllHandlers() => _handlers.Clear();

    internal void Dispatch(PdfDocumentEvent e)
    {
        if (_handlers.TryGetValue(e.GetEventType(), out var l))
            foreach (var h in l.ToList()) h.HandleEvent(e);
    }

    // ---- close --------------------------------------------------------------------------------------

    public void Close()
    {
        if (_closed) return;
        _closed = true;
        if (_writer != null)
        {
            // END_PAGE is fired for every page at close time, so handlers always know the total page count.
            for (int i = 0; i < _pages.Count; i++) Dispatch(new PdfDocumentEvent(PdfDocumentEvent.END_PAGE, this, _pages[i]));
            Dispatch(new PdfDocumentEvent(PdfDocumentEvent.END_DOCUMENT, this, null));
            foreach (var hook in CloseHooks.ToList()) hook();
            foreach (var f in Fonts) f.Flush();
            foreach (var p in _pages) p.FinishForWrite();

            var kids = new PdfArray();
            foreach (var p in _pages) { kids.Add(p.Dictionary); p.Dictionary.Put(PdfName.Parent, _pagesRoot); }
            _pagesRoot.Put(PdfName.Kids, kids);
            _pagesRoot.Put(PdfName.Count, new PdfNumber(_pages.Count));
            _catalog.Put(PdfName.Pages, _pagesRoot);

            if (_outlines != null && _outlines.HasChildren()) { _catalog.Put(PdfName.Outlines, _outlines.Build()); }
            if (_outlines != null && _outlines.HasChildren() && !_catalog.ContainsKey(PdfName.PageMode))
                _catalog.Put(PdfName.PageMode, new PdfName("UseOutlines"));

            if (_namedDestinations.Count > 0)
            {
                var names = new PdfArray();
                foreach (var kv in _namedDestinations) names.Add(new PdfString(kv.Key)).Add(kv.Value);
                var namesDict = _catalog.GetAsDictionary(PdfName.Names) ?? new PdfDictionary();
                namesDict.Put(PdfName.Dests, new PdfDictionary().Put(PdfName.Names, names).MakeIndirect());
                _catalog.Put(PdfName.Names, namesDict);
            }
            _writer.Write(_catalog, _info.GetPdfObject());
            _writer.Close();
        }
        _reader?.Close();
    }

    public void Dispose() => Close();
}

/// <summary>The document catalog (iText <c>PdfCatalog</c>): the root dictionary of a PDF.</summary>
public class PdfCatalog
{
    private readonly PdfDictionary _dict;
    internal PdfCatalog(PdfDictionary dict) => _dict = dict;

    /// <summary>The catalog dictionary itself.</summary>
    public PdfDictionary GetPdfObject() => _dict;
    public PdfObject? Get(PdfName key) => _dict.Get(key);
    public PdfCatalog Put(PdfName key, PdfObject value) { _dict.Put(key, value); return this; }
    public PdfCatalog Remove(PdfName key) { _dict.Remove(key); return this; }
}
