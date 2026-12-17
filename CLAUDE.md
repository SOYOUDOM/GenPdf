# AIAPdfEngine – project guide for Claude Code

A dependency-free PDF library for **.NET Standard 2.0** (runs on .NET Framework 4.6.1+ and .NET Core/.NET 5+) with an **iText 7-style API** (namespaces `AIAPdfEngine.*` mirror `iText.*`).
It is used for insurance documents (policy statements, COI tables, invoices) in **Khmer and English**.

## Hard rules
- **No NuGet packages** in `src/AIAPdfEngine`. Only the .NET BCL (System.IO.Compression, System.Security.Cryptography, System.Net.Http).
  If something truly cannot be done without a package, stop and ask; only MIT-licensed packages are acceptable.
- The library targets **netstandard2.0** so .NET Framework apps can use it. Only use APIs that exist in .NET Standard 2.0
  (no `Span`/`AsSpan`, `MathF`, `ZLibStream`, `X.HashData`, `Encoding.Latin1`, `Math.Clamp`, `TryAdd`, `string.StartsWith(char)` from
  the framework...). `Compat/NetCompat.cs` has internal stand-ins (`NetCompat.Sha256/RandomBytes/Latin1/Clamp/ZlibCompress`,
  `MathF`, `ReferenceEqualityComparer`, extension methods) and `Compat/LanguagePolyfills.cs` the compiler types for `init`,
  records, ranges (`s[1..]`, `a[^1]`) and nullable attributes. Array range slicing (`arr[1..3]`) is not available – use `SubArray`.
  Samples/tests/tools stay on net8.0. To check .NET Framework behaviour, build a net472 exe with the Demo sources and run it with Mono.
- `nuget.config` keeps nuget.org only for the SDK's `NETStandard.Library` reference package (build time only). Do not add packages.
- **Security scan (Veracode) rules**: no `HttpClient`/`WebClient`/`System.Random`/`Process` in the library. HTML resources
  go through `IResourceRetriever` (`Html/ResourceRetriever.cs`; default `LocalResourceRetriever` = base folder only, fixed at
  construction so `<base href>` cannot widen it; it opens only paths found by listing the allowed folders, never a path
  built from the URL). **No MD5/RC4/SHA-1 anywhere in the shipped code** (Veracode CWE-327): the legacy security handler (R2–R4: RC4,
  AES-128) calls `Kernel/Crypto/LegacyEncryption` (`ILegacyEncryptionAlgorithms`), which has no implementation, so such
  files throw `UnsupportedEncryptionException`; the old add-on assembly was deleted on purpose – do not bring it back.
  Only the tests register a test-only MD5/RC4 (`TestLegacyAlgorithms`) to keep those code paths covered. A test checks the core DLL's
  type references for banned APIs. Random values (file IDs, subset tags) = `NetCompat.RandomBytes`. See SECURITY.md.
