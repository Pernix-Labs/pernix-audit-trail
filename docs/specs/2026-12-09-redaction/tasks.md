---
status: approved
createdAt: 2026-12-08T23:28:43Z
updatedAt: 2026-12-09T00:02:16Z
approvedAt: 2026-12-08T23:30:31Z
completedAt: 2026-12-09T00:02:16Z
---

# Tasks: Sanctioned redaction of personal data (Pernix.AuditTrail.PostgreSql, P6)

**Spec ID:** 2026-12-09-redaction
**Requirements:** [requirements.md](./requirements.md)
**Design:** [design.md](./design.md)

<!--
Common rules for every task (each block repeats the ones it needs):
- Spec refs: docs/specs/2026-12-09-redaction/requirements.md (Req N ACm), design.md (components by name, D1–D12, F1–F9).
- src/Pernix.AuditTrail.PostgreSql: net8.0, TreatWarningsAsErrors, nullable, XML docs on every public member. Namespace Pernix.AuditTrail.PostgreSql. One public type per file. Helpers internal. No new PackageReference. No LINQ, no reflection in src.
- Messages name parameter, argument, path index, column or role, never field values or snapshot content.
- Tests: tests/Pernix.AuditTrail.PostgreSql.Integration.Tests (net10.0, xunit v3, postgres:17.11 PostgreSqlFixture). Run: dotnet test --project tests/Pernix.AuditTrail.PostgreSql.Integration.Tests (Docker required). DDL only via AuditTrailSchema accessors.
- Comment-verbosity hook: commit with [comment-verbosity-ok] only when extra comment lines are XML docs on public API (plus spec-required notes). Other overflow: trim, never override.
- Secret scanning: never add .gitleaksignore entries. Rename test values that trip the scanner.
- Commit only declared Files. No edits outside them.
-->

- [ ] 1 Writer reserved-record guard and AuditReservedRecordException
  - Files: src/Pernix.AuditTrail.PostgreSql/AuditReservedRecordException.cs, src/Pernix.AuditTrail.PostgreSql/ReservedRecordGuard.cs, src/Pernix.AuditTrail.PostgreSql/PostgreSqlAuditTrailWriter.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ReservedRecordGuardTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ReservedRecordGuardAllocationTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/WriterReservedRecordTests.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: Req 11, Req 9 AC13. design.md "ReservedRecordGuard (internal, writer)", D12, Data Models "Reserved record shape".
  - Steps:
    - `public sealed class AuditReservedRecordException : ArgumentException`: copy shape of src/Pernix.AuditTrail.PostgreSql/AuditNulCharacterException.cs. Internal ctor `(int index, string paramName)`, `base(Format(index, paramName), paramName)`, public `int Index` (-1 single-entry). Message exactly per design.md sketch: `{owner} has no before and a top-level "$redaction" member in after. That shape is reserved for redaction records written by the redaction function.`, owner `entry` or `entries[i]`. XML docs per design sketch.
    - `internal static class ReservedRecordGuard.Check(AuditEntry entry, string paramName, int index)`: return unless `entry.Before is null` and `entry.After` non-null; skip leading JSON whitespace; return unless first byte `{`; `Utf8JsonReader` over `After.Utf8Json.Span`, at depth 1 each property name `ValueTextEquals("$redaction"u8)` (handles escapes), else skip value. Hit → throw. Zero allocation.
    - `PostgreSqlAuditTrailWriter`: call `ReservedRecordGuard.Check` right after each `NulGuard.Check` (two single-entry members with `nameof(entry), -1`, and in `Validate` with `nameof(entries), i`). Add `<exception cref="AuditReservedRecordException">` to all four append members. No other change.
  - Acceptance:
    - ReservedRecordGuardTests (no container): rejects absent `Before` + object `After` with top-level `"$redaction"`, escaped `"$redaction"`, leading whitespace, duplicate member. Passes `Before` JSON `null`, `Before` present, array or string `After`, nested `"$redaction"`, absent `After`. Exception type, `ParamName` `entry`/`entries`, `Index` -1 / i, message text, no snapshot content.
    - ReservedRecordGuardAllocationTests: non-parallel collection, warm-up, `GC.GetAllocatedBytesForCurrentThread` delta 0 on passing entries incl. absent `Before` with ~1 KB and ~100 KB object `After` (pattern of NulGuardAllocationTests.cs).
    - WriterReservedRecordTests (container, existing `AuditDatabase`): all four members (`AppendAsync` single/list, `AppendEnlistedAsync` single/list) throw before send; list with one bad entry inserts no row; passing shapes insert.
    - `dotnet build AuditTrail.slnx` clean, whole PostgreSql test project green.

