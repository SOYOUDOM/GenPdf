using AIAPdfEngine.Html;
using AIAPdfEngine.Kernel.Crypto;
using AIAPdfEngine.Kernel.Pdf;
using AIAPdfEngine.Kernel.Utils;

namespace AIAPdfEngine.Demo;

public static partial class Samples
{
    // HtmlConverter lays out like iText pdfHTML by default (code written for pdfHTML needs no changes). These samples
    // were designed in a browser, so they ask for Chrome's print-to-PDF layout instead.
    private static ConverterProperties ChromeMode() => new ConverterProperties().SetRenderingMode(HtmlRenderingMode.Chrome);

    /// <summary>HTML + CSS → PDF (one call).</summary>
    public static void HtmlShowcase(string dest)
    {
        var html = new FileInfo(Asset("html/showcase.html"));
        HtmlConverter.ConvertToPdf(html, new FileInfo(dest), ChromeMode());
    }

    /// <summary>A modern invoice template: CSS variables, flex header, grid cards, @page footer.</summary>
    /// <summary>
    /// Modern CSS in one page: flex header, grid cards with shadows, a floating inline SVG chart, generated section numbers,
    /// two balanced columns, a rotated badge, and a form whose controls become fillable PDF fields.
    /// </summary>
    public static void HtmlModernLayout(string dest)
    {
        var props = ChromeMode()
            .SetCreateAcroForm(true)
            .SetFontProvider(new DefaultFontProvider().AddDirectory(Asset("fonts")));
        HtmlConverter.ConvertToPdf(new FileInfo(Asset("html/modern.html")), new FileInfo(dest), props);
    }

    public static void HtmlInvoice(string dest) =>
        HtmlConverter.ConvertToPdf(new FileInfo(Asset("html/invoice.html")), new FileInfo(dest), ChromeMode());

    /// <summary>Khmer HTML statement with @font-face fonts, encrypted, then merged with the showcase.</summary>
    public static void HtmlKhmerStatement(string dest)
    {
        // A private template (gitignored, e.g. "Oudom Soeksa.html") is used when present, else the shipped demo.
        var htmlPath = Asset("html/Oudom Soeksa.html");
        if (!File.Exists(htmlPath)) htmlPath = Asset("html/policy_statement_km.html");
        var props = ChromeMode()
            .SetBaseUri(Path.GetDirectoryName(htmlPath)!)    // resolves url("../fonts/...") and images
            // resources are read only from these folders (default: the base folder only) – url("../fonts/...") needs assets/fonts
            .SetResourceRetriever(new LocalResourceRetriever(Asset("html"), Asset("fonts")))
            // every font in assets/fonts (also private, gitignored ones such as Hanuman or AIA Everest)
            .SetFontProvider(new DefaultFontProvider().AddDirectory(Asset("fonts")));
        // Fonts can also be registered one by one: new DefaultFontProvider().AddFont(@"C:\Fonts\KhmerOS.ttf")

        // 1) plain conversion
        // the caller owns the stream, so close it (otherwise the file stays locked on Windows and step 3 cannot read it)
        using (var fs = new FileStream(dest, FileMode.Create))
            HtmlConverter.ConvertToPdf(File.ReadAllText(htmlPath), fs, props);

        // 2) the same HTML, password protected (open password "1234")
        var encrypted = Path.ChangeExtension(dest, ".encrypted.pdf");
        var writerProps = new WriterProperties().SetStandardEncryption("1234", "owner-secret",
            EncryptionConstants.ALLOW_PRINTING, EncryptionConstants.ENCRYPTION_AES_256);
        HtmlConverter.ConvertToPdf(File.ReadAllText(htmlPath), new PdfWriter(encrypted, writerProps), props);

        // 3) merge the statement with the showcase into one file
        var showcase = Path.Combine(Path.GetDirectoryName(dest)!, "13_HtmlShowcase.pdf");
        if (!File.Exists(showcase)) HtmlShowcase(showcase);
        using var target = new PdfDocument(new PdfWriter(Path.ChangeExtension(dest, ".merged.pdf")));
        var merger = new PdfMerger(target);
        foreach (var f in new[] { dest, showcase })
        {
            using var src = new PdfDocument(new PdfReader(f));
            merger.Merge(src, 1, src.GetNumberOfPages());
        }
    }

    /// <summary>
    /// A Khmer certificate of insurance converted like iText pdfHTML (<see cref="HtmlRenderingMode.PdfHtml"/>, the default –
    /// set here only to make it visible): code that used pdfHTML gets the same pages. The template asks for "AIA Everest"
    /// (a commercial font, not shipped): put AIAEverest-Regular/-Bold into assets/fonts to use it, otherwise Hanuman
    /// draws the Latin text too.
    /// </summary>
    public static void HtmlKhmerCertificate(string dest)
    {
        var htmlPath = Asset("html/oudom_soeksa_km.html");
        if (!File.Exists(htmlPath)) htmlPath = Asset("html/policy_statement_km.html");
        var props = new ConverterProperties()
            .SetRenderingMode(HtmlRenderingMode.PdfHtml)
            .SetBaseUri(Path.GetDirectoryName(htmlPath)!)
            .SetResourceRetriever(new LocalResourceRetriever(Asset("html"), Asset("fonts")))
            // Hanuman 2.00, Khmer OS Muol Light, Battambang (+ AIA Everest when present locally)
            .SetFontProvider(new DefaultFontProvider().AddDirectory(Asset("fonts")));
        HtmlConverter.ConvertToPdf(new FileInfo(htmlPath), new FileInfo(dest), props);
    }
}
