# AIAPdfEngine

A dependency-free PDF library for **.NET Standard 2.0** whose API is modelled on **iText 7**. It uses only the .NET base class library (`System.IO.Compression` for Flate and `System.Security.Cryptography` for MD5/SHA/AES), so it needs **no NuGet packages at all**. The code is released under the MIT license.

Because it targets .NET Standard 2.0, the same `AIAPdfEngine.dll` works in every kind of .NET application:

| Runtime | Versions |
|---|---|
| .NET Framework | 4.6.1 and later (4.7.2 or later recommended) |
| .NET Core / .NET | .NET Core 2.0 and later, .NET 5, 6, 7, 8, 9 ... |
| Mono, Xamarin, Unity | any version that supports .NET Standard 2.0 |

Reference the project (or the built `AIAPdfEngine.dll`) from a .NET Framework project the same way as from a .NET 8 one.

```csharp
using AIAPdfEngine.Kernel.Pdf;
using AIAPdfEngine.Layout;
using AIAPdfEngine.Layout.Element;

using var pdf = new PdfDocument(new PdfWriter("hello.pdf"));
using var document = new Document(pdf);
document.Add(new Paragraph("Hello World!"));
```

If you know iText 7, most of the code reads the same: change the `iText.` namespace prefix to `AIAPdfEngine.` (for example `iText.Layout.Element` becomes `AIAPdfEngine.Layout.Element`).

## Solution layout

```
AIAPdfEngine.sln
├─ src/AIAPdfEngine/                 the library (.NET Standard 2.0, no package references)
│  ├─ Kernel/Pdf                PdfDocument, PdfWriter, PdfReader, PdfPage, objects, filters, navigation
│  ├─ Kernel/Canvas             PdfCanvas, PdfFormXObject, PdfImageXObject, PdfExtGState, PdfShading
│  ├─ Kernel/Font               standard 14 fonts, TrueType/OpenType embedding + subsetting
│  ├─ Kernel/Font/Shaping       OpenType layout engine (GSUB/GPOS/GDEF) + Khmer shaper
│  ├─ Kernel/Crypto             AES-256 standard security handler (RC4/AES-128 via the add-on below)
│  ├─ Kernel/Parser             text extraction
│  ├─ Kernel/Utils              PdfMerger, PdfSecurityScanner (dangerous-feature check for uploads)
│  ├─ IO/Image                  JPEG, PNG (all colour types, alpha, interlaced), BMP
│  ├─ Layout                    Document, Canvas, Paragraph, Text, Table, List, Image, Div ...
│  ├─ Html                      HTML + CSS → PDF (parser, CSS cascade, FontProvider, HtmlConverter)
│  ├─ Forms                     AcroForm creation, filling and flattening
│  ├─ Barcodes                  QR code, Code 128, EAN-13
│  └─ Compat                    stand-ins for newer .NET APIs (zlib, hashing, MathF ...) used on .NET Standard 2.0
├─ samples/AIAPdfEngine.Demo/        17 runnable samples (one PDF each); assets/html has the HTML inputs,
│                               assets/fonts has Battambang (SIL OFL)
└─ tests/AIAPdfEngine.Tests/         self-checking tests (plain console app, no test framework)
```

## Build and run

```bash
dotnet build
dotnet run --project samples/AIAPdfEngine.Demo -- ./output          # writes 01_HelloWorld.pdf ... 18_HtmlModernLayout.pdf
dotnet run --project tests/AIAPdfEngine.Tests                       # round-trip tests
dotnet run --project tests/AIAPdfEngine.Tests -- C:\some\pdfs [pwd] # also reads/extracts/copies every PDF in a folder
```

The library has no package references. The only package the build restores is Microsoft's `NETStandard.Library` reference package, which the .NET SDK uses to compile any .NET Standard 2.0 project; it is needed at build time only and is not shipped with the DLL. The samples and tests run on .NET 8.

## Feature matrix (compared with iText 7)

✅ implemented · ⚠️ partial or simplified · ❌ not implemented

