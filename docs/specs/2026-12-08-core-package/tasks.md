---
status: approved
createdAt: 2026-12-08T19:08:04Z
updatedAt: 2026-12-08T20:45:28Z
approvedAt: 2026-12-08T20:04:35Z
completedAt: 2026-12-08T20:45:28Z
---

# Tasks: Core package Pernix.AuditTrail (contracts, diff engine)

**Spec ID:** 2026-12-08-core-package
**Requirements:** [requirements.md](./requirements.md)
**Design:** [design.md](./design.md)

<!--
Common rules for every task (each block repeats the ones it needs):
- Spec refs: docs/specs/2026-12-08-core-package/requirements.md (Req N ACm), design.md (sections by component name).
- src/Pernix.AuditTrail targets net8.0, TreatWarningsAsErrors, nullable, GenerateDocumentationFile: XML docs on every public member.
- Namespace Pernix.AuditTrail. One public type per file. Engine internals `internal` under src/Pernix.AuditTrail/Diff/.
- No PackageReference/ProjectReference in src/Pernix.AuditTrail. No LINQ, no reflection, no `dynamic` in src.
- Exception messages name parameter, index or byte offset; never the value or snapshot content; no inner exception carrying input.
- Tests: tests/Pernix.AuditTrail.Unit.Tests (net10.0, xunit v3, Microsoft.Testing.Platform). Run: dotnet test --project tests/Pernix.AuditTrail.Unit.Tests
- Outbox pattern sources (copy, never reference): ~/sources/pernix-outbox-relay/client/src/Pernix.OutboxRelay.Client/
- Commit only your declared Files. No edits outside them.
-->

- [ ] 1 Package setup and TextRules
  - Files: src/Pernix.AuditTrail/Pernix.AuditTrail.csproj, src/Pernix.AuditTrail/TextRules.cs, tests/Pernix.AuditTrail.Unit.Tests/ScaffoldTests.cs, tests/Pernix.AuditTrail.Unit.Tests/TextRulesTests.cs
  - Verify: standard
  - Purpose: AOT analyzers on, lone-surrogate helper in place, scaffold test replaced.
  - Steps:
    - csproj: add `<IsAotCompatible>true</IsAotCompatible>` (design.md "Accepted decisions" D8). Add no references.
    - `TextRules.cs`: `internal static class TextRules` with `HasLoneSurrogate(ReadOnlySpan<char>)` copied verbatim from outbox `StrictUtf8.HasLoneSurrogate` (design.md "Existing Components to Leverage"). Do not copy `Encode`.
    - Delete `ScaffoldTests.cs`. Add `TextRulesTests.cs`: no surrogate, valid pair, lone high at end, lone high mid, lone low.
  - Acceptance: `dotnet build AuditTrail.slnx` clean; `dotnet test --project tests/Pernix.AuditTrail.Unit.Tests` green; csproj has no PackageReference/ProjectReference.

- [ ] 2 AuditSnapshot and UTF-8 JSON validation
  - Deps: 1
  - Files: src/Pernix.AuditTrail/AuditSnapshot.cs, src/Pernix.AuditTrail/Diff/Utf8JsonValidator.cs, tests/Pernix.AuditTrail.Unit.Tests/TestJsonContext.cs, tests/Pernix.AuditTrail.Unit.Tests/AuditSnapshotTests.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: typed JSON snapshot (Req 2), design.md "AuditSnapshot".
  - Steps:
    - `public sealed class AuditSnapshot`: `static Json<T>(T value, JsonTypeInfo<T> typeInfo)` (ThrowIfNull typeInfo, one `JsonSerializer.SerializeToUtf8Bytes`, no validation pass); `static FromUtf8(ReadOnlyMemory<byte> utf8Json)` (validate, store without copy); `ReadOnlyMemory<byte> Utf8Json { get; }`. XML doc: caller must not mutate backing array after `FromUtf8`; absent slot = null reference, distinct from snapshot of `null` literal.
    - `internal static class Utf8JsonValidator`: `Validate(ReadOnlySpan<byte>, string paramName)`: (1) `System.Text.Unicode.Utf8.IsValid` — confirm it exists on net8.0; if not, use `new UTF8Encoding(false, throwOnInvalidBytes: true).GetCharCount` caught; on failure `ArgumentException("Snapshot is not valid UTF-8 at byte {n}.", paramName)`. (2) `Utf8JsonReader(span, isFinalBlock: true, new JsonReaderState(new JsonReaderOptions { MaxDepth = 64 }))` read to end; catch `JsonException` → `ArgumentException("Snapshot is not well-formed JSON at byte {offset}.", paramName)`, no inner exception. Reused later by diff for `CompareUtf8` inputs.
    - No `jsonb` rules: `\u0000` escape accepted (Req 2 AC3b).
    - `TestJsonContext.cs`: source-generated `JsonSerializerContext` with a nested test model (object with nested object + array).
  - Acceptance (one test each): Req 2 AC1 (Json<T> via TestJsonContext), AC2 (null typeInfo), AC3 (FromUtf8 no copy: `MemoryMarshal.TryGetArray` returns same array), AC3a (malformed, empty, trailing second value, invalid UTF-8, depth 65 → ArgumentException with byte offset, message excludes input text), AC3b (`"\u0000"` accepted), AC4 (member order preserved byte-for-byte), AC5 (depth 64 accepted), AC7 (`null` literal snapshot non-null object), AC8.

