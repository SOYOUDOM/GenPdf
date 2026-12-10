#!/usr/bin/env bash
# Render every HTML template of a folder three ways and compare:
#   1. AIAPdfEngine, default pdfHTML mode (what production uses)   2. AIAPdfEngine, Chrome mode   3. real Chrome
# Output (./template-check/): <name>_pdfhtml.pdf, <name>_chrome-mode.pdf, <name>_chrome.pdf and <name>-cmp-N.png
# (three pages side by side), plus a summary: page counts and how close Chrome mode is to Chrome (word positions).
#
# usage: tools/template-check/check.sh <templates-folder> <fonts-folder>
# Requires: google-chrome (or CHROME=chromium), poppler-utils, python3 (+ Pillow for the PNGs, optional).
# IMPORTANT: install the same fonts for Chrome first (Linux: copy them to ~/.fonts and run fc-cache -f), otherwise
# Chrome falls back to other fonts and every comparison is off. The HTML needs <!DOCTYPE html> (else quirks mode).
# How to read the result: tools/template-check/README.md
set -e
src=$(realpath "$1"); fonts=$(realpath "$2"); root=$(realpath "$(dirname "$0")/../..")
out=$PWD/template-check; mkdir -p "$out"
dotnet build "$root/tools/HtmlToPdf" -c Release -v q -nologo >/dev/null
run() { dotnet "$root/tools/HtmlToPdf/bin/Release/net8.0/HtmlToPdf.dll" "$@"; }
for f in "$src"/*.html; do
  n=$(basename "$f" .html)
  run "$f" "$out/${n}_pdfhtml.pdf" "$fonts" >/dev/null
  run "$f" "$out/${n}_chrome-mode.pdf" --chrome "$fonts" >/dev/null 2>&1
  # Chrome's headless default paper depends on the locale: force A4 like AIAPdfEngine (the template's own @page wins)
  tmp="$(dirname "$f")/.${n}.a4.$$.html"
  python3 - "$f" "$tmp" <<'PY'
import re, sys
s = open(sys.argv[1], encoding="utf-8-sig").read()
rule = "<style>@page { size: A4 }</style>"
m = re.search(r"<head[^>]*>", s, re.I) or re.search(r"<html[^>]*>", s, re.I) or re.search(r"<!doctype[^>]*>", s, re.I)
open(sys.argv[2], "w", encoding="utf-8").write(s[:m.end()] + rule + s[m.end():] if m else rule + s)
PY
  ${CHROME:-google-chrome} --headless=new --no-sandbox --disable-gpu --no-pdf-header-footer --print-to-pdf="$out/${n}_chrome.pdf" "file://$tmp" 2>/dev/null
  rm -f "$tmp"
  pages() { pdfinfo "$1" | awk '/^Pages:/{print $2}'; }
  printf '%-28s pages: pdfHTML %s, Chrome mode %s, Chrome %s | Chrome mode vs Chrome: %s\n' "$n" \
    "$(pages "$out/${n}_pdfhtml.pdf")" "$(pages "$out/${n}_chrome-mode.pdf")" "$(pages "$out/${n}_chrome.pdf")" \
    "$(python3 "$root/tools/template-check/word-positions.py" "$out/${n}_chrome-mode.pdf" "$out/${n}_chrome.pdf")"
  if python3 -c "import PIL" 2>/dev/null; then
    for k in pdfhtml chrome-mode chrome; do pdftoppm -r 50 -png "$out/${n}_$k.pdf" "$out/.${n}_$k"; done
    python3 - "$out" "$n" <<'PY'
import glob, sys
from PIL import Image, ImageDraw
out, n = sys.argv[1:]
kinds = [('pdfhtml', 'AIAPdfEngine pdfHTML (default)'), ('chrome-mode', 'AIAPdfEngine Chrome mode'), ('chrome', 'real Chrome')]
pages = max(len(glob.glob(f'{out}/.{n}_{k}-*.png')) for k, _ in kinds)
for i in range(1, pages + 1):
    ims = []
    for k, _ in kinds:
        g = [p for p in glob.glob(f'{out}/.{n}_{k}-*.png') if int(p.rsplit('-', 1)[1][:-4]) == i]
        ims.append(Image.open(g[0]) if g else Image.new('RGB', (414, 585), 'white'))
    w = Image.new('RGB', (sum(im.width for im in ims) + 20, max(im.height for im in ims) + 18), 'white')
    d = ImageDraw.Draw(w); x = 0
    for im, (_, label) in zip(ims, kinds):
        w.paste(im, (x, 18)); d.text((x + 4, 3), label, fill='red'); x += im.width + 10
    w.save(f'{out}/{n}-cmp-{i}.png')
for p in glob.glob(f'{out}/.{n}_*.png'):
    import os; os.remove(p)
PY
  fi
done
echo "Results in $out"
