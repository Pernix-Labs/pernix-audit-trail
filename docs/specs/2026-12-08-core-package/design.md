---
status: approved
createdAt: 2026-12-08T19:03:00Z
updatedAt: 2026-12-08T20:04:03Z
approvedAt: 2026-12-08T20:04:35Z
---

# Design: Core package Pernix.AuditTrail (contracts, diff engine)

**Spec ID:** 2026-12-08-core-package
**Requirements:** [requirements.md](./requirements.md)

## Overview

Fill `src/Pernix.AuditTrail` (empty scaffold) with:
- write contract: `AuditEntry`, `AuditSubject`, `AuditActor`, `AuditSnapshot`, `IAuditTrailWriter`;
- read-side engine: `AuditDiff` (`Compare`, `AreSame`), `AuditDiffOptions`, `AuditChange`, `AuditChangeKind`.

Namespace `Pernix.AuditTrail`. Target `net8.0`. Zero package/project references: `System.Text.Json`, `System.Buffers`, `System.Data.Common`, `System.Text.Unicode` are shared framework. P3 (PostgreSql) implements `IAuditTrailWriter` and feeds `jsonb` bytes from reads into `AuditDiff`. EF spec consumes `IAuditTrailWriter`.

## Code Reuse Analysis

Repo has no code yet. Reuse = outbox client copies (ADR 0001 pattern, Principle 3: copy, never reference) + BCL.

### Existing Components to Leverage
- **`StrictUtf8.HasLoneSurrogate`** (`pernix-outbox-relay/client/src/Pernix.OutboxRelay.Client/StrictUtf8.cs`): copied verbatim into internal `TextRules` for Req 1 AC5. `Encode` not needed (core never encodes entry text).
- **`OutboxMessage.Json<T>`**: pattern for `AuditSnapshot.Json<T>`: `ArgumentNullException.ThrowIfNull(typeInfo)` then `JsonSerializer.SerializeToUtf8Bytes(value, typeInfo)`.
- **`OutboxMessage.FromBytes`**: pattern for `AuditSnapshot.FromUtf8`: store `ReadOnlyMemory<byte>` without copy, doc says array not copied.
- **`IOutboxPublisher`**: member shape, XML doc wording (never commits/rolls back/disposes, cancellation, empty list, `TransactionScope` remarks) for `IAuditTrailWriter`.
- **`OutboxHeaders.Builder`**: immutable-instance-plus-builder pattern, validation in `Build()`, for `AuditDiffOptions`.
- **BCL**: `Utf8JsonReader` (validation, tokenizing, `ValueIsEscaped`, `CopyString`, `TokenStartIndex`), `ArrayPool<T>.Shared`, `System.Text.Unicode.Utf8.IsValid`, `MemoryExtensions.Sort<T, TComparer>` (struct comparer, no delegate), `Encoding.UTF8.GetString`.

### Rejected reuse
- **`JsonDocument` / `JsonElement`**: on `net8.0` no raw UTF-8 slice of a value (`JsonMarshal.GetRawUtf8Value` is `net9.0`+), `GetRawText` allocates a string per value. Breaks Req 4 AC18 and NFR "allocations proportional to change count". Also `TryGetProperty` is a linear scan, giving O(n·m) object compare.
- **`JsonNode`**: allocates per node, throws on duplicate member names (Req 4 AC13 says last wins).

### Integration Points
- **P3 `Pernix.AuditTrail.PostgreSql`**: implements `IAuditTrailWriter`, stamps `created_at` from injected `TimeProvider` (Req 1 AC1), maps `AuditEntry` to columns. Read model hands `jsonb` text bytes to `AuditDiff.CompareUtf8`.
- **EF package**: queue holds `AuditEntry`, writes through `IAuditTrailWriter`.

## Architecture