- [ ] 3 Entry contract and writer interface
  - Deps: 2
  - Files: src/Pernix.AuditTrail/AuditSubject.cs, src/Pernix.AuditTrail/AuditActor.cs, src/Pernix.AuditTrail/AuditEntry.cs, src/Pernix.AuditTrail/IAuditTrailWriter.cs, tests/Pernix.AuditTrail.Unit.Tests/AuditSubjectTests.cs, tests/Pernix.AuditTrail.Unit.Tests/AuditActorTests.cs, tests/Pernix.AuditTrail.Unit.Tests/AuditEntryTests.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: Req 1 + Req 3; design.md "AuditSubject", "AuditActor", "AuditEntry", "IAuditTrailWriter".
  - Steps:
    - `readonly struct AuditSubject : IEquatable<AuditSubject>(string type, string id)`; null → ArgumentNullException, empty → ArgumentException, lone surrogate (`TextRules.HasLoneSurrogate`) → ArgumentException; param name only in message.
    - `readonly struct AuditActor : IEquatable<AuditActor>(string id, string? type = null, string? onBehalfOf = null)`: id as subject; optional null/empty kept; surrogate rejected.
    - `sealed class AuditEntry` ctor exactly as design.md "AuditEntry" (subject, action, actor, stateSchema, before, after, scope, correlationId, source, description, comment), get-only properties. Validation order per design: default subject → `ArgumentException("Subject is default.", "subject")`; default actor same; action null/empty/surrogate; `stateSchema < 1` → `new ArgumentOutOfRangeException(nameof(stateSchema), "…")` (message without value; not `ThrowIfLessThan`); optional strings surrogate check. No `created_at`. Never read `Activity.Current`.
    - `IAuditTrailWriter`: `AppendAsync(DbTransaction, AuditEntry, CancellationToken)`, `AppendAsync(DbTransaction, IReadOnlyList<AuditEntry>, CancellationToken)`, `AppendEnlistedAsync(DbConnection, AuditEntry, CancellationToken)`, `AppendEnlistedAsync(DbConnection, IReadOnlyList<AuditEntry>, CancellationToken)`; `ct = default`. XML docs per Req 3 AC3, shape/wording copied from outbox `IOutboxPublisher.cs`; state implementations stamp `created_at` from injected `TimeProvider`. No implementation.
  - Acceptance: one test per Req 1 AC1–AC9 incl. AC7a/AC7b (`stateSchema` 0 and -1 rejected, message excludes value; `correlationId` null stays null with an `Activity` started); default subject/actor rejected; messages never contain the offending value. Build clean (XML docs).

