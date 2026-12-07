namespace AIAPdfEngine.Html;

/// <summary>
/// Loads the images, stylesheets and fonts an HTML document refers to (like iText's <c>IResourceRetriever</c>).
/// Set one with <see cref="ConverterProperties.SetResourceRetriever"/>. The library itself never downloads anything:
/// to allow http(s) resources, implement this interface in the application and check the URL against an allow-list there.
/// </summary>
public interface IResourceRetriever
{
    /// <summary>
    /// Returns the bytes of the resource, or null to skip it. <paramref name="url"/> is absolute: relative references are
    /// resolved against the base URI first (<c>file:</c> URIs for local files). <c>data:</c> URIs never reach the retriever.
    /// </summary>
    byte[]? GetByteArrayByUrl(Uri url);
}

/// <summary>
/// The default retriever: reads local files only, and only inside the allowed folders. Paths that leave them (<c>../</c>,
/// absolute paths, <c>file:</c> URLs elsewhere) and every non-file URL (http, https, ftp, UNC shares) are refused.
/// Without explicit folders the converter allows the base URI folder (the HTML file's folder).
/// </summary>
public sealed class LocalResourceRetriever : IResourceRetriever
{
    private readonly string[] _roots;

    /// <summary>Largest file that is read (default 50 MB).</summary>
    public long MaxFileSize { get; set; } = 50L * 1024 * 1024;

    /// <param name="allowedDirectories">Folders resources may be read from (their subfolders included).</param>
    public LocalResourceRetriever(params string[] allowedDirectories)
    {
        if (allowedDirectories == null || allowedDirectories.Length == 0) throw new ArgumentException("At least one folder is required.", nameof(allowedDirectories));
        _roots = allowedDirectories.Select(NormalizeRoot).ToArray();
    }

    private static string NormalizeRoot(string dir)
    {
        var full = Path.GetFullPath(dir);
        return full.EndsWith(Path.DirectorySeparatorChar.ToString()) ? full : full + Path.DirectorySeparatorChar;
    }

    /// <summary>The checked full path of <paramref name="url"/>, or null when it is not a local file inside an allowed folder.</summary>
    public string? ResolveAllowedPath(Uri url)
    {
        if (url == null || !url.IsAbsoluteUri || !url.IsFile || url.IsUnc) return null;
        string full;
        try { full = Path.GetFullPath(url.LocalPath); }
        catch (Exception) { return null; }
        var comparison = NetCompat.IsWindows || NetCompat.IsMacOS ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (var root in _roots)
            if (full.StartsWith(root, comparison)) return full;
        return null;
    }

    public byte[]? GetByteArrayByUrl(Uri url)
    {
        var path = ResolveAllowedPath(url);
        if (path == null) return null;
        var info = new FileInfo(path);
        if (!info.Exists || info.Length > MaxFileSize) return null;
        return File.ReadAllBytes(info.FullName);
    }
}
