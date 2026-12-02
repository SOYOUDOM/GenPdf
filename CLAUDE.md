# MiniPdf – project guide for Claude Code

A dependency-free PDF library for .NET 8 with an **iText 7-style API** (namespaces `MiniPdf.*` mirror `iText.*`).
It is used for insurance documents (policy statements, COI tables, invoices) in **Khmer and English**.

## Hard rules
- **No NuGet packages** in `src/MiniPdf`. Only the .NET BCL (System.IO.Compression, System.Security.Cryptography, System.Net.Http).
  If something truly cannot be done without a package, stop and ask; only MIT-licensed packages are acceptable.
- `nuget.config` clears all package sources on purpose (it proves the build is offline). Do not remove it.
- Keep the iText-like public API (fluent setters returning the element, `PdfDocument/PdfWriter/Document/Paragraph/Table/Cell...`).
- Build must stay at **0 warnings, 0 errors**. Do not break existing samples or tests.
- Every change gets verified (see "Verification") before it is reported as done.

## Commands
```bash
dotnet build                                                     # whole solution
dotnet run --project samples/MiniPdf.Demo -- ./output            # 15 samples -> ./output/*.pdf
dotnet run --project samples/MiniPdf.Demo -- ./output 13_HtmlShowcase   # run selected samples by name
dotnet run --project tests/MiniPdf.Tests                         # self-checking tests (expect "N passed, 0 failed")
dotnet run --project tests/MiniPdf.Tests -- <folder-with-pdfs> [password]   # also read/extract/copy third-party PDFs
dotnet run --project tools/HtmlToPdf -- in.html out.pdf [font.ttf ...]      # HTML CLI
tools/html-compare.sh file.html [font.ttf ...]   # MiniPdf vs Chrome print-to-PDF (A4), rasterized to html-compare/*.png
tools/shaping/compare.sh font.ttf ...    # Khmer shaping vs HarfBuzz (needs: pip install uharfbuzz)
```
Tests are a plain console app (`tests/MiniPdf.Tests/Program.cs`) with a tiny `Test(name, () => ...)` / `Assert(...)` helper –
no test framework package. Add new tests there.

## Layout of src/MiniPdf
| Folder | What |
|---|---|
| `Kernel/Pdf` | Object model (`PdfObjects.cs`), `PdfWriter` (xref tables, object streams, encryption hook), `PdfReader` (xref/xref-streams, object streams, repair, decryption), `PdfDocument`, `PdfPage`, outlines/destinations/actions/annotations (`Navigation.cs`), `PdfTokenizer`, `Filters` |
| `Kernel/Canvas` | `PdfCanvas` (all graphics/text operators), `PdfFormXObject`, `PdfImageXObject`, `PdfExtGState`, `PdfShading` |
| `Kernel/Font` | Standard-14 metrics, `PdfType1Font`, `PdfType0Font` (Identity-H, subsetting, ToUnicode, shaped output), `TrueTypeFont` (sfnt parser + glyf subsetter), `PdfFontFactory` |
| `Kernel/Font/Shaping` | OpenType engine: `OpenTypeTables.cs` (GSUB/GPOS/GDEF parse), `LayoutEngine.cs` (`LookupApplier`: HarfBuzz-compatible lookup application), `KhmerShaper.cs` (+ `TextShaper` entry point) |
| `Kernel/Crypto` | Standard security handler: RC4-128, AES-128 (R4), AES-256 (R6) |
| `Kernel/Parser` | Text extraction (`PdfCanvasProcessor`, Location/Simple strategies, ToUnicode, Type3, `/ActualText`) |
| `Kernel/Utils` | `PdfMerger` |
| `IO/Image` | JPEG (passthrough), PNG (all types, alpha → SMask, interlace), BMP |
| `Layout` | `Document`, `Canvas`, elements (`Elements.cs`), properties, borders, `Renderer/LayoutEngine.cs` + `Renderer/LayoutModel.cs` |
| `Forms` | AcroForm create/fill/flatten with generated appearances |
| `Barcodes` | QR (v1–40), Code128, EAN-13 |
| `Html` | `HtmlParser` (tolerant DOM), `Css.cs` (parser, selectors, values), `StyleResolver` (cascade, UA sheet, shorthands, var()), `FontProvider`, `HtmlConverter` (+ internal `HtmlBuilder`) |

