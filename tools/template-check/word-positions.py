#!/usr/bin/env python3
"""Compare where Latin/number words land in two PDFs (e.g. AIAPdfEngine vs Chrome).

usage: word-positions.py ours.pdf reference.pdf
Words are paired in reading order per page (difflib), so a moved line does not break the pairing.
Prints: matched words, median and 90th percentile deviation (pt, max of x and bottom y), share within 2pt.
Khmer words are skipped: different fonts/fallbacks make their boxes differ even when the layout is the same.
Glyph boxes of different fonts differ by ~1-3pt (Chrome embeds Liberation where AIAPdfEngine uses the standard 14),
so a median of 1-3pt means "same layout"; tens of points mean a real layout difference.
Needs only python3 and pdftotext (poppler-utils).
"""
import re
import subprocess
import sys
from difflib import SequenceMatcher


def words(pdf):
    out = subprocess.run(['pdftotext', '-bbox', pdf, '-'], capture_output=True, text=True).stdout
    res = []
    for pi, page in enumerate(out.split('<page ')[1:]):
        for m in re.finditer(r'xMin="([\d.]+)" yMin="([\d.]+)" xMax="([\d.]+)" yMax="([\d.]+)">([^<]*)<', page):
            w = m.group(5)
            if re.fullmatch(r'[A-Za-z0-9.,/()$%:-]{2,}', w):
                res.append((pi, w, float(m.group(1)), float(m.group(4))))
    return res


def main():
    a, b = words(sys.argv[1]), words(sys.argv[2])
    sm = SequenceMatcher(None, [(p, w) for p, w, _, _ in a], [(p, w) for p, w, _, _ in b], autojunk=False)
    d = []
    for blk in sm.get_matching_blocks():
        for k in range(blk.size):
            x, y = a[blk.a + k], b[blk.b + k]
            d.append(max(abs(x[2] - y[2]), abs(x[3] - y[3])))
    d.sort()
    n = len(d)
    if n == 0:
        print('no Latin words to compare')
        return
    print(f"matched {n}/{len(b)}  median {d[n // 2]:.1f}pt  p90 {d[int(n * .9)]:.1f}pt  within2pt {sum(1 for v in d if v <= 2) * 100 // n}%")


if __name__ == '__main__':
    main()
