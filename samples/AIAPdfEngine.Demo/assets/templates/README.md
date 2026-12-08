# Real-world HTML templates

- `html/` – the production HTML templates (EN/KH) used to check AIAPdfEngine's pdfHTML-compatible output.
- `reference/` – for each template: `NN_Name_Existing.pdf` = the PDF the current iText pdfHTML production system
  generated, `NN_Name.pdf` = the reference rendered for comparison.

Convert one (pdfHTML layout is the default):

```bash
dotnet run --project tools/HtmlToPdf -- samples/AIAPdfEngine.Demo/assets/templates/html/IMR_en.html out.pdf samples/AIAPdfEngine.Demo/assets/fonts
```

Fonts that are not redistributable (AIA Everest, KhmerMEF) are not in the repo: put them into `assets/fonts` locally.
