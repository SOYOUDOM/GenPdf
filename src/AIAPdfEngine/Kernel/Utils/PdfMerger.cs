using AIAPdfEngine.Kernel.Pdf;
using AIAPdfEngine.Kernel.Pdf.Navigation;

namespace AIAPdfEngine.Kernel.Utils;

/// <summary>Appends pages of other documents to a destination document.</summary>
public class PdfMerger
{
    private readonly PdfDocument _dest;
    private readonly bool _mergeOutlines;
    private bool _closeSource;

    public PdfMerger(PdfDocument destination, bool mergeTags = false, bool mergeOutlines = true)
    {
        _dest = destination;
        _mergeOutlines = mergeOutlines;
    }

    /// <summary>When true, source documents are closed after merging.</summary>
    public PdfMerger SetCloseSourceDocuments(bool close) { _closeSource = close; return this; }

    public PdfMerger Merge(PdfDocument from, int fromPage, int toPage) => Merge(from, Enumerable.Range(fromPage, toPage - fromPage + 1).ToList());

    public PdfMerger Merge(PdfDocument from, IList<int> pages)
    {
        var map = new Dictionary<int, PdfPage>();
        var copied = from.CopyPagesTo(pages, _dest);
        for (int i = 0; i < pages.Count; i++) map[pages[i]] = copied[i];
        if (_mergeOutlines && from.GetCatalog().GetPdfObject().GetAsDictionary(PdfName.Outlines) != null)
        {
            var srcRoot = from.GetOutlines();
            CopyOutlines(srcRoot, _dest.GetOutlines(), from, map);
        }
        if (_closeSource) from.Close();
        return this;
    }

    public PdfMerger Merge(PdfDocument from) => Merge(from, 1, from.GetNumberOfPages());

    private static void CopyOutlines(PdfOutline src, PdfOutline dst, PdfDocument from, Dictionary<int, PdfPage> map)
    {
        foreach (var child in src.GetAllChildren())
        {
            var target = ResolvePage(child, from);
            if (target == 0 || !map.TryGetValue(target, out var page)) { CopyOutlines(child, dst, from, map); continue; }
            var n = dst.AddOutline(child.Title).AddDestination(PdfExplicitDestination.CreateFit(page));
            CopyOutlines(child, n, from, map);
        }
    }

    private static int ResolvePage(PdfOutline o, PdfDocument from)
    {
        var dest = o.RawDestination;
        if (dest is PdfString s && from.NamedDestinations.TryGetValue(s.GetValue(), out var named)) dest = named;
        if (dest is PdfName nm && from.NamedDestinations.TryGetValue(nm.Value, out var named2)) dest = named2;
        if (dest is PdfDictionary dd) dest = dd.Get("D");
        if (dest is PdfArray a && a.Size() > 0 && a.Get(0) is PdfDictionary pd) return from.GetPageNumber(pd);
        if (dest is PdfArray a2 && a2.Size() > 0 && a2.Get(0) is PdfNumber pn) return pn.IntValue() + 1;
        return 0;
    }

    public void Close() => _dest.Close();
}