| Area | Feature | Status |
|---|---|---|
| **Kernel** | Create PDF 1.4–2.0, Flate compression, document info | ✅ |
| | Full compression (object streams + cross-reference streams) | ✅ `SetFullCompressionMode(true)` |
| | Read existing PDFs: xref tables/streams, object streams, incremental updates | ✅ |
| | Repair damaged files (rebuilds the xref by scanning) | ✅ |
| | Stamping mode `new PdfDocument(reader, writer)` | ✅ (rewrites the whole file; no incremental append) |
| | Copy pages between documents, `PdfMerger` (keeps bookmarks) | ✅ |
| | Page add/insert/remove/move/rotate, page sizes, crop box | ✅ |
| | Page events (`START_PAGE`, `END_PAGE`, `END_DOCUMENT`) | ✅ `END_PAGE` fires at close, so "Page X of Y" works directly |
| **Canvas** | Paths, rectangles, rounded rectangles, circles, ellipses, arcs, wedges, Bézier curves | ✅ |
| | Line width/cap/join/dash, clipping, transforms, save/restore state | ✅ |
| | RGB / CMYK / Gray colours, transparency, blend modes | ✅ |
| | Linear and radial gradients | ✅ |
| | Text operators (Tc, Tw, Tz, TL, Ts, Tr, TJ) | ✅ |
| | Form XObjects (templates), image XObjects | ✅ |
| | Tiling patterns, separation/ICC colour spaces | ❌ |
| **Fonts** | Standard 14 fonts with AFM metrics (WinAnsi) | ✅ (Times-Italic metrics included; ZapfDingbats approximate) |
| | TrueType / OpenType (CFF) embedding, Identity-H, ToUnicode | ✅ |
| | Glyph subsetting | ✅ for TrueType outlines; CFF fonts are embedded whole |
| | **Khmer shaping** (coeng subscripts, Coeng+Ro, pre-base and split vowels, robat, mark positioning) | ✅ pure C# OpenType engine, output identical to HarfBuzz (see below) |
| | Other complex scripts (Thai, Lao, Myanmar, Arabic, Indic), Latin kerning/ligatures | ❌ the engine is generic; only the Khmer shaper is written |
| | Font fallback (`SetFontFallback(...)`, per character) | ✅ |
| **Images** | JPEG (passthrough), PNG (palette, gray, RGB, alpha, 16-bit, interlaced), BMP | ✅ |
| | GIF, TIFF, JPEG 2000, JBIG2 | ❌ |
| **Layout** | `Document` with margins and automatic page breaks | ✅ |
| | `Paragraph` / `Text` / `Link` / `Tab`: fonts, size, colour, bold, italic, underline, strike-through, background, rise, character/word spacing, horizontal scaling, render mode | ✅ (bold/italic switch faces for standard fonts and are simulated for others) |
| | Alignment left/center/right/justified, first-line indent, fixed/multiplied leading | ✅ |
| | Margins, paddings, borders (solid, dashed, dotted, double, round dots), border radius, backgrounds | ✅ |
| | `Div`, `LineSeparator`, `AreaBreak`, keep-together, keep-with-next | ✅ |
| | `List`: bullets, custom symbols, decimal/roman/letters/greek, nesting | ✅ |
| | `Table`: point/percent/auto column widths, colspan, rowspan, header and footer repeated on every page, nested tables, vertical alignment | ✅ |
| | Table rows split across pages | ⚠️ rows (and rowspan groups) move to the next page whole; a single row taller than a page is not split |
| | `Image` element: scaling, auto-scale, alignment, rotation, opacity, inline images, fixed position | ✅ (oversized images are shrunk to the available width) |
| | `SetFixedPosition`, `ShowTextAligned` (with rotation), layout `Canvas` | ✅ |
| | Named destinations, internal links, bookmarks (outline tree) | ✅ |
| | Khmer line breaking | ✅ between dictionary words like Chrome/iText (ICU algorithm + word list, default), between syllables, or only at spaces / U+200B |
| | Floats, flexbox, grid, multi-column, absolute/fixed positioning, transforms (HTML and layout API), `Style` inheritance | ✅ |
| | Hyphenation | ❌ |
| | Right-to-left / bidi text | ❌ |
| **Annotations** | Link, text (sticky note), free text, square/circle, highlight/underline/strike-out | ✅ |
| | File attachments, ink, stamps, multimedia | ❌ |
| **Forms** | Text (single, multiline, password, comb), check box, radio group, combo box, list box, push button | ✅ with generated appearances |
| | Fill existing forms, read values, remove fields, flatten | ✅ |
| | XFA forms, JavaScript formatting/calculation | ❌ |
| **Security** | Password encryption AES-256 with permissions (RC4 / AES-128 are refused: they need MD5/RC4, see SECURITY.md) | ✅ |
| | Decrypt with user or owner password | ✅ |
| | Digital signatures (PAdES), certificate encryption | ❌ |
| **Extraction** | Text extraction (location-sorted and simple strategies, ToUnicode, encodings, Type3, `/ActualText`) | ✅ |
| | Image extraction, structure (tag) extraction | ❌ |
| **Barcodes** | QR code (versions 1–40, ECC L/M/Q/H, numeric/alphanumeric/UTF-8) | ✅ |
| | Code 128 (auto B/C), EAN-13 | ✅ |
| | PDF417, DataMatrix, Code 39, UPC-A/E | ❌ |
| **Standards** | Tagged PDF / PDF/UA, PDF/A, XMP metadata | ❌ |
| **Forms** | Khmer text inside form fields | ❌ field appearances use Helvetica |
| **HTML** | HTML + CSS → PDF (`HtmlConverter`, like pdfHTML) | ✅ document subset, see below |
| **SVG** | Inline `<svg>`, SVG files in `<img>`, `SvgConverter` (shapes, paths, text, gradients, clip paths, `use`) | ✅ vector output |
| **Fonts** | TTF, OTF, TTC, WOFF, WOFF2 (own Brotli decoder) | ✅ |
| **Add-ons** | Redaction (pdfSweep), OCR | ❌ |

