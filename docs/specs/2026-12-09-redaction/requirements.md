---
status: approved
createdAt: 2026-12-08T23:09:47Z
updatedAt: 2026-12-08T23:58:16Z
approvedAt: 2026-12-08T23:58:16Z
---

# Requirements: Sanctioned redaction of personal data (Pernix.AuditTrail.PostgreSql, P6)

**Spec ID:** 2026-12-09-redaction
**Author:** Architect (Orca tasks task_15663faaacb8, task_7e2e44a11ea8, task_7938a1c1df73)

## Introduction

P6 of Pernix.AuditTrail v1. Adds the one supported mutation of audit rows: redaction of personal data from all rows of one subject. Redaction replaces targeted values in `before`/`after` with markers and, when asked, clears free text (`description`, `comment`). It runs in caller's transaction, records its own audit row in that transaction (a reserved record shape that is never redactable and that only the function may insert), and works with the optional immutability trigger installed or absent. One PR to `main`.

Current state (merged P3–P5):
- Mandatory scripts `V001__create_audit_trail`, `V002__partition_functions`. Immutability `V001__reject_changes`: `<prefix>_reject_change()` (no args, `RETURNS trigger`, name and signature fixed for P6), row trigger `<prefix>_no_update_delete` (cloned to partitions), statement trigger `<prefix>_no_truncate` (added per partition by script and helper). Rejects with SQLSTATE `23001`.
- `PrivilegesScript(table, appRole, namePrefix)`: unversioned, re-runnable, app role INSERT + SELECT + sequence USAGE, rejects `public` and reserved keywords.
- `SqlTemplates.LongestSuffix` computed from shipped names. Max prefix = 63 − longest suffix.
- Writer design D8 names the P6 path: `CREATE OR REPLACE FUNCTION <prefix>_reject_change()` admitting UPDATE only inside `SECURITY DEFINER` `<prefix>_redact(…)` owned by non-app role. Signature of `<prefix>_redact` left to P6.
- Reader returns stored bytes as is (query design: "P6: no coupling"). Diff engine compares bytes, no redaction awareness.

## Alignment with Product Vision

Implements `pernix-architecture/blocks/audit-trail.md` direction point 7, within point 6 (privileges are the guarantee, trigger optional) and point 5 (diff keeps absent vs null). Principle 2: package ships DDL text, never runs it, adopter names semantic choices. Principle 5: fewest moving parts. Principle 6: errors name paths, never values. ADR 0001 point 2 (never autocommit, never own the transaction) and point 5 (additive `Vnnn` in a minor version).

## Goals

- **G1.** A `SECURITY DEFINER` function `<prefix>_redact`, shipped as mandatory script `V003`, replaces targeted values in `before`/`after` of every row of one exact subject, except redaction record rows, with equality-preserving markers, and with `clear_text = true` sets `description` and `comment` to `NULL` on those rows, in caller's transaction.
- **G2.** Each redaction call inserts one audit row recording it, in same transaction. Redaction and its record commit or roll back together. Record rows are evidence of erasure: never redacted, never cleared, and insertable only by `<prefix>_redact` (mandatory insert trigger) and rejected early by the writer.
- **G3.** Immutability `V002` replaces `<prefix>_reject_change()` via `CREATE OR REPLACE` (same name, same signature) so it admits UPDATE of `before`, `after`, `description`, `comment` only inside `<prefix>_redact`. Everything else still rejected. No trigger disable, drop or `session_replication_role`.
- **G4.** A redaction privileges script, per the `PrivilegesScript` pattern, gives redaction rights to a NOLOGIN definer role and an EXECUTE-only caller role, neither the app role. App role cannot EXECUTE `<prefix>_redact`.
- **G5.** After redaction, diff of every redacted row reports `added`/`removed`/`changed` at the same paths as before redaction, except that changes inside a redacted object or array collapse to its path (Req 2 AC10), and absent stays distinct from `null`.
- **G6.** Testcontainers tests on real PostgreSQL prove G1–G5 with trigger installed and absent, on partitions created before and after install.

## Non-goals

