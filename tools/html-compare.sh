#!/usr/bin/env bash
# Render an HTML file with MiniPdf and with Chrome (reference), then rasterize both for side-by-side review.
# Requires: google-chrome (or chromium), poppler-utils (pdftoppm). Output in ./html-compare/
# usage: tools/html-compare.sh path/to/file.html [font.ttf ...]
#   Font files are registered in MiniPdf; install the same fonts on the system (e.g. ~/.fonts) so Chrome uses them too.
#   Chrome's headless default paper depends on the locale (often US Letter); MiniPdf defaults to A4, so the Chrome copy
#   gets "@page { size: A4 }" at the start of <head> (the document's own @page rules still win).
set -e
html=$(realpath "$1"); shift; name=$(basename "$html" .html); out=html-compare; mkdir -p $out
root=$(dirname "$0")/..
fonts=(); for f in "$@"; do fonts+=("$(realpath "$f")"); done
dotnet run --project "$root/tools/HtmlToPdf" -c Release -- "$html" "$out/${name}_minipdf.pdf" "${fonts[@]}"
tmp="$(dirname "$html")/.${name}.chrome-a4.$$.html"
trap 'rm -f "$tmp"' EXIT
python3 - "$html" "$tmp" <<'PY'
import re, sys
s = open(sys.argv[1], encoding="utf-8-sig").read()
rule = "<style>@page { size: A4 }</style>"
m = re.search(r"<head[^>]*>", s, re.I) or re.search(r"<html[^>]*>", s, re.I) or re.search(r"<!doctype[^>]*>", s, re.I)
s = s[:m.end()] + rule + s[m.end():] if m else rule + s
open(sys.argv[2], "w", encoding="utf-8").write(s)
PY
${CHROME:-google-chrome} --headless=new --no-sandbox --disable-gpu --no-pdf-header-footer --print-to-pdf="$out/${name}_chrome.pdf" "file://$tmp" 2>/dev/null
pdftoppm -r 60 -png "$out/${name}_minipdf.pdf" "$out/${name}_minipdf"
pdftoppm -r 60 -png "$out/${name}_chrome.pdf" "$out/${name}_chrome"
echo "PNGs written to $out/ – compare *_minipdf-N.png with *_chrome-N.png"