- [ ] 4 JsonNumber
  - Deps: 1
  - Files: src/Pernix.AuditTrail/Diff/JsonNumber.cs, tests/Pernix.AuditTrail.Unit.Tests/JsonNumberTests.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: numeric equality and canonical key text (Req 4 AC12, AC8b); design.md "JsonNumber".
  - Steps:
    - `internal` parse of a JSON number UTF-8 span into normalized (negative, significant digits view, exponent as long): strip leading/trailing zeros and `.`; zero → `0`, sign dropped (`-0` == `0`).
    - `Equals(ReadOnlySpan<byte>, ReadOnlySpan<byte>)`: sign, digit count + exponent, then digits walking both spans skipping `.`. Zero allocation.
    - Exponent text over 18 digits → compare raw text (deterministic, never throws).
    - `WriteCanonical(ReadOnlySpan<byte>, Span<byte>/IBufferWriter-like dest)`: plain decimal (`1.50`→`1.5`, `1e2`→`100`, `1e-2`→`0.01`, `-0`→`0`, `1.0`→`1`); if plain form > 40 chars → `d.dddE±n`.
  - Acceptance: equality table (`1`/`1.0`/`1e0`/`10e-1`/`0.1e1` equal; `-0`/`0` equal; `1`/`-1`, `1`/`1.0000001` unequal; huge exponent fallback); canonical text table incl. > 40-char case; allocation zero for `Equals` after warm-up (`GC.GetAllocatedBytesForCurrentThread`, assert 0).

- [ ] 5 JsonIndex
  - Deps: 2
  - Files: src/Pernix.AuditTrail/Diff/JsonIndex.cs, tests/Pernix.AuditTrail.Unit.Tests/JsonIndexTests.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: pooled node table over UTF-8 JSON, replaces JsonDocument; design.md "JsonIndex", "Rejected reuse".
  - Steps:
    - `internal struct JsonIndex : IDisposable`, built from one `Utf8JsonReader` pass (MaxDepth 64), container stack `stackalloc int[64]`.
    - Rented arrays (`ArrayPool<T>.Shared`, grow by rent-copy-return, returned in Dispose): `Node[]` (Kind object/array/string/number/true/false/null; Start/End byte range of whole value incl. containers; NextSibling; ChildCount; ChildStart into members; NameStart/NameLength/NameInScratch; ValueEscaped), `int[] members`, `byte[] scratch`.
    - Escaped member names unescaped via `reader.CopyString` into scratch. At object end sort its member slice with `MemoryExtensions.Sort(span, comparer)` using a struct comparer: (unescaped name bytes ordinal, node index). Arrays keep element order.
    - Expose accessors the walker needs: root, kind, raw slice (`ReadOnlyMemory<byte>` of input), member name span, sorted members span, array elements span, string escaped flag, scratch append for canonical keys.
    - Errors: input UTF-8/JSON validity via `Utf8JsonValidator` semantics: `JsonException` → `ArgumentException("… at byte {n}.", paramName)`, no inner exception.
  - Acceptance: ranges slice exact raw text for scalars/containers; duplicate names adjacent with ascending node index; escaped names (`"a\u0062"` sorts as `ab`); nested depth 64 ok, 65 throws ArgumentException; second build after Dispose allocates 0 bytes for same-size input after warm-up (assert 0 or constant bound with headroom, not size-dependent).

- [ ] 6 AuditDiffOptions and KeyPattern
  - Deps: 1
  - Files: src/Pernix.AuditTrail/AuditDiffOptions.cs, src/Pernix.AuditTrail/Diff/KeyPattern.cs, tests/Pernix.AuditTrail.Unit.Tests/AuditDiffOptionsTests.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: Req 5; design.md "AuditDiffOptions", Accepted decisions D5, D6.
  - Steps:
    - `public sealed class AuditDiffOptions`: `static AuditDiffOptions None`; `static Builder CreateBuilder()`; nested `public sealed class Builder` with `KeyArray(string arrayPath, string keyMember)` returning builder and `Build()` returning new immutable options; builder reusable after Build (outbox `OutboxHeaders.Builder` pattern).
    - Pattern: RFC 6901 pointer, `~0`/`~1` escapes, token exactly `*` = any array element, `""` = root array. Member literally named `*` not targetable (XML doc).
    - `Build()` validation → `ArgumentException` param `arrayPath`, message gives registration index only: not `""` and not starting `/`; bad `~` escape; duplicate pattern after unescape; `*` prefix not registered (e.g. `/items/*/settings` without `/items`). `keyMember` null → ArgumentNullException, empty → ArgumentException (param `keyMember`).
    - `internal sealed class KeyPattern`: unescaped UTF-8 `byte[][]` tokens, wildcard flags, key member UTF-8 `byte[]`; method to match against a segment sequence (walker supplies segments as UTF-8 spans + "is array element" flags; `*` matches only array-element segments).
    - Options and patterns immutable, no mutation after Build (Req 5 AC3).
  - Acceptance: one test per Req 5 AC1–AC5; each Build() failure case; `None` has no patterns; KeyPattern match: `/items` vs `/items`, `/items/*/settings` vs `/items/<key>/settings`, no match on member segment for `*`, escaped tokens `~0`/`~1`.