- **NG1.** Redaction of `subject_type`, `subject_id`, `actor_id`, `actor_type`, `on_behalf_of`, `scope`, `correlation_id`, `source`, `action`, `state_schema`, `created_at`, `id`. Architect ruling: only `before`, `after`, `description`, `comment` change. P7 docs state that `subject_id`, `actor_id` and `on_behalf_of` must be opaque identifiers, never personal data.
- **NG2.** Redaction across subjects in one call. Adopters erase a person across subjects by calling `<prefix>_redact` once per subject, finding the subjects through the reader (`IAuditTrailReader`). Calls may share one transaction.
- **NG3.** Time-window or partial-history redaction. One call covers all rows of the subject (Q7).
- **NG4.** .NET redaction API (`…Redactor`, core contract). The SQL function is the API (Q3). A .NET wrapper may ship later additively.
- **NG5.** Core package and reader changes, including redaction awareness in the diff (Q2).
- **NG6.** Retention scheduling, partition drop. Adopter-owned (direction "Does not own").
- **NG7.** Hash chains, tamper evidence. v1 non-goal.
- **NG8.** Writer changes beyond the reserved-record guard (Req 11).
- **NG9.** Benchmarks, docs recipes (EF migrations, DbUp, Flyway guide, README guarantees, opaque-identifier guidance). P7.
- **NG10.** Creating roles, running DDL. Principle 2: adopter creates roles and applies text.
- **NG11.** Preventing the table owner or a superuser from mutating rows. Not tamper-evident (direction point 6).
- **NG12.** Redaction of rows written after the redaction commits. Adopter stops writing the personal data before redacting (see Reliability).

## Requirements

### Requirement 1: Redaction function

**User Story:** As data controller, I want one sanctioned database function that redacts named paths and free text from one subject's rows, so that an erasure request never needs ad hoc UPDATEs or a disabled trigger.

#### Acceptance Criteria

1. Package SHALL ship `<schema>.<prefix>_redact(…)` as `LANGUAGE plpgsql SECURITY DEFINER` with a pinned `search_path`, rendered for adopter table and prefix, in mandatory script `V003__redaction_function` returned by `AuditTrailSchema.Scripts`. `AuditTrailSchema.Version` becomes 3. Exact signature in design.md.
2. WHEN function created THEN `V003` SHALL `REVOKE EXECUTE … FROM PUBLIC` in same script, so no role can call it until granted (Req 7).
3. Function SHALL take: subject type, subject id, target paths (`text[]`), `clear_text` (`boolean`, required, no default), and the record-row arguments of Req 3 AC2.
4. WHEN called THEN function SHALL change only rows whose `subject_type` and `subject_id` equal the arguments exactly (`COLLATE "C"`), all of them regardless of `created_at` except redaction record rows (Req 3 AC4), and only columns `before`, `after`, `description`, `comment`.
5. Each target path SHALL be a JSON Pointer (RFC 6901, `~0`/`~1` escapes) where a segment `*` matches every element of an array and every member of an object at that level. Empty pointer `""` targets the whole snapshot. A member literally named `*` cannot be targeted (as core design D5).
6. IF a path is malformed THEN function SHALL raise SQLSTATE `22023` naming the path index, never a snapshot value, and change nothing.
7. IF subject type, subject id or `clear_text` is null, or subject type or id is empty THEN function SHALL raise `22023` and change nothing.
8. IF target path set is null or empty AND `clear_text` is false THEN function SHALL raise `22023` (nothing to redact) and change nothing. WHEN path set is empty AND `clear_text` is true THEN function SHALL clear text only.
9. WHEN a target path is absent in a snapshot THEN that snapshot SHALL stay unchanged at that path (no member or element added).
10. WHEN a snapshot slot is SQL `NULL` (absent) THEN it SHALL stay SQL `NULL`.
11. WHEN a target path resolves to a present non-null value THEN value SHALL be replaced by a marker per Req 2. A target nested inside a value already replaced has no further effect.
12. WHEN `clear_text` is true THEN function SHALL set `description` and `comment` to SQL `NULL` on every row of the subject except record rows. WHEN false THEN both SHALL stay unchanged.
13. WHEN function returns THEN it SHALL return the count of rows of the subject where any of `before`, `after`, `description`, `comment` changed. Record rows (Req 3 AC4) SHALL NOT count.
14. WHEN subject has no rows other than record rows THEN function SHALL change nothing, still record per Req 3, and return 0.
15. WHEN called twice with same arguments THEN second call SHALL change nothing and return 0. It still inserts its own record row (Req 3 AC1).
16. New object names SHALL NOT exceed `SqlTemplates.LongestSuffix` of P3, so every prefix valid in P3 stays valid (no breaking change, ADR 0001 point 5).

