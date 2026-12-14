# PdfCompare – iText7 vs AIAPdfEngine comparison report

Compares two PDFs page by page and writes a report: one A3 landscape sheet per page with the reference page
(e.g. your iText7 production file), the new page (AIAPdfEngine) and a findings panel. Differences are marked
with boxes on both pages: **red** = more than 2pt, **amber** = 0.5–2pt, **green** = within 0.5pt.

It uses only AIAPdfEngine (its PDF reader, content parser and layout) – no browser, no Python, no other program.

## Run

It works on our letters only: `samples/AIAPdfEngine.Demo/assets/letters/<Letter>/` (see the README there).

```bash
# every letter
dotnet run --project tools/PdfCompare

# only some letters (a prefix is enough) or one template of a letter
dotnet run --project tools/PdfCompare -- M009858A10 E017471A09
dotnet run --project tools/PdfCompare -- M009858A10/COI_KH_Schedule
```

Each template is converted with AIAPdfEngine (pdfHTML default mode, `new FontProvider()` + `AddDirectory(fonts)` like
production) and compared with its iText7 pages from `compare.txt`. Results go to
`samples/AIAPdfEngine.Demo/assets/letters-comparison/<Letter>/`: `<Letter>_<Template>_AIAPdfEngine.pdf`,
`<Letter>_<Template>_iText7.pdf` and `<Letter>_<Template>_comparison.pdf`. A run over all letters also rewrites
`SUMMARY.md` there.

| Option | Meaning |
|---|---|
| `--fonts dir` | Production font folder. Default: `letters/fonts/` if it exists (git-ignored – put AIA Everest, Khmer MEF1/MEF2, Arial there once), else the demo fonts |
| `--out dir` | Report folder (default `letters-comparison`) |
| `--khmer-font font.ttf` | Font for Khmer text in the findings panel (default: demo `Hanuman.ttf`) |

The console prints one line per template with the result of every page (`G` match, `A` review, `R` differs).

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
