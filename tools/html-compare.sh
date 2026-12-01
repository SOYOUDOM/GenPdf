#!/usr/bin/env bash
# Render an HTML file with MiniPdf and with Chrome (reference), then rasterize both for side-by-side review.
# Requires: google-chrome (or chromium), poppler-utils (pdftoppm). Output in ./html-compare/
# usage: tools/html-compare.sh path/to/file.html
set -e
html=$(realpath "$1"); name=$(basename "$html" .html); out=html-compare; mkdir -p $out
root=$(dirname "$0")/..
dotnet run --project "$root/tools/HtmlToPdf" -c Release -- "$html" "$out/${name}_minipdf.pdf"
${CHROME:-google-chrome} --headless=new --no-sandbox --disable-gpu --no-pdf-header-footer --print-to-pdf="$out/${name}_chrome.pdf" "file://$html" 2>/dev/null
pdftoppm -r 60 -png "$out/${name}_minipdf.pdf" "$out/${name}_minipdf"
pdftoppm -r 60 -png "$out/${name}_chrome.pdf" "$out/${name}_chrome"
echo "PNGs written to $out/ – compare *_minipdf-N.png with *_chrome-N.png"
