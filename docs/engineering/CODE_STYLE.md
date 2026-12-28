# OpenVehicleLab — C# Coding Conventions & Clean-Code Standards

- **Status:** Authoritative repository coding standard (established in `OVL-005-R`).
- **Scope:** Applies to all `.NET` production and test code under `src/` and `tests/`.
- **Goal:** A competent developer should be able to open the repository, locate any entry point or invariant, understand dependencies, and modify code safely without relying on hidden framework conventions or an LLM.

---

## 1. File Organization
- **One primary type per file:** Each named `class`, `enum`, `struct`, `record`, `interface`, or `delegate` lives in its own dedicated source file, matching the layout established in `OVL-005-CODE-LAYOUT`.
- **File name matches type name:** `RecordingCoordinator.cs` declares `RecordingCoordinator`.
- **Namespace matches folder structure:** Capabilities are grouped by domain folder (e.g., `OpenVehicleLab.Core.Recording`, `OpenVehicleLab.Cli.Commands`).
- **No speculative folders:** Create folders only when files exist for them.
- **Nested private types:** Prefer top-level `internal` types over private nested classes unless a genuine encapsulation reason exists.

## 2. Naming
- Use explicit domain-oriented names (`RecordingCoordinator`, `ClockSegment`, `SqliteCommittedEvidenceReader`, `SessionFinalization`, `SyntheticRawDecoder`).
- Avoid vague suffixes (`Manager`, `Helper`, `Utility`, `Common`, `Miscellaneous`, `Processor`, `BaseService`) unless the actual responsibility genuinely justifies the name.

## 3. Accessibility & API Surface
- Default to `internal` for implementation details.
- Expose `public` types and members only across real assembly or consumer boundaries.
- Never widen visibility solely to make unit tests easier; use `InternalsVisibleTo` sparingly where internal seams are genuinely required.
- Never introduce new public APIs during a behaviour-preserving refactor without review.

## 4. Methods & Control Flow
- One clear purpose per method with explicit inputs, outputs, and side effects.
- Use guard clauses (`ArgumentNullException.ThrowIfNull`, `ArgumentOutOfRangeException.ThrowIf...`) to avoid deep nesting.
- Keep `try`/`catch` close to the responsibility that can meaningfully handle or translate the error; never swallow exceptions to hide failures.
- Do not split readable methods into meaningless one-line wrappers.

## 5. Class Size & Abstractions
- Do not enforce arbitrary line-count ceilings; treat large classes, deep branching, and unrelated dependencies as review signals to split along diverging responsibilities.
- Do not create an interface for every class. Introduce an interface only when it represents a meaningful architectural boundary, multiple implementations, an external resource contract, or a necessary test seam.
- Do not introduce speculative frameworks (MediatR, dynamic command buses, reflection-based plugin discovery, generic repository layers, or unnecessary DI containers).

## 6. Resource Ownership & Concurrency
- Every `IDisposable` / `IAsyncDisposable` resource must have a single explicit owner.
- Document whether an API transfers ownership or borrows a resource (e.g., `CanonicalEvidenceEncoder` borrows caller-owned `Stream`s without disposing them).
- Keep cancellation, drain, and cleanup deadlines explicit. Never release an exclusive OS lock while a background writer operation is still active.
- Do not confuse read-only database mode (`Mode=ReadOnly`) with filesystem immutability.

## 7. Documentation & Formatting
- Write XML documentation on meaningful public contracts; keep inline comments focused on *why*, invariants, units, failure behaviour, and trade-offs (never restate obvious code).
- Follow `.editorconfig` and `Directory.Build.props` (`TreatWarningsAsErrors=true`, `AnalysisLevel=latest-recommended`).
- Separate broad formatting-only or layout-only refactors from behavioural bug fixes in Git history.

## 8. Testing
- Test observable behaviour, domain invariants, and failure modes using independently calculated expectations (e.g., Python stdlib reference oracles).
- Avoid arbitrary sleep-based synchronization in concurrency tests; prefer `TaskCompletionSource`, `ManualResetEventSlim`, or explicit fault hooks.
- Never use a raw test count as a substitute for meaningful negative-path coverage.

## 9. Portable Embedded C++ Conventions (`firmware/protocol/`)
- Target **C++17** with strict warnings as errors (`-Wall -Wextra -Wpedantic -Werror` on GCC/Clang; `/W4 /WX` on MSVC).
- Use fixed-width integer types (`std::uint8_t`, `std::uint16_t`, `std::uint32_t`, `std::uint64_t`) and explicit byte-order encoding — never serialize raw packed structs.
- Zero heap allocation and `noexcept` explicit status-code returns in portable codec/parser APIs; no platform/ESP-IDF dependencies in `firmware/protocol/`.
- Use Release-safe test assertions that never disappear under `NDEBUG`.
