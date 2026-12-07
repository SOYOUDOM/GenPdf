namespace AIAPdfEngine.Kernel.Exceptions;

/// <summary>Base class of the library's PDF errors (iText <c>iText.Kernel.Exceptions.PdfException</c>).</summary>
public class PdfException : Exception
{
    public PdfException(string message) : base(message) { }
    public PdfException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>Thrown when an encrypted document cannot be opened with the given (or an empty) password.</summary>
public class BadPasswordException : PdfException
{
    public BadPasswordException(string message) : base(message) { }
}

/// <summary>Thrown when a document uses an encryption method that is not enabled (see <c>LegacyEncryption</c>).</summary>
public class UnsupportedEncryptionException : PdfException
{
    public UnsupportedEncryptionException(string message) : base(message) { }
}
