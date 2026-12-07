# Security notes

## Static analysis findings and how they are handled

| CWE | Where | Status |
|---|---|---|
| 918 Server-Side Request Forgery | HTML converter downloaded http(s) images/CSS/fonts named in the HTML | **Fixed.** The library contains no HTTP client. Resources are loaded by an `IResourceRetriever`; the default one reads local files only. Applications that need remote resources implement the interface themselves, with their own host allow-list. |
| 73 External Control of File Name or Path | HTML converter read files named in the HTML (`<img src>`, `<link href>`, `@font-face url()`) | **Fixed.** `LocalResourceRetriever` resolves the full path and reads it only when it lies inside an allowed folder (default: the base folder given by the caller; `<base href>` in the HTML cannot change it). `../` escapes, absolute paths, `file:` URLs elsewhere, UNC shares and files over 50 MB are refused. |
| 331 Insufficient Entropy | `System.Random` for font subset tags | **Fixed.** Subset tags and PDF file identifiers use `RandomNumberGenerator`. The library no longer uses `System.Random`. |
| 327 Broken or Risky Cryptographic Algorithm | unused `MD5.Create()` in the security handler | **Fixed** (removed). The file identifier no longer uses MD5 either. |
| 327 Broken or Risky Cryptographic Algorithm | `NetCompat.Md5` | **Mitigation by design** (see below). |

### MD5 (CWE-327) – proposed mitigation

`MD5` is called in exactly one place, `Compat/NetCompat.cs` (`NetCompat.Md5`). It is used only by the PDF *standard security
handler* revisions 2–4 (RC4 and AES-128 encryption). ISO 32000-1 §7.6.3.3 (Algorithms 2–7) defines the key derivation of
these revisions with MD5, so a PDF reader must use MD5 to open such files. Many existing PDFs (bank statements, forms with
print restrictions) are encrypted this way, often with an empty user password. Removing MD5 would mean these files can no
longer be read, scanned (`PdfSecurityScanner`) or processed.

MD5 is not used to protect data produced by applications using this library:

* New documents should be encrypted with `EncryptionConstants.ENCRYPTION_AES_256` (revision 6: AES-256 with SHA-256/384/512
  key derivation, no MD5). All samples do this. RC4/AES-128 output is written only when the caller explicitly requests it,
  for compatibility with very old viewers.
* MD5 is never used for passwords, signatures, integrity checks or identifiers.

Suggested mitigation text: *"MD5 is required by ISO 32000-1 §7.6.3.3 to derive keys for legacy PDF encryption (standard
security handler R2–R4). It is used only to open existing legacy-encrypted PDFs, or to write them when explicitly
requested. Applications encrypt new documents with AES-256 (R6, SHA-2), which does not use MD5. MD5 is not used for
authentication, integrity or password storage."*

## Checking uploaded PDFs

`PdfSecurityScanner.FindDangerousFeatures` reports PDFs that run JavaScript or launch applications when opened, and files
that are not PDFs (see README, sample 17).
