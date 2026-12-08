---
status: approved
createdAt: 2026-12-08T18:58:53Z
updatedAt: 2026-12-08T19:02:15Z
approvedAt: 2026-12-08T19:02:15Z
---

# Requirements: Core package Pernix.AuditTrail (contracts, diff engine)

**Spec ID:** 2026-12-08-core-package
**Author:** Architect (Orca task task_c3011a8269fe)

## Introduction

P2 of Pernix.AuditTrail v1. `src/Pernix.AuditTrail` is an empty scaffold (ADR 0001 D7). This spec fills it: audit entry contract, typed JSON snapshot, writer interface shared by the PostgreSql and EF packages, and pure structural diff engine with same-state helper. One PR to `main`. No package dependencies: `System.Text.Json`, `System.Data.Common`, `System.Diagnostics` are in the `net8.0` shared framework.

Current state:
- `src/Pernix.AuditTrail/Pernix.AuditTrail.csproj`: packable, `net8.0`, `GenerateDocumentationFile`, `InternalsVisibleTo Pernix.AuditTrail.Unit.Tests`, no source files.
- `tests/Pernix.AuditTrail.Unit.Tests`: `net10.0`, xunit v3, MTP, only `ScaffoldTests.cs`.
- Root `Directory.Build.props`: `TreatWarningsAsErrors`, nullable on.

## Alignment with Product Vision

Implements `pernix-architecture/blocks/audit-trail.md` direction points 3 (row), 4 (snapshots), 5 (diff), 9 (allocation-conscious), and the core-package row of its package table. Write contract follows `pernix-architecture/adr/0001-transactional-row-writer-pattern.md` entry points, copied from `pernix-outbox-relay/client/src/Pernix.OutboxRelay.Client` (copied, not referenced). Avoids blueprint §10 limits: absent vs null indistinguishable, flat maps, sorted keys, no correlation id.

## Goals

- **G1.** `Pernix.AuditTrail` ships public types for audit entry, actor, subject, snapshot, writer interface, diff result, diff options, diff engine, same-state helper. Namespace `Pernix.AuditTrail`.
- **G2.** Package has zero `PackageReference` and zero `ProjectReference`. Nuspec lists no dependencies.
- **G3.** Diff engine reports `added` / `removed` / `changed` at RFC 6901 JSON Pointer paths, absent and null distinct, arrays whole-value unless element key registered.
- **G4.** Same-state helper answers "no change" consistently with diff engine.
- **G5.** `tests/Pernix.AuditTrail.Unit.Tests` covers every acceptance criterion below. `ScaffoldTests.cs` removed.
- **G6.** Snapshot creation and diff hot paths meet Principle 4 rules (no LINQ, no reflection, no avoidable allocation), with allocation assertions in unit tests.

## Non-goals

- **NG1.** PostgreSQL writer implementation, schema scripts, query service, keyset paging, read model (row id, cursor). P3+ specs.
- **NG2.** EF Core queue, interceptor, `DbContext` overloads. Later spec. Only the writer interface it consumes lands here.
- **NG3.** Redaction (direction point 7). Later spec.
- **NG4.** Benchmark project content and recorded baseline. Later spec (P7). Allocation checks here are unit assertions only.
- **NG5.** Column-name constants, table-name type, subject-id separator rules. No consumer in core. P3 decides where they live.
- **NG6.** Query service interface in core. EF package does not read, so no shared contract is needed (goal rule "only where needed").
- **NG7.** Subject factories, action constants, actor resolution, tenant meaning. Adopter-owned per direction "Does not own".
- **NG8.** Rendering diff to text or UI. Not owned.
- **NG9.** README guarantees section. Lands with first releasable package set (ADR 0001 D7).

## Requirements

### Requirement 1: Audit entry contract

**User Story:** As adopter, I want one immutable entry type carrying every audit column, so that every write path takes the same validated input.

#### Acceptance Criteria