- [ ] 2 Redaction privileges template, role tokens, RedactionPrivilegesScript accessor
  - Files: src/Pernix.AuditTrail.PostgreSql/Pernix.AuditTrail.PostgreSql.csproj, src/Pernix.AuditTrail.PostgreSql/SqlTemplates.cs, src/Pernix.AuditTrail.PostgreSql/AuditTrailSchema.cs, src/Pernix.AuditTrail.PostgreSql/Sql/RedactionPrivileges/grant_redaction_roles.sql, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RedactionPrivilegesScriptTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/SchemaScriptsTests.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: Req 7 AC1–AC6 (script text and accessor), Req 8 AC3–AC4. design.md "Redaction privileges template", "AuditTrailSchema.RedactionPrivilegesScript", "SqlTemplates (internal)", D1, D8, F1.
  - Steps:
    - csproj: add `<EmbeddedResource Include="Sql\RedactionPrivileges\*.sql" LogicalName="Pernix.AuditTrail.PostgreSql.Sql.RedactionPrivileges.%(Filename)%(Extension)" />` beside the three existing items.
    - `SqlTemplates`: `RedactionPrivileges = LoadSingle("RedactionPrivileges")`, add to `AllTemplates()`. `internal readonly record struct RoleNames(string? App = null, string? Definer = null, string? Caller = null)`. `Render(template, schema, table, prefix, RoleNames roles)`; token regex gains whole-word groups `definer` (`audit_redaction_definer`) and `caller` (`audit_redaction_caller`); null role leaves token. Existing callers pass `new(App: role)` or `default`. `LongestSuffix` must stay 19.
    - `grant_redaction_roles.sql`: one `DO` block per design steps 1–6. Resolve table schema from `'audit_trail'::regclass` and `<prefix>_redact` via `to_regprocedure` with the 13-arg signature `(text, text, text[], boolean, text, text, timestamptz, text, text, text, text, text, text)` qualified by resolved schema (`55000` "apply mandatory V003 first" if null). Guards `0LP01` naming roles: app member of definer or caller, definer or caller member of app, caller member of definer, definer `rolcanlogin`, redact owner = app. Temporary `CREATE` on schema only if definer lacks it, `ALTER FUNCTION … OWNER TO definer`, revoke it. `REVOKE ALL ON FUNCTION … FROM PUBLIC, app`, `GRANT EXECUTE … TO caller`. `GRANT USAGE ON SCHEMA` to definer, caller. `REVOKE ALL ON table FROM definer, caller`. `GRANT SELECT, INSERT, UPDATE (before, after, description, comment) ON table TO definer`. `GRANT USAGE ON SEQUENCE <prefix>_id_seq TO definer`. Use `format(%I)` for every dynamic identifier.
    - `AuditTrailSchema`: extract private `ValidateRole(string role, string paramName)` from `PrivilegesScript` (messages unchanged). Add `public static string RedactionPrivilegesScript(AuditTable table, string appRole, string definerRole, string callerRole, string? namePrefix = null)`: table default, each role null then `ValidateRole`, then equality `OrdinalIgnoreCase`: definer == app → `ArgumentException(definerRole)`, caller == app or caller == definer → `ArgumentException(callerRole)`, then prefix rules. XML docs: role model, runner precondition (must be able to SET ROLE to definer, F1), apply after mandatory V003, re-runnable, integrity guarantee, `<prefix>_redact` signature, path syntax, `clear_text`, marker `{"$redacted": n}` and caveats, reserved record shape and record `paths`/`comment` hold no personal data, second identical call changes nothing, once-per-subject erasure.
  - Acceptance:
    - RedactionPrivilegesScriptTests (no container): null roles, grammar, 64 chars, reserved keyword, `public` any case, each equality case incl. case-folded (`APP` vs `app`) with correct `ParamName`, default table, prefix rules, no unrendered `audit_app_role` / `audit_redaction_definer` / `audit_redaction_caller` / `audit_trail` / `audit_schema.` token after render.
    - SchemaScriptsTests: add `LongestSuffix` 19 assertion (via `AuditTrailSchema` max-prefix behaviour: 44 ok / 45 throws), keep existing assertions green.
    - `dotnet build AuditTrail.slnx` clean, existing tests green (CommittedScriptsTests unchanged: privileges template not yet committed).

