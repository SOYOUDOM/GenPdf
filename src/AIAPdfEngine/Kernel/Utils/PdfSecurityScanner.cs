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
    /// Legacy-encrypted files (RC4/AES-128) are checked without decryption unless AIAPdfEngine.LegacyEncryption is enabled.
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
            // Without AIAPdfEngine.LegacyEncryption, RC4/AES-128 files are checked without decrypting them: the
            // structure (dictionaries, names such as /S /JavaScript) is never encrypted in PDF, only strings and streams.
            using var reader = new PdfReader(stream, new ReaderProperties { SkipUnsupportedDecryption = true });

            // iText compatibility: owner-restricted (permission) documents are read anyway
            reader.SetUnethicalReading(true);

            if (!reader.HasHeader())
                throw new PdfException("PDF header not found.");

            PdfDocument pdf;
            try { pdf = new PdfDocument(reader); }
            catch (Exception) when (reader.StructureOnly)
            {
                // e.g. the catalog sits in an encrypted object stream
                findings.Add("Legacy encrypted PDF (RC4/AES-128) could not be inspected: enable AIAPdfEngine.LegacyEncryption");
                return findings;
            }
            using var _ = pdf;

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
