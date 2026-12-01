using MiniPdf.Html;
using MiniPdf.Kernel.Crypto;
using MiniPdf.Kernel.Pdf;
using MiniPdf.Kernel.Utils;

namespace MiniPdf.Demo;

public static partial class Samples
{
    /// <summary>HTML + CSS → PDF (one call).</summary>
    public static void HtmlShowcase(string dest)
    {
        var html = new FileInfo(Asset("html/showcase.html"));
        HtmlConverter.ConvertToPdf(html, new FileInfo(dest));
    }

    /// <summary>A modern invoice template: CSS variables, flex header, grid cards, @page footer.</summary>
    public static void HtmlInvoice(string dest) =>
        HtmlConverter.ConvertToPdf(new FileInfo(Asset("html/invoice.html")), new FileInfo(dest));

    /// <summary>Khmer HTML statement with @font-face fonts, encrypted, then merged with the showcase.</summary>
    public static void HtmlKhmerStatement(string dest)
    {
        var htmlPath = Asset("html/Oudom Soeksa.html");
        var props = new ConverterProperties()
            .SetBaseUri(Path.GetDirectoryName(htmlPath)!)
                .SetFontProvider(new DefaultFontProvider()
        .AddFont(@"C:\Users\MSI\Documents\GenPdf\samples\MiniPdf.Demo\assets\fonts\Hanuman-Regular.ttf")      // your real paths
        .AddFont(@"C:\Users\MSI\Documents\GenPdf\samples\MiniPdf.Demo\assets\fonts\Hanuman-Bold.ttf")
        .AddFont(@"C:\Users\MSI\Documents\GenPdf\samples\MiniPdf.Demo\assets\fonts\AIAEverest-Regular.ttf")); ;   // resolves url("../fonts/...") and images
        // Fonts can also be registered in code instead of @font-face:
        //   props.SetFontProvider(new DefaultFontProvider().AddFont(@"C:\Fonts\KhmerOS.ttf"));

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
}