```mermaid
graph TD
    subgraph Write contract
        E[AuditEntry] --> S[AuditSubject]
        E --> A[AuditActor]
        E --> N["AuditSnapshot (before/after, nullable)"]
        W[IAuditTrailWriter] --> E
        E --> T[TextRules internal]
    end
    subgraph Diff engine
        D[AuditDiff static] --> O[AuditDiffOptions]
        D --> X["JsonIndex internal (pooled)"]
        D --> K["DiffWalker&lt;TSink&gt; internal"]
        K --> X
        K --> M[JsonNumber internal]
        K --> P[PointerBuilder internal]
        K --> C[AuditChange / AuditChangeKind]
        O --> KP[KeyPattern internal]
    end
    N -. UTF-8 bytes .-> D
```

One walker, two sinks: `ChangeCollector` (diff) and `FirstDifference` (same-state). Generic over struct sink, so JIT specializes, no virtual call, no closure. Same traversal guarantees Req 6 AC1 (`AreSame` == `Compare(...).Count == 0`) by construction.

### Modular Design Principles
- One public type per file. Engine types `internal`, under `Diff/`.
- `TextRules`, `JsonIndex`, `JsonNumber`, `PointerBuilder` each one concern, unit-testable through `InternalsVisibleTo` (already in csproj).
- No static mutable state. Static readonly: `AuditDiffOptions.None`, empty change array.

## Components and Interfaces

### AuditSubject
- **Purpose:** `subject_type` + `subject_id`.
- **Interfaces:** `readonly struct AuditSubject : IEquatable<AuditSubject>`; ctor `AuditSubject(string type, string id)`; `string Type`, `string Id`.
- **Validation:** null → `ArgumentNullException(nameof(type|id))`; empty → `ArgumentException`; lone surrogate → `ArgumentException`. Messages name parameter only.
- **Default hole:** `default(AuditSubject)` has null `Type`. `AuditEntry` ctor rejects it: `ArgumentException("Subject is default.", "subject")`.

### AuditActor
- **Purpose:** `actor_id`, `actor_type`, `on_behalf_of`.
- **Interfaces:** `readonly struct AuditActor : IEquatable<AuditActor>`; ctor `AuditActor(string id, string? type = null, string? onBehalfOf = null)`; `Id`, `Type`, `OnBehalfOf`.
- **Validation:** `id` null/empty as subject. Optional values: null kept, empty kept (opaque), lone surrogate rejected. Default rejected by `AuditEntry` like subject.

### AuditSnapshot
- **Purpose:** one before/after state as UTF-8 JSON. Absent slot = `null` reference (`AuditSnapshot?`), distinct from `AuditSnapshot` holding `null` literal (Req 2 AC7).
- **Interfaces:**
  - `sealed class AuditSnapshot`. Class, not struct: no `default` instance with empty bytes, nullable reference = absent.
  - `static AuditSnapshot Json<T>(T value, JsonTypeInfo<T> typeInfo)`: one `SerializeToUtf8Bytes`, no validation pass (serializer output well-formed).
  - `static AuditSnapshot FromUtf8(ReadOnlyMemory<byte> utf8Json)`: validate, store without copy. Doc: caller must not mutate backing array after.
  - `ReadOnlyMemory<byte> Utf8Json { get; }`.
- **Validation (`FromUtf8`, Req 2 AC3/3a/3b, Q6):**
  1. `Utf8.IsValid(span)` (`net8.0` API; if implementation finds it absent, use `UTF8Encoding(throwOnInvalidBytes: true).GetCharCount` on failure-free path); fail → `ArgumentException("Snapshot is not valid UTF-8 at byte {n}.", "utf8Json")` (offset via `Utf8.ToUtf16` status scan only on failure path).
  2. `Utf8JsonReader(span, new JsonReaderOptions { MaxDepth = 64 })` read to end. `isFinalBlock: true` rejects empty input and trailing values. Catch `JsonException` → `ArgumentException("Snapshot is not well-formed JSON at byte {reader.TokenStartIndex}.", "utf8Json")`, no inner exception (its message can quote input chars; `StrictUtf8` precedent).
  3. Same reader pass: string value or member name containing an escaped lone UTF-16 surrogate (`"\ud800"`, `"\udc00"`, high escape not followed by low escape) → `ArgumentException("Snapshot contains an escaped lone surrogate at byte {n}.", "utf8Json")`, no inner exception, message excludes input (D9). Checked only for tokens with `ValueIsEscaped`; unescaped tokens add no allocation. Escaped pair (`"\ud83d\ude00"`) accepted.
  4. No `jsonb` rules (`\u0000` accepted).
