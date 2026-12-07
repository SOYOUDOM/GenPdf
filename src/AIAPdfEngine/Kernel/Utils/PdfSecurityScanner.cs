using AIAPdfEngine.Kernel.Exceptions;
using AIAPdfEngine.Kernel.Pdf;

namespace AIAPdfEngine.Kernel.Utils;

/// <summary>
/// Checks an uploaded PDF for features that can run code when the file is opened, before the file is accepted or passed
/// on (to OCR, merging, archiving ...). Uses only the library's own reader, no other packages.
/// </summary>
public static class PdfSecurityScanner
{
    /// <summary>
    /// Returns a list of dangerous features found in the PDF; an empty list means none were found.
    /// <list type="bullet">
    /// <item>"OpenAction executes JavaScript": the catalog /OpenAction is a JavaScript action.</item>
    /// <item>"OpenAction launches external application": the catalog /OpenAction is a Launch action.</item>
    /// <item>"Corrupted PDF Structure: ...": the file could not be read as a PDF.</item>
    /// </list>
    /// Password-protected documents that cannot be opened without a password are let through (no finding).
    /// The stream is read from the start and its position is restored afterwards when it can seek; it is not closed.
    /// </summary>
    public static List<string> FindDangerousFeatures(Stream stream)
    {
        var findings = new List<string>();

        long originalPosition = 0;
        if (stream.CanSeek)
        {
            originalPosition = stream.Position;
            stream.Position = 0;
        }

        try
        {
            using var reader = new PdfReader(stream);

            // iText compatibility: owner-restricted (permission) documents are read anyway
            reader.SetUnethicalReading(true);

            if (!reader.HasHeader())
                throw new PdfException("PDF header not found.");

            using var pdf = new PdfDocument(reader);

            var catalog = pdf.GetCatalog()?.GetPdfObject();
            if (catalog != null)
            {
                var openAction = catalog.Get(PdfName.OpenAction);
                if (openAction != null)
                {
                    System.Diagnostics.Debug.WriteLine($"OpenAction Type: {openAction.GetType().Name}");

                    if (openAction is PdfDictionary actionDict)
                    {
                        var actionType = actionDict.GetAsName(PdfName.S);

                        if (PdfName.JavaScript.Equals(actionType))
                        {
                            findings.Add("OpenAction executes JavaScript");
                        }

                        if (PdfName.Launch.Equals(actionType))
                        {
                            findings.Add("OpenAction launches external application");
                        }
                    }
                }
            }
        }
        catch (BadPasswordException)
        {
            // Password-protected documents are allowed through. To reject them instead (e.g. because OCR cannot read
            // them anyway), add: findings.Add("Password Protected Document");
        }
        catch (Exception ex)
        {
            findings.Add($"Corrupted PDF Structure: {ex.Message}");
        }
        finally
        {
            if (stream.CanSeek) stream.Position = originalPosition;
        }

        return findings;
    }

    /// <summary>Same as <see cref="FindDangerousFeatures(Stream)"/> for a file on disk.</summary>
    public static List<string> FindDangerousFeatures(string path)
    {
        using var fs = File.OpenRead(path);
        return FindDangerousFeatures(fs);
    }

    /// <summary>Same as <see cref="FindDangerousFeatures(Stream)"/> for a PDF in memory.</summary>
    public static List<string> FindDangerousFeatures(byte[] pdf)
    {
        using var ms = new MemoryStream(pdf, false);
        return FindDangerousFeatures(ms);
    }

}
