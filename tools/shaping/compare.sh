#!/usr/bin/env bash
# Compare AIAPdfEngine Khmer shaping with HarfBuzz (reference). Requires: python3 + `pip install uharfbuzz`.
# usage: tools/shaping/compare.sh font1.ttf [font2.ttf ...]
# NOTE: HarfBuzz prefers an Apple 'morx' table over GSUB; strip morx/feat/prop (fontTools) before comparing such fonts.
set -e
fonts=(); for f in "$@"; do fonts+=("$(realpath "$f")"); done
cd "$(dirname "$0")"
dotnet build ShapeDump -c Release -v q -nologo >/dev/null
[ -f fuzz.txt ] || python3 fuzz.py fuzz.txt
for f in "${fonts[@]}"; do
  for t in corpus fuzz; do
    python3 hb.py "$f" $t.txt > /tmp/hb_$t.out
    dotnet ShapeDump/bin/Release/net8.0/ShapeDump.dll "$f" $t.txt > /tmp/mp_$t.out
    total=$(wc -l < /tmp/hb_$t.out)
    diff=$(paste -d'\n' /tmp/hb_$t.out /tmp/mp_$t.out | paste - - | awk -F'\t' '$1!=$2' | wc -l)
    printf "%-28s %-7s %5d/%5d mismatches\n" "$(basename "$f")" $t $diff $total
  done
done