## HTML to PDF

```csharp
using AIAPdfEngine.Html;

// one line
HtmlConverter.ConvertToPdf(new FileInfo("statement.html"), new FileInfo("statement.pdf"));

// with fonts, a base folder for images/CSS, and password protection
var props = new ConverterProperties()
    .SetBaseUri(@"C:\templates")                                    // resolves <img src>, <link href>, @font-face url()
    .SetFontProvider(new DefaultFontProvider()                       // standard PDF fonts + your files
        .AddFont(@"C:\Fonts\Battambang-Regular.ttf")
        .AddFont(@"C:\Fonts\Battambang-Bold.ttf"));
var writer = new PdfWriter("statement.pdf", new WriterProperties()
    .SetStandardEncryption("1234", "owner", EncryptionConstants.ALLOW_PRINTING, EncryptionConstants.ENCRYPTION_AES_256));
HtmlConverter.ConvertToPdf(htmlString, writer, props);

// or keep the Document open to add more content, or get layout elements only
Document doc = HtmlConverter.ConvertToDocument(htmlString, pdfDocument, props);
IList<IBlockElement> elements = HtmlConverter.ConvertToElements(htmlString, props);
```

**Fonts without any setup.** Khmer always renders: the DLL contains Hanuman Regular/Bold (OFL) and uses it for any Khmer
text that no other font can draw, so it never shows as "?" or empty boxes. When no font provider is set, the converter
also registers the fonts that were copied into `src/AIAPdfEngine/Resources/PrivateFonts` before the DLL was built
(e.g. AIA Everest – that folder is git-ignored, see its README); the regular one becomes the default font instead of Times.

**Images, stylesheets and fonts referenced by the HTML.** They are loaded by a resource retriever. The default one only reads files inside the base folder (`SetBaseUri`). It refuses `../` paths that leave the folder, absolute paths, `file:` URLs elsewhere, network shares and every http(s) URL. The library contains no HTTP client, so it never downloads anything by itself. `data:` URIs always work.

```csharp
// allow more local folders, e.g. templates that use url("../fonts/x.ttf")
props.SetResourceRetriever(new LocalResourceRetriever(@"C:	emplates", @"C:onts"));

// remote images: implement IResourceRetriever in your application and allow only hosts you trust
sealed class CdnRetriever : IResourceRetriever
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    readonly LocalResourceRetriever _local = new(@"C:	emplates");
    public byte[]? GetByteArrayByUrl(Uri url) =>
        url.Scheme == Uri.UriSchemeHttps && url.Host == "cdn.example.com" ? Http.GetByteArrayAsync(url).GetAwaiter().GetResult()
        : _local.GetByteArrayByUrl(url);
}
```

