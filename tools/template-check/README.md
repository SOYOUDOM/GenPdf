# Checking HTML templates (guide for maintainers)

Production converts HTML with the **default pdfHTML mode** (`new ConverterProperties()`), which imitates iText pdfHTML 5.
**Chrome mode** (`SetRenderingMode(HtmlRenderingMode.Chrome)`, CLI `--chrome`) imitates Chrome's print-to-PDF.
Run this check whenever a template changes, a new template arrives, or the HTML/layout code changes.

## 1. One-time setup (Linux)

```bash
sudo apt-get install -y poppler-utils qpdf   # pdftotext, pdftoppm, pdfinfo, qpdf
pip install pillow                           # optional: side-by-side PNGs
mkdir -p ~/.fonts && cp /path/to/fonts/*.ttf /path/to/fonts/*.otf ~/.fonts/ && fc-cache -f
```

Chrome must see **the same font files** as AIAPdfEngine. Without them Chrome silently uses other fonts and every
comparison is meaningless.

## 2. Run

```bash
tools/template-check/check.sh path/to/templates path/to/fonts
```

You get one summary line per template, and `./template-check/` with three PDFs per template plus
`<name>-cmp-N.png`, which shows the pages side by side: pdfHTML (default) | Chrome mode | real Chrome.

```
IMR_kh   pages: pdfHTML 1, Chrome mode 1, Chrome 1 | Chrome mode vs Chrome: matched 26/30  median 2.5pt  p90 8.6pt  within2pt 42%
```

## 3. Reading the result

- **Page counts:** Chrome mode should have the same page count as Chrome. pdfHTML mode may differ, because iText uses
  36pt margins and no shrink-to-fit, so a signature block moving to page 2 can be correct there.
- **Word positions** (Latin words only): a median of 0–3pt means the same layout. The rest comes from glyph boxes,
  because Chrome embeds Liberation fonts where we use the standard 14. Tens of points mean a real layout bug:
  open the PNG.
- **Khmer:** look at the PNGs. Subscripts or vowels drawn as gaps, the same in Chrome, mean the **font file** lacks
  shaping tables (GSUB/GPOS). This usually happens to fonts extracted from a PDF. `HtmlToPdf` prints a warning for
  such files. Ask for the original font; nothing in the code can fix it.
- **pdfHTML mode vs real iText:** English templates match iText pdfHTML 5.0.2 line for line (see CLAUDE.md,
  "Checking against real pdfHTML"). iText without its paid pdfCalligraph add-on cannot shape Khmer, so its Khmer
  output is wrong and not a reference.

## 4. Template CSS that browsers treat specially (all handled; good to know when a template looks odd)

| CSS in the template | What Chrome does (and Chrome mode copies) |
|---|---|
| `padding: -8px 0 0 20px` | A negative part makes the whole declaration invalid, so the 20px is lost too. pdfHTML keeps the paddings. |
| `@page { padding: ... }` | The content starts inside the page padding. |
| `@page { background-image; background-size: cover }` | The image starts at the page box (inside the margins) and is scaled to the page-area **width**. `contain` draws nothing. pdfHTML covers the whole page. |
| `th { position: absolute }` | The cell leaves the table: its column stays but gets no width, so it takes the spare width. |
| `p { width: 220px }` inside a narrower cell | The box keeps its width and overflows the cell. |
| an absolutely positioned box past the page edge | It widens the document, so the page is shrunk to fit. |
| no `<!DOCTYPE html>` | Quirks mode: different table layout. Add the doctype to the template. |

## 5. When you fix something

1. Add a test in `tests/AIAPdfEngine.Tests/Program.cs`, with expected numbers measured in real Chrome.
2. `dotnet build` (0 warnings), then `dotnet run --project tests/AIAPdfEngine.Tests` (all pass).
3. Run this check again. Compare before and after: no template may get worse in either mode.