### Requirement 2: Marker and diff after redaction

**User Story:** As reader of history, I want the diff of a redacted row to show where something changed without showing what, so that the audit of who changed what survives erasure.

#### Acceptance Criteria

1. Marker SHALL be the JSON string `"$redacted:<n>"`, `<n>` a positive integer in decimal without sign or leading zeros (`"$redacted:1"`). The marker is a scalar, so the unchanged core diff compares it as a leaf and never reports a path below it.
2. WHEN redacting THEN function SHALL assign `n` per target path as given (wildcards included), over all present non-null values it matches in the subject's non-record rows in `(created_at, id)` order, `before` before `after` within a row: first distinct value gets 1, the next distinct value 2, and equal values (`jsonb` equality) get equal `n`.
3. WHEN row diffed after redaction THEN `AuditDiff.CompareUtf8(before, after)` SHALL report exactly the same set of (`Kind`, `Path`) pairs as before redaction, except paths below a replaced object or array, which collapse per AC10. A change between two markers at `/email` SHALL report (`Changed`, `/email`).
4. WHEN a targeted path is present on one side and absent on the other THEN change SHALL stay `Added` or `Removed`. Absent SHALL never become present or `null`.
5. WHEN targeted value is JSON `null` THEN it SHALL stay `null`.
6. Marker SHALL NOT carry anything derived from the original: no hash, no length, no prefix of the value, no type. Only equality between values under one target path within one subject stays visible.
7. A literal string `"$redacted:<n>"` in adopter data reads the same as a marker. Package SHALL NOT distinguish them and SHALL NOT reject such data on write.
8. Core package (`Pernix.AuditTrail`) and reader SHALL need no change.
9. XML docs on the `V003` accessor path (`AuditTrailSchema.Scripts` remarks) SHALL document marker shape, `n` assignment, that equality is visible within one subject, that a literal string `"$redacted:<n>"` is indistinguishable from a marker, and the collapse of AC10.
10. WHEN a replaced value is an object or array THEN it SHALL become a marker string, so changes inside it collapse into one pair at its path: `Changed` when both sides are replaced with different `n`, `Added` or `Removed` as before when one side is absent, none when `n` is equal. Intended: the inner structure is itself personal data. `""` turns the whole snapshot into a marker string.

### Requirement 3: Redaction is recorded

**User Story:** As auditor, I want each redaction to leave its own audit row, so that history shows who redacted what, when and why.

#### Acceptance Criteria

