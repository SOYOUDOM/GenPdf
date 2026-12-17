# Final audit report – AIAPdfEngine (2026-12-17)

Branch `claude/engine-audit-1797509282`, based on `main` @ 3ec9b29. `main` is untouched.

This audit found and fixed real defects; it does **not** prove the engine is free of bugs. What was not covered is in
`UNTESTED_SCENARIOS.md`.

## What was done
1. **Inventory** of every component and the untrusted input it handles (`COMPONENT_INVENTORY.md`).
2. **Static review** of parsers, decoders, recursion, integer arithmetic, shared static state and file access.
3. **Adversarial harness** `tools/AuditHarness` (149 cases, each in its own process with a timeout and a 2 GB heap
   limit): decompression bombs, deep nesting, reference cycles, fuzzing of PDFs, images and fonts, pathological CSS,
   SVG `<use>` bombs, path traversal and symbolic links, 384 parallel conversions, 256 KB request stacks.
4. **Fixes** for every confirmed defect that has a clear expected behaviour (HTML5/CSS specs, Blink/Chrome, iText for
   the PDF backend), each with a regression test that fails on the old code.
5. **Regression checks**: unit tests, public API dump, sample pixels, letter comparison against iText7, harness
   (`REGRESSION_RESULTS.md`).

## Results
29 entries in `DEFECT_REGISTER.md`:

| Severity | Fixed and verified | Open |
|---|---|---|
| Critical (process crash or endless loop) | D01 nested PDF objects, D04 deep HTML, D28 small-stack threads | – |
| High (memory exhaustion, multi-minute hangs) | D02 Flate bomb, D06 selector matching, D07 `@page` loop, D08 SVG `<use>`, D11 images, D27 nested flex, D29 nested inline-blocks | – |
| Medium (security, wrong data) | D03 predictors, D05 lone surrogates, D09 symlink escape, D10 stamping without owner password, D12 font registry race, D16 EAN-13 invalid input, D17 corrupt fonts | – |
| Low | D13, D14, D15, D18, D19 | D20, D21, D22, D23, D24, D25 (minor, see register) |

D26 (right-to-left scripts) is a documented unsupported feature, not a defect.

### Security-relevant fixes
- **Denial of service**: every case that crashed the process, hung or exhausted memory now ends in a normal,
  catchable exception (`PdfException`, `InvalidDataException`, `NotSupportedException`,
  `InsufficientExecutionStackException`) or renders. A stack overflow in IIS would have ended the worker process for
  all users (D01, D04, D28).
- **File access**: `LocalResourceRetriever` no longer follows symbolic links or junctions out of the allowed folder (D09).
- **Encryption**: stamping an encrypted file opened with only the user password is refused like iText, so the
  encryption can no longer be removed without the owner password (D10).
- No new dependencies, no `HttpClient/WebClient/Random/Process`, no MD5/SHA-1/RC4 (the existing banned-API test passes).

### Behaviour changes callers may notice
All are the specified or reference-engine behaviour; none changes the public API.
- `PdfDocument(reader, writer)` throws `BadPasswordException` for an encrypted file opened with the user password
  (iText does the same). Use the owner password or `reader.SetUnethicalReading(true)`.
- Corrupt images and fonts throw `InvalidDataException` instead of runtime exceptions.
- Deep HTML on small stacks throws `InsufficientExecutionStackException`.
- Chrome mode ignores an `@page` rule whose margins leave no page area (as Chrome does).
- Numeric character references follow HTML5 (`&#0;` → U+FFFD, `&#128;` → €).
- Ordered lists outside a counter style's range fall back to decimal (`<ol type=I start=5000>`).
- `BarcodeEAN` throws `ArgumentException` for anything but 12 digits or 13 digits with the correct check digit (D16).
None of the 18 samples or 33 letter templates changes by a single pixel or position.

## Owner decision applied
**D16 – EAN-13 input validation** (decided 2026-12-17: reject invalid numbers). `BarcodeEAN` now draws only 12 digits
(check digit computed) or 13 digits with the correct check digit; letters, other lengths, non-ASCII digits and a wrong
check digit throw `ArgumentException` when the barcode is drawn. Before, such input became a different but scannable
product code.

## Recommendations
1. Hosts converting untrusted HTML should run conversions with a time limit and catch the exceptions above.
2. Re-run `tools/AuditHarness/run.sh` and the unit tests before every release; add a harness case for each new parser
   or recursive feature (CLAUDE.md "Robustness limits").
3. Run the unit tests once on .NET Framework / Windows (IIS) and re-scan the DLL with Veracode.

## Where to resume
The audit is complete for this round. Natural next steps, in order of value: fix D24 (cache parsed
`:not()/:is()/:has()` arguments); a soak test under a real web server; CFF/CFF2 font fuzzing; a per-document sum
limit for decoded streams (iText has one).
