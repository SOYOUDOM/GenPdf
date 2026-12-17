# Component inventory (audit of 2026-12-17)

Library: `src/AIAPdfEngine` (netstandard2.0, ~22 300 lines of C#, no NuGet packages). Line counts are approximate.

| Component | Files | Lines | Untrusted input it handles | Audit focus |
|---|---|---|---|---|
| `Kernel/Pdf` – object model, `PdfReader`, `PdfWriter`, `PdfTokenizer`, `Filters`, navigation | 9 | 2 460 | Third-party PDF files | Parser recursion, xref/object-stream loops, stream decoding (Flate/LZW/predictors), repair, encryption, stamping |
| `Kernel/Crypto` | 2 | 220 | Passwords, /Encrypt dictionaries | AES-256 R6 only; legacy R2–R4 refused (no MD5/RC4 in the DLL) |
| `Kernel/Parser` – text extraction | 1 | 580 | Content streams, ToUnicode CMaps, Type3 fonts | Recursion through XObjects/Type3, CMap ranges, glyph names |
| `Kernel/Utils` – merger, security scanner | 2 | 180 | Uploaded PDFs | Scanner must not decode streams |
| `Kernel/Canvas` | 1 | 510 | Application values (NaN, infinity) | Number serialisation |
| `Kernel/Font` – TrueType/OpenType/WOFF/WOFF2/Brotli, Type0, Type1, subsetting, synthetic bold | 8 | 2 320 | Font files (`@font-face`, font folders) | Table offsets, counts, decompression |
| `Kernel/Font/Shaping` – GSUB/GPOS, Khmer shaper | 3 | 1 550 | Font layout tables, text | Count explosions, surrogates |
| `IO/Image` – JPEG, PNG, BMP | 1 | 310 | Image files / data URIs | Header validation, decompression bombs, integer overflow |
| `Layout` + `Layout/Renderer` – elements, line breaking, tables, pagination | 11 | 5 510 | Element trees, CSS-derived values | Termination of pagination, overflow of counters |
| `Html` – parser, CSS, cascade, converter, form controls, resource retriever | 8 | 5 510 | HTML/CSS templates, resources | Tree depth, selector matching cost, entities, `@page`, file access |
| `Svg` | 2 | 1 490 | SVG markup | `<use>` expansion, recursion |
| `Forms`, `Barcodes` | 2 | 1 160 | Field values, barcode data | Input validation |
| `Compat` | 2 | 280 | – | netstandard2.0 stand-ins |

Shared static state (thread safety): `PdfFontFactory` registry (now locked), `CssParser._order` (now `Interlocked`),
`[ThreadStatic]` viewport/media width, `SystemFonts`, `StandardFontMetrics`, `LayoutEngine.StdVariants` and
`BuiltInFonts` caches (locked), `PdfImageXObject` cache (`ConditionalWeakTable`), `TextBreaking.KhmerLineBreaking`
(a global setting by design).
