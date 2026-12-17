# Untested scenarios and known limits

What this audit did **not** cover, or covered only partly. None of these is known to be broken; each is a place where
a bug could still hide. Open defects are in `DEFECT_REGISTER.md` (D16, D20–D25).

## Not run in this environment
| Scenario | Why not | Suggested check |
|---|---|---|
| .NET Framework 4.6.1–4.8 on Windows (IIS, w3wp 256/512 KB request threads) | Linux container; only .NET 8 and Mono are available | Run `tests/AIAPdfEngine.Tests` built for net472 on Windows; convert one letter inside an IIS request |
| Windows directory junctions / NTFS reparse points in the HTML resource folder | Linux only (symlinks were tested; junctions carry the same `FileAttributes.ReparsePoint` flag) | Create a junction inside the base folder and load a CSS file through it: it must be refused |
| Fonts installed in the Windows font folder (`SystemFonts`) | No Windows font folder here | Convert a template that names an installed font (e.g. `Arial`) without a font provider |
| Real viewers (Adobe Acrobat, Edge/pdfium, Chrome, phone viewers) for every fixed path | Only qpdf, poppler and pypdfium2 here | Open the samples in Acrobat and Edge once per release |
| Veracode re-scan of the changed DLL | The scanner runs at AIA | Re-scan `AIAPdfEngine.dll` from this branch; no new APIs were introduced (no HttpClient, Random, Process, MD5, SHA-1, RC4) |

## Partly covered
| Area | What was tested | What was not |
|---|---|---|
| PDF reader robustness | 3 000 bit-flip mutations of generated files, hand-made nesting/cycle/xref cases | Mutations of large third-party PDFs (linearised, hybrid xref, broken object streams from real producers) |
| Fonts | 400 TTF and 400 WOFF2 mutations, corrupt table records | CFF/CFF2 (OpenType PostScript) outlines and subsetting under fuzzing; `glyf` outline contents are trusted after the table checks |
| Images | 3 000 PNG/BMP/JPEG mutations, dimension overflows | 16-bit or interlaced PNGs near the 2 GB array limit still decode fully in memory (several GB) |
| Concurrency | 384 parallel conversions (identical output), parallel font registration, cascade order | A long soak test (hours) under a real web server; `TextBreaking.KhmerLineBreaking` is a global setting by design |
| Deep HTML | 20 000-deep input (capped at 512 levels), 600-deep on a 256 KB thread | Each recursive layout function separately on tiny stacks: the builder fails first (D28), so the layout engine is never reached with a deeper tree |
| Layout time | 200-deep flex, grid, inline-block, tables, floats, columns, transforms | Combinations of many features at depth; nested two-cell tables are ~quadratic (200 levels: 2.6–4 s) |
| Decompression limits | One stream over the limit | Many streams each just under the per-stream limit (iText also limits the sum per document; not implemented) |

## Unsupported (documented, not defects)
- Right-to-left scripts and bidi (Arabic, Hebrew), and complex scripts other than Khmer (D26; backlog item 6).
- SVG `<pattern>`, `<mask>`, filters, `<marker>`; CSS `writing-mode`, `hyphens`.
- JavaScript, `<canvas>` drawing, iframe contents, audio.
- Legacy PDF encryption (RC4, AES-128): refused on purpose (no MD5/RC4 in the DLL).
- JBIG2, JPX and CCITT images are passed through, never decoded.
- Khmer text inside AcroForm field appearances (backlog item 3).

## Recommendations for hosts that convert untrusted HTML
1. Run each conversion with a time limit (e.g. a `Task` with a timeout, or a separate worker). Every pathological case
   found by this audit now terminates, but nested two-cell tables and very large documents can still take seconds.
2. Catch `InsufficientExecutionStackException` (very deep HTML on small-stack threads) and `InvalidDataException`
   (corrupt images and fonts) as well as `PdfException`.
3. Keep `LocalResourceRetriever` pointed at a folder that contains only template resources.