- [ ] 3 Mandatory V003 (redact function, reserve-record trigger), immutability V002, committed scripts, core integration tests
  - Deps: 2
  - Files: src/Pernix.AuditTrail.PostgreSql/Sql/Mandatory/V003__redaction_function.sql, src/Pernix.AuditTrail.PostgreSql/Sql/Immutability/V002__admit_redaction.sql, src/Pernix.AuditTrail.PostgreSql/AuditTrailSchema.cs, docs/schema/postgresql/V003__redaction_function.sql, docs/schema/postgresql/immutability/V002__admit_redaction.sql, docs/schema/postgresql/redaction-privileges.sql, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/CommittedScriptsTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/SchemaScriptsTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/AuditDatabase.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RedactionPathTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RedactionRecordTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ReservedRecordTriggerTests.cs
  - Isolation: worktree
  - Verify: standard
  - Purpose: Req 1, Req 2 AC1–AC7, Req 3, Req 4, Req 5, Req 10, Req 8, Req 9 AC5, AC6, AC12. design.md "Call sequence", "V003__redaction_function.sql (mandatory)", "immutability/V002__admit_redaction.sql", "Data Models" (marker, match plan, record `after`, reserved shape), D1–D7, D9, D11, F2, F5–F9.
  - Steps:
    - V003: one `DO` block resolving `nsp`, `rel` from `'audit_trail'::regclass`; `EXECUTE replace(replace(<text>, '@nsp@', quote_ident(nsp)), '@rel@', quote_ident(rel))` for, in order: `CREATE FUNCTION @nsp@.audit_trail_redact(…)` (signature exactly per design, `SECURITY DEFINER`, `SET search_path = pg_catalog, pg_temp`, returns integer), `REVOKE ALL ON FUNCTION … FROM PUBLIC`, `COMMENT ON FUNCTION` (path syntax, marker, `clear_text`, reserved record shape, record rows never redacted, second identical call changes nothing, record `paths`/`comment` hold no personal data), `CREATE FUNCTION @nsp@.audit_trail_reserve_record()` and `CREATE TRIGGER audit_trail_reserve_record BEFORE INSERT … FOR EACH ROW WHEN (NEW.before IS NULL AND jsonb_typeof(NEW.after) = 'object' AND NEW.after ? '$redaction')` exactly per design. Body steps 1–9 of "Call sequence": copy `$1…$13` to `v_` locals, validate (`22023`, messages per design), parse pointers (D5), `FOR UPDATE` excluding reserved shape, recursive-CTE match plan with dominance and `dense_rank` per pattern (design "Match plan", probe-verified shape), PL/pgSQL loop with `jsonb_set(doc, path, marker, false)`, GUC `pernix_audit.audit_trail_redact` = `'1'` around one `UPDATE … FROM unnest(…)`, clear GUC, insert record row `after = {"$redaction": {"paths", "clear_text", "rows"}}`, return rows. No `--` inside literals.
    - Immutability V002: one `DO` block per design (resolve trigger function via `pg_trigger.tgfoid` of `audit_trail_no_update_delete`, else `55000`; resolve redact via `to_regprocedure`, else `55000`; `CREATE OR REPLACE FUNCTION` same name, `SET search_path = pg_catalog, pg_temp`, body per design incl. record-shape rejection on `OLD` and `NEW`, verbatim V001 message and `23001`). No trigger drop/disable.
    - `AuditTrailSchema` XML docs only: `Version`/`ImmutabilityVersion` values follow automatically (3, 2). `Scripts` remarks gain marker paragraph (Req 2 AC9), reserved record shape, insert guard. `ImmutabilityScripts` remarks gain V002 admission rule and order (after mandatory V003).
    - `AuditDatabase.CreateAsync`: add `(string App, string Definer, string Caller)? redaction` applying `RedactionPrivilegesScript` after `PrivilegesScript`; helper to create unique roles (definer NOLOGIN, fixture superuser granted membership in definer so ALTER OWNER works) and drop them on `Dispose`.
    - CommittedScriptsTests: `PackageScripts` adds `redaction-privileges.sql` (roles `audit_app`, `audit_redact_definer`, `audit_redact_caller`); expected list 7 files; synthetic `V003__new_script.sql` / `V003__stale.sql` → `V004`. Render the three new committed files from the package.
    - SchemaScriptsTests: `Version` 3, `ImmutabilityVersion` 2, versions `[1, 2, 3]`, `@nsp@` / `@rel@` survive render.
  - Acceptance:
    - RedactionPathTests: theories over immutability installed/absent and `qualified` true/false. Req 1 AC5–AC15, Req 2 AC1–AC7: nested, array index, `*` over arrays and objects, `""`, `~0`/`~1`, leading-zero index no match, malformed paths (`22023`, `paths[i]` in message, nothing changed), absent kept, `null` kept, marker ordinals across rows and partitions, `1` vs `1.0` same `n`, literal marker in data, second identical call changes nothing and returns 0 (with `clear_text` true, `""`, `/*`).
    - RedactionRecordTests: Req 3, Req 4, Req 9 AC6: record fields incl. `$redaction`, `rows` excludes record rows, earlier and current record rows byte-equal after later calls with `clear_text` true / `""` / `/*`, record rows absent from ordinals, rollback with caller, two subjects in one transaction commit/rollback together, missing partition for record `created_at` raises and changes nothing, required argument null/empty `22023`.
    - ReservedRecordTriggerTests: Req 10, Req 9 AC12: theories over immutability and `qualified`. App role raw INSERT of the shape via parent and into a partition `42501`, on a helper-created later partition and an attached partition; superuser rejected; forged GUC does not admit; non-shape rows insert; `<prefix>_redact` inserts its record as definer and as table owner before privileges.
    - CommittedScriptsTests, SchemaScriptsTests green. Full PostgreSql test project and `dotnet build AuditTrail.slnx` clean.

