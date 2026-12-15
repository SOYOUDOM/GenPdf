# Private fonts compiled into AIAPdfEngine.dll

Font files (`.ttf` / `.otf`) placed in this folder are embedded into `AIAPdfEngine.dll` when it is built.
They are used when an HTML conversion sets **no** font provider (`new ConverterProperties()` without
`SetFontProvider`, or `HtmlConverter.ConvertToPdf(html, stream)`), and by `new DefaultFontProvider(registerShippedFonts: true)`:

- every font here is registered, and the family of the first regular face (file name order) becomes the default
  family – the font used when the CSS names no font the library knows (instead of Times);
- Khmer always works without setup: the DLL always contains Hanuman Regular/Bold (OFL) for Khmer text.

**AIA setup (once per build machine):** copy `AIAEverest.ttf` and `AIAEverestBold.otf` (the regular and bold
files of your production font folder) into this folder, then build/publish `src/AIAPdfEngine` in Release.

This folder is **git-ignored** (only this README is committed): AIA Everest is AIA's proprietary font and must never
be pushed to the public repository. A DLL built with these fonts contains them – share it only inside AIA.
Without files here the DLL still works: English then uses the standard PDF font Times like before.
