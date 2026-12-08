---
status: approved
createdAt: 2026-12-08T23:19:38Z
updatedAt: 2026-12-08T23:58:16Z
approvedAt: 2026-12-08T23:58:16Z
---

# Design: Sanctioned redaction of personal data (Pernix.AuditTrail.PostgreSql, P6)

**Spec ID:** 2026-12-09-redaction
**Requirements:** [requirements.md](./requirements.md)

## Overview

Three new SQL templates, one accessor and one internal writer guard with its named exception in `Pernix.AuditTrail.PostgreSql`. No core, reader or EF change. One new public type: `AuditReservedRecordException`.

- Mandatory `V003__redaction_function`: `<schema>.<prefix>_redact(…)`, `SECURITY DEFINER`, `EXECUTE` revoked from `PUBLIC`. Plus `BEFORE INSERT` row trigger `<prefix>_reserve_record` guarding the reserved record shape.
- Immutability `V002__admit_redaction`: `CREATE OR REPLACE` of `<prefix>_reject_change()` admitting the sanctioned UPDATE.
- Redaction privileges template (unversioned) behind new `AuditTrailSchema.RedactionPrivilegesScript(table, appRole, definerRole, callerRole, namePrefix)`.
- Internal `ReservedRecordGuard` in the writer's validate pass: reserved record shape → `AuditReservedRecordException` before send.
- `AuditTrailSchema.Version` 2 → 3, `ImmutabilityVersion` 1 → 2.

Rendered copies committed under `docs/schema/postgresql/`.

## Probe findings (PostgreSQL 13.23 and 17.11, throwaway container, 2026-12-09)

Run before design to pin server behaviour. Not repo code. Same result on both versions unless noted.
- **F1.** `ALTER FUNCTION … OWNER TO definer` by a non-superuser table owner needs (a) ability to `SET ROLE definer` (PG 13: "must be member of role", PG 17: "must be able to SET ROLE") and (b) `CREATE` on the function's schema for the definer. Granting `CREATE`, altering, then revoking `CREATE` works. Ownership persists.
- **F2.** Inside a `SECURITY DEFINER` function, the row trigger sees `current_user` = function owner, `session_user` = caller. Transaction-local `set_config(…, true)` made by the function is visible to the trigger.
- **F3.** Column grant `UPDATE (before, description)` on the partitioned parent lets the definer UPDATE rows in every partition through the parent, including a partition created after the grant. Direct `UPDATE` on a partition: `42501`. `SELECT … FOR UPDATE` on parent works with only column UPDATE.
- **F4.** App role: `EXECUTE` on revoked function `42501`, UPDATE `42501`. Caller role with only `EXECUTE`: direct UPDATE `42501`.
- **F5.** Superuser `SET ROLE definer` then direct UPDATE: rejected by a trigger requiring GUC = `'1'` (GUC unset outside the function). Same session forging the GUC with `set_config` passes. Only a superuser or a member of the definer role can do that (D3, NG11).
- **F6.** `set_config(…, true)` reverts on `ROLLBACK TO SAVEPOINT`.
- **F7.** `CREATE OR REPLACE FUNCTION` of the trigger function adding `SET search_path` keeps the existing triggers bound to it.
- **F8.** Recursive-CTE JSON Pointer walk with `*` (members and elements), dominance filter and `dense_rank` per pattern runs on PG 13. `jsonb` equality treats `1.0` and `1` as equal, matching core Req 4 AC12 (numerically equal numbers equal), so markers never hide a change the diff would report. `jsonb_set(doc, '{a,1}', m, false)` addresses array index or member `"1"` by container type.
- **F9.** `BEFORE INSERT … FOR EACH ROW WHEN (NEW.before IS NULL AND jsonb_typeof(NEW.after) = 'object' AND NEW.after ? '$redaction')` on the partitioned parent is cloned, with its `WHEN`, to existing partitions, partitions created later and partitions attached later. Fires for inserts through the parent and directly into a partition. Rejects app role and superuser (not owner). Admits insert from a `SECURITY DEFINER` function whose owner the trigger tests. Escaped key `"\u0024redaction"` is normalised by `jsonb` and caught. Non-shape rows (nested member, `before` JSON `null`, array or string `after`) insert. `'"$redaction"'::jsonb ? '$redaction'` is true, so the `jsonb_typeof` test is required.

## Code Reuse Analysis

