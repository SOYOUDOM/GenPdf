# Letters: HTML templates + iText7 production output

Each folder is one letter (policy) as delivered by the business, so the conversion can be checked again after every change.

| Folder | Contents |
|---|---|
| `Html/` | The HTML templates of the letter (`COI_EN.html`, `COI_KH.html`, `COI_ADDR.html`, schedules, or one `COI.html`) |
| `iText7/` | Production PDFs made by iText7 pdfHTML (`CCOI` = certificate, `COIADDR` = address page, `COIPWD` = password-protected copy) |
| `AIAPdfEngine/` | AIAPdfEngine output delivered with the letter (older builds) |
| `Difference/` | The business's own comparison reports (not every letter has one) |
| `compare.txt` | Which iText7 file and pages belong to each template: `template | iText7 file | pages` (`all`, `last`, `3`, `2-4`; `-` = no reference) |

The `password.txt` files of the `COIPWD` PDFs are **not** in the repository (it is public); keep them locally.

## Generate the comparison reports

```bash
dotnet run --project tools/PdfCompare                                 # all letters
dotnet run --project tools/PdfCompare -- M009858A10                   # one letter
dotnet run --project tools/PdfCompare -- M009858A10/COI_KH_Schedule   # one template
```

Put the production fonts (AIA Everest, Khmer MEF1/MEF2, Arial, ...) into `letters/fonts/` once (git-ignored, never committed)
or pass `--fonts dir`; without them the demo fonts are used and Khmer pages differ.
For every template the tool writes, into `letters-comparison/<Letter>/`:

- `<Letter>_<Template>_AIAPdfEngine.pdf` – the template converted now (pdfHTML default mode, `new FontProvider()` + `AddDirectory(fonts)` like production),
- `<Letter>_<Template>_iText7.pdf` – the iText7 pages of that template (from `compare.txt`),
- `<Letter>_<Template>_comparison.pdf` – the report; its header names the letter, the template file and the iText7 source file.

`letters-comparison/SUMMARY.md` lists every template with its result per page (G/A/R).