1. WHEN entry created THEN core SHALL carry: `subject_type`, `subject_id`, `action`, `actor_id`, `actor_type`, `on_behalf_of`, `scope`, `correlation_id`, `source`, `state_schema`, `description`, `comment`, `before`, `after`. Entry SHALL NOT carry `created_at`: writer implementation stamps it at append from an injected `TimeProvider` (Q1).
2. IF `subject_type`, `subject_id`, `action` or `actor_id` is null THEN core SHALL throw `ArgumentNullException` naming the parameter.
3. IF `subject_type`, `subject_id`, `action` or `actor_id` is empty THEN core SHALL throw `ArgumentException` naming the parameter.
4. WHEN `actor_type`, `on_behalf_of`, `scope`, `correlation_id`, `source`, `description` or `comment` omitted THEN entry SHALL hold null for it.
5. IF any string field contains a lone UTF-16 surrogate THEN core SHALL throw `ArgumentException` naming the parameter.
6. WHEN any validation fails THEN exception message SHALL name the parameter and SHALL NOT contain the value (Principle 6).
7. WHEN entry created THEN core SHALL treat `subject_type`, `subject_id`, `action`, `actor_id`, `actor_type`, `on_behalf_of`, `scope`, `correlation_id`, `source` as opaque text: no case folding, trimming, format check or length limit.
7a. WHEN `correlation_id` omitted THEN core SHALL leave it null and SHALL NOT read `Activity.Current` or any ambient context (Q2).
7b. `state_schema` SHALL be a required `int`. IF it is < 1 THEN core SHALL throw `ArgumentOutOfRangeException` naming the parameter (Q3).
8. WHEN entry created THEN entry SHALL expose no mutating member.
9. WHEN `before` and `after` both absent THEN core SHALL accept the entry (action-only record, e.g. login).

### Requirement 2: Typed JSON snapshot

**User Story:** As adopter, I want to hand state as source-generated JSON or ready UTF-8 bytes, so that snapshots are AOT-safe, nested, and written without re-serialization.

#### Acceptance Criteria

1. WHEN adopter creates snapshot from `T` value and `JsonTypeInfo<T>` THEN core SHALL serialize once to UTF-8 bytes through that metadata and SHALL NOT use reflection-based serialization.
2. IF `JsonTypeInfo<T>` argument is null THEN core SHALL throw `ArgumentNullException`.
3. WHEN adopter creates snapshot from pre-serialized UTF-8 bytes THEN core SHALL validate them as well-formed JSON with `Utf8JsonReader` and store them without copying (Q6).
3a. IF pre-serialized bytes are not well-formed JSON THEN core SHALL throw a named exception whose message gives the byte offset, never content.
3b. Core SHALL apply no provider-specific JSON rule (e.g. `jsonb` refusal of `\u0000`) at snapshot creation (Q6).
4. WHEN snapshot written THEN core SHALL NOT sort, reorder or rewrite object members.
5. WHEN state nests objects or arrays THEN core SHALL accept it at any depth up to `System.Text.Json` default max depth (64).
6. Core SHALL expose no API that takes `IDictionary<string, object?>`, `IReadOnlyDictionary<string, object?>` or `object` as snapshot input.
7. WHEN snapshot slot is absent (no snapshot) THEN core SHALL keep it distinct from snapshot holding JSON literal `null`.
8. WHEN snapshot exposes content THEN it SHALL expose UTF-8 bytes as `ReadOnlyMemory<byte>`.

### Requirement 3: Writer interface

**User Story:** As EF package author, I want an engine-neutral writer contract in core, so that the EF package writes through it without depending on the PostgreSql package (ADR 0001 point 1, outbox `IOutboxPublisher` precedent).

#### Acceptance Criteria

1. Core SHALL define one writer interface with `…Async(DbTransaction, entry, CancellationToken)` and `…EnlistedAsync(DbConnection, entry, CancellationToken)`, plus list overloads of both.
2. Writer interface SHALL have no member that writes without a `DbTransaction` or ambient transaction (ADR 0001 point 2).
3. Writer interface XML docs SHALL state: never commits, rolls back, disposes or enlists the caller's transaction; `…EnlistedAsync` throws `InvalidOperationException` when `Transaction.Current` is null; empty list returns without contacting database.
4. Core SHALL ship no implementation of the writer interface.

### Requirement 4: Structural diff

**User Story:** As reader of history, I want before/after compared structurally at JSON Pointer paths, so that I see exactly which values were added, removed or changed, with absent and null distinct.

#### Acceptance Criteria