- **Dependencies:** BCL only.

### AuditEntry
- **Purpose:** immutable write input (Req 1).
- **Interfaces:**
  ```csharp
  public sealed class AuditEntry
  {
      public AuditEntry(
          AuditSubject subject, string action, AuditActor actor, int stateSchema,
          AuditSnapshot? before = null, AuditSnapshot? after = null,
          string? scope = null, string? correlationId = null, string? source = null,
          string? description = null, string? comment = null);

      public AuditSubject Subject { get; }
      public string Action { get; }
      public AuditActor Actor { get; }
      public int StateSchema { get; }
      public AuditSnapshot? Before { get; }
      public AuditSnapshot? After { get; }
      public string? Scope { get; }
      public string? CorrelationId { get; }
      public string? Source { get; }
      public string? Description { get; }
      public string? Comment { get; }
  }
  ```
- Get-only properties, no `with`, no setters (Req 1 AC8). Class, not struct: list overloads pass references, no 100-byte struct copies.
- **Validation order:** subject default → actor default → `action` null/empty/surrogate → `stateSchema < 1` → `ArgumentOutOfRangeException(nameof(stateSchema))` (message without value: `ArgumentOutOfRangeException(string paramName, string message)` overload, not `ThrowIfLessThan`, which prints the actual value) → optional strings surrogate check.
- No `created_at` (Q1). No ambient reads (Q2): `CorrelationId` only what caller passed. Both snapshots null accepted (Req 1 AC9).

### IAuditTrailWriter
- **Purpose:** engine-neutral write contract (Req 3), shape copied from `IOutboxPublisher`.
- **Interfaces:**
  ```csharp
  public interface IAuditTrailWriter
  {
      Task AppendAsync(DbTransaction transaction, AuditEntry entry, CancellationToken ct = default);
      Task AppendAsync(DbTransaction transaction, IReadOnlyList<AuditEntry> entries, CancellationToken ct = default);
      Task AppendEnlistedAsync(DbConnection connection, AuditEntry entry, CancellationToken ct = default);
      Task AppendEnlistedAsync(DbConnection connection, IReadOnlyList<AuditEntry> entries, CancellationToken ct = default);
  }
  ```
- **XML docs (Req 3 AC3):** never commits, rolls back, disposes or enlists; `AppendEnlistedAsync` throws `InvalidOperationException` when `Transaction.Current` is null; empty list returns without contacting database; implementations stamp `created_at` from injected `TimeProvider`. No `Table` property: table type is P3 (NG5).
- `Append` verb: matches append-only storage.
- No implementation in core (Req 3 AC4).

### AuditChangeKind / AuditChange
- `enum AuditChangeKind : byte { Added = 1, Removed = 2, Changed = 3 }`. No zero member, so `default(AuditChange)` is detectably invalid.
- `readonly struct AuditChange`:
  - `AuditChangeKind Kind`
  - `string Path`: RFC 6901 pointer, `""` = root.
  - `ReadOnlyMemory<byte>? Before`: null iff `Added`. Slice of input (Req 4 AC18).
  - `ReadOnlyMemory<byte>? After`: null iff `Removed`.
  - `int SegmentCount`
  - `bool IsKeyedSegment(int index)`: segment `index` (0-based) is keyed-element token (Req 4 AC1, Q5). Backed by internal `ulong` keyed-segment mask field (not public): depth ≤ 64 ⇒ ≤ 64 segments, bit `i` = segment `i`.
- XML doc note on `Before`/`After`: slices of the caller's input buffers, valid only while those buffers live (and are not mutated). No copy.
- XML doc note on `AuditDiff` / `AuditChange`: change order is ordinal by member name / key token (D3), deliberately not document order, because `jsonb` does not keep member order.

