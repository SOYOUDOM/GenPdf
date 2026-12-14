# PdfCompare – iText7 vs AIAPdfEngine comparison report

Compares two PDFs page by page and writes a report: one A3 landscape sheet per page with the reference page
(e.g. your iText7 production file), the new page (AIAPdfEngine) and a findings panel. Differences are marked
with boxes on both pages: **red** = more than 2pt, **amber** = 0.5–2pt, **green** = within 0.5pt.

It uses only AIAPdfEngine (its PDF reader, content parser and layout) – no browser, no Python, no other program.

## Run

It compares **all** our letters (`samples/AIAPdfEngine.Demo/assets/letters/<Letter>/`, see the README there) in one go;
there are no arguments:

```bash
dotnet run --project tools/PdfCompare
```

In Visual Studio: set **PdfCompare** as startup project and press F5 (it finds the repository from its bin folder).

Before converting anything it checks that every letter has a `compare.txt`, every template has a line in it, every
iText7 file exists and every font folder is present (`letters/fonts/<folder>`, git-ignored – see its README). If
something is missing it stops and lists it, so no template is silently skipped.

Each template is converted with AIAPdfEngine (pdfHTML default mode, `new FontProvider()` + `AddDirectory(<the letter's
font folder>)` like production) and compared with its iText7 pages. Each run writes a new folder; older runs stay:

```
Letter-Comparison/                                  (repository root, git-ignored)
  Letters-comparison_20261214_101425/
    SUMMARY.md                                      every template, result per page, links
    A258435A09_KapeaPakthom/
      A258435A09_KapeaPakthom_COI_comparison.pdf    report: header = letter | template, iText7 file + pages, fonts
      A258435A09_KapeaPakthom_COI_AIAPdfEngine.pdf  the template converted now
      A258435A09_KapeaPakthom_COI_iText7.pdf        the iText7 pages of that template
    M009858A10/ ...
  Letters-comparison_20261214_101515/ ...
```

The console prints one line per template with the result of every page (`G` match, `A` review, `R` differs).
`SUMMARY.md` ends with **"Details of every amber/red page"**: the same findings as the report panels, as text
(what moved, where, by how many points, which lines or images are missing), so it can be pasted into a chat or ticket.
A **language check** compares each page pair: if a Khmer page is paired with an English page (a wrong `compare.txt`
line) the template is marked `LANGUAGE: ...` and the program exits with code 1. `SUMMARY.md` also lists the iText7 files
that are not compared page by page (password copies, combined certificates whose pages are covered by the per-language
files).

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
