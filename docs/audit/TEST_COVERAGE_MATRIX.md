# Test coverage matrix

`tests` = `tests/AIAPdfEngine.Tests` (139 tests, all passing). `harness` = `tools/AuditHarness` (149 adversarial cases,
each in its own process with a timeout and a 2 GB heap limit). `samples` = the 18 demo samples (+ qpdf). `letters` =
`tools/PdfCompare` (33 templates vs iText7 production output).

| Area | tests | harness | Other | Gaps (see UNTESTED_SCENARIOS.md) |
|---|---|---|---|---|
| PDF writing (objects, xref, object streams) | yes | – | samples + `qpdf --check` | PDF/A, incremental update |
| PDF reading, repair, object streams, xref streams | yes | bit-flip fuzz (3000), deep nesting, cycles, ref chains, huge /Length, bad object streams | third-party folder mode | Linearised files, hybrid xref edge cases |
| Stream filters + predictors | yes (new: bomb, predictor) | Flate bomb, bad predictor, A85/AHx/LZW garbage | – | JBIG2/JPX/CCITT (passed through, not decoded) |
| Encryption AES-256 / refusal of legacy | yes | bad/empty/unicode passwords, stamping with user password | qpdf on encrypted samples | Public-key security handler (unsupported) |
| Text extraction | yes | ToUnicode huge range, Type3 recursion | – | Vertical writing |
| Fonts: TTF/OTF/WOFF/WOFF2, subsetting | yes | TTF fuzz (400), WOFF2 fuzz (400) | Khmer safeguard tests | CFF subsetting fuzz |
| Khmer shaping | yes (HarfBuzz equality) | Khmer noise strings | `tools/shaping/compare.sh` | Other complex scripts (unsupported) |
| Images | yes (new: corrupt headers) | image fuzz (3000), huge/overflowing dimensions | – | Progressive/arithmetic JPEG (passed through) |
| Layout + pagination | yes (new: nested flex/inline-block time) | tall rows/cells/images, 1000 pages, NaN sizes, empty elements, 200-deep flex/grid/inline-block/table nesting | samples, letters | Rows taller than a page (backlog) |
| HTML parser + builder | yes (new: depth, entities, 256 KB stack) | 20 000-deep div/span/unclosed b, 600-deep on a 256 KB thread, null, control chars, RTL | templates | Full HTML5 tree-builder conformance |
| CSS cascade + selectors | yes (new: selector cost) | pathological selectors, var() cycles/bombs, calc edge values | letters | – |
| `@page` | yes (new: oversized margins) | margins/sizes 0 and larger than the page | letters | – |
| SVG | yes (new: `<use>` bomb) | recursion, huge paths | – | `<pattern>/<mask>/filter` (unsupported) |
| Resource access (security) | yes (new: symlinks) | 15 traversal probes, `<base href>`, data URIs, positive control | – | Windows junctions (same code path, not run here) |
| Concurrency | yes (new: font registry) | 384 parallel conversions deterministic, cascade order, shared fonts | – | Long-running soak test |
| Barcodes | yes (new: EAN-13 validation) | QR over capacity, EAN invalid input refused, Code128 non-Latin | zxing decode of sample 09 | Code 128 non-Latin input (D23) |