1. WHEN diff runs on two snapshots THEN engine SHALL return changes, each with kind (`added`, `removed`, `changed`), RFC 6901 JSON Pointer path, before value (absent for `added`), after value (absent for `removed`), and per path segment whether it is a keyed-element token (Q5).
2. WHEN object member exists only in after THEN engine SHALL report `added` at member path. WHEN only in before THEN `removed`.
3. WHEN member value is JSON `null` on one side and absent on the other THEN engine SHALL report `added` or `removed`, never `changed` and never no change.
4. WHEN member is `null` on one side and non-null on the other THEN engine SHALL report `changed`.
5. WHEN both values are objects THEN engine SHALL recurse member by member, independent of member order.
6. WHEN values differ in JSON kind (object, array, string, number, boolean, null) THEN engine SHALL report one `changed` at that path and SHALL NOT recurse.
7. WHEN both values are arrays AND no element key registered for that path THEN engine SHALL compare arrays as whole values (element order significant) and report at most one `changed` at array path.
8. WHEN both values are arrays AND element key registered for that path THEN engine SHALL match elements by key value, report `added` / `removed` per unmatched element, recurse into matched pairs, and ignore position. Path token for a keyed element SHALL be its key value, marked keyed in the change (Q5).
8a. WHEN key-value token contains `~` or `/` THEN path SHALL escape it as `~0` / `~1`, as for member names.
8b. WHEN key value is a number THEN engine SHALL use its canonical JSON text as token and identity, so `1` and `1.0` are the same key.
9. IF keyed array has an element that is not an object, lacks the key member, has a key that is not string or number, or repeats a key THEN engine SHALL compare that array as whole value (fallback, no throw).
10. WHEN member name contains `~` or `/` THEN path SHALL escape as `~0` / `~1`. Root value path SHALL be empty string `""`.
11. WHEN both strings compared THEN engine SHALL compare unescaped values ordinally (`"\u0041"` equals `"A"`).
12. WHEN both numbers compared THEN engine SHALL treat numerically equal values as equal (`1`, `1.0`, `1e0`).
13. WHEN object contains duplicate member names THEN engine SHALL use last occurrence.
14. WHEN one snapshot slot is absent and other present THEN engine SHALL report a single `added` (before absent) or `removed` (after absent) at root path `""` carrying the whole document (Q4).
15. WHEN both snapshot slots absent THEN engine SHALL return no changes.
16. IF snapshot bytes are not well-formed JSON THEN engine SHALL throw a named exception whose message gives the byte offset or path, never content.
17. WHEN same inputs and options diffed twice THEN engine SHALL return identical change sequence (deterministic order).
18. WHEN change value exposed THEN engine SHALL expose UTF-8 JSON text of that value, sliced from input without copying.
19. Engine SHALL be pure: no I/O, no static mutable state, no clock, thread-safe for concurrent calls with shared options.

### Requirement 5: Element key registration

**User Story:** As adopter, I want to register an element key for an array path, so that reorders do not show as changes and edits show at element level.

#### Acceptance Criteria

1. WHEN adopter registers element key THEN options SHALL take array path pattern and key member name.
2. WHEN array path pattern targets arrays nested inside array elements THEN pattern SHALL support it, with token `*` matching any array element (e.g. `/items/*/settings`) (Q5).
3. WHEN options built THEN options SHALL be immutable and shareable across threads and calls.
4. IF registration path pattern is malformed or registered twice THEN builder SHALL throw `ArgumentException` naming the pattern parameter.
5. WHEN no options passed THEN engine SHALL use no element keys (all arrays whole-value). No silent default key such as `id` (Principle 2).

### Requirement 6: Same-state helper

**User Story:** As writer of audit entries, I want a cheap same-state check, so that I skip no-op writes.

#### Acceptance Criteria

1. WHEN same-state check runs on two snapshot slots with options THEN result SHALL be `true` exactly when diff with same options returns no changes.
2. WHEN both slots absent THEN result SHALL be `true`. WHEN one absent THEN `false`.
3. WHEN inputs differ only in object member order, whitespace or string escape form THEN result SHALL be `true`.
4. WHEN first difference found THEN check SHALL stop without building change list.

### Requirement 7: Unit tests

**User Story:** As maintainer, I want each criterion proven by a unit test, so that diff semantics cannot regress silently.