1. WHEN `<prefix>_redact` runs THEN it SHALL insert exactly one row into the audit table, after the UPDATE, in same transaction, recording the redaction.
2. Record row SHALL hold: `subject_type`, `subject_id` = targeted subject. `action` = required argument (library defines no action names). `actor_id` = required argument. `actor_type`, `on_behalf_of`, `scope`, `correlation_id`, `source`, `comment` = optional arguments, default `NULL`. `description` = `NULL`. `state_schema` = 1. `before` = SQL `NULL`. `after` = `{"$redaction":{"paths":[…],"clear_text":<bool>,"rows":n}}` (reserved shape, AC9), `n` the count of Req 1 AC13. `created_at` = required argument, no default (app clock, as writer Req 4 AC5). Callers wanting the database clock pass `now()` explicitly.
3. Record row SHALL carry no redacted value.
4. Record rows, of the current call and of earlier calls, SHALL never be redacted or text-cleared. `<prefix>_redact` SHALL skip every row of the reserved shape (AC9), so record rows keep `after`, `comment` and every other column as written.
5. Record row SHALL itself be append-only: same privileges and trigger rules as any row. With immutability `V002` installed, any UPDATE of a record row SHALL be rejected, inside `<prefix>_redact` too (Req 5 AC10).
6. IF required record arguments (`action`, `actor_id`, `created_at`) are null or empty THEN function SHALL raise `22023` and change nothing.
7. IF record insert fails (missing partition, constraint) THEN function SHALL raise and no row SHALL change (caller's transaction aborts).
8. IF caller rolls back THEN neither redaction nor record SHALL persist.
9. Reserved record shape SHALL be: `before` SQL `NULL` AND `after` a JSON object (`jsonb_typeof = 'object'`) with top-level member `"$redaction"`. `$redaction` is library-reserved at top level of `after`. Nested `"$redaction"` members, a `before` of JSON `null`, or a non-object `after` (array, string) are not the shape.
10. XML docs and the function comment SHALL state that the record's `paths` and `comment` are never redactable and SHALL NOT contain personal data: no member names that are personal values (objects keyed by e-mail, keyed-array key values written into paths). Use `*` instead.

### Requirement 4: Transaction ownership

**User Story:** As adopter, I want redaction to run inside my transaction, so that it composes with my erasure workflow and fails closed.

#### Acceptance Criteria

1. Function SHALL NOT commit, roll back, or open a transaction or autonomous session (no `dblink`, no procedure `COMMIT`).
2. WHEN called outside an explicit transaction THEN it SHALL run in the statement's implicit transaction, UPDATE and record atomic.
3. WHEN several calls (one per subject, NG2) run in one transaction THEN they SHALL commit or roll back together.

### Requirement 5: Immutability trigger admits sanctioned path only

**User Story:** As adopter with the trigger installed, I want redaction to work without disabling the trigger, so that every other mutation stays blocked.

#### Acceptance Criteria

1. Package SHALL ship immutability `V002` that runs `CREATE OR REPLACE FUNCTION <schema>.<prefix>_reject_change() RETURNS trigger` with same name and signature as `V001`. It SHALL NOT drop, disable or recreate triggers and SHALL NOT touch `session_replication_role`. `AuditTrailSchema.ImmutabilityVersion` becomes 2.
2. WHEN trigger installed AND UPDATE runs inside `<prefix>_redact` AND only `before`, `after`, `description`, `comment` differ between `OLD` and `NEW` THEN trigger SHALL admit the row.
3. WHEN trigger installed AND UPDATE runs inside `<prefix>_redact` AND any other column differs THEN trigger SHALL reject with `23001`.
4. WHEN trigger installed AND UPDATE runs outside `<prefix>_redact` THEN trigger SHALL reject with `23001`, for every role including the definer and caller roles, whatever columns change.
5. WHEN trigger installed THEN DELETE and TRUNCATE SHALL stay rejected with `23001` for every role, inside or outside `<prefix>_redact`.
6. Admission check SHALL NOT rely on a value a session can set itself (custom GUC, session variable) as its only condition. Design.md names the mechanism and why a direct UPDATE by the definer role cannot pass it.
7. WHEN only immutability `V001` installed (not `V002`) THEN `<prefix>_redact` SHALL fail with `23001` and change nothing (fail closed).
8. WHEN trigger absent THEN `<prefix>_redact` SHALL work, with privileges (Req 7) as the only guard.
9. `V002` SHALL require mandatory `V003` applied. Ordering stated in XML docs. IF applied without it THEN `V002` SHALL fail at apply time, not at first UPDATE.
10. WHEN trigger installed AND `OLD` or `NEW` has the reserved record shape (Req 3 AC9) THEN trigger SHALL reject the UPDATE with `23001`, inside or outside `<prefix>_redact`.

### Requirement 6: Partitions

**User Story:** As adopter, I want redaction to reach every partition, including ones created after install, so that monthly partition creation never breaks erasure.

#### Acceptance Criteria

1. WHEN subject has rows in several monthly partitions THEN one call SHALL redact rows in all of them.
2. WHEN partition created by `<prefix>_create_partitions` after immutability `V002` and redaction privileges applied THEN sanctioned redaction SHALL succeed on rows in it, and direct UPDATE, DELETE, TRUNCATE on it SHALL stay rejected.
3. Redaction privileges SHALL be granted on the parent only. Direct UPDATE on a partition by redaction roles SHALL fail `42501`.
4. Record row of Req 3 SHALL route by its `created_at`. IF no partition covers it THEN function SHALL raise and change nothing.

### Requirement 7: Redaction privileges script

**User Story:** As DBA, I want a privileges script for redaction, so that only roles I name can redact and the app role never can.

#### Acceptance Criteria

1. Package SHALL ship `AuditTrailSchema.RedactionPrivilegesScript(table, appRole, definerRole, callerRole, namePrefix)`, unversioned and re-runnable, following `PrivilegesScript` (role validation, `public` and reserved keywords rejected, roles must exist).
2. IF `definerRole` or `callerRole` equals `appRole`, or `definerRole` equals `callerRole` (case-folded as PostgreSQL folds unquoted names) THEN accessor SHALL throw `ArgumentException` naming the parameter.
3. WHEN script runs THEN it SHALL raise and grant nothing IF the app role is a member of the definer or caller role or either is a member of the app role (`pg_has_role`), IF the app role owns `<prefix>_redact`, or IF the definer role can log in (`rolcanlogin`).
4. Script SHALL make `<prefix>_redact` owned by the definer role and grant that role `UPDATE (before, after, description, comment)`, `SELECT` and `INSERT` on the parent table, and `USAGE` on the `id` sequence. It SHALL grant no `DELETE`, `TRUNCATE`, `TRIGGER`, `REFERENCES` and no `UPDATE` on other columns.
5. Script SHALL grant `EXECUTE` on `<prefix>_redact` to the caller role only, and no table privilege to it.
6. App role SHALL end with no `EXECUTE` on `<prefix>_redact` and its P3 privileges unchanged. `PrivilegesScript` SHALL NOT grant `EXECUTE`.
7. WHEN app role calls `<prefix>_redact` THEN database SHALL reject `42501`, trigger installed or absent.
8. WHEN app role runs UPDATE, DELETE or TRUNCATE THEN database SHALL reject (P3 behaviour kept), trigger installed or absent.
9. WHEN caller role runs UPDATE, DELETE or TRUNCATE directly THEN database SHALL reject `42501`, trigger installed or absent.

### Requirement 8: Committed scripts and accessors

**User Story:** As maintainer, I want new scripts under the same byte-equality test, so that committed DDL never drifts.

#### Acceptance Criteria

1. Mandatory `V003` and immutability `V002` SHALL be embedded resources, one file per script, and SHALL appear in the committed-scripts test of writer Req 11.
2. Redaction privileges script SHALL be committed rendered for the reference table, prefix and roles, and covered by same test.
3. Existing scripts mandatory `V001`/`V002`, immutability `V001` and `grant_app_role.sql` SHALL NOT change byte for byte (additive only).
4. Every new public member SHALL carry XML docs stating guards, exceptions, role model, script order, marker shape (Req 2 AC9) and the integrity guarantee.

### Requirement 9: Integration tests

**User Story:** As maintainer, I want every redaction rule proven on real PostgreSQL, so that the only mutation path cannot widen silently.

#### Acceptance Criteria

1. Tests SHALL run on `postgres:17.11` via existing fixture, apply DDL only through package accessors, and create test roles (app, NOLOGIN definer, caller) in test setup.
2. Each test of AC3–AC10 SHALL run with immutability scripts installed and absent, unless the AC names one.
3. Tests SHALL prove redaction changes only rows of the targeted subject: rows of another subject, a subject with same type and id prefix, and same id under another type stay byte-equal in every column, `clear_text` true included.
4. Tests SHALL prove `clear_text`: true sets `description` and `comment` to `NULL` on every row of the subject, false leaves them unchanged, path set empty with true clears text only, path set empty with false raises `22023`. Columns of NG1 stay equal in all cases.
5. Tests SHALL prove Req 1 AC5–AC15 and Req 2 AC1–AC7, AC10: marker shape and `n` assignment across rows, diff pairs exactly equal before and after redaction, collapse of a redacted object or array into one `Changed` at its path, absent vs `null` kept, nested, array and wildcard paths, whole-snapshot `""`, second identical call changes nothing and returns 0 (with `clear_text` true and `""` included), literal string `"$redacted:<n>"` in data left as is.
6. Tests SHALL prove redaction is recorded: one record row per call, field values per Req 3 AC2 including `clear_text` in `after`, in same transaction, rolled back with caller, no redacted value in it. Earlier and current record rows stay byte-equal under later calls with `clear_text` true, `""` and `/*`, and are excluded from `rows` and from marker ordinals. With trigger installed, an UPDATE of a record row is rejected `23001`, inside redaction (test-only replacement function) and outside.
7. Tests SHALL prove app role cannot UPDATE, DELETE, TRUNCATE (parent and partition) or EXECUTE `<prefix>_redact`, and caller role cannot UPDATE, DELETE or TRUNCATE directly.
8. Tests SHALL prove with trigger installed: direct UPDATE by the definer role (via `SET ROLE` from the test superuser) rejected `23001`, DELETE and TRUNCATE rejected inside and outside redaction, change of a non-admitted column inside redaction rejected, `V001`-only trigger fails redaction closed.
9. Tests SHALL prove partitions created by the helper after `V002` and privileges accept sanctioned redaction and still reject other mutations.
10. Tests SHALL prove redaction privileges script guards: role equality throws, membership either way raises, LOGIN definer raises, re-run idempotent.
11. Non-DB tests (accessor guards, versions, names, committed scripts, writer guard) MAY run without container. Build SHALL pass with `TreatWarningsAsErrors`.
12. Tests SHALL prove Req 10: app role raw INSERT of the reserved shape rejected `42501` through parent and directly into a partition, on a partition created by the helper after `V003` and on an attached partition, immutability installed and absent. Superuser not owning `<prefix>_redact` rejected. Forged GUC does not admit. Non-shape rows (nested member, `before` JSON `null`, array or string `after`) insert. `<prefix>_redact` inserts its record.
13. Tests SHALL prove Req 11: each of the four append members throws `AuditReservedRecordException` with `ParamName`, `Index` and message per AC2, escaped `"\u0024redaction"` rejected, list sends no row, passing shapes per AC4 insert, zero allocation on pass.

### Requirement 10: Reserved record insert guard (mandatory `V003`)

**User Story:** As auditor, I want only the redaction function to insert redaction records, so that the evidence of erasure cannot be forged by the app role or raw SQL.

#### Acceptance Criteria

1. Mandatory `V003` SHALL create a `BEFORE INSERT … FOR EACH ROW` trigger `<prefix>_reserve_record` on the audit table, executing trigger function `<prefix>_reserve_record()`, independent of the immutability scripts.
2. Trigger SHALL carry a `WHEN` clause testing `NEW.before IS NULL` first, then `jsonb_typeof(NEW.after) = 'object'`, then `NEW.after ? '$redaction'`, so rows not of the reserved shape never call the function.
3. WHEN a row of the reserved shape (Req 3 AC9) is inserted AND `current_user` is not the owner of `<prefix>_redact` THEN trigger SHALL reject with SQLSTATE `42501` and a message naming the reserved member and the table, never row values.
4. WHEN the row is inserted by `<prefix>_redact` (runs as its owner) THEN trigger SHALL admit it. Ownership is the same test as immutability `V002`. The GUC of `V002` SHALL NOT be consulted and SHALL NOT admit an insert.
5. Trigger SHALL fire for inserts through the parent and directly into a partition, on every partition including ones created later by `<prefix>_create_partitions` or attached later.
6. WHEN app role runs raw SQL `INSERT` of the reserved shape THEN database SHALL reject it with `42501`, immutability installed or absent.
7. Rows not of the reserved shape, including nested `"$redaction"`, `before` JSON `null`, and non-object `after`, SHALL insert unchanged.
8. New names SHALL respect Req 1 AC16.

### Requirement 11: Writer rejects the reserved record shape

**User Story:** As adopter, I want the writer to reject an entry of the reserved record shape before sending, so that the mistake surfaces as a named error, not a database error.

#### Acceptance Criteria

1. WHEN an entry has `Before` null (absent) AND `After` is a JSON object with top-level member `"$redaction"` (after JSON unescaping, so `"\u0024redaction"` matches) THEN `PostgreSqlAuditTrailWriter` SHALL throw `AuditReservedRecordException` before sending anything, from all four append members.
2. Exception SHALL be new public `sealed class AuditReservedRecordException : ArgumentException` in `Pernix.AuditTrail.PostgreSql`, following `AuditNulCharacterException`: internal constructor, `ParamName` `entry` (single) or `entries` (list), public `Index` (list index, -1 for single-entry calls), message naming the entry (`entry` or `entries[i]`) and the reserved member `"$redaction"`, never snapshot content. XML docs on type and members.
3. WHEN the guard throws for one entry of a list THEN writer SHALL send no row of that list.
4. Entries with `Before` present (JSON `null` included), a non-object `After`, or `"$redaction"` only below top level SHALL pass.
5. Guard SHALL run in the existing validate pass next to the NUL guard and SHALL allocate nothing on entries that pass.
6. Writer XML docs SHALL list `AuditReservedRecordException` on all four append members.

## Non-Functional Requirements

### Code Architecture and Modularity
- Changes confined to `Pernix.AuditTrail.PostgreSql` (scripts, `AuditTrailSchema` accessors, internal writer guard, `AuditReservedRecordException`) and its test project. No core, reader or EF change. One new public type: `AuditReservedRecordException`.
- No new package reference. AOT and trim analyzers clean.

### Performance
- Redaction is an operator path, not a hot path. One UPDATE statement over the subject's rows via the `(subject_type, subject_id, created_at, id)` index. No per-row round trip.
- Trigger `V002` adds no cost to INSERT (row trigger fires only on UPDATE/DELETE).
- Insert trigger `<prefix>_reserve_record` uses a `WHEN` clause, so ordinary inserts never call PL/pgSQL. `before IS NULL` is tested first.
- Writer guard runs only when `Before` is null and `After` starts with `{`, single forward pass, zero allocation.

### Security
- App role never redacts. Definer and caller roles never overlap the app role. Definer role is NOLOGIN. `EXECUTE` revoked from `PUBLIC`.
- `SECURITY DEFINER` function pins `search_path` and schema-qualifies every object.
- Errors name path index, column or role, never snapshot or text values (Principle 6).
- Integrity guarantee stated in XML docs: append-only for the app role, single sanctioned mutation through `<prefix>_redact`, not tamper-evident against owner or superuser.

### Reliability
- Redaction and record are atomic in caller's transaction. Failure changes nothing.
- XML docs state: rows of the subject inserted by a transaction that commits after the redaction's snapshot are not redacted. Adopter stops writing the personal data first, or re-runs.
- UPDATE takes row locks on the subject's rows only. Concurrent INSERTs of other subjects are not blocked.

### Usability
- XML docs document function signature, path syntax, `clear_text`, marker shape and its caveats (Req 2 AC9), the reserved record shape and that record `paths` and `comment` must not hold personal data (Req 3 AC10), and the once-per-subject pattern for erasing a person (NG2).

## Resolved questions

Architect rulings 2026-12-09: Q1–Q7 all O1.

1. [x] **Q1 Target path syntax.** O1: JSON Pointer list with `*` wildcard segment, `""` for whole snapshot. Applied: Req 1 AC5–AC6.
2. [x] **Q2 Replacement value and diff interaction.** O1: equality-preserving marker, `null` and absent kept, no core change. Caveat accepted: equality visible within one subject. Marker shape superseded by item 11: scalar string `"$redacted:<n>"`, not the object `{"$redacted": n}`. Applied: Req 2, NG5, Usability.
3. [x] **Q3 .NET API surface.** O1: none beyond script accessors. Applied: NG4, Req 4.
4. [x] **Q4 Record row shape.** O1: adopter `action` and `created_at` arguments, `after` = `{"redaction":{"paths","clear_text","rows"}}`. Applied: Req 3 AC2. Member renamed to `$redaction` by item 10.
5. [x] **Q5 Role model.** O1: NOLOGIN definer role plus EXECUTE-only caller role. Applied: Req 7, Security.
6. [x] **Q6 Script placement.** O1: mandatory `V003__redaction_function`. Applied: Req 1 AC1, Req 5 AC9, Req 8 AC1.
7. [x] **Q7 Subject filter.** O1: exact subject, all rows. Cross-subject erasure is once per subject via the reader. Applied: Req 1 AC4, NG2, NG3.
8. [x] **Addition: free text.** Required `clear_text` boolean sets `description` and `comment` to `NULL` on the subject's rows. `V002` admits those columns under the same inside-redact rule. Flag recorded in record row `after`. `subject_id`, `actor_id`, `on_behalf_of` not redacted, P7 docs require opaque identifiers. Applied: NG1, Req 1 AC3, AC8, AC12–AC13, Req 3 AC2, AC4, Req 5 AC2–AC3, Req 7 AC4, Req 9 AC4, AC6.
9. [x] **Amendment (design Q1, 2026-12-09). Superseded by item 10.** O1: Req 1 AC15 amended. Rows that existed before the first call stay byte-equal, a second identical call changes at most the first call's record row. Req 3 AC4 kept. Re-run rule documented in the redact SQL comment and XML docs. Applied: Req 1 AC15.
10. [x] **Correction (Pernix Architect, 2026-12-09), supersedes item 9.** Redaction record rows are never redactable, they are the evidence of erasure. Reserved shape: `before` NULL, `after` object with top-level `"$redaction"`. `<prefix>_redact` skips them, `V002` rejects any change to them. Req 1 AC15 restored to "second identical call changes nothing". Mandatory `V003` adds a `BEFORE INSERT` row trigger admitting the shape only when `current_user` owns `<prefix>_redact` (GUC does not count). Writer rejects the shape early with a named error, `AuditReservedRecordException : ArgumentException` (approval change 2026-12-09: a named error in this package is a named exception type, as `AuditNulCharacterException`). Docs: record `paths` must not contain personal data. Applied: Introduction, G2, NG8, Req 1 AC4, AC12–AC15, Req 2 AC2, Req 3 AC2, AC4, AC5, AC9, AC10, Req 5 AC10, Req 9 AC5, AC6, AC11–AC13, Req 10, Req 11, NFR.
11. [x] **Ruling (Pernix Architect, 2026-12-09), supersedes the `{"$redacted": n}` object marker of Q2.** O1: scalar string marker `"$redacted:<n>"`. Reason: the task 5 diff tests showed the unchanged `AuditDiff` descends into an object marker, so a marker-vs-marker change reported (`Changed`, `/email/$redacted`) instead of (`Changed`, `/email`), breaking Req 2 AC1/AC3. Caveat becomes: a literal string `"$redacted:<n>"` in real data reads the same. A redacted object or array becomes a string, so its inner paths collapse into one `Changed` at its path. Intended, since the inner structure is itself personal data. No core change. Applied: G5, Req 2 AC1, AC3, AC6, AC7, AC9, AC10, Req 9 AC5, Q2.

## Links

- Direction: `pernix-architecture/blocks/audit-trail.md` points 5, 6, 7
- ADRs: `pernix-architecture/adr/0001-transactional-row-writer-pattern.md`, `docs/adr/0001-repository-layout-and-release-unit.md`
- Principles: `pernix-architecture/PRINCIPLES.md` 2, 5, 6
- Writer spec: `docs/specs/2026-12-08-postgresql-writer/` (Req 9, Req 10 AC6, Req 11, design D8)
- Query spec: `docs/specs/2026-12-08-postgresql-query/`
- Core spec: `docs/specs/2026-12-08-core-package/` (diff, absent vs null, design D5)
- Background: generic audit trail blueprint §10
