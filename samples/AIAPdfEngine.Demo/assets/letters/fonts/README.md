# Production fonts (not in git)

This folder stays empty in the repository: the fonts are licensed and must not be public. Everything here except this
README is git-ignored, so you can add or replace fonts without anything to commit.

Copy the production font folders here, one sub-folder per product, exactly as the iText7 servers register them
(`new FontProvider()` + `AddDirectory(folder)`):

```
fonts/
  CX_FONTS/
  FLX_FONTS/   AIAEverest.ttf, AIAEverestBold.otf, Hanuman*.ttf, KHMERMEF1.TTF, KHMERMEF2.TTF, KhmerOSmuol*.ttf
  IMR_FONTS/   AIAEverest.ttf, AIAEverest-Bold.otf, AIAEverest-ExtraBold.otf, Hanuman-*.ttf, KhmerOSmuol*.ttf
  LRI_FONTS/   AIA Everest, Arial (ARIAL_1.TTF, ARIBLK_1.TTF ...), Hanuman*.ttf, KhmerOS.ttf, KunKhmer.ttf
  YRT_FONTS/
```

Each letter's `compare.txt` says which folder it uses (`fonts | FLX_FONTS`). `dotnet run --project tools/PdfCompare`
stops with a message if a folder it needs is missing.