- [ ] 7 AuditChange, AuditChangeKind, PointerBuilder
  - Deps: 1
  - Files: src/Pernix.AuditTrail/AuditChange.cs, src/Pernix.AuditTrail/AuditChangeKind.cs, src/Pernix.AuditTrail/Diff/PointerBuilder.cs, tests/Pernix.AuditTrail.Unit.Tests/PointerBuilderTests.cs, tests/Pernix.AuditTrail.Unit.Tests/AuditChangeTests.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: diff result types and path rendering; design.md "AuditChangeKind / AuditChange", "PointerBuilder", Accepted decisions "Change".
  - Steps:
    - `public enum AuditChangeKind : byte { Added = 1, Removed = 2, Changed = 3 }` (no zero member).
    - `public readonly struct AuditChange`: `Kind`, `string Path` (`""` = root), `ReadOnlyMemory<byte>? Before` (null iff Added), `ReadOnlyMemory<byte>? After` (null iff Removed), `int SegmentCount`, `bool IsKeyedSegment(int index)` (ArgumentOutOfRangeException outside `[0, SegmentCount)`). Keyed mask = `internal` `ulong` field, NOT public. `internal` ctor.
    - XML doc notes required: `Before`/`After` are slices of the caller's input buffers, valid only while those buffers live (no copy); change order is ordinal by member name / key token, deliberately not document order, because `jsonb` does not keep member order.
    - `internal` PointerBuilder: from segment UTF-8 spans (+ keyed flags) build pooled UTF-8 `/token` sequence escaping `~`→`~0`, `/`→`~1`, then `Encoding.UTF8.GetString` → one string; root → `string.Empty`; produce keyed mask (bit i = segment i, ≤ 64 segments).
  - Acceptance: escape table (`a/b`→`/a~1b`, `m~n`→`/m~0n`, `~1` literal → `/~01`), root empty, non-ASCII token round-trip, mask bits, `IsKeyedSegment` bounds; reflection-free check that no public `KeyedSegmentMask` exists is not required (compile-time API review in verify task).

- [ ] 8 Diff walker and AuditDiff
  - Deps: 2, 4, 5, 6, 7
  - Files: src/Pernix.AuditTrail/AuditDiff.cs, src/Pernix.AuditTrail/Diff/DiffWalker.cs, src/Pernix.AuditTrail/Diff/IChangeSink.cs, src/Pernix.AuditTrail/Diff/ChangeCollector.cs, src/Pernix.AuditTrail/Diff/FirstDifference.cs, tests/Pernix.AuditTrail.Unit.Tests/AuditDiffObjectTests.cs, tests/Pernix.AuditTrail.Unit.Tests/AuditDiffScalarTests.cs, tests/Pernix.AuditTrail.Unit.Tests/AuditDiffArrayTests.cs, tests/Pernix.AuditTrail.Unit.Tests/AuditDiffKeyedTests.cs, tests/Pernix.AuditTrail.Unit.Tests/AuditDiffAbsentTests.cs, tests/Pernix.AuditTrail.Unit.Tests/AuditSameStateTests.cs, src/Pernix.AuditTrail/Diff/Utf8JsonValidator.cs, tests/Pernix.AuditTrail.Unit.Tests/AuditSnapshotTests.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: Req 4 + Req 6 engine; design.md "AuditDiff", "DiffWalker<TSink>", "ChangeCollector / FirstDifference", Accepted decisions D2–D4, D9.
  - Steps:
    - `public static class AuditDiff`: `Compare(AuditSnapshot?, AuditSnapshot?, AuditDiffOptions? = null)`, `CompareUtf8(ReadOnlyMemory<byte>?, ReadOnlyMemory<byte>?, AuditDiffOptions? = null)` → `IReadOnlyList<AuditChange>`; `AreSame` / `AreSameUtf8` → bool. null options = `AuditDiffOptions.None`. XML doc: ordinal change order rationale (jsonb), slice lifetime.
    - Flow: both absent → `Array.Empty` / true; one absent → validate present side (`Utf8JsonValidator`, param `before`/`after`) then single Added/Removed at `""` with whole document / false; byte-identical → empty / true, no parse; else build two `JsonIndex`, run walker, dispose.
    - `ref struct DiffWalker<TSink> where TSink : struct, IChangeSink`; sink returns false to stop. Rules: kind differ (true/false = one boolean kind) → Changed, no recurse; null/boolean by token; string raw `SequenceEqual` when neither escaped else unescape both into pooled buffers and compare ordinal; number `JsonNumber.Equals`; object merge-walk sorted members, last of duplicate run wins, Added/Removed/recurse; array: match path vs `KeyPattern`s — no match → deep-equal (same rules) → at most one Changed; match → keyed walk.
    - Keyed walk: element must be object with key member (last wins) of string or number; token = unescaped string or `JsonNumber` canonical text; sort by token ordinal; any irregular element or adjacent equal tokens (incl. `"1"` vs `1`) → whole-value fallback, no throw; else merge: Added / Removed at `…/<token>`, matched → push keyed segment and recurse.
    - `Utf8JsonValidator` (D9): during the existing `Utf8JsonReader` pass, for string values and member names with `ValueIsEscaped`, detect escaped lone UTF-16 surrogates (high not followed by low escape, lone low) → `ArgumentException("Snapshot contains an escaped lone surrogate at byte {TokenStartIndex}.", paramName)`, no inner exception, message excludes input. No allocation for unescaped tokens. Applies to `FromUtf8`, `CompareUtf8` / `AreSameUtf8`, and absent-side validation.
    - Path stack fixed 64 entries; recursion ≤ 64. `ChangeCollector`: pooled array, exact-size `AuditChange[]` at end. `FirstDifference`: flag, stop, builds no path string.
  - Acceptance: one test per Req 4 AC1–AC19 (incl. AC8a/AC8b) and Req 6 AC1–AC4; `AreSame == (Compare.Count == 0)` over a fixed corpus of ≥ 20 pairs with and without options; deterministic order test (Compare twice, member-reordered inputs same sequence); `CompareUtf8` malformed → ArgumentException param `before`/`after` with byte offset; D9: `FromUtf8` rejects lone high, lone low, high + non-low escape, each in member name and in string value, with correct byte offset and message excluding input; escaped pair `"\ud83d\ude00"` accepted; `CompareUtf8` rejects the same cases with param `before` / `after`.

