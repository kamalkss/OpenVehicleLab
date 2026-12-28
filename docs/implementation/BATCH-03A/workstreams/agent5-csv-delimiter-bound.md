# Agent 5 workstream: F-SEC1 bounded CSV delimiter detection

Baseline `e5af2ae54fa1e38a9c11d8d8dcf594ae93f301a5`. Branch `codex/batch-03a-security-readiness`.

## Concept: bounded reads of untrusted input
A parser limit only protects you if it sits in front of every code path that touches the bytes. `CsvStreamReader` caps fields (1,024 chars), columns (128) and the file (32 MiB), and reads char by char. `CsvPreviewResult.DetectDelimiter` ran *before* it and used `StreamReader.ReadLine()`. `ReadLine` has no cap: a 24 MiB file with no newline is materialised as one string (about 48 MiB of UTF-16 plus growth buffers) only to count three characters. The later, correct limit therefore never protected this step.

## Reconciliation
| Original claim | Reproduced? | Root cause | Fix | Test | Status |
|---|---|---|---|---|---|
| F-SEC1 (Low): unbounded `ReadLine()` up to 32 MiB before `CsvStreamReader` | Yes. Unmodified code allocated 184,050,000 bytes (thread allocation counter) for a 24 MiB single-line file | Delimiter detection was written independently of the reader's limits | Scan the first line in place with `Read()`, counting `,` `;` `\t`, stop at newline/EOF or `MaxColumns * (MaxFieldChars + 1)` = 131,200 chars; no string is built | `CsvPreviewDelimiterBoundTests` (3) | Fixed |

After the fix the same input allocates 24,376 bytes (two runs, identical), a ~7,500x reduction. The file is still rejected with `InvalidDataException` by `CsvStreamReader` (field > 1,024 chars), so rejection behaviour is unchanged.

## Why this design
Alternatives: (a) keep `ReadLine` but pre-check `FileInfo.Length` (does not help: the limit is 32 MiB, already allowed); (b) a bounded `ReadLine` wrapper that builds a capped string (allocates up to the cap for no reason); (c) count in place (chosen; O(cap) time, O(1) memory). The cap equals the largest header row the reader itself accepts, so any file the importer can parse is classified exactly as before; only rows the importer would reject anyway can see a truncated count. Whitespace-only first line still returns `,` (tracked via an `anyContent` flag, same as `IsNullOrWhiteSpace`). Behaviour difference noted: a lone `\r` also ends the scan (as `ReadLine` already did).

## Failure modes and tests
- Huge single line: allocation < 4 MiB asserted (test is hand-derived: UTF-16 doubling means unbounded path costs >= 48 MiB).
- Semicolon, tab, comma, BOM+CRLF files still detected (raw literals, independent of production logic).
- Maximum legitimate header (127 x 1,024-char fields) still detects `;`.
Allocation is measured with `GC.GetAllocatedBytesForCurrentThread`, which is deterministic and not affected by other agents' CPU load; no wall-clock benchmark was needed.

## Study next
Streaming parsers and "limit at the earliest consumer"; `GC.GetAllocatedBytesForCurrentThread` for allocation regression tests; the same pattern in other `ReadLine`/`ReadAllText` callers (none found in `src` outside bounded stores in this audit's grep, but not exhaustively proven).