## Architecture notes (read before editing)
- **Writer**: objects are numbered at write time by walking from the catalog/info/encrypt dicts; anything reachable and
  marked `IndirectFlag` (streams always) becomes an indirect object. Unreachable objects are simply not written.
- **Reader**: loads all objects eagerly, then replaces `PdfIndirectReference`s with real objects. Stamping mode
  (`new PdfDocument(reader, writer)`) rewrites the whole file (no incremental update).
- **Events**: `END_PAGE` handlers run at `PdfDocument.Close()` for every page, so total page count is known (differs from iText).
- **Layout engine**: elements → list of `LItem` (`LRow` unbreakable rows, `LBlockStart/End` for decorations, `LPageBreak`).
  `Paginator` places them; backgrounds of blocks that split across pages go to an "under" content stream.
  Margin spacers at the top of a page are dropped only after an automatic break; at the document start and after a forced
  break (`AreaBreak`, CSS `break-before: page`) they stay (CSS fragmentation, Chrome, iText). Paragraph line groups honour
  orphans/widows (`SetOrphansControl/SetWidowsControl`, CSS default 2).
  Properties resolve own → style → parent (if inherited) → element default (`Ctx`). Margins/paddings are boxed `float`s.
  `Paragraph` defaults: margins 4pt, leading ×1.35. `Cell` defaults: padding 2, solid 0.5 black border.
  Tables default to **collapsed** borders (centred on cell edges; each shared edge takes the wider border and both cells
  reserve half of it, the outer halves lie inside the table box – CSS 2.1 17.6.2 / iText). `SetBorderCollapse(SEPARATE)` +
  `SetHorizontalBorderSpacing/SetVerticalBorderSpacing`: cells draw their whole borders inside their box, spacing between them.
  `Leading.NORMAL` = per-font ascent+descent+lineGap, each rounded to whole CSS px (Blink), union over the fonts of the line.
  HTML leadings (`Leading.Css`) use the same Blink line box for numbers/lengths: per inline box rounded px ascent/descent,
  half-leading above floored to whole px, a factor applied to the LayoutUnit (1/64 px) font size; inline images contribute
  their margin box (negative margins too) and `vertical-align` top/middle/bottom (`Property.VERTICAL_ALIGNMENT` on the image).
  HTML documents paint text baselines on whole CSS px below the page area top (`DrawContext.SnapY`), like Chrome.
  Table rows never split across pages (whole rows move).
- **Fonts/shaping**: `PdfType0Font.GetWidth(string)` and `PdfCanvas.ShowText` shape automatically when text contains Khmer;
  output is a positioned `TJ` wrapped in `/Span <</ActualText ...>> BDC ... EMC`. Shape results are cached per string.
  Khmer line breaking = syllable boundaries (`TextBreaking.KhmerLineBreaking`). Font fallback: `SetFontFallback(...)` (inherited).
- **HTML**: parse → cascade per node (`StyleResolver.Compute`, var() substituted before shorthand expansion) →
  `HtmlBuilder.Blocks()` groups inline runs into anonymous `Paragraph`s, blocks become `Div/Paragraph/List/Table/Image/LineSeparator`.
  Sibling + parent/first-child vertical margins collapse. Flex rows and grid columns are approximated by borderless tables.
  `@page` size/margins and margin boxes (`counter(page)`, `counter(pages)`, `counter(page, khmer)`) are drawn in an END_PAGE handler.
  All registered `FontProvider` fonts are appended as fallbacks (so Khmer works even with `font-family: Arial`).
  `DefaultFontProvider` also finds installed system fonts by family name like a browser (`SystemFonts`: lazy name-table
  index of the OS font folders, .ttc via `PdfFontFactory.CreateTtcFont`; `registerSystemFonts: false` turns it off).
  Chrome print defaults are mirrored (`HtmlBuilder.ApplyPageBox`): default margins 28pt; the page area starts at the margin
  rounded to whole CSS px and is laid out at ceil(paper − margins) px (A4: origin 37px, 720×1048px; exact ISO paper sizes);
  shrink-to-fit of over-wide content (at most to 2/3), `line-height: normal` from font metrics, UA
  `table { border-collapse: separate; border-spacing: 2px }` (`cellspacing` supported). Inherited em/%-lengths
  (`line-height`, `letter-spacing`, `word-spacing`) compute where declared. Outside list markers end one space before the
  text; disc/circle/square markers are vector shapes with Blink's geometry (`List.MarkerShape`).
  Compare with `tools/html-compare.sh` and compare **baselines** (pdfminer `matrix[5]`), not pdftotext boxes: Chrome embeds
  Liberation fonts where we use the standard 14, so glyph boxes differ although baselines match. Chrome in this container
  maps "Helvetica Neue" to Inter (fontconfig) – Windows Chrome falls back to Arial like MiniPdf.