### Existing Components to Leverage
- **`SqlTemplates`**: embedded-resource load, `Vnnn__name.sql` regex, comment strip, one-pass token render, `ComputeLongestSuffix`. New templates join `Mandatory` and `Immutability` arrays unchanged. `AllTemplates()` adds the redaction privileges template.
- **`AuditTrailSchema.PrivilegesScript`**: role validation (grammar, 63 chars, reserved keyword, `public`) extracted to a private `ValidateRole(string role, string paramName)` reused by both accessors. Messages unchanged.
- **`grant_app_role.sql` pattern**: schema resolved from `'audit_trail'::regclass` in a `DO` block, `REVOKE ALL` then grant, re-runnable.
- **`V001__reject_changes.sql`**: function name, signature, rejection message `audit rows are append-only: % on % rejected` and SQLSTATE `23001` kept verbatim in `V002`.
- **Tests**: `PostgreSqlFixture`, `AuditDatabase.CreateAsync` (gains `redaction` option), `PrivilegesTests` role-creation helper, `CommittedScriptsTests`, `SchemaScriptsTests`, `FixedTimeProvider`, writer for seeding, `AuditDiff.CompareUtf8` for diff assertions.

### Rejected reuse / alternatives
- **`PG_CONTEXT` call-stack check in the trigger**: parses error-context text, format not a contract. Same threat model as D3 (superuser can bypass either). Rejected for fewer moving parts.
- **`SET search_path` including the audit schema**: `public` is writable by every role on PG 13/14, so a role could shadow a function by a better-matching overload. Rejected for `pg_catalog, pg_temp` plus resolved, quoted schema (D2).
- **Single set-based UPDATE folding `jsonb_set` over matches**: needs a custom aggregate or a recursive CTE over every match. Rejected for a PL/pgSQL loop that builds new values in memory, then one UPDATE (D6).

### Integration Points
- **Writer**: one internal guard next to `NulGuard` (Req 11). Rows it writes are redactable. It can never write the reserved record shape. The record row is inserted by the function with the same columns.
- **EF package**: unchanged. Queued entries reach the writer at commit, so the guard error surfaces there like the NUL error.
- **Reader**: unchanged. Returns marker bytes like any `jsonb`.
- **Core diff**: unchanged. Markers are ordinary JSON strings, compared as leaves (Req 2 AC1, AC8).
- **Partition helper**: unchanged. Row trigger is cloned to new partitions (writer F3). Privileges sit on the parent (F3).
- **Adopter migration tool**: applies mandatory `V003`, then immutability `V002` (if immutability installed), then the redaction privileges script.

## Architecture

```mermaid
graph TD
    subgraph Roles
        APP[app role: INSERT, SELECT]
        CALL[caller role: EXECUTE only]
        DEF[definer role: NOLOGIN, owns redact, UPDATE before/after/description/comment, SELECT, INSERT, seq USAGE]
    end
    subgraph Database objects, prefix p
        RED["p_redact(...) SECURITY DEFINER, search_path pg_catalog, pg_temp"]
        TBL[(audit table, partitions)]
        TRG["p_reject_change() V002 (opt-in)"]
        RES["p_reserve_record BEFORE INSERT, WHEN reserved shape (V003)"]
    end
    APP -->|INSERT via writer| TBL
    APP -.->|EXECUTE 42501| RED
    CALL -->|SELECT p_redact| RED
    CALL -.->|UPDATE 42501| TBL
    RED -->|runs as| DEF
    RED -->|1 FOR UPDATE, 2 set GUC, 3 UPDATE, 4 clear GUC, 5 INSERT record| TBL
    TBL -->|row UPDATE/DELETE| TRG
    TRG -->|admit: UPDATE, GUC = 1, current_user = owner of p_redact, only 4 columns differ, not a record row| TBL
    TBL -->|row INSERT of reserved shape| RES
    RES -->|admit: current_user = owner of p_redact| TBL
```

Call sequence of `<prefix>_redact` (one statement for the caller, one transaction):
1. Copy positional arguments to locals (no name clash with columns). Validate all arguments and parse every path (D5). Any failure raises `22023` before any read or write.
2. `PERFORM 1 FROM <table> WHERE subject_type = … AND subject_id = … AND NOT <record shape> ORDER BY created_at, id FOR UPDATE` (D7). `<record shape>` = `before IS NULL AND jsonb_typeof(after) = 'object' AND after ? '$redaction'` (D9). Steps 3, 4 and 6 apply the same predicate.
3. One `SELECT` computes the match plan: matched concrete paths per (row, side), dominance filter, marker ordinal per pattern (D4).
4. PL/pgSQL loop over the subject's rows in `(created_at, id)` order applies the row's matches with `jsonb_set(doc, path, to_jsonb('$redacted:' || n), false)` (empty path: the marker string replaces doc), collects changed rows into arrays (D6).
5. `set_config('pernix_audit.<prefix>_redact', '1', true)`.
6. One `UPDATE <table> t SET before, after, description, comment FROM unnest(…)` restricted to subject and changed rows. `GET DIAGNOSTICS rows = ROW_COUNT`.
7. `set_config('pernix_audit.<prefix>_redact', '', true)`.
8. `INSERT` the record row (Req 3 AC2). Insert trigger admits it: `current_user` is the owner (D11).
9. `RETURN rows`.

