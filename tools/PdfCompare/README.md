# PdfCompare – iText7 vs AIAPdfEngine comparison report

Compares two PDFs page by page and writes a report: one A3 landscape sheet per page with the reference page
(e.g. your iText7 production file), the new page (AIAPdfEngine) and a findings panel. Differences are marked
with boxes on both pages: **red** = more than 2pt, **amber** = 0.5–2pt, **green** = within 0.5pt.

It uses only AIAPdfEngine (its PDF reader, content parser and layout) – no browser, no Python, no other program.

## Run

```bash
# one pair of files
dotnet run --project tools/PdfCompare -- new.pdf itext7.pdf report.pdf --title "COI_EN | Policy X001816A00"

# whole folders: files with the same name are paired, one report per file (name_comparison.pdf)
dotnet run --project tools/PdfCompare -- newFolder itext7Folder reportFolder --khmer-font path/to/Hanuman.ttf
```

Options:

| Option | Meaning |
|---|---|
| `--title "…"` | Report title (single-file mode; folders use the file name) |
| `--new-label "…"` / `--ref-label "…"` | Captions above the two pages (default "AIAPdfEngine new" / "iText7 reference") |
| `--khmer-font font.ttf` | Draw Khmer text in the findings panel (otherwise Khmer is shown as `[Khmer]`) |
| `--note "…"` | Extra note under the assessment of pages that contain Khmer (e.g. which fonts were used) |

The console prints one line per file with the result of every page (`G` match, `A` review, `R` differs).

## What it measures

- **Text lines** – baseline and left edge of every line. Lines are paired by their Latin letters and digits in
  reading order (iText's Khmer text cannot always be read back from its PDF), so a line that moved to another page
  shows up as "only in …".
- **Horizontal rules** – table borders, `<hr>`, underlines. Engines draw them differently (iText fills shapes,
  AIAPdfEngine strokes lines), so everything painted at the same height is merged into one visible rule first.
- **Images** – position and size.

Not compared: glyph shapes (e.g. Khmer subscripts), colours, fonts. Look at the page pictures for those.

## How it works

`Measure.cs` reads each page with `PdfCanvasProcessor` and an `IGraphicsListener` (text chunks, painted paths, images).
`Compare.cs` pairs lines, rules and images and turns the differences into findings. `Report.cs` draws the sheet:
the pages are placed with `PdfPage.CopyAsFormXObject` (vector, nothing is rasterized), the panel text with the
layout `Canvas`.

## Letters mode

```bash
dotnet run --project tools/PdfCompare -- --letters lettersFolder fontsFolder outFolder [--khmer-font f.ttf]
```

Converts every `<letter>/Html/*.html` with AIAPdfEngine and compares it with the iText7 pages named in
`<letter>/compare.txt`. Report titles and file names carry the letter and the template name; `outFolder/SUMMARY.md`
lists all results. The letters in `samples/AIAPdfEngine.Demo/assets/letters` are set up for it (see its README).
