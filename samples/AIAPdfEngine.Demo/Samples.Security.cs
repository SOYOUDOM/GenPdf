using AIAPdfEngine.Kernel.Colors;
using AIAPdfEngine.Kernel.Crypto;
using AIAPdfEngine.Kernel.Pdf;
using AIAPdfEngine.Kernel.Pdf.Navigation;
using AIAPdfEngine.Kernel.Utils;
using AIAPdfEngine.Layout;
using AIAPdfEngine.Layout.Element;
using AIAPdfEngine.Layout.Properties;

namespace AIAPdfEngine.Demo;

public static partial class Samples
{
    /// <summary>
    /// Sample 17: checking uploaded PDFs for dangerous features (JavaScript / Launch on open) before accepting them.
    /// Part A handles the uploads WITHOUT the check, part B WITH <see cref="PdfSecurityScanner.FindDangerousFeatures(Stream)"/>.
    /// Both parts merge the accepted uploads into one file, as an app would before OCR or archiving.
    /// </summary>
    public static void SecurityScan(string dest)
    {
        var uploads = CreateSampleUploads(Path.Combine(Path.GetDirectoryName(dest)!, "17_uploads"));

        // ---- A) WITHOUT the check: every upload that can be read is accepted -----------------------------------
        var acceptedWithout = new List<string>();
        foreach (var file in uploads)
        {
            using var stream = File.OpenRead(file);
            if (CanOpen(stream)) acceptedWithout.Add(file);   // the JavaScript / Launch files get through
        }
        MergeInto(Path.ChangeExtension(dest, ".without-check.pdf"), acceptedWithout);

        // ---- B) WITH the check: scan first, reject anything with findings ----------------------------------------
        var acceptedWith = new List<string>();
        var report = new List<(string file, List<string> findings)>();
        foreach (var file in uploads)
        {
            using var stream = File.OpenRead(file);
            List<string> findings = PdfSecurityScanner.FindDangerousFeatures(stream);
            report.Add((file, findings));

            if (findings.Count > 0)
            {
                Console.WriteLine($"  rejected {Path.GetFileName(file)}: {string.Join("; ", findings)}");
                continue;
            }
            // the scanner put the stream back at its original position, so it can be used directly
            if (CanOpen(stream)) acceptedWith.Add(file);
        }
        MergeInto(Path.ChangeExtension(dest, ".with-check.pdf"), acceptedWith);

        // ---- report ---------------------------------------------------------------------------------------------
        using var doc = new Document(new PdfDocument(new PdfWriter(dest)));
        doc.Add(new Paragraph("Checking uploaded PDFs for dangerous features").SetFontSize(18).SetBold());
        doc.Add(new Paragraph("PdfSecurityScanner.FindDangerousFeatures(stream) returns an empty list for a safe file. " +
                              "Without the check, the files that run JavaScript or start a program when opened are accepted " +
                              "like any other upload; with the check they are rejected before they reach the rest of the system."));
        var table = new Table(UnitValue.CreatePercentArray(new float[] { 26, 44, 15, 15 })).UseAllAvailableWidth();
        foreach (var h in new[] { "Upload", "FindDangerousFeatures(...)", "Without check", "With check" })
            table.AddHeaderCell(new Cell().Add(new Paragraph(h).SetBold()).SetBackgroundColor(new DeviceRgb(0xD3, 0x11, 0x45)).SetFontColor(ColorConstants.WHITE));
        foreach (var (file, findings) in report)
        {
            bool without = acceptedWithout.Contains(file), with = acceptedWith.Contains(file);
            table.AddCell(new Paragraph(Path.GetFileName(file)));
            table.AddCell(new Paragraph(findings.Count == 0 ? "(none)" : string.Join("\n", findings)));
            bool locked = file.EndsWith("_protected.pdf");
            table.AddCell(Verdict(without, findings.Count > 0, locked));
            table.AddCell(Verdict(with, findings.Count > 0, locked));
        }
        doc.Add(table);
        doc.Add(new Paragraph($"Merged without the check: {acceptedWithout.Count} file(s) -> 17_SecurityScan.without-check.pdf\n" +
                              $"Merged with the check: {acceptedWith.Count} file(s) -> 17_SecurityScan.with-check.pdf").SetMarginTop(10));
    }

    /// <summary>
    /// The app's normal processing step (here: open the PDF). Password-protected files pass the scanner (they cannot be
    /// inspected without the password) but cannot be opened, so they are kept aside instead of being processed.
    /// </summary>
    private static bool CanOpen(Stream stream)
    {
        try
        {
            using var pdf = new PdfDocument(new PdfReader(stream));
            return true;
        }
        catch (AIAPdfEngine.Kernel.Exceptions.BadPasswordException)
        {
            return false; // e.g. ask the customer for the password
        }
        catch (Exception)
        {
            return false; // not readable
        }
    }

    private static Cell Verdict(bool accepted, bool dangerous, bool locked)
    {
        string text = accepted ? (dangerous ? "accepted (unsafe!)" : "accepted") : locked ? "needs password" : "rejected";
        var bg = accepted && dangerous ? new DeviceRgb(0xFF, 0xCD, 0xD2) : !accepted ? new DeviceRgb(0xFF, 0xF3, 0xC4) : new DeviceRgb(0xC8, 0xE6, 0xC9);
        return new Cell().Add(new Paragraph(text)).SetBackgroundColor(bg);
    }

    private static void MergeInto(string path, List<string> files)
    {
        using var target = new PdfDocument(new PdfWriter(path));
        var merger = new PdfMerger(target);
        foreach (var f in files)
        {
            using var source = new PdfDocument(new PdfReader(f));
            merger.Merge(source, 1, source.GetNumberOfPages());
        }
        if (files.Count == 0) target.AddNewPage();
    }

    /// <summary>Writes five example "uploads": a normal file, a password-protected one and three bad ones.</summary>
    private static List<string> CreateSampleUploads(string dir)
    {
        Directory.CreateDirectory(dir);
        string Make(string name, Action<PdfDocument>? setup = null, WriterProperties? props = null)
        {
            var path = Path.Combine(dir, name);
            using var pdf = new PdfDocument(new PdfWriter(path, props));
            setup?.Invoke(pdf);
            using var doc = new Document(pdf);
            doc.Add(new Paragraph($"Uploaded document: {name}"));
            return path;
        }

        var files = new List<string>
        {
            Make("claim_form.pdf"),
            Make("statement_protected.pdf", props: new WriterProperties().SetStandardEncryption("1234", "owner", EncryptionConstants.ALLOW_PRINTING, EncryptionConstants.ENCRYPTION_AES_256)),
            Make("invoice_with_script.pdf", pdf => pdf.SetOpenAction(PdfAction.CreateJavaScript("app.alert('Hello from JavaScript');"))),
            Make("receipt_launch.pdf", pdf => pdf.SetOpenAction(PdfAction.CreateLaunch("cmd.exe"))),
        };
        var notPdf = Path.Combine(dir, "renamed_picture.pdf");
        File.WriteAllText(notPdf, "This is not a PDF file, only a renamed text file.");
        files.Add(notPdf);
        return files;
    }
}