- [ ] 9 Allocation tests
  - Deps: 8
  - Files: tests/Pernix.AuditTrail.Unit.Tests/AllocationTests.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: NFR Performance per Req 7 AC3; design.md "Testing Strategy" AllocationTests row.
  - Steps:
    - Non-parallel collection (`[Collection]` with `DisableParallelization = true`) so thread counter is clean.
    - Warm up each call, then `GC.GetAllocatedBytesForCurrentThread` around: `AreSame` and `Compare` on equal, member-reordered docs of ~1 KB and ~100 KB (no keyed arrays); `AuditSnapshot.FromUtf8`.
    - Assert only deterministic bounds: zero, or constant bound with headroom (e.g. ≤ 1 KB) identical for both sizes. No tight byte budgets (tests run net10.0; P7 benchmarks own measured budgets).
  - Acceptance: tests green and stable across 5 consecutive runs (`dotnet test` loop); if a bound fails, report the engine allocation source, do not loosen to a size-dependent bound.

- [ ] 10 Package verification
  - Deps: 3, 9
  - Verify: standard
  - Purpose: whole-spec gate: G1–G6, Req 7 AC4.
  - Steps (read-only unless a defect found; report defects, do not fix outside scope):
    - `dotnet build AuditTrail.slnx -c Release` clean (warnings as errors, AOT analyzers).
    - `dotnet test --project tests/Pernix.AuditTrail.Unit.Tests -c Release` green.
    - `dotnet pack src/Pernix.AuditTrail -c Release -o <tmp>`; nuspec in nupkg lists no dependencies (G2).
    - Public API matches design.md: types AuditEntry, AuditSubject, AuditActor, AuditSnapshot, IAuditTrailWriter, AuditDiff, AuditDiffOptions(+Builder), AuditChange, AuditChangeKind; no public `KeyedSegmentMask`; no `created_at` on entry.
    - `grep -rE 'using System.Linq|System.Reflection|dynamic ' src/Pernix.AuditTrail` → no hits.
    - Every Req 1, 2, 4, 5, 6 AC has ≥ 1 test (Req 7 AC1): list AC → test name mapping in report.
  - Acceptance: all checks pass; report AC→test mapping and any gaps.