## Components and Interfaces

### `V003__redaction_function.sql` (mandatory)

- **Purpose:** create `<prefix>_redact`, revoke `PUBLIC` execute (Req 1 AC1–AC2), create the reserved-record insert guard (Req 10).
- **Shape:** one `DO` block. Resolves `nsp` and `rel` from `'audit_trail'::regclass` (table token, same as existing scripts), then `EXECUTE replace(replace(<function text>, '@nsp@', quote_ident(nsp)), '@rel@', quote_ident(rel))` and `EXECUTE` the `REVOKE`, the `COMMENT ON FUNCTION`, the guard function and the guard trigger, in that order (the guard function references `<prefix>_redact`). Placeholders `@nsp@` / `@rel@` never match `SqlTemplates` tokens and avoid `format` `%` escaping in `RAISE`. Reason: D2.
- **Signature (public SQL contract):**

```sql
@nsp@.<prefix>_redact(
    subject_type   text,
    subject_id     text,
    paths          text[],
    clear_text     boolean,
    action         text,
    actor_id       text,
    created_at     timestamptz,
    actor_type     text DEFAULT NULL,
    on_behalf_of   text DEFAULT NULL,
    scope          text DEFAULT NULL,
    correlation_id text DEFAULT NULL,
    source         text DEFAULT NULL,
    comment        text DEFAULT NULL)
RETURNS integer
LANGUAGE plpgsql VOLATILE SECURITY DEFINER
SET search_path = pg_catalog, pg_temp
```

  `COMMENT ON FUNCTION` (rendered in `V003`) states path syntax, marker shape, `clear_text`, the reserved record shape, that record rows are never redacted, that a second identical call changes nothing and returns 0 (Req 1 AC15), and that record `paths` and `comment` must not hold personal data (Req 3 AC10). `RedactionPrivilegesScript` and `Scripts` XML docs state the same.
  Parameter names equal column names so adopters can call with named notation (`subject_id => …`). Body reads `$1…$13` into `v_` locals, so no `#variable_conflict` reliance. `clear_text`, `action`, `actor_id`, `created_at` have no default (Req 1 AC3, Req 3 AC2).
- **Validation (`22023`, message `<prefix>_redact: <argument> …`, never a value):** `subject_type`, `subject_id`, `action`, `actor_id` null or empty. `clear_text`, `created_at` null. `paths` null treated as empty. Element null or malformed: `paths[i] is not a JSON Pointer` (1-based, as SQL arrays). Empty set with `clear_text` false: `nothing to redact`.
- **Record row (Req 3 AC2):** `after = jsonb_build_object('$redaction', jsonb_build_object('paths', to_jsonb(coalesce(paths, '{}')), 'clear_text', clear_text, 'rows', rows))`. `before`, `description` NULL, `state_schema` 1. `id` from the sequence default.
- **Insert guard (Req 10):**

```sql
CREATE FUNCTION @nsp@.<prefix>_reserve_record() RETURNS trigger
    LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
AS $body$
BEGIN
    IF (SELECT p.proowner FROM pg_proc p WHERE p.oid = '<qualified redact signature>'::regprocedure)
       = (SELECT r.oid FROM pg_roles r WHERE r.rolname = current_user) THEN
        RETURN NEW;
    END IF;
    RAISE EXCEPTION 'audit redaction records ("$redaction" in after with no before) are written only by <prefix>_redact: insert on % rejected', TG_TABLE_NAME
        USING ERRCODE = 'insufficient_privilege';
END
$body$;

CREATE TRIGGER <prefix>_reserve_record BEFORE INSERT ON @nsp@.@rel@ FOR EACH ROW
    WHEN (NEW.before IS NULL AND jsonb_typeof(NEW.after) = 'object' AND NEW.after ? '$redaction')
    EXECUTE FUNCTION @nsp@.<prefix>_reserve_record();
```

  Row trigger on the parent, cloned to every partition, later ones included (F9). `WHEN` keeps ordinary inserts out of PL/pgSQL. No GUC test (Req 10 AC4). Independent of immutability scripts. Interaction with `V002`: none on INSERT (V002 triggers fire on UPDATE, DELETE, TRUNCATE only). Both use the same ownership test. A row admitted here is then protected from UPDATE by `V002` (record clause) and by privileges. `EXECUTE` on trigger functions is not needed by inserting roles.
- **Reuses:** table token, name token, comment rule of `SqlTemplates`.

### `immutability/V002__admit_redaction.sql`