### AuditDiffOptions
- **Purpose:** immutable element-key registrations (Req 5).
- **Interfaces:**
  - `sealed class AuditDiffOptions`; `static AuditDiffOptions None` (no keys, Req 5 AC5).
  - `static Builder CreateBuilder()`; `Builder.KeyArray(string arrayPath, string keyMember)` returns builder; `Builder.Build()` returns new immutable options, builder reusable (outbox pattern).
- **Pattern syntax (Q5):** RFC 6901 pointer, `~0`/`~1` escapes; reference token exactly `*` = any array element. `""` = root array. Consequence: member literally named `*` cannot be targeted (documented limitation; RFC 6901 has no escape for it).
- **Validation at `Build()`** (`ArgumentException`, param `arrayPath`, message gives registration index, not text):
  - not `""` and not starting with `/`; bad `~` escape (`~` not followed by `0`/`1`);
  - same pattern twice (compared after unescape);
  - `keyMember` null → `ArgumentNullException`; empty → `ArgumentException` (param `keyMember`);
  - pattern with `*` whose prefix up to the `*` is not itself registered (e.g. `/items/*/settings` without `/items`): unreachable, because only keyed arrays recurse.
- **Storage:** `KeyPattern[]`: tokens as unescaped UTF-8 `byte[][]` + wildcard flags + key member UTF-8 `byte[]`. Built once; read-only arrays.
- Shareable across threads (Req 5 AC3): no mutation after `Build()`.

### AuditDiff
- **Purpose:** public entry to engine (Req 4, Req 6). Pure static (Req 4 AC19).
- **Interfaces:**
  ```csharp
  public static class AuditDiff
  {
      public static IReadOnlyList<AuditChange> Compare(AuditSnapshot? before, AuditSnapshot? after, AuditDiffOptions? options = null);
      public static IReadOnlyList<AuditChange> CompareUtf8(ReadOnlyMemory<byte>? before, ReadOnlyMemory<byte>? after, AuditDiffOptions? options = null);
      public static bool AreSame(AuditSnapshot? before, AuditSnapshot? after, AuditDiffOptions? options = null);
      public static bool AreSameUtf8(ReadOnlyMemory<byte>? before, ReadOnlyMemory<byte>? after, AuditDiffOptions? options = null);
  }
  ```
- `…Utf8` overloads: read path (P3 hands `jsonb` text bytes) without a second validation pass. Distinct names avoid `null, null` overload ambiguity. Malformed input → `ArgumentException` param `before`/`after`, byte offset (Req 4 AC16). Not valid UTF-8 checked with `Utf8.IsValid` as in snapshot.
- `null` options = `AuditDiffOptions.None`.
- **Flow:**
  1. both absent → empty (Req 4 AC15) / `true`.
  2. one absent → validate present side (reader pass), then single `Added`/`Removed` at `""` with whole document (Req 4 AC14, Q4) / `false`.
  3. byte-identical (`SequenceEqual`) → empty / `true`. No parse. For the `…Utf8` overloads this shortcut runs after validating both sides.
  4. build `JsonIndex` for each side, run `DiffWalker<TSink>` from root, dispose indexes (return pooled arrays).
- Return: `Array.Empty<AuditChange>()` when no change, else `AuditChange[]` from collector. Returned as `IReadOnlyList<AuditChange>`.

### JsonIndex (internal)
- **Purpose:** one `Utf8JsonReader` pass → flat pooled node table giving raw byte ranges and pre-sorted object members. Replaces `JsonDocument` (see Rejected reuse).
- **Shape:** `struct JsonIndex : IDisposable` over rented arrays:
  - `Node[] nodes`: `Kind` (object/array/string/number/true/false/null), `Start`, `End` (byte range of whole value, containers included: start token to end token + 1), `NextSibling` (node index after subtree), `ChildCount`, `ChildStart` (into `members`), `NameStart`/`NameLength`/`NameInScratch` (member name), `ValueEscaped` (strings).
  - `int[] members`: per object, child node indices sorted by (unescaped name bytes ordinal, node index); per array, child node indices in order.
  - `byte[] scratch`: unescaped member names when `ValueIsEscaped` (via `reader.CopyString`), and canonical number keys when needed.