#### Acceptance Criteria

1. WHEN `dotnet test` runs `tests/Pernix.AuditTrail.Unit.Tests` THEN suite SHALL include at least one test per acceptance criterion of Requirements 1, 2, 4, 5, 6.
2. WHEN tests use `JsonTypeInfo<T>` THEN they SHALL use a source-generated `JsonSerializerContext`.
3. WHEN allocation criteria (NFR Performance) tested THEN tests SHALL measure with `GC.GetAllocatedBytesForCurrentThread` after warm-up, and SHALL assert only deterministic bounds: zero, or a constant bound independent of document size with headroom. No tight byte budgets (tests run on `net10.0`). Measured budgets belong to P7 benchmarks.
4. WHEN CI runs THEN build SHALL pass with `TreatWarningsAsErrors` and XML docs on every public member.

## Non-Functional Requirements

### Code Architecture and Modularity
- One public type per file. Diff engine internals `internal`.
- No `PackageReference` / `ProjectReference` in `src/Pernix.AuditTrail` (G2).
- No reflection, no `dynamic`, AOT- and trim-compatible (`IsAotCompatible` analyzers clean).
- Patterns copied from outbox client (`OutboxMessage.Json<T>`, `StrictUtf8`, `IOutboxPublisher`), never referenced.

### Performance
- Hot paths: snapshot creation, same-state check, diff. No LINQ, no reflection, no repeated conversions. Pooled buffers (`ArrayPool<byte>`) where scratch space needed.
- Snapshot from `JsonTypeInfo<T>`: one serialization, one result buffer.
- Snapshot from bytes: zero allocations beyond the snapshot itself.
- Same-state and diff on equal inputs with no keyed arrays: allocated bytes bounded by a constant independent of document size, asserted in unit tests with headroom (Req 7 AC3).
- Diff on unequal inputs: allocations proportional to change count, not document size (excluding keyed-array lookup tables). Design target, not a unit-test byte budget (P7 measures).

### Security
- Exception messages name parameter, path or byte offset, never snapshot content or field values (Principle 6).
- Engine bounds recursion at max depth (64). Deeper input throws named exception, no stack overflow.

### Reliability
- Diff total over well-formed JSON: never throws for any valid pair of documents (keyed-array fallback, Req 4 AC9).
- No static mutable state.

### Usability
- Every public member has XML docs stating null/absent semantics and exceptions.

## Resolved questions

Foreman rulings, 2026-12-08.

1. [x] **Q1 `created_at` source.** Ruling: writer stamps `created_at` from injected `TimeProvider`. Entry has no `created_at`. (Req 1 AC1)
2. [x] **Q2 `correlation_id` capture and format.** Ruling: caller passes it. Core never reads `Activity.Current`. Opaque text. (Req 1 AC7, AC7a)
3. [x] **Q3 `state_schema` type and presence.** Ruling: required `int` >= 1. (Req 1 AC7b)
4. [x] **Q4 diff when one snapshot slot absent.** Ruling: single `added` / `removed` at root `""` carrying whole document. (Req 4 AC14)
5. [x] **Q5 keyed array path syntax.** Ruling: registration pattern uses `*` for any array element. Change path token for keyed element = key value, plus flag/field marking keyed segments. Key-value tokens escaped `~0` / `~1` like member names. Number keys use canonical JSON text, so `1` and `1.0` are the same key. (Req 4 AC1, AC8, AC8a, AC8b; Req 5 AC2)
6. [x] **Q6 validation of pre-serialized bytes.** Ruling: validated as well-formed JSON with `Utf8JsonReader` at snapshot creation. Core stays provider-neutral, no `jsonb` rules. (Req 2 AC3, AC3a, AC3b)

## Links

- Direction: `pernix-architecture/blocks/audit-trail.md` points 3, 4, 5, 9
- ADRs: `pernix-architecture/adr/0001-transactional-row-writer-pattern.md`, `docs/adr/0001-repository-layout-and-release-unit.md`
- Principles: `pernix-architecture/PRINCIPLES.md` 1, 2, 3, 4, 6
- Pattern reference: `pernix-outbox-relay/client/src/Pernix.OutboxRelay.Client`, `pernix-outbox-relay/docs/client-packages.md`
- Background: generic audit trail blueprint §10