- **Purpose:** replace `<prefix>_reject_change()` in place (Req 5).
- **Shape:** one `DO` block.
  1. Resolve the trigger function from `pg_trigger.tgfoid` of `<prefix>_no_update_delete` on `'audit_trail'::regclass`. Missing: raise `55000` "apply immutability V001 first".
  2. Resolve `nsp` of the table and `to_regprocedure('<nsp>.<prefix>_redact(<13 arg types>)')`. Null: raise `55000` "apply mandatory V003 first" (Req 5 AC9).
  3. `EXECUTE` `CREATE OR REPLACE FUNCTION <fn schema>.<prefix>_reject_change() RETURNS trigger LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp` with the qualified redact signature embedded as a literal (`quote_literal`), built from `quote_ident` parts, not `regprocedure::text` (which drops the schema when visible in the migration session's path).
- **Body:**

```sql
IF TG_OP = 'UPDATE'
   AND NOT (OLD.before IS NULL AND jsonb_typeof(OLD.after) = 'object' AND OLD.after ? '$redaction')
   AND NOT (NEW.before IS NULL AND jsonb_typeof(NEW.after) = 'object' AND NEW.after ? '$redaction')
   AND current_setting('pernix_audit.<prefix>_redact', true) = '1'
   AND (SELECT p.proowner FROM pg_proc p WHERE p.oid = '<qualified redact signature>'::regprocedure)
       = (SELECT r.oid FROM pg_roles r WHERE r.rolname = current_user)
   AND to_jsonb(OLD) - ARRAY['before','after','description','comment']
       = to_jsonb(NEW) - ARRAY['before','after','description','comment']
THEN
    RETURN NEW;
END IF;
RAISE EXCEPTION 'audit rows are append-only: % on % rejected', TG_OP, TG_TABLE_NAME
    USING ERRCODE = 'restrict_violation';
```

  DELETE and TRUNCATE never pass (Req 5 AC5). UPDATE of a record row, or one producing the record shape, never passes (Req 5 AC10). Column comparison via `to_jsonb` row image also covers columns added later. No `DISABLE TRIGGER`, drop or `session_replication_role` (Req 5 AC1).

### Redaction privileges template (`Sql/RedactionPrivileges/grant_redaction_roles.sql`)

- **Purpose:** Req 7. Whole script is one `DO` block, so it is atomic even when the migration tool runs without a transaction (Req 7 AC3 "grant nothing").
- **Steps:**
  1. Resolve table schema and `<prefix>_redact` (missing: `55000` "apply mandatory V003 first").
  2. Guards, raise `0LP01` (`invalid_grant_operation`) naming the roles: `pg_has_role(app, definer|caller, 'MEMBER')`, `pg_has_role(definer|caller, app, 'MEMBER')`, `pg_has_role(caller, definer, 'MEMBER')` (D8), definer `rolcanlogin`, redact owner = app role.
  3. If definer lacks `CREATE` on the schema: grant it, `ALTER FUNCTION … OWNER TO definer`, revoke it (F1). Else only alter.
  4. `REVOKE ALL ON FUNCTION redact FROM PUBLIC, app`. `GRANT EXECUTE … TO caller`.
  5. `GRANT USAGE ON SCHEMA` to definer and caller.
  6. `REVOKE ALL ON table FROM definer, caller`. `GRANT SELECT, INSERT, UPDATE (before, after, description, comment) ON table TO definer`. `GRANT USAGE ON SEQUENCE <prefix>_id_seq TO definer`.
- **Runner precondition (XML docs):** the role applying the script must be able to `SET ROLE` to the definer (superuser, or member) and own the function (F1). Typical: table owner granted membership in the NOLOGIN definer.
- **Tokens:** new role tokens `audit_redaction_definer`, `audit_redaction_caller` beside existing `audit_app_role`.

### `AuditTrailSchema.RedactionPrivilegesScript`

```csharp
public static string RedactionPrivilegesScript(
    AuditTable table, string appRole, string definerRole, string callerRole, string? namePrefix = null)
```

- Guards in order: `table` default, each role `ArgumentNullException` then `ValidateRole`, then equality (`OrdinalIgnoreCase`, grammar is ASCII so it equals PostgreSQL folding): `definerRole == appRole` → `ArgumentException(definerRole)`, `callerRole == appRole` or `callerRole == definerRole` → `ArgumentException(callerRole)` (Req 7 AC2). Then prefix rules.
- XML docs: role model, runner precondition, script order, integrity guarantee, `<prefix>_redact` signature, path syntax, `clear_text`, marker shape and caveats incl. the object or array collapse (Req 2 AC10), re-run rule (Req 1 AC15), once-per-subject erasure (Req 2 AC9, Req 8 AC4, NFR Usability). `Scripts` remarks gain the marker paragraph. `ImmutabilityScripts` remarks gain the V002 admission rule.

### `ReservedRecordGuard` (internal, writer)

- **Purpose:** Req 11. `internal static class ReservedRecordGuard { static void Check(AuditEntry entry, string paramName, int index) }`, called in `PostgreSqlAuditTrailWriter` right after `NulGuard.Check` (single members) and inside `Validate` (lists), so a hit sends nothing.
- **Logic:** return unless `entry.Before is null` and `entry.After` is non-null. Skip leading JSON whitespace. Return unless first byte is `{`. `Utf8JsonReader` over `After.Utf8Json.Span` (already validated by core): at depth 1 read each property name, `ValueTextEquals("$redaction"u8)` (handles escapes), skip its value. Hit → throw.
- **Error:** `throw new AuditReservedRecordException(index, paramName)`.

```csharp
/// <summary>
/// Thrown before any row is sent when an audit entry has no <c>Before</c> and an <c>After</c> object with a top-level
/// <c>"$redaction"</c> member. That shape is reserved for redaction records written by the redaction function.
/// </summary>
/// <remarks>
/// The message names the entry and the reserved member. It never contains field values or snapshot content.
/// <see cref="ArgumentException.ParamName"/> is <c>entry</c> for single-entry calls and <c>entries</c> for list calls.
/// </remarks>
public sealed class AuditReservedRecordException : ArgumentException
{
    internal AuditReservedRecordException(int index, string paramName)
        : base(Format(index, paramName), paramName) => Index = index;

    /// <summary>Gets the index of the entry in the list, or -1 for single-entry calls.</summary>
    public int Index { get; }

    private static string Format(int index, string paramName)
    {
        var owner = index < 0 ? paramName : $"{paramName}[{index}]";
        return $"{owner} has no before and a top-level \"$redaction\" member in after. That shape is reserved for redaction records written by the redaction function.";
    }
}
```

  Mirrors `AuditNulCharacterException`: sealed, `ArgumentException` base, internal constructor, `Index` -1 for single calls, owner text `entry` / `entries[i]`. No column or offset property: the shape is whole-entry. One file `AuditReservedRecordException.cs`.
- **Cost:** zero allocation (`Utf8JsonReader` is a ref struct, literal is `u8`). Entries with `Before` present never parse.
- **XML docs:** writer append members gain `<exception cref="AuditReservedRecordException">`. Interface `IAuditTrailWriter` docs unchanged (core untouched).

### `SqlTemplates` (internal)

- `RedactionPrivileges = LoadSingle("RedactionPrivileges")`, added to `AllTemplates()`.
- `Render(template, schema, table, prefix, RoleNames roles)`: `RoleNames` internal readonly record struct `(App, Definer, Caller)`, nulls leave the token. Existing call sites pass `new(App: role)`. Token regex gains groups `definer`, `caller`.
- `LongestSuffix` stays 19: new suffixes `_redact` (7), `_reserve_record` (15), `_reject_change`, `_no_update_delete` already counted (Req 1 AC16, Req 10 AC8). GUC literal `pernix_audit.<prefix>_redact` is rendered by the name token and counts 7.

## Data Models

### Marker (Req 2)

```
"$redacted:<n>"     JSON string, n: integer >= 1, decimal, no sign, no leading zeros
```

- Built as `to_jsonb('$redacted:' || n)`. A scalar, so `AuditDiff` compares it as a leaf: marker vs marker with different `n` reports (`Changed`, `<path>`), never a path below it (Req 2 AC3).
- A replaced object or array becomes a string. Changes inside it collapse into one pair at its path: `Changed` for different `n`, `Added`/`Removed` unchanged when one side is absent, none for equal `n` (Req 2 AC10). Intended: the inner structure is itself personal data. `""` makes the whole snapshot a JSON string.

- `n` assigned per pattern index (path as given). Domain: kept matches of that pattern across the subject's non-record rows. Order: first occurrence by `(created_at, id, side)`, `before` = 0, `after` = 1. Equal values (`jsonb =`) share `n`. `dense_rank()` over first occurrence.
- Re-run with same paths: markers are the matched values, first occurrence order unchanged, so each marker maps to itself. Record rows are skipped. Second identical call changes nothing and returns 0 (Req 1 AC15).
- Literal string `"$redacted:<n>"` in data is matched and ranked like any value. Indistinguishable from a marker (Req 2 AC7).

### Match plan (D4)

Per pattern (segments `text[]`, `*` wildcard), walk each non-NULL snapshot with a recursive CTE over `jsonb_each` (objects, segment `*` or equal key) and `jsonb_array_elements WITH ORDINALITY` (arrays, segment `*` or equal canonical index text `(o-1)::text`). Hit = full depth reached and `jsonb_typeof <> 'null'`. Kept = hits with no other hit (any pattern) on a proper prefix path of the same (row, side), one per concrete path choosing lowest pattern index. Leading-zero index (`"01"`) and `-` never match an array element.

### Record row `after`

```json
{"$redaction": {"paths": ["/email", "/contacts/*/phone"], "clear_text": true, "rows": 3}}
```

Reserved record shape (Req 3 AC9): `before IS NULL AND jsonb_typeof(after) = 'object' AND after ? '$redaction'`. One predicate, used verbatim by `<prefix>_redact` (skip), the insert guard `WHEN` and `V002` (reject). Writer mirrors it on `AuditEntry` (absent `Before`, object `After`, top-level member after unescape).

## Decisions

- **D1 (Req 1 AC1).** All three templates schema-resolve at apply time from the table token, never from `audit_schema.`, because `AuditTable` may be unqualified (`PrivilegesTests` runs both).
- **D2 (NFR Security).** `<prefix>_redact` pins `search_path = pg_catalog, pg_temp` and references table, sequence default and itself via `quote_ident` names resolved at apply time. `V002` trigger function pins the same path.
- **D3 (Req 5 AC6).** Admission = `UPDATE` AND transaction-local GUC `pernix_audit.<prefix>_redact = '1'` AND `current_user` = owner of `<prefix>_redact` AND only the four columns differ. Direct UPDATE by the definer cannot pass without forging the GUC, and only a superuser or a member of the NOLOGIN definer can act as the definer (F5). The privileges script refuses app and caller membership (D8). Superuser bypass is NG11. GUC is set only around the UPDATE statement and reverts on error or savepoint rollback (F6).
- **D4 (Req 1 AC5, AC9–AC11, Req 2 AC2).** Ordinal per pattern, not per concrete path, so reordered array elements under `*` keep equal markers. Dominance filter implements "nested target has no further effect" and makes jsonb_set order irrelevant.
- **D5 (Req 1 AC5–AC6).** Pointer parse in PL/pgSQL: `""` → `{}`. Otherwise must start with `/`, split on `/`, each segment: `~` only as `~0`/`~1`, unescape `~1` → `/` then `~0` → `~`. Segment `*` is the wildcard (member `*` untargetable, core D5).
- **D6 (NFR Performance).** One `UPDATE … FROM unnest(ids, created_ats, befores, afters)` for changed rows, not one UPDATE per row. Subject history held in function memory once. Text clear applies in the same UPDATE (`CASE WHEN clear_text THEN NULL ELSE t.description END`). Row counted when any of the four columns changes (Req 1 AC13).
- **D7 (Reliability).** `FOR UPDATE` on the subject's rows before computing the plan. In READ COMMITTED a concurrent redaction of the same subject waits, then step 3 runs with a new snapshot and sees its result, so a later call never restores values an earlier call redacted. In REPEATABLE READ or SERIALIZABLE the second call fails `40001` (caller retries). Rows inserted for the subject after step 2 and visible at step 3 are redacted too.
- **D8 (Req 7 AC3, AC9).** Script also refuses caller membership in definer: membership would give the caller the definer's column UPDATE directly, breaking Req 7 AC9.
- **D9 (Req 3 AC4, AC9, correction 2026-12-09).** Record rows are evidence of erasure. `<prefix>_redact` excludes the reserved shape from lock, plan, ordinals, UPDATE and `rows`. `V002` rejects any UPDATE touching the shape. Supersedes the earlier D9 (record rows redactable).
- **D11 (Req 10).** Insert guard in mandatory `V003`, not in immutability scripts, so forged records are blocked even without the trigger. Admission = ownership of `<prefix>_redact` only, same test as `V002`, no GUC. `WHEN` clause, `before IS NULL` first, keeps the writer hot path free of PL/pgSQL calls. SQLSTATE `42501`.
- **D12 (Req 11, approval change 2026-12-09).** Writer error is public `AuditReservedRecordException : ArgumentException`, the package's named-error pattern (`AuditNulCharacterException`, `AuditInvalidCursorException`, `AuditPartitionMissingException`). Caller input fault, so `ArgumentException` base. Same validate pass as `NulGuard`, so list semantics (nothing sent) are shared.
- **D10 (Req 8).** `CommittedScriptsTests` expects 7 files: add `V003__redaction_function.sql`, `immutability/V002__admit_redaction.sql`, `redaction-privileges.sql` (roles `audit_app`, `audit_redact_definer`, `audit_redact_caller`). Its synthetic `V003__new_script.sql` / `V003__stale.sql` names move to `V004`.

## Error Handling

### Error Scenarios
1. **Bad argument or path:** `22023`, message names argument or `paths[i]`. Raised before any read. Nothing changed.
2. **Caller without `EXECUTE` (app role):** `42501` from PostgreSQL.
2b. **Raw INSERT of the reserved shape by a non-owner:** `42501` from `<prefix>_reserve_record`, message names `"$redaction"` and the partition. Via the writer: `AuditReservedRecordException` before send (D12).
2c. **UPDATE touching a record row with `V002`:** `23001`.
3. **Only immutability `V001` installed:** UPDATE rejected `23001`. Statement aborts, nothing changed (Req 5 AC7).
4. **No partition for record `created_at`:** INSERT `23514`, function aborts, UPDATE rolled back with it (Req 3 AC7, Req 6 AC4). Not translated: no .NET entry point (NG4).
5. **Concurrent redaction, REPEATABLE READ or higher:** `40001` at step 2.
6. **Scripts out of order:** `V002` or privileges script before `V003`, or `V002` before immutability `V001`: `55000` at apply time, naming the missing script.
7. **Privileges guard:** `0LP01` naming roles. Script grants nothing (single `DO`).
8. **Runner cannot act as definer:** PostgreSQL error from `ALTER FUNCTION … OWNER` (F1). Single `DO`, nothing granted.
9. **Accessor misuse:** `ArgumentNullException` / `ArgumentException` naming the parameter.

## Testing Strategy

Fixture: existing `PostgreSqlFixture` (`postgres:17.11`). DDL only through accessors (Req 9 AC1). `AuditDatabase.CreateAsync` gains `redaction: (string app, string definer, string caller)?`, applying `RedactionPrivilegesScript` after `PrivilegesScript`. Roles are cluster-wide: unique names per test, created NOLOGIN (definer) or LOGIN-less with `SET ROLE` from the fixture superuser, dropped in `Dispose`. Seeding through `PostgreSqlAuditTrailWriter` with `FixedTimeProvider` (months in different partitions). Theories over `immutability: true/false` (Req 9 AC2) and `qualified: true/false` (D1).

### Unit (no container, same project)
- `ReservedRecordGuardTests`: shape matrix (absent `Before` + object `After` with top-level `$redaction` rejects, escaped `\u0024redaction` rejects, nested member, `Before` JSON `null`, array or string `After`, whitespace before `{`, duplicate member), exception type `AuditReservedRecordException`, `ParamName` and `Index` (-1 single, i in list), message for `entry` and `entries[i]`, no snapshot text in message.
- `ReservedRecordGuardAllocationTests`: zero bytes on pass (`AllocationTests` pattern).
- `SchemaScriptsTests` (extend): `Version` 3, `ImmutabilityVersion` 2, `LongestSuffix` 19, no unrendered token in new templates, `@nsp@`/`@rel@` survive render untouched.
- `RedactionPrivilegesScriptTests`: null roles, grammar, reserved, `public`, equality cases incl. case-folded (`APP` vs `app`), parameter names, default table, prefix rules.
- `CommittedScriptsTests` (extend, D10).

### Integration
- `RedactionPathTests`: Req 1 AC5–AC11, AC15, Req 2 AC1–AC7. Nested, array index, `*` over array and object, `""`, `~0`/`~1`, leading-zero index no match, malformed paths (`paths[i]` in message, nothing changed), absent kept, `null` kept, marker ordinals across rows and partitions, `1` vs `1.0` same `n`, literal `"$redacted:<n>"` string in data, marker bytes equal `"$redacted:<n>"` exactly, second identical call changes nothing and returns 0 (with `clear_text` true, `""` and `/*`).
- `RedactionDiffTests`: for every seeded row with scalar targets, (`Kind`, `Path`) set from `AuditDiff.CompareUtf8` exactly equal before and after redaction, incl. marker vs marker reporting (`Changed`, `/email`) and nothing below it, and keyed-array registration with `*` paths (Req 2 AC1, AC3). Collapse case: a targeted object or array with inner changes (`Changed` and `Added` below it) reports exactly one (`Changed`, `<path>`) after redaction, and one side absent keeps `Added`/`Removed` at `<path>` (Req 2 AC10).
- `RedactionScopeTests`: other subject, same type with id prefix, same id other type byte-equal in every column. NG1 columns unchanged (Req 9 AC3).
- `RedactionClearTextTests`: Req 9 AC4.
- `RedactionRecordTests`: Req 3, Req 9 AC6. Record field values incl. `$redaction`, `rows` count excluding record rows, earlier and current record rows byte-equal after later calls with `clear_text` true, `""`, `/*`, record rows absent from ordinals, rollback with caller, two calls (two subjects) in one transaction commit and roll back together (Req 4 AC3), missing partition for `created_at` raises and changes nothing.
- `RedactionPrivilegesTests`: Req 7 AC5–AC9, Req 9 AC7, AC10. App `EXECUTE`/UPDATE/DELETE/TRUNCATE denied, caller direct changes denied, membership each way raises (incl. caller in definer), LOGIN definer raises, app-owned function raises, rerun idempotent (catalog privileges equal).
- `RedactionTriggerTests` (trigger installed): Req 5, Req 9 AC8. Definer direct UPDATE via `SET ROLE` `23001`, DELETE/TRUNCATE inside and outside rejected, function body changing a non-admitted column rejected (test-only replacement function owned by definer, same signature, applied in the test schema), `V001`-only fails closed, `V002` before `V003` and before immutability `V001` raises `55000`, UPDATE of a record row rejected inside (test-only replacement function) and outside redaction.
- `RedactionPartitionTests`: Req 6. Rows across months, partition created by helper after `V002` and privileges, direct partition UPDATE `42501`.
- `ReservedRecordTriggerTests`: Req 10, Req 9 AC12. Theories over immutability and `qualified`. App role raw INSERT of the shape via parent and directly into a partition `42501`, on a helper-created later partition and an attached partition. Superuser rejected. Forged GUC (`set_config`) does not admit. Non-shape rows insert. `<prefix>_redact` inserts its record (as definer after privileges, and as table owner before).
- `WriterReservedRecordTests`: Req 11, Req 9 AC13. All four append members (`DbTransaction` single and list, enlisted single and list) throw `AuditReservedRecordException` before send. List with one bad entry inserts no row. Passing shapes insert.
- `RedactionConcurrencyTests`: two connections redact the same subject with different paths under READ COMMITTED, both redactions survive (D7).

### End-to-End Testing
None. Benchmarks and docs recipes P7.

## Risks

- **R1.** Keyed arrays: a non-wildcard index path (`/contacts/0/phone`) on an array the reader diffs by key can mark different elements in `before` and `after`, so the diff shows a change that was not there. Redacting a registered key member turns keys into marker strings, which changes the key type of non-string keys. XML docs: use `*` for keyed arrays and never target a key member.
- **R2.** Large subject histories are loaded into function memory once (D6). Accepted: operator path, one subject.
- **R3.** Superuser or definer member can forge the GUC (F5) or insert records as owner. Covered by NG11 and D8.
- **R4.** Record `paths` and `comment` are never redactable. A path naming a personal value (object keyed by e-mail) persists forever. Mitigation: docs (Req 3 AC10), `*` in paths.

## Resolved questions

1. [x] **Q1 Req 1 AC15 vs Req 3 AC4. Superseded by item 2.** Ruling 2026-12-09: O1. Req 1 AC15 amended: rows that existed before the first call stay byte-equal, a second identical call changes at most the first call's record row. Req 3 AC4 kept. Re-run rule documented in the `COMMENT ON FUNCTION` and XML docs. Applied: Marker data model, `V003` component, accessor XML docs, `RedactionPathTests`.
2. [x] **Correction (Pernix Architect, 2026-12-09), supersedes Q1 ruling.** Record rows never redactable. Reserved shape `before` NULL + top-level `"$redaction"` in `after`. `<prefix>_redact` skips it, `V002` rejects changes to it. Req 1 AC15 restored (second identical call changes nothing). Mandatory `V003` adds `BEFORE INSERT` trigger `<prefix>_reserve_record` (ownership test, no GUC). Writer rejects the shape with `AuditReservedRecordException` before send. Docs: record `paths` hold no personal data. No other public API name change. Applied: Overview, F9, Integration Points, Architecture, call sequence, `V003`, `V002` body, `ReservedRecordGuard`, `SqlTemplates`, Data Models, D9, D11, D12, Error Handling, Testing, R4.
3. [x] **Approval change (2026-12-09).** Named writer error is a named exception type: public `sealed AuditReservedRecordException : ArgumentException` mirroring `AuditNulCharacterException` (`ParamName` `entry`/`entries`, `Index`). Within the Architect's named-error ruling, no re-approval needed. Applied: Overview, `ReservedRecordGuard`, D12, Error Handling, Testing.
4. [x] **Ruling (Pernix Architect, 2026-12-09), supersedes the `{"$redacted": n}` object marker.** O1: scalar string marker `"$redacted:<n>"`. Reason: the task 5 diff tests showed the unchanged `AuditDiff` descends into an object marker, so a marker-vs-marker change reported (`Changed`, `/email/$redacted`) instead of (`Changed`, `/email`), breaking Req 2 AC1/AC3. Caveat becomes: a literal string `"$redacted:<n>"` in real data reads the same. A redacted object or array becomes a string, so its inner paths collapse into one `Changed` at its path. Intended, since the inner structure is itself personal data. No core change. `V003` builds the marker with `to_jsonb('$redacted:' || n)`. Applied: Integration Points, call sequence step 4, accessor XML docs, Marker data model, `RedactionPathTests`, `RedactionDiffTests`, R1.

## Links

- ADRs: `pernix-architecture/adr/0001-transactional-row-writer-pattern.md` points 2, 5. `docs/adr/0001-repository-layout-and-release-unit.md`
- Related specs: `docs/specs/2026-12-08-postgresql-writer/` (design D8, F3, Req 9–11), `docs/specs/2026-12-08-core-package/` (Req 4 AC12, D5), `docs/specs/2026-12-08-postgresql-query/`
- Principles: `pernix-architecture/PRINCIPLES.md` 2, 5, 6