- **Fix behaviour, never a template** (user's standing rule): every HTML/CSS fix must implement what the HTML5/CSS specs
  and real engines do – iText 7 pdfHTML for the default mode, Chrome for Chrome mode – for any document. Never special-case
  a template, class name, selector or value to make one of the user's files look right. Find the general rule first
  (minimal repro HTML + real pdfHTML/Chrome output), then implement it and test it with that repro, not with the template.
  If the reference engine gives the same "wrong" result, the template is at fault: report it, don't patch around it.
- Keep the iText-like public API (fluent setters returning the element, `PdfDocument/PdfWriter/Document/Paragraph/Table/Cell...`).
- Build must stay at **0 warnings, 0 errors**. Do not break existing samples or tests.
- Every change gets verified (see "Verification") before it is reported as done.

## Commands
```bash
dotnet build                                                     # whole solution
dotnet run --project samples/AIAPdfEngine.Demo -- ./output            # 18 samples -> ./output/*.pdf
dotnet run --project samples/AIAPdfEngine.Demo -- ./output 13_HtmlShowcase   # run selected samples by name
dotnet run --project tests/AIAPdfEngine.Tests                         # self-checking tests (expect "N passed, 0 failed")
dotnet run --project tests/AIAPdfEngine.Tests -- <folder-with-pdfs> [password]   # also read/extract/copy third-party PDFs
dotnet run --project tools/HtmlToPdf -- in.html out.pdf [--chrome] [--no-shrink] [--acroform] [--margin pt] [--allow-dir dir] [font.ttf|fontDir ...]  # HTML CLI
tools/html-compare.sh file.html [font.ttf ...]   # AIAPdfEngine vs Chrome print-to-PDF (A4), rasterized to html-compare/*.png
tools/template-check/check.sh templatesDir fontsDir   # every template: pdfHTML | Chrome mode | Chrome, page counts + word-position score (see its README)
tools/shaping/compare.sh font.ttf ...    # Khmer shaping vs HarfBuzz (needs: pip install uharfbuzz)
dotnet run --project tools/PdfCompare        # ALL letter templates vs iText7 -> Letter-Comparison/Letters-comparison_<time>/ (fonts: assets/letters/fonts, git-ignored; never edit the templates)
tools/AuditHarness/run.sh [case ...]         # adversarial cases (bombs, deep nesting, fuzzing, small stacks), each in its own process with a timeout; see docs/audit/
```
Tests are a plain console app (`tests/AIAPdfEngine.Tests/Program.cs`) with a tiny `Test(name, () => ...)` / `Assert(...)` helper –
no test framework package. Add new tests there.

## Layout of src/AIAPdfEngine
| Folder | What |
|---|---|
| `Kernel/Pdf` | Object model (`PdfObjects.cs`), `PdfWriter` (xref tables, object streams, encryption hook), `PdfReader` (xref/xref-streams, object streams, repair, decryption), `PdfDocument`, `PdfPage`, outlines/destinations/actions/annotations (`Navigation.cs`), `PdfTokenizer`, `Filters` |
| `Kernel/Canvas` | `PdfCanvas` (all graphics/text operators), `PdfFormXObject`, `PdfImageXObject`, `PdfExtGState`, `PdfShading` |
| `Kernel/Font` | Standard-14 metrics, `PdfType1Font`, `PdfType0Font` (Identity-H, subsetting, ToUnicode, shaped output), `TrueTypeFont` (sfnt parser + glyf subsetter), `PdfFontFactory` |
| `Kernel/Font/Shaping` | OpenType engine: `OpenTypeTables.cs` (GSUB/GPOS/GDEF parse), `LayoutEngine.cs` (`LookupApplier`: HarfBuzz-compatible lookup application), `KhmerShaper.cs` (+ `TextShaper` entry point) |
| `Kernel/Crypto` | Standard security handler: AES-256 (R6); RC4 / AES-128 (R2–R4) are refused (no MD5/RC4 in the library) |
| `Kernel/Parser` | Text extraction (`PdfCanvasProcessor`, Location/Simple strategies, ToUnicode, Type3, `/ActualText`); a strategy that also implements `IGraphicsListener` gets painted paths and images |
| `Kernel/Utils` | `PdfMerger`, `PdfSecurityScanner.FindDangerousFeatures` (catalog /OpenAction JavaScript/Launch, unreadable files; user-password files pass) |
| `Kernel/Exceptions` | `PdfException`, `BadPasswordException` (iText namespace) |
| `IO/Image` | JPEG (passthrough), PNG (all types, alpha → SMask, interlace), BMP |
| `Layout` | `Document`, `Canvas`, elements (`Elements.cs`), properties, borders, `Renderer/LayoutEngine.cs` + `Renderer/LayoutModel.cs` |
| `Forms` | AcroForm create/fill/flatten with generated appearances |
| `Barcodes` | QR (v1–40), Code128, EAN-13 |
| `Html` | `HtmlParser` (tolerant DOM), `Css.cs` (parser, selectors, values), `StyleResolver` (cascade, UA sheet, shorthands, var()), `FontProvider`, `HtmlConverter` (+ internal partial `HtmlBuilder`; `FormControls.cs`: controls, AcroForm fields, canvas/iframe/video) |
| `Svg` | `SvgRenderer` (internal: SVG → `PdfFormXObject`, deferred drawing), public `Svg.Converter.SvgConverter` (iText-like) |

## Architecture notes (read before editing)
- **Writer**: objects are numbered at write time by walking from the catalog/info/encrypt dicts; anything reachable and
  marked `IndirectFlag` (streams always) becomes an indirect object. Unreachable objects are simply not written.
- **Reader**: an object is decrypted at most once (`_decrypted`): object streams are decrypted either as an object or when
  their contents are loaded, whichever comes first (third-party files, e.g. qpdf AES + object streams).
  Loads all objects eagerly, then replaces `PdfIndirectReference`s with real objects. Stamping mode
  (`new PdfDocument(reader, writer)`) rewrites the whole file (no incremental update).
- **Catalog**: `PdfDocument.GetCatalog()` returns a `PdfCatalog` wrapper like iText (`GetPdfObject()` = the dictionary).
  `PdfReader.SetUnethicalReading` exists for iText compatibility only (permissions are never enforced when reading).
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
  Auto table layout (Blink): column min/max = widest cell contribution (`Intrinsic()`: CSS min/max-content of any block –
  paragraph words, nested Div/List/Table, images; percent-sized HTML images count 0 / their auto size), ceiled to LayoutUnits.
  `Table.ColumnHints` (HTML): every `<col>` and colspan=1 cell with a width contributes; the largest percentage wins and
  beats fixed widths (fixed = max over cells, content box + padding + border, half borders when collapsed); percentages
  are capped at 100% in column order; extra width goes to auto, else fixed, else percent columns. `table-layout: fixed`
  uses `<col>`s, else the first row only. A table is never narrower than its min-content.
  Line breaking ignores run boundaries: an atom that continues the previous run's word is `Atom.Glued` and moves with it
  ("PREMIUM<sup>PAYOR</sup>", "code(),"); UAX #14 LB25: no break between '-' or '/' and a digit ("17/07/2036").
  Overflowing lines are start-aligned (CSS Text). `Ctx.OverflowLimit` (HTML, `Document.CssOverflow`): tables at their
  min-content and over-long words may overflow their container up to the page area edge (+1px) instead of being squeezed
  or split; `Ctx.Probe` (`LayoutEngine.MeasureOverflow`) records how far content overflows on a measuring pass.
- **Fonts/shaping**: `PdfType0Font.GetWidth(string)` and `PdfCanvas.ShowText` shape automatically when text contains Khmer;
  output is a positioned `TJ` wrapped in `/Span <</ActualText ...>> BDC ... EMC`. Shape results are cached per string.
  Khmer line breaking = dictionary words (`KhmerWordBreaker`: port of ICU's KhmerBreakEngine + ICU khmerdict, embedded
  gzipped in `Resources/`, Unicode License; verified identical to ICU 74 `ubrk` on 4400+ strings – Chrome ships a trimmed
  dictionary, so Chrome splits some compounds more). Words wider than the line split between syllables, never inside
  one. `TextBreaking.KhmerLineBreaking` = Dictionary (default) / SyllableBoundaries / SpacesOnly. U+200B is a break
  opportunity that is never drawn. Font fallback: `SetFontFallback(...)` (inherited).
- **HTML**: parse → cascade per node (`StyleResolver.Compute`, var() substituted before shorthand expansion) →
  `HtmlBuilder.Blocks()` groups inline runs into anonymous `Paragraph`s, blocks become `Div/Paragraph/List/Table/Image/LineSeparator`.
  Sibling + parent/first-child vertical margins collapse. Flexbox and grid are laid out natively (`Layout/Renderer/FlexGridLayout.cs`,
  also multi-column: Blink balancing, the multicol container is a BFC); floats per block formatting context with line
  bands; absolute/fixed boxes are resolved against their containing block, painted after in-flow content in z-index order;
  transforms/relative offsets/clips/opacity are `LEffectStart/End` items. `calc()/min()/max()/clamp()`, vw/vh, @media
  width queries, `::before/::after` (counters, quotes, attr()).
  Form controls (`FormControls.cs`): boxes with Chrome's sizes over a UA sheet (`FormUserAgentCss`: Chrome's 2px inset
  borders drawn as 1px + 1px padding), `InlineBox.Baseline` = text baseline (checkbox: border-box bottom on the baseline,
  progress/meter −0.2em), graphics drawn in `Div.OnPlaced` (`PlacedBox`: canvas + page rect). `SetCreateAcroForm(true)`
  adds AcroForm widgets over the padding box; the page text is drawn invisible (opacity 0) so the field shows the value.
  Input `size` width = size × round(xAvgCharWidth) + round(bbox width) − round(avg) px (Liberation metrics for the
  standard 14). pdfHTML mode: canvas/iframe/audio produce nothing (no tag worker), video poster / embed images are shown.
  `@page` size/margins and margin boxes (`counter(page)`, `counter(pages)`, `counter(page, khmer)`) are drawn in an END_PAGE handler.
  All registered `FontProvider` fonts are appended as fallbacks (so Khmer works even with `font-family: Arial`).
  Built-in fonts (`Kernel/Font/BuiltInFonts.cs`): the DLL embeds Hanuman Regular/Bold (OFL, `Resources/Fonts`); Khmer that
  no font of the document can draw always falls back to it (HTML `LastResort`, Layout API `SplitByFontCoverage`), so
  Khmer never shows as '?'/boxes. Without a font provider the converter uses `DefaultFontProvider(registerShippedFonts:
  true)`: Hanuman + the private fonts copied into the git-ignored `Resources/PrivateFonts` on the build machine
  (AIA Everest – never commit it); the first regular private face becomes the default family. Tests set
  `BuiltInFonts.PrivateFontsEnabled = false` so results never depend on the build machine.
  Family matching follows CSS: font-stretch normal first (OS/2 usWidthClass: "AIA Everest" = Regular, not Condensed), then weight.
  `DefaultFontProvider` also finds installed system fonts by family name like a browser (`SystemFonts`: lazy name-table
  index of the OS font folders, .ttc via `PdfFontFactory.CreateTtcFont`; `registerSystemFonts: false` turns it off).
  Chrome print defaults are mirrored (`HtmlBuilder.ApplyPageBox`): default margins 28pt; the page area starts at the margin
  rounded to whole CSS px and is laid out at ceil(paper − margins) px (A4: origin 37px, 720×1048px; exact ISO paper sizes);
  shrink-to-fit like Chrome: the document width is max(explicit widths `RequiredWidth`, measured overflow of a first layout
  pass – a table's min-content, long words, fixed-size images), the page is laid out again floor(min(width, 1.5 × page))
  px wide and scaled to the paper (at most to 2/3), `line-height: normal` from font metrics, UA
  `table { border-collapse: separate; border-spacing: 2px }` (`cellspacing` supported). Inherited em/%-lengths
  (`line-height`, `letter-spacing`, `word-spacing`) compute where declared. Outside list markers end one space before the
  text; disc/circle/square markers are vector shapes with Blink's geometry (`List.MarkerShape`).
  The parser always builds html/body like the HTML5 tree builder (so `body{}` rules and the UA body margin apply) and skips a
  BOM; an unterminated `/*` comment swallows the rest of the stylesheet (CSS Syntax 3 – Chrome drops those rules too);
  invalid (negative) widths/paddings/font sizes are dropped; `th` is centred only when the inherited text-align is the
  initial value (Chrome `-internal-center`), otherwise it inherits (e.g. `body { text-align: justify }`).
  Without `<!DOCTYPE html>` Chrome uses quirks mode (other table layout) – reference HTML for comparisons needs the doctype.
  Chrome specifics verified on the user's templates (Chrome mode only; tests "HTML (Chrome): ..."): `@page` padding moves the
  content; the `@page` background image's positioning area starts at the page margin edge (padding does not move it), is
  the page-area width minus the `@page` padding wide and the root element's height tall (whole document; `RootHeight`),
  and background-size/-position/-repeat apply to it like any CSS background (Chrome 158, test "@page background-size"); a shorthand with one negative part is dropped
  whole; a CSS length width is never capped at the container (it overflows); an absolutely positioned cell keeps its
  column slot without width (`Cell.NoWidth`; its text is laid out in the column, Chrome uses its own width – only
  visible with centred text); absolutely positioned boxes without a positioned ancestor are resolved on the measuring
  pass (`AbsRow.Probe`) so they count for shrink-to-fit.
  Remaining known differences to Chrome: Latin kerning (Chrome kerns, AIAPdfEngine does not: ~1–2px per long word).
- **pdfHTML mode** (the **default** of `ConverterProperties`, so code migrating from iText needs no changes; Chrome layout =
  `SetRenderingMode(HtmlRenderingMode.Chrome)`, CLI `--chrome`, used by samples 13–15, `tools/html-compare.sh` and the
  test helper `Html()`): imitates iText
  pdfHTML 5 for apps migrating from it (reference: a COI rendered by pdfHTML 5.0.2 – all 134 baselines of page 1 within
  0.4pt). Differences to Chrome mode: screen media (`SetMediaType`), 36pt margins used as given (no px rounding), no
  shrink-to-fit, no px snapping/overflow, unknown tags (e.g. `<page>`) are unwrapped after styling (no box, inherited
  properties still apply), line boxes per iText `LineHeightHelper` (`Leading.PdfHtml`: every text chunk –
  fallback fonts included – and the strut get line-height with symmetric unrounded half-leading; `normal` =
  max(1.15 × size, ascent + descent), Type1 = AFM metrics), a collapsed table's horizontal padding is taken off its width
  but not its position. iText runs its Khmer word breaker on visually reordered glyph text, so a few of its breaks fall
  inside words ("ក្រុមហ៊ុ|ន"); AIAPdfEngine keeps the ICU breaks there.
  Percentages of body children refer to the body's content box (`Build` passes `InnerWidth(body)`).
  More pdfHTML 5.0.2 behaviour (each verified against real pdfHTML output, see `Layout/Renderer/ITextTableWidths.cs` for
  the table width algorithm): default.css has no body margin, th always centred, `pre/code` 9pt/12pt; HTML_MODE font
  metrics = OS/2 win ascent/descent unless 0 or equal to typo (`PdfFont.GetITextMetrics`, Type1 = AFM × 1.2);
  `position:absolute` without offsets = out of flow at the parent's padding-box top (`Div.OutOfFlow`, no width
  contribution, not moved by cell vertical-align); a cell's own width is ignored for its min/max (CellRenderer), missing
  cells take no width (`Cell.Filler`); cell `height` is content-box (`Cell.ContentMinHeight`), `tr` height is ignored;
  cell vertical-align: only middle/bottom apply, anything else (also the invalid "center") = top; colspan/rowspan parse like iText **.NET** `Convert.ToInt32` ("2 " = 2, "2px" = 1 – the user's production is iText .NET; Java pdfHTML would give 1); `text-align` only left/right/center/justify; `bolder/lighter` = normal face;
  font-family lists like `FontFamilySplitterUtil` (unquoted names with spaces are dropped → default Times); glyph
  fallback order like `FontSelector` (weight ±1, bold ±5/−3, italic, ties in registration order = file name order of
  `AddDirectory`); line-height applies per inline text chunk; `&nbsp;` is content; whitespace collapses across inline
  padding edges; trailing spaces don't count for max-content. HTML5 parsing: foster parenting, `<table>` inside a row
  closes the table, a cell outside a row opens an implied `<tr>`.
  Pagination/fonts (verified on 164 repro files against pdfHTML 5.0.2): `@page :first` margins; empty blocks collapse
  through; `hr` = inset border gray 212,208,200 + its darker shade; a box split across pages repeats its padding, border
  and margin on every part (`Document.CloneSplitBoxes`, original own margins via `OwnMargins`), a table continuation
  repeats its outer half border; CSS height/min-height filler continues on the next page (`LRow.Fragmentable`, both
  modes); a line fits when its text content (iText ascent+descent) fits, the leading may overhang (`LRow.FitHeight`);
  HTML images are never shrunk to their container (`Image.NoShrink`; % widths still resolve); thead stays with the first
  body row (`Table.KeepHeaderTogether`); rowspan groups split at row boundaries, each page part of a spanning cell gets
  all four borders (`Table.SplitRowspans`, `LRow.Parts`); a space before `<br>` is kept. Fonts: no face of the CSS
  families nor of "times" → best-ranked registered face (FontSelector score); standard fonts only for an empty provider;
  italic = OS/2/head style bits (not post italicAngle); numeric weights pick faces (800 ExtraBold, 900 Black; Chrome mode
  = CSS Fonts 4 weight matching); the legacy family name (ID 1, "Arial Black") matches too; an @font-face family hides
  provider fonts of that name, and @font-face fonts live in a per-conversion copy of the provider (`ForDocument`);
  text-decoration lines are 0.75pt at −1/10 (underline), +1/4 (line-through), +9/10 (overline) of the font size.
  Production iText registers only its font folder (`new FontProvider()` + `AddDirectory`) – configure ours the same way.
  **Checking against real pdfHTML**: render the same HTML with iText html2pdf 5.0.2 (Java, Maven: html2pdf 5.0.2 +
  bouncy-castle-adapter 8.0.2 + slf4j-nop; `DefaultFontProvider` + `addDirectory(fonts)`) and compare baselines per
  text line. iText code (AGPL) is only read for behaviour – never copy it. Without pdfCalligraph iText neither shapes
  nor word-breaks Khmer, so such a reference is exact for Latin pages only.
  Synthetic bold (both modes, like the browser – the user wants Chrome's bold, not iText's regular text): bold text in a
  font without a bold weight (the primary font or a fallback that draws some of its characters, e.g. Khmer MEF1/MEF2 or
  Khmer OS Muol Light next to bold AIA Everest) is emboldened (`Property.FONT_SYNTHESIS_BOLD`, per fallback segment,
  advances unchanged; `font-synthesis(-weight): none` turns it off). TrueType fonts: an embedded copy of the font whose
  outlines grow `LayoutEngine.SyntheticBoldEm` (1/64 em, Chrome's strength) on each side (`GlyphEmbolden`, FreeType's
  FT_Outline_EmboldenXY method; no hinting tables in that copy; BaseFont "…-SyntheticBold"), drawn as ordinary text (Tr 0).
  CFF fonts (rare) fall back to text + 8 offset copies in a clip (Tr 7) filled once. **Never a stroke and never a clip
  for TrueType**: viewers draw thin strokes at least 1 device pixel wide (Acrobat), and pdfium (Edge/Chrome's PDF viewer)
  fills text clips without text anti-aliasing (73% fully black pixels vs 31% in Edge) – both looked far heavier than the
  browser. Measured in pdfium at 100%: bold Khmer MEF1 ink 989 vs Edge/Chrome screen 997, title 5315 vs 5214.
  Chrome's own print PDF misplaces Khmer marks in its fake-bold Type3 glyphs – never use it as the bold reference; compare
  with Chrome's screen rendering (headless `--screenshot`) and render our PDF with pypdfium2 (= Edge's viewer).
  Lesson: check appearance at screen resolution in the user's viewer, not only positions; `tools/PdfCompare` reports
  stroked text ('Text weight') and font faces per page.
  No-break spaces: legacy fonts (Khmer MEF1/MEF2) map U+00A0 to an unrelated glyph ("icircumflex"). Spaces that the
  converter turns into U+00A0 (`white-space: nowrap/pre`) – and every U+00A0 in Chrome mode (Blink shapes it as a space) –
  are measured and drawn with the space glyph (`Property.NBSP_AS_SPACE`, `Run.Glyphs`); pdfHTML mode draws a real
  `&nbsp;` with the font's own glyph like iText. Subsets keep the `gasp` table like Chrome.
  `display:inline-block` = atomic inline box (`InlineBox`, shrink-to-fit width, bottom on the baseline);
  `background-image` url with size (contain/cover/lengths), repeat, position (`BackgroundImage`, padding-box origin,
  clipped to the border box); a block's CSS height/min-height is content-box (padding and borders added) unless
  `box-sizing: border-box`. `@font-face` takes TTF/OTF/WOFF/WOFF2 (`Kernel/Font/Woff.cs` → sfnt, glyf/loca/hmtx transforms;
  `Brotli.cs` = own RFC 7932 decoder, dictionary + transforms from google/brotli, MIT, `Resources/brotli-LICENSE.txt`;
  `TrueTypeFont` accepts woff data directly). pdfHTML-mode differences that stay on purpose: flex/grid are laid out like a
  browser (pdfHTML 5 approximates), `transform-origin` ignored and `position: fixed` static (like pdfHTML), multicol
  balanced height differs by ~3–4pt, SVG fully rendered.
  Compare with `tools/html-compare.sh` and compare **baselines** (pdfminer `matrix[5]`), not pdftotext boxes: Chrome embeds
  Liberation fonts where we use the standard 14, so glyph boxes differ although baselines match. Chrome in this container
  maps "Helvetica Neue" to Inter (fontconfig) – Windows Chrome falls back to Arial like AIAPdfEngine.

## Robustness limits (security audit, docs/audit/) – keep them
Hostile or broken input must end in a catchable exception, never a process crash, a hang or memory exhaustion:
- PDF objects nest at most `PdfTokenizer.MaxNesting` (1000) levels; streams read from a file decode to at most
  max(int.MaxValue/100, 100 × file size) bytes (`PdfReader.MaxDecodedStreamLength`, Flate/LZW/A85/RL) → `PdfException`.
- HTML trees are capped at Blink's depth 512 (`HtmlParser.MaxTreeDepth`); recursive builder methods call
  `StackGuard.Check()` (`RuntimeHelpers.EnsureSufficientExecutionStack`) so small request stacks (IIS 256/512 KB) throw
  `InsufficientExecutionStackException`. Add `StackGuard.Check()` to any new recursive method over the tree.
- Never lay out the same subtree twice per level: flex lines lay items out once at their final x (again only to
  stretch), width measurement never lays out inline-blocks, inline-block size is cached per pass. Nested
  layouts must stay polynomial (test "Audit: nested flex boxes and inline-blocks…").
- Selector matching uses Blink's fail-states (linear); SVG draws at most 200 000 element instances; GSUB/GPOS parsing has
  a 4 M entry budget (corrupt tables are dropped like HarfBuzz); image/font headers are validated → `InvalidDataException`.
- `LocalResourceRetriever` never follows symbolic links/junctions; stamping an encrypted file needs the owner password.
- `BarcodeEAN` draws only 12 digits or 13 digits with the correct check digit, else `ArgumentException` (owner's decision:
  an invalid number must never print as a different, scannable product code).

## Shaping engine – lessons that must not regress
The Khmer shaper is a port of HarfBuzz `hb-ot-shaper-khmer` and matched HarfBuzz 11 with **0 differences** on 8 fonts
(~44k strings). Keep these details:
- Feature stages: [locl, ccmp, pref, blwf, abvf, pstf, cfar] per-syllable → [pres, abvs, blws, psts, rlig, calt, clig, rclt];
  **`liga` is disabled for Khmer**; GPOS [abvm, blwm, mark, mkmk, curs, dist, kern]. Lookups in a stage run in lookup-index order.
- Manual joiners: Khmer features and GPOS `mark`/`mkmk` do NOT auto-skip ZWJ; ZWNJ is always skippable in GPOS.
- A glyph touched by any GSUB substitution is no longer default-ignorable (HarfBuzz "substituted" flag).
- Syllable grammar quirk (verified against HarfBuzz): a broken cluster may start with one Robatic (U+17C9/17CA/17CC);
  U+17B4/17B5 = Other, U+17D3/17DD = Ygroup, U+17D9 = Placeholder.
- A Khmer font without GSUB/GPOS (e.g. rebuilt from a PDF subset) draws subscripts as gaps in Chrome too – not a shaping
  bug; `HtmlToPdf` warns about such files. Tests "Khmer safeguard: ..." check every bundled Khmer font for .notdef glyphs.
- HarfBuzz prefers an Apple `morx` table if present – strip `morx/feat/prop` from a font before comparing.
- When changing anything in `Kernel/Font/Shaping`, run `tools/shaping/compare.sh` on several Khmer fonts and the
  "Khmer shaping == HarfBuzz" tests; mismatches must stay at 0.

## Verification (do this for every change)
1. `dotnet build` – 0 warnings.
2. `dotnet run --project tests/AIAPdfEngine.Tests` – all pass; add a test for the new behaviour.
3. Run affected samples; validate with `qpdf --check out.pdf` (if available).
4. Look at the result: `pdftoppm -r 60 -png out.pdf page` and inspect the PNGs. For HTML templates run
   `tools/template-check/check.sh` before and after the change (no template may get worse). For single files use `tools/html-compare.sh`
   and compare with Chrome. Text: `pdftotext out.pdf -` must return the original (logical) text, also for Khmer.
5. Barcodes: decode rendered PNGs (e.g. `pip install zxing-cpp`) – output must equal the input.

## Backlog (highest value first – confirm priorities with the user)
1. Real-world HTML templates from the user: convert, compare with Chrome, fix differences.
2. HTML: SVG `<pattern>`/`<mask>`/filters, `<marker>`; `writing-mode`; CSS `hyphens`. (float, position, ::before/::after,
   calc(), flex/grid, multicol, svg, WOFF/WOFF2, form controls: done.)
3. **Khmer text inside AcroForm fields** (field appearances use Helvetica today; the drawn controls already shape Khmer).
4. Table rows taller than a page should split; `orphans/widows`.
5. Kerning/ligatures for Latin (opt-in). (Khmer dictionary word breaking: done.)
6. Other complex scripts on the same engine (Thai, Lao, Myanmar, Indic, Arabic + bidi).
7. Standards: PDF/A-2b (XMP + output intent), tagged PDF/UA, digital signatures (PAdES, System.Security.Cryptography.Pkcs is BCL-adjacent – check licence/package rules first).
8. Packaging: `dotnet pack` to a `.nupkg` and publish to the company's Sonatype Nexus NuGet feed.

## Style
- C# 12, nullable enabled, file-scoped namespaces, iText-like names (`SetFontSize`, `AddCell`, `GetNumberOfPages`).
- Public API documented with `///` summaries; internal helpers `internal`. Keep files cohesive; no new top-level folders without reason.
- Prefer small, verified steps; show the user rendered output (PNG/PDF) for visual changes.