- **Build:** reader `MaxDepth = 64`; container stack `stackalloc int[64]`. Arrays rented from `ArrayPool<T>.Shared`, grown by rent-copy-return. At object end: sort its member slice with `MemoryExtensions.Sort(span, NameComparer)` (struct comparer).
- **Duplicates (Req 4 AC13):** after sort, equal names adjacent with ascending node index; walker takes last of each run.
- **Errors:** `JsonException` → `ArgumentException` with `TokenStartIndex`, no inner exception.
- **Allocation:** zero heap after pool warm-up; constant (pool buckets) otherwise. Independent of document size (NFR Performance).

### DiffWalker<TSink> (internal)
- `ref struct DiffWalker<TSink> where TSink : struct, IChangeSink`. Sink: `bool OnChange(AuditChangeKind kind, ReadOnlySpan<…> path state, int beforeNode, int afterNode)`; returns `false` to stop (same-state stops at first, Req 6 AC4).
- `Compare(b, a)` (node pair, path stack):
  1. kind differ (true/false count as one kind `boolean`) → `Changed` at path, no recurse (Req 4 AC6).
  2. `null`/`boolean` → equal by kind/token.
  3. string → raw-slice `SequenceEqual` when neither escaped; else unescape both into pooled buffers (`Utf8JsonReader` over the slice + `CopyString`) and compare ordinal (Req 4 AC11).
  4. number → `JsonNumber.Equals` (Req 4 AC12).
  5. object → merge-walk sorted member lists: name only in after → `Added`; only in before → `Removed`; both → push segment, recurse, pop (Req 4 AC2, AC3, AC5).
  6. array → match path against `KeyPattern[]`. No match → `DeepEqual` (same rules, members order-independent, elements positional); unequal → one `Changed` at array path (Req 4 AC7). Match → keyed walk.
- **Keyed walk (Req 4 AC8/8a/8b/9):** for each side build pooled `(keyToken, node)` list: element must be object, key member present (last wins), value string or number. Token: string → unescaped value; number → `JsonNumber` canonical text. Sort by token ordinal. Any element failing, or any adjacent equal token (includes string `"1"` vs number `1`: same token, so collision = repeated key), → fall back to whole-value compare of this array (no throw). Else merge-walk: unmatched after → `Added` at `…/<token>`, unmatched before → `Removed`, matched → push keyed segment, recurse. Position ignored.
- **Path stack:** fixed 64 entries (`stackalloc`-free: inline array struct of segment refs: source buffer id + start + length + keyed flag). Max depth 64 ⇒ no overflow; recursion depth ≤ 64 ⇒ no stack overflow (NFR Security).
- **Order (Req 4 AC17):** depth-first; object members by ordinal unescaped name; keyed elements by ordinal token; unkeyed arrays emit at most one change. Deterministic, independent of input member order. Not document order (`jsonb` reorders keys anyway).

### JsonNumber (internal)
- Parse JSON number span into normalized `(negative, significant digits view, exponent)`: strip leading zeros, trailing zeros, decimal point; adjust exponent. Zero normalizes to `0`, sign dropped (`-0` == `0`).
- `Equals(a, b)`: compare sign, digit count + exponent, then digits walking both spans skipping `.`. No allocation.
- Exponent parsed as `long`. Exponent text over 18 digits → compare raw text (edge, deterministic, never throws).
- **Canonical text (keys, Q5):** plain decimal (`1.50` → `1.5`, `1e2` → `100`, `1e-2` → `0.01`, `-0` → `0`). When plain form would exceed 40 chars: `d.dddE±n`. Written into index scratch. `1` and `1.0` → `1`.

