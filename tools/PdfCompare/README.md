# PdfCompare – letters: AIAPdfEngine vs iText7 production

One command converts **every** letter template again with the current AIAPdfEngine build and compares each one, page by
page, with the iText7 PDFs that production made from the same template. It uses only AIAPdfEngine (its HTML converter,
PDF reader, content parser and layout) – no browser, no Python, no other program.

The templates are **never changed**. A difference is always fixed in the engine, following what real iText 7 pdfHTML
does (see "Fix behaviour, never a template" in `CLAUDE.md`).

---

## 1. One-time setup

1. Pull `main`.
2. Put the production fonts into `samples/AIAPdfEngine.Demo/assets/letters/fonts/`, one folder per product, exactly as
   the iText7 servers have them (they are git-ignored and never pushed – see the README in that folder):
   ```
   fonts/CX_FONTS  fonts/FLX_FONTS  fonts/IMR_FONTS  fonts/LRI_FONTS  fonts/YRT_FONTS
   ```

## 2. Run

```bash
dotnet run --project tools/PdfCompare
```

or in Visual Studio: right-click **PdfCompare** → *Set as Startup Project* → F5. There are no arguments; it always does
all letters.

What happens, in order:

1. **Checks** – every letter folder has `compare.txt`, every `Html/*.html` has a line in it, every iText7 file it names
   exists and every font folder is there. If anything is missing it stops before converting and lists what to fix, so
   no template is ever skipped silently.
2. **Generate** – each `Html/*.html` is converted again now, in the default pdfHTML mode, with fonts registered like
   production: `new FontProvider()` + `AddDirectory(letters/fonts/<the letter's folder>)`.
3. **Cut the iText7 reference** – the pages of that template are copied out of the iText7 file named in `compare.txt`
   (e.g. pages 3–4 of the Khmer certificate = the Khmer benefits schedule).
4. **Measure and compare** each page pair: text lines (baseline, left edge, width, font), table rules, images, and
   **how the text is drawn** – characters drawn with an outline stroke (synthetic bold) and the font faces used on the
   page (Khmer included). A heavier face or fake bold moves nothing, so the position checks alone would call it green.
5. **Language check** – a Khmer page paired with an English page means a wrong `compare.txt` line: reported as
   `LANGUAGE`, and the program exits with code 1.
6. **Diagnose** – fixed rules turn the measured pattern into a probable cause and the engine code to look at (section 5).
7. **Write** the run folder.

## 3. Output

Every run writes a new folder at the repository root; older runs stay so you can compare runs:

```
Letter-Comparison/                                   (git-ignored)
  Letters-comparison_20261214_101425/
    SUMMARY.md                                       start here
    M009858A10/
      M009858A10_COI_KH_comparison.pdf               the report (one A3 sheet per page)
      M009858A10_COI_KH_AIAPdfEngine.pdf             the template converted in this run
      M009858A10_COI_KH_iText7.pdf                   the iText7 pages of that template
      ... the same three files for every template of the letter
    A258435A09_KapeaPakthom/ ...
  Letters-comparison_20261214_101515/ ...
```

## 4. Reading the results

**Console / results table** – one line per template, one letter per page:
`G` = match (every difference ≤ 0.5 pt), `A` = review (0.5–2 pt), `R` = differs (> 2 pt).

**Report PDF** (one sheet per page):
- left: the iText7 page, middle: the AIAPdfEngine page, both drawn as vectors (zoom in freely);
- red/amber boxes on both pages mark the lines, rules and images that differ;
- right, top: **Difference from the reference** – what was measured (which lines moved, by how many points and in
  which direction, lines on only one side, rules, images);
- right, bottom: **Probable cause & where to look** – the automatic diagnosis (section 5), most important first;
- header: letter | template, the iText7 file and pages, the font folder.

**SUMMARY.md**:
- the results table with a link to each report;
- **Details of every amber/red page** – the same findings and causes as the report panels, as text;
- the iText7 files that are not compared page by page (password copies, combined certificates whose pages are
  covered by the per-language files).

All positions are PDF points (1 pt = 1/72 inch ≈ 0.35 mm) measured from the top of the page. "Lower / higher /
further right / wider" always describe the AIAPdfEngine page compared with the iText7 page.

## 5. The automatic diagnosis (probable cause)

These are **fixed rules**, not an analysis of the code: they recognise a pattern and name the usual cause and the
files that implement it. Treat them as a starting point – the real root cause is found by re-analysing the difference
(minimal HTML repro, real pdfHTML output) every time.