**pdfHTML or Chrome layout.** By default the converter follows iText pdfHTML's layout rules, so an application that used
pdfHTML gets the same pages without code changes (screen media, 36pt margins, no shrink-to-fit, unknown tags such as `<page>`
ignored, iText line heights and table widths). For HTML designed in a browser, imitate Chrome's "Print to PDF" instead
(print media, 1cm margins, shrink-to-fit):

```csharp
var props = new ConverterProperties().SetRenderingMode(HtmlRenderingMode.Chrome);   // CLI: HtmlToPdf in.html out.pdf --chrome
```

The output is a normal AIAPdfEngine document, so merging (`PdfMerger`), stamping, encryption and text extraction all work with it. Fonts load from `@font-face { src: url(...) }` or from the `FontProvider`. Every registered font is also used as an automatic fallback, so Khmer text renders even when the CSS says `font-family: Arial`.

**Supported HTML**
* Text and inline elements:
  * `p`, `div`, `span`, `h1`–`h6`
  * `b/strong`, `i/em`, `u/ins`, `s/del`, `mark`, `small/big`, `sub/sup`, `code/kbd/pre`
  * `a` (URL, `mailto:`, `#anchor` links to `id`s), `br`, `wbr`, `blockquote`, `hr`
* Lists: `ul/ol/li` (nested, `start`, `type`), `dl/dt/dd`
* Tables: `table/thead/tbody/tfoot/tr/th/td`, `caption`, `col`, `colspan`/`rowspan`. Header and footer rows repeat on every page.
* Images: `img` from a file in an allowed folder, a `data:` URI or your own `IResourceRetriever` (e.g. http(s)); PNG, JPEG, BMP and SVG.
* SVG: inline `<svg>` and SVG files are drawn as vectors (shapes, paths, text, gradients, clip paths, `use`/`symbol`, CSS styles).
* Sectioning elements: `section`, `article`, `header`, `footer`, `main`, `nav`, `aside`, `figure`, `figcaption`, `address`
* Head and document info: `<style>`, `<link rel=stylesheet>`, `@import`, `<title>`, `<meta>`
* Form controls: `input` (text-like types, checkbox, radio, buttons, date, color, range), `select`, `textarea`, `button`, `progress`, `meter` are drawn like Chrome prints them. `ConverterProperties.SetCreateAcroForm(true)` (CLI `--acroform`) turns them into fillable PDF form fields.
* Media: `video` shows its `poster`, `object`/`embed` show image or SVG data. In Chrome mode `canvas` and `iframe` keep their empty box (pdfHTML prints nothing for them).
* Legacy attributes: `align`, `valign`, `bgcolor`, `width`, `height`, `border`, `cellpadding`, `<font>`

**Supported CSS**
* Selectors:
  * type, `.class`, `#id`, `*`, attribute selectors (`[a]`, `=`, `^=`, `$=`, `*=`, `~=`, `|=`)
  * descendant, `>`, `+` and `~` combinators
  * `:first-child`, `:last-child`, `:nth-child(odd/even/an+b)`, `:not()`
  * correct specificity and `!important`
* Box model: `margin`/`padding`/`border` (all forms, solid/dashed/dotted/double/inset/outset), `border-radius`, `background(-color)` with `rgba()` transparency, `width`/`max-width`/`height`/`min-height`, `box-sizing`, `margin: 0 auto` centring. Vertical margins collapse.
* Text: `color`, `font` / `font-family` stacks, `font-size` (px, pt, em, rem, %, keywords), `font-weight`, `font-style`, `line-height`, `text-align` (incl. `justify`), `text-indent`, `text-decoration`, `text-transform`, `letter-spacing`, `word-spacing`, `white-space`, `vertical-align`
* Lists and tables: `list-style(-type)`, `border-collapse`
* Display: `display: none/block/inline/inline-block/flow-root/table…`, `visibility`, `opacity`
* Positioning and effects: `float` + `clear` (text wraps around floats), `position: relative/absolute/fixed` with offsets and `z-index`, `transform`, `overflow: hidden`, `box-shadow`, `background-image` (size, repeat, position)
* Generated content: `::before/::after` with `content` strings, `attr()`, `counter()`/`counters()`, quotes
* Pagination: `page-break-*` / `break-*`
* Custom properties: `var(--x, fallback)`
* Paged media: `@page { size; margin }`, margin boxes (`@top-left/center/right`, `@bottom-…`) with `content: "Page " counter(page) " of " counter(pages)`, `counter(page, khmer)` for Khmer numerals, and `@page :first`
* Values: `calc()`, `min()`, `max()`, `clamp()`, `vw/vh/vmin/vmax`
* Other at-rules: `@media` with types and width/height/orientation queries, `@font-face` (TTF, OTF, WOFF, WOFF2, also as `data:` URIs)
* Flexbox: row/column (and reverse), wrap, `flex` grow/shrink/basis, `gap`, `justify-content`, `align-items/self`, `order`, auto margins
* Grid: `grid-template-columns/rows` (px, %, fr, auto, min/max-content, `minmax()`, `repeat()` incl. `auto-fill`), line placement and spans, `grid-template-areas`, auto-placement, gaps, alignment
* Multi-column: `columns`, `column-count/width/gap/rule/fill` (balanced like Chrome)