### PointerBuilder (internal)
- On emit only: encode segments into pooled UTF-8 buffer: `/` + token with `~` → `~0`, `/` → `~1` (Req 4 AC8a, AC10), then `Encoding.UTF8.GetString` → one string per change. Root → `string.Empty`.
- Internal keyed mask built from segment flags.

### ChangeCollector / FirstDifference (internal sinks)
- `ChangeCollector`: pooled `AuditChange[]` grows by doubling; final `ToArray` exact-size. Allocations ∝ change count.
- `FirstDifference`: sets flag, returns `false`. No path string built (Req 6 AC4).

## Data Models

### Column mapping (for P3, informative)
| Column | Source |
|---|---|
| `subject_type` / `subject_id` | `Subject.Type` / `Subject.Id` |
| `action` | `Action` |
| `actor_id` / `actor_type` / `on_behalf_of` | `Actor.Id` / `Actor.Type` / `Actor.OnBehalfOf` |
| `scope`, `correlation_id`, `source`, `description`, `comment` | same-named properties |
| `state_schema` | `StateSchema` (`int`) |
| `before` / `after` | `Before?.Utf8Json` / `After?.Utf8Json`, SQL NULL when null |
| `created_at` | writer `TimeProvider` (P3) |

### Files
```
src/Pernix.AuditTrail/
  AuditActor.cs  AuditChange.cs  AuditChangeKind.cs  AuditDiff.cs  AuditDiffOptions.cs
  AuditEntry.cs  AuditSnapshot.cs  AuditSubject.cs  IAuditTrailWriter.cs  TextRules.cs
  Diff/ JsonIndex.cs  JsonNumber.cs  KeyPattern.cs  DiffWalker.cs  IChangeSink.cs
        ChangeCollector.cs  FirstDifference.cs  PointerBuilder.cs  Utf8JsonValidator.cs
```
`Pernix.AuditTrail.csproj` gains `<IsAotCompatible>true</IsAotCompatible>` (trim + AOT analyzers, NFR). No references added.

## Error Handling

All are caller faults (Principle 5): `ArgumentException` family, message names parameter + index/offset, never value (Principle 6), no inner exception that could carry input.

1. **Entry field invalid:** `ArgumentNullException` / `ArgumentException` / `ArgumentOutOfRangeException` with param name. Caller fixes input.
2. **Snapshot bytes malformed, not UTF-8, or escaped lone surrogate (D9):** `ArgumentException("… at byte {n}.", "utf8Json")` at creation.
3. **Diff input malformed / deeper than 64 / escaped lone surrogate (D9):** `ArgumentException("… at byte {n}.", "before"|"after")`. On read path this means stored data not produced by this library: surfaces to caller, no partial result.
4. **Options registration invalid:** `ArgumentException` at `Build()`, param `arrayPath`/`keyMember`, registration index.
5. **Keyed array irregular:** not an error; whole-value fallback (Req 4 AC9, NFR Reliability).

## Testing Strategy

### Unit Testing
`tests/Pernix.AuditTrail.Unit.Tests` (`net10.0`, xunit v3). Delete `ScaffoldTests.cs`. One test file per public type plus engine internals:

