# Security notes

## Static analysis findings and how they are handled

| CWE | Where | Status |
|---|---|---|
| 918 Server-Side Request Forgery | HTML converter downloaded http(s) images/CSS/fonts named in the HTML | **Fixed.** The library contains no HTTP client. Resources are loaded by an `IResourceRetriever`; the default one reads local files only. Applications that need remote resources implement the interface themselves, with their own host allow-list. |
| 73 External Control of File Name or Path | HTML converter read files named in the HTML (`<img src>`, `<link href>`, `@font-face url()`) | **Fixed.** `LocalResourceRetriever` checks that the full path lies inside an allowed folder (default: the base folder given by the caller; `<base href>` in the HTML cannot change it). It then never opens a path built from the URL. Starting at the allowed folder, it looks up each folder and the file by name in the directory listing and opens only the listed entry. `../` escapes, absolute paths, `file:` URLs elsewhere, UNC shares, alternate data streams and files over 50 MB are refused. |
| 331 Insufficient Entropy | `System.Random` for font subset tags | **Fixed.** Subset tags and PDF file identifiers use `RandomNumberGenerator`. |
| 327 Broken or Risky Cryptographic Algorithm | MD5 (and RC4) of the legacy PDF security handler | **Removed from the library.** See below. |

A test (`Core DLL references no MD5, HttpClient, ...`) fails the build's test run if `AIAPdfEngine.dll` references
`MD5`, `SHA1`, `HttpClient`, `WebClient`, `System.Random` or `Process`.

### Legacy PDF encryption (MD5 / RC4) is not supported

ISO 32000-1 §7.6.3.3 defines the keys of the standard security handler revisions 2–4 (RC4-40, RC4-128, AES-128) with
MD5, and RC4 as their cipher. AIAPdfEngine contains neither (CWE-327), and there is no add-on assembly for them any more.
Documents are encrypted with AES-256 (revision 6, SHA-256/384/512 key derivation). Opening or writing an RC4/AES-128 file
throws `UnsupportedEncryptionException`. `PdfSecurityScanner.FindDangerousFeatures` still inspects such files, because
PDF never encrypts the document structure.

## Checking uploaded PDFs

`PdfSecurityScanner.FindDangerousFeatures` reports PDFs that run JavaScript or launch applications when opened, and files
that are not PDFs (see README, sample 17).