- [ ] 4 Security integration tests: trigger, privileges, partitions
  - Deps: 3
  - Files: tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RedactionTriggerTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RedactionPrivilegesTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RedactionPartitionTests.cs, src/Pernix.AuditTrail.PostgreSql/Sql/Mandatory/V003__redaction_function.sql, src/Pernix.AuditTrail.PostgreSql/Sql/Immutability/V002__admit_redaction.sql, src/Pernix.AuditTrail.PostgreSql/Sql/RedactionPrivileges/grant_redaction_roles.sql, docs/schema/postgresql/V003__redaction_function.sql, docs/schema/postgresql/immutability/V002__admit_redaction.sql, docs/schema/postgresql/redaction-privileges.sql
  - Isolation: worktree
  - Verify: standard
  - Purpose: Req 5, Req 6, Req 7 AC3–AC9, Req 9 AC7–AC10. design.md D3, D8, F1–F6, "Error Handling". SQL and committed files listed only to fix defects these tests expose (re-render committed copies on any SQL change); no design change.
  - Steps: use `AuditDatabase` with `redaction` roles (task 3). Theories over immutability installed/absent where the AC does not name one.
  - Acceptance:
    - RedactionTriggerTests (trigger installed): definer direct UPDATE via `SET ROLE` → `23001`; DELETE and TRUNCATE rejected inside and outside redaction; test-only replacement of `<prefix>_redact` (same signature, owned by definer) changing a non-admitted column → `23001`, and updating a record row → `23001`; immutability `V001` only (no V002) → redaction `23001`, nothing changed; `V002` applied before mandatory `V003` and before immutability `V001` → `55000`.
    - RedactionPrivilegesTests: app role `EXECUTE` → `42501`; app UPDATE/DELETE/TRUNCATE on parent and partition rejected; caller direct UPDATE/DELETE/TRUNCATE → `42501`; caller can redact; membership app↔definer, app↔caller, caller→definer each raise `0LP01` and grant nothing; LOGIN definer raises; app-owned redact raises; re-run idempotent (catalog privileges equal before/after second run); redact owner is definer.
    - RedactionPartitionTests: subject rows across months all redacted in one call; partition created by helper after V002 and privileges accepts redaction and still rejects direct UPDATE/DELETE/TRUNCATE; direct partition UPDATE by definer → `42501`.
    - Full PostgreSql test project green.

- [ ] 5 Diff, scope, clear-text and concurrency integration tests; full verification
  - Deps: 1, 4
  - Files: tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RedactionDiffTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RedactionScopeTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RedactionClearTextTests.cs, tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/RedactionConcurrencyTests.cs, src/Pernix.AuditTrail.PostgreSql/Sql/Mandatory/V003__redaction_function.sql, docs/schema/postgresql/V003__redaction_function.sql
  - Isolation: worktree
  - Verify: standard
  - Purpose: Req 2 AC3, Req 9 AC3–AC4, NFR Reliability. design.md D4, D6, D7, R1. SQL and committed file listed only to fix defects these tests expose (re-render committed copy); no design change.
  - Steps: seed through `PostgreSqlAuditTrailWriter` with `FixedTimeProvider` across months. Theories over immutability installed/absent.
  - Acceptance:
    - RedactionDiffTests: for each seeded row, set of (`Kind`, `Path`) from `AuditDiff.CompareUtf8` equal before and after redaction (paths below a replaced value collapse to it), incl. `AuditDiffOptions` keyed-array registration with `*` paths and element reorder.
    - RedactionScopeTests: other subject, same type with id prefix, same id under another type byte-equal in every column; NG1 columns of target rows unchanged; `clear_text` true included.
    - RedactionClearTextTests: true nulls `description`/`comment` on every non-record row of the subject; false leaves them; empty paths + true clears text only; empty paths + false `22023`.
    - RedactionConcurrencyTests: two connections redact same subject with different paths under READ COMMITTED, both redactions survive; REPEATABLE READ second call `40001`.
    - `dotnet build AuditTrail.slnx` clean; `dotnet test` green for all three test projects.