| File | Covers |
|---|---|
| `AuditSubjectTests`, `AuditActorTests`, `AuditEntryTests` | Req 1 AC1–9: null/empty/surrogate per field, message excludes value, default subject/actor rejected, `stateSchema` 0/-1 rejected without value in message, both snapshots null accepted, no setters (compile-time: no reflection test) |
| `AuditSnapshotTests` | Req 2: `Json<T>` via `TestJsonContext` (source-gen), null `typeInfo`, `FromUtf8` no copy (`MemoryMarshal.TryGetArray` same array), malformed/trailing/empty/invalid UTF-8/depth 65 rejected with offset, `\u0000` accepted, member order preserved, `null` literal vs absent |
| `AuditDiffObjectTests` | Req 4 AC2–6, 10, 13, 15, 17 |
| `AuditDiffScalarTests` | AC11 escapes, AC12 numbers (`1`/`1.0`/`1e0`/`-0`/`0`, huge exponent fallback) |
| `AuditDiffArrayTests` | AC7 whole-value, nested objects order-independent inside arrays |
| `AuditDiffKeyedTests` | AC8/8a/8b/9: match, reorder no change, add/remove element, `~`/`/` in key token, `1` vs `1.0` same key, every fallback trigger, `"1"` vs `1` collision fallback, nested `/items/*/settings`, `IsKeyedSegment` |
| `AuditDiffAbsentTests` | AC14 root `Added`/`Removed` whole document, AC16 malformed via `CompareUtf8` |
| `AuditDiffOptionsTests` | Req 5 AC1–5 incl. unregistered wildcard prefix, duplicate, bad escape, `None` |
| `AuditSameStateTests` | Req 6: property test `AreSame == Compare.Count == 0` over a fixed corpus, member order/whitespace/escape equality |
| `JsonNumberTests`, `JsonIndexTests` | internals: canonical text table, duplicate-name ordering, scratch names |
| `AllocationTests` | NFR Performance per Req 7 AC3: warm up, then `GC.GetAllocatedBytesForCurrentThread` around `AreSame`/`Compare` on equal reordered docs of 1 KB and 100 KB: both ≤ fixed bound (headroom, e.g. 1 KB) and not growing with size; `FromUtf8` ≤ one object bound. No tight budgets. `[Collection]` non-parallel so thread counter is clean. |
| `TestJsonContext` | `JsonSerializerContext` for test models (Req 7 AC2) |

### Integration Testing
None in this spec. Writer interface has no implementation (Req 3 AC4). P3 integration tests round-trip snapshots through `jsonb` and diff them.

### End-to-End Testing
None. Library only.

## Accepted decisions

Foreman rulings, 2026-12-08. Accepted as written above.

- **D1.** `AuditSubject` / `AuditActor` are readonly structs; `AuditEntry` rejects `default` instances.
- **D2.** `AuditDiff.CompareUtf8` / `AreSameUtf8` public overloads for the read path (no second validation pass).
- **D3.** Change order ordinal by unescaped member name / key token, depth-first, not document order (`jsonb` does not keep member order). Stated in XML docs.
- **D4.** String key `"1"` and number key `1` share token `1`: collision = repeated key, whole-array fallback.
- **D5.** Member literally named `*` cannot be targeted by a key pattern (`*` always wildcard).
- **D6.** Wildcard pattern requires its parent array pattern registered; else `Build()` throws.
- **D7.** Writer verb `Append` (`AppendAsync`, `AppendEnlistedAsync`).
- **D8.** `Pernix.AuditTrail.csproj` sets `<IsAotCompatible>true</IsAotCompatible>`.
- **D9.** Unicode validity rule (O1), consistent with Req 1 AC5 and Q6: `AuditSnapshot.FromUtf8` and `Utf8JsonValidator` (used by `CompareUtf8` / `AreSameUtf8` and absent-side validation) reject JSON strings and member names containing an escaped lone UTF-16 surrogate (`"\ud800"`, `"\udc00"`, high not followed by low) with `ArgumentException("… at byte {n}.", paramName)`, no inner exception, message excludes input. Well-formedness only, no `jsonb` rule. `Json<T>` output unaffected. Consequence: `JsonIndex` / `DiffWalker` unescape (`CopyString`) never fails on validated input.
- **Change.** `AuditChange` exposes `IsKeyedSegment(int index)` only; keyed-segment mask stays an internal field.

## Links

- ADRs: `pernix-architecture/adr/0001-transactional-row-writer-pattern.md`, `docs/adr/0001-repository-layout-and-release-unit.md`
- Related specs: P3 PostgreSql (writer, schema, query), EF package, P7 benchmarks
- Pattern source: `pernix-outbox-relay/client/src/Pernix.OutboxRelay.Client` (`StrictUtf8.cs`, `OutboxMessage.cs`, `IOutboxPublisher.cs`, `OutboxHeaders.cs`)