**Not supported:** JavaScript (scripts are not run, so content a script would create or draw on a `canvas` is missing – the same as pdfHTML), CSS animations and transitions, `audio`, `iframe` contents, right-to-left text. Neither this engine nor pdfHTML is a browser.

**Verification:** the showcase, invoice and Khmer statement samples were compared page by page with Chrome's print-to-PDF of the same HTML. Layout, fonts, colours, tables and page breaks are visually equivalent; small differences remain in exact line heights and spacing.

## Khmer

```csharp
var khmer = PdfFontFactory.CreateFont(@"C:\Fonts\Battambang-Regular.ttf"); // any Khmer .ttf/.otf file
var helv  = PdfFontFactory.CreateFont(StandardFonts.HELVETICA);

using var pdf = new PdfDocument(new PdfWriter("khmer.pdf"));
using var doc = new Document(pdf);
doc.SetFont(khmer).SetFontFallback(helv);      // Helvetica supplies symbols the Khmer font lacks (– × ÷ ‰ •)
doc.Add(new Paragraph("ព្រះរាជាណាចក្រកម្ពុជា ជាតិ សាសនា ព្រះមហាក្សត្រ"));
doc.Add(new Paragraph("Policy No. / លេខបណ្ណសន្យា: AIA-2026-000123").SetFont(helv).SetFontFallback(khmer));
```

Shaping happens automatically for any embedded TrueType/OpenType font whenever the text contains Khmer, both in the layout engine and in `PdfCanvas.ShowText`. There is nothing to switch on.

How it works (`src/AIAPdfEngine/Kernel/Font/Shaping`):

* `OpenTypeTables.cs` parses GSUB, GPOS and GDEF:
  * GSUB: single, multiple, alternate, ligature, context and chaining-context lookups, plus extensions.
  * GPOS: single and pair adjustment, mark-to-base, mark-to-ligature, mark-to-mark, and context positioning.
* `LayoutEngine.cs` applies lookups the way HarfBuzz does:
  * lookup flags and mark-filtering sets
  * ZWJ/ZWNJ skipping rules
  * nested context lookups
  * mark attachment chains
* `KhmerShaper.cs` is a port of HarfBuzz's Khmer shaper:
  * split-vowel decomposition
  * syllable grammar and dotted-circle insertion for broken clusters
  * Coeng+Ro and pre-base vowel reordering
  * the `pref/blwf/abvf/pstf/cfar` and `pres/abvs/blws/psts/clig` feature stages
  * `abvm/blwm/mark/mkmk/dist/kern` positioning
* In the PDF, shaped text is written as a positioned `TJ` and wrapped in `/ActualText`. Copy/paste and text extraction therefore return the original logical Khmer text, and the ToUnicode map is still filled for viewers that ignore `/ActualText`.

**Verification.** The shaper was compared glyph by glyph (glyph id, advance and mark offsets) with HarfBuzz 11 on 8 Khmer font families: Battambang, Hanuman, Kantumruy Pro, Khmer, Moul, Noto Sans Khmer, Noto Serif Khmer and Siemreap. The test set was a corpus of real phrases plus 5,500 random valid and invalid syllable strings per font, about 44,000 strings in total, with **0 differences in Khmer shaping**. One corpus line differed in Kantumruy, but only in the kerning of the Latin letters "(COI)" inside a Khmer sentence: HarfBuzz kerns them as part of the Khmer run, while AIAPdfEngine leaves Latin unkerned. One method note: HarfBuzz prefers an Apple `morx` table when a font has one (Khmer.ttf and Siemreap.ttf do), so those two were compared on their OpenType tables. `tests/AIAPdfEngine.Tests` keeps a set of HarfBuzz reference results as regression tests.