## Shaping engine – lessons that must not regress
The Khmer shaper is a port of HarfBuzz `hb-ot-shaper-khmer` and matched HarfBuzz 11 with **0 differences** on 8 fonts
(~44k strings). Keep these details:
- Feature stages: [locl, ccmp, pref, blwf, abvf, pstf, cfar] per-syllable → [pres, abvs, blws, psts, rlig, calt, clig, rclt];
  **`liga` is disabled for Khmer**; GPOS [abvm, blwm, mark, mkmk, curs, dist, kern]. Lookups in a stage run in lookup-index order.
- Manual joiners: Khmer features and GPOS `mark`/`mkmk` do NOT auto-skip ZWJ; ZWNJ is always skippable in GPOS.
- A glyph touched by any GSUB substitution is no longer default-ignorable (HarfBuzz "substituted" flag).
- Syllable grammar quirk (verified against HarfBuzz): a broken cluster may start with one Robatic (U+17C9/17CA/17CC);
  U+17B4/17B5 = Other, U+17D3/17DD = Ygroup, U+17D9 = Placeholder.
- HarfBuzz prefers an Apple `morx` table if present – strip `morx/feat/prop` from a font before comparing.
- When changing anything in `Kernel/Font/Shaping`, run `tools/shaping/compare.sh` on several Khmer fonts and the
  "Khmer shaping == HarfBuzz" tests; mismatches must stay at 0.

## Verification (do this for every change)
1. `dotnet build` – 0 warnings.
2. `dotnet run --project tests/MiniPdf.Tests` – all pass; add a test for the new behaviour.
3. Run affected samples; validate with `qpdf --check out.pdf` (if available).
4. Look at the result: `pdftoppm -r 60 -png out.pdf page` and inspect the PNGs. For HTML work use `tools/html-compare.sh`
   and compare with Chrome. Text: `pdftotext out.pdf -` must return the original (logical) text, also for Khmer.
5. Barcodes: decode rendered PNGs (e.g. `pip install zxing-cpp`) – output must equal the input.

## Backlog (highest value first – confirm priorities with the user)
1. Real-world HTML templates from the user: convert, compare with Chrome, fix differences.
2. HTML: `float` (text wrapping around images/boxes), `position: absolute` inside a page, `::before/::after` content,
   `calc()`, `background-image`, `inline-block` boxes, flex-wrap / column flex, `<svg>` (basic shapes).
3. Interactive AcroForm fields from HTML `<input>/<select>` (option) and **Khmer text inside form fields** (appearances use Helvetica today).
4. Table rows taller than a page should split; `orphans/widows`.
5. Khmer dictionary-based word breaking (better than syllable breaking); kerning/ligatures for Latin (opt-in).
6. Other complex scripts on the same engine (Thai, Lao, Myanmar, Indic, Arabic + bidi).
7. Standards: PDF/A-2b (XMP + output intent), tagged PDF/UA, digital signatures (PAdES, System.Security.Cryptography.Pkcs is BCL-adjacent – check licence/package rules first).
8. Packaging: `dotnet pack` to a `.nupkg` and publish to the company's Sonatype Nexus NuGet feed.

## Style
- C# 12, nullable enabled, file-scoped namespaces, iText-like names (`SetFontSize`, `AddCell`, `GetNumberOfPages`).
- Public API documented with `///` summaries; internal helpers `internal`. Keep files cohesive; no new top-level folders without reason.
- Prefer small, verified steps; show the user rendered output (PNG/PDF) for visual changes.
