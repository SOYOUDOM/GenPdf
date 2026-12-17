# Regression results (2026-12-17, branch `claude/engine-audit-1797509282`, base `main` @ 3ec9b29)

| Check | Command | Result |
|---|---|---|
| Build | `dotnet build` | 0 warnings, 0 errors |
| Unit tests | `dotnet run --project tests/AIAPdfEngine.Tests` | **139 passed, 0 failed** (121 existing + 18 new "Audit: …" tests) |
| New tests on the old code | the first 17 audit tests copied into a worktree of `main` | 16 fail, time out or crash the test process ("Stack overflow"); the font-registry race test is probabilistic and passes on old code too (D12) |
| Public API | reflection dump of every public type and member, `main` vs branch | identical (1 726 lines) – no rename, signature or namespace change |
| Samples | `dotnet run --project samples/AIAPdfEngine.Demo` + `qpdf --check` | all 18 samples written, every PDF passes qpdf (encrypted ones with their passwords) |
| Sample rendering | every page at 40 dpi (`pdftoppm`), `main` vs branch | 62 of 62 pages pixel-identical (3 more encrypted pages rendered on the branch only) |
| Letters vs iText7 | `dotnet run --project tools/PdfCompare` (33 templates, real production fonts) | SUMMARY table and every finding identical to the run before the audit (`Letters-comparison_20261217_080221` vs `_133046`) |
| Adversarial harness | `T=120 tools/AuditHarness/run.sh` (149 cases, own process each, 2 GB heap limit) | **144 OK, 5 expected exceptions, 0 CRASH, 0 TIMEOUT** |

Sample 09 (barcodes): the valid EAN-13 still decodes as 5901234123457 (zxing-cpp), page pixel-identical to `main`.
The EAN test (18th) checks input the old code rendered as a different code (harness `ean_invalid_render` printed "rendered").

## Harness: the 5 expected exceptions
| Case | Exception | Why it is correct |
|---|---|---|
| `reader_flate_bomb` | `PdfException`: decoded stream larger than the allowed 104 428 200 bytes | D02 limit (iText `MemoryLimitsAwareHandler` behaviour) |
| `reader_empty`, `reader_garbage` | `InvalidDataException`: PDF has no catalog | Not a PDF |
| `reader_predictor_bad` | `InvalidDataException`: predictor row too long | D03 |
| `html_null` | `NullReferenceException` | D22, left unchanged on purpose (exception contract) |

## Harness: fuzzing totals (no other exception types occur any more)
| Case | Inputs | Result |
|---|---|---|
| `reader_fuzz_bitflip` | 3 000 mutated PDFs | 2 619 read, 381 `InvalidDataException` |
| `reader_fuzz_scanner` | 2 000 mutated PDFs through `PdfSecurityScanner` | 2 000 handled |
| `img_fuzz` | 3 000 mutated PNG/BMP/JPEG | 1 739 decoded, 982 `InvalidDataException`, 279 `NotSupportedException` |
| `font_fuzz_ttf` | 400 mutated TTF | 355 parsed, 45 `InvalidDataException` |
| `font_fuzz_woff2` | 400 mutated WOFF2 | 8 parsed, 392 `InvalidDataException` |

Before the fixes the same fuzzers produced `OutOfMemoryException`, `OverflowException`, `IndexOutOfRangeException` and
`ArgumentOutOfRangeException` (D11, D17).

## Slowest harness cases (all terminate)
| Case | Time | Note |
|---|---|---|
| `css_selector_pathological` | 8.8 s | was > 120 s (D06); remaining cost is D24 (`:not()` re-parsing) |
| `html_deep_div_20000` | 6.4 s | 20 000 nested divs, tree capped at depth 512 |
| `html_unclosed_b_20000` | 5.0 s | |
| `html_nested_tbl2_200_chrome` | 4.6 s | nested two-cell tables are ~quadratic |
| `reader_flate_bomb` | 4.1 s | inflates up to the limit, then refuses |

## Time per nesting level (both modes together, 256 MB stack)
| Structure | 50 levels | 100 | 200 | 400 | Before the fix |
|---|---|---|---|---|---|
| `display:flex` | 23 ms | 24 ms | 52 ms | – | 24 levels > 120 s (D27) |
| `display:inline-block` | 15 ms | 31 ms | 101 ms | 383 ms | 20 levels > 60 s (D29) |
| `display:grid` | 22 ms | 24 ms | 49 ms | – | already linear |
| table, two cells per level | 141 ms | 501 ms | 3.0 s | 10 s | unchanged (quadratic) |

## Stack depth on a 256 KB thread (IIS 32-bit request thread)
Every structure either converts or throws `InsufficientExecutionStackException`; none crashes any more (D28). Deepest
that still converts: div 70–99, flex/grid/list 50–69, table 20–34, `<b>`/`<q>`/`<a>`/SVG `<g>` 140–199. On a 1 MB
thread 512-deep div, table, list and `<b>` trees convert.