| Pattern measured | Probable cause | Where to look first |
|---|---|---|
| Everything below a line moves by the same amount | the box between the last unmoved line and the first moved one is taller/shorter: line height, margin/padding, a table row, an image | `Layout/Renderer/LayoutEngine.cs` (line boxes, table rows), `Html/HtmlConverter.cs` (margin collapsing, images), `Html/FontProvider.cs` (font metrics) |
| Several pieces on the same row move sideways by different amounts | table column widths | `Layout/Renderer/ITextTableWidths.cs`, `Html/HtmlConverter.cs` (colspan, widths) |
| One line is wider/narrower | glyph widths: font face or size, spacing, justification | `Html/FontProvider.cs`, `Layout/Renderer/LayoutEngine.cs` |
| One line has the same width but starts elsewhere | alignment, indent, padding, container width | `Layout/Renderer/LayoutEngine.cs`, `Html/HtmlConverter.cs` |
| `Text weight`: characters drawn with an outline stroke on one side only | a stroked fake bold – iText7 never draws one, AIAPdfEngine fills an emboldened outline instead (never a stroke) | `Html/HtmlConverter.cs` (`AddRun`, `FONT_SYNTHESIS_BOLD`), `Layout/Renderer/LayoutEngine.cs` (`Run.BoldSim`) |
| `Font faces`: a face used on one side only, or its share of the page changed | font face selection (family, weight, fallback for digits/punctuation inside Khmer text) | `Html/FontProvider.cs` (`Find`, `ITextScore`), the letter's font folder |
| A line uses another font than iText7 | font face selection (family, weight, fallback order) | `Html/FontProvider.cs` (`Find`, `ITextScore`), the letter's font folder |
| The same text is split into lines differently | line breaking or available width | `Layout/KhmerWordBreaker.cs`, `Layout/Renderer/LayoutEngine.cs` (`BreakLines`) |
| Khmer lines have no partner at the same height | a Khmer paragraph wraps differently or moved | as above |
| Words differ (e.g. "Richard Bates" vs "CEO Name") | the template data differs from the production data – not an engine issue | the template data |
| An image is a different file (pixel size differs) | the HTML embeds another picture than production (e.g. signature) – data | the `<img>` in the template |
| Same image drawn at another size | width/height resolution | `Html/HtmlConverter.cs` (images) |
| A rule/border on one side only | border style/width/collapse | `Layout/Borders.cs`, `Layout/Renderer/LayoutEngine.cs` |
| Page count differs / page missing | pagination – fix the first vertical difference on the earlier page first | `Layout/Renderer/LayoutModel.cs` (`Paginator`) |

Known differences that stay on purpose (not bugs): iText stores Khmer unshaped, so its Khmer text cannot be read back
letter by letter – Khmer-only lines are compared by position, not by text; iText breaks a few Khmer words inside the
word, AIAPdfEngine keeps the dictionary breaks.

## 6. When you find a problem

1. Run `dotnet run --project tools/PdfCompare`.
2. Open the newest `Letter-Comparison/Letters-comparison_<time>/SUMMARY.md`.
3. Send Claude the **SUMMARY.md** (paste it – it is text) and, if you can, the `…_comparison.pdf` of the page you
   mean, plus one sentence of what looks wrong.
4. Claude re-runs the same comparison, re-analyses the difference from scratch (the automatic cause is only a
   hint), reproduces it with a minimal HTML against real pdfHTML, fixes the **engine**, adds a test and runs the
   comparison again to show the result.
5. Pull, run again, check that the page is green and nothing else got worse.

## 7. Adding a letter or a template

1. Create `samples/AIAPdfEngine.Demo/assets/letters/<Letter>/` with `Html/` (the templates as production uses them)
   and `iText7/` (the production PDFs). `AIAPdfEngine/` and `Difference/` are optional.
2. Add `<Letter>/compare.txt`:
   ```
   fonts | FLX_FONTS
   COI_EN.html | iText7_<Letter>_CCOI_<date> EN.pdf | all
   COI_KH.html | iText7_<Letter>_CCOI_<date> KH.pdf | 1-2
   COI_ADDR.html | iText7_<Letter>_COIADDR_<date>.pdf | last
   ```
   pages: `all`, `last`, `3` or `2-4`; `-` (file and pages) = no iText7 file to compare with.
3. Run. The start-up check tells you if a template has no line or a file name is wrong; the language check tells you
   if a Khmer template points at English pages.

## 8. Code

| File | What it does |
|---|---|
| `Program.cs` | finds the repository, creates the run folder, runs the checks, starts the run |
| `Letters.cs` | the run: checks, converts every template, cuts the iText7 pages, language check, SUMMARY.md |
| `Measure.cs` | reads a page with `PdfCanvasProcessor` + `IGraphicsListener`: text lines (with fonts), merged rules, images |
| `Compare.cs` | pairs lines (in reading order), rules and images and produces the findings |
| `Diagnose.cs` | the fixed root-cause rules of section 5 |
| `Report.cs` | draws the A3 sheet: both pages as vectors (`PdfPage.CopyAsFormXObject`), marks, findings, causes |
