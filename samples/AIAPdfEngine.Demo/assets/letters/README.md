# Letters: HTML templates + iText7 production output

Each folder is one letter (policy) as delivered by the business, so the conversion can be checked again after every change.

| Folder | Contents |
|---|---|
| `Html/` | The HTML templates of the letter (`COI_EN.html`, `COI_KH.html`, `COI_ADDR.html`, schedules, or one `COI.html`) |
| `iText7/` | Production PDFs made by iText7 pdfHTML (`CCOI` = certificate, `COIADDR` = address page, `COIPWD` = password-protected copy) |
| `AIAPdfEngine/` | AIAPdfEngine output delivered with the letter (older builds) |
| `Difference/` | The business's own comparison reports (not every letter has one) |
| `compare.txt` | `fonts | FLX_FONTS` = the production font folder of the letter, and per template `template | iText7 file | pages` (`all`, `last`, `3`, `2-4`; `-` = no iText7 file) |

The `password.txt` files of the `COIPWD` PDFs are **not** in the repository (it is public); keep them locally.

## Generate the comparison reports

The templates are never changed – differences are fixed in the engine.

1. Copy the production font folders into `fonts/` (git-ignored, see `fonts/README.md`).
2. Run

```bash
dotnet run --project tools/PdfCompare
```

Every run writes `Letter-Comparison/Letters-comparison_<yyyyMMdd_HHmmss>/` at the repository root (git-ignored) with one
folder per letter and `SUMMARY.md`; see `tools/PdfCompare/README.md`.