**Line breaking.** Khmer is usually written without spaces between words, so lines break between dictionary words, exactly like ICU (Chrome, iText): AIAPdfEngine contains a port of ICU's Khmer break engine and ICU's Khmer word list (`src/AIAPdfEngine/Resources`, Unicode License V3). The port gave the same breaks as ICU 74 on more than 4,400 test strings. A word wider than the line is split between syllables, never inside one. ZERO WIDTH SPACE (U+200B) is always a break opportunity and is not drawn. `TextBreaking.KhmerLineBreaking = KhmerLineBreakMode.SyllableBoundaries` breaks between any syllables instead; `SpacesOnly` breaks only at spaces and U+200B.

## Verification

The library was tested on Linux with .NET 8 and, for .NET Framework, with Mono (net472 profile), where all samples produce byte-identical PDFs:

* Every sample PDF passes `qpdf --check` with no warnings and renders correctly with Poppler.
* All QR, Code 128 and EAN-13 barcodes decode back to their input with zxing-cpp.
* The reader opens files produced by LibreOffice, pdfLaTeX, Matplotlib and ReportLab. It also opens qpdf-rewritten files: linearized, object streams, QDF, AES-256 encrypted, and a file with a corrupted xref.
* Encrypted output opens in qpdf with both the user and the owner password.

## Legacy encryption (RC4, AES-128) is not supported

Encrypt documents with `EncryptionConstants.ENCRYPTION_AES_256`. RC4 and AES-128 (security handler revisions 2–4) need MD5 and RC4, which ISO 32000 prescribes for them. Both are broken algorithms (CWE-327), so AIAPdfEngine contains neither: opening or writing such a file throws `UnsupportedEncryptionException`. `PdfSecurityScanner` still checks these files without decrypting them.

```csharp
new WriterProperties().SetStandardEncryption(userPwd, ownerPwd, EncryptionConstants.ALLOW_PRINTING, EncryptionConstants.ENCRYPTION_AES_256);
```

## Checking uploaded PDFs for dangerous features

`PdfSecurityScanner.FindDangerousFeatures` checks a PDF before your application accepts it, for example before OCR or archiving. An empty list means nothing dangerous was found. It needs no extra package.

```csharp
using AIAPdfEngine.Kernel.Utils;

List<string> findings = PdfSecurityScanner.FindDangerousFeatures(uploadStream); // also: (string path), (byte[] pdf)
if (findings.Count > 0)
    return Reject(string.Join("; ", findings));
// uploadStream is back at its original position: continue with it as before
```

| Finding | Meaning |
|---|---|
| `OpenAction executes JavaScript` | the document runs JavaScript when it is opened |
| `OpenAction launches external application` | the document starts a program or opens a file when it is opened |
| `Corrupted PDF Structure: <message>` | the file cannot be read as a PDF (for example a renamed picture or text file) |

The check reads the stream from its start, restores the stream position afterwards and leaves the stream open. A document that needs a user password to open is not reported (it cannot be inspected); `new PdfDocument(new PdfReader(stream))` then throws `AIAPdfEngine.Kernel.Exceptions.BadPasswordException`. Sample `17_SecurityScan` runs the same uploads through an upload handler without the check and with it.

## Differences from iText worth knowing

* `END_PAGE` handlers run when the document is closed, not when each page is finished. Because of this, the total page count is always available in the handler. Use `START_PAGE` for content that should appear under the page content.
* On standard fonts, `SetBold()` and `SetItalic()` switch to the real bold or italic face (for example Helvetica-Bold). On embedded fonts they are simulated, as in iText.
* Images wider than the available area are scaled down automatically.
* Khmer is shaped by AIAPdfEngine's own engine (no HarfBuzz, no native code). Other complex scripts (Thai, Arabic, Indic...) would each need their own shaper module on top of the same OpenType engine.
* Latin text is not kerned. iText doesn't kern by default either.
