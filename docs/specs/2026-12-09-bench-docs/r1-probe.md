# R1 probe: package scripts and suite on postgres:13.23

- Date: 2026-12-09
- Commit: c498cfe
- Image: `postgres:13.23` (`postgres@sha256:4689940c683801b4ab839ab3b0a0a3555a5fe425371422310944e89eca7d8068`)
- Npgsql: 8.0.3 for `tests/Pernix.AuditTrail.PostgreSql.Integration.Tests` (`VersionOverride`, confirmed in `project.assets.json`), 10.0.3 for `tests/Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests` (unchanged)
- Overrides were local only and reverted with `git checkout`.

## Result

No (a) failure. Every package script applies and behaves on PG 13.

| Project | Total | Passed | Failed |
|---|---|---|---|
| `Pernix.AuditTrail.PostgreSql.Integration.Tests` | 1010 | 1005 | 5 |
| `Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests` | 117 | 117 | 0 |

## Scripts

The fixtures apply every script through `AuditTrailSchema`. Script and behaviour tests (`SchemaScriptsTests`, `ImmutabilityTests`, `Redaction*Tests`, `ReservedRecord*Tests`, `CommittedScriptsTests`) all passed.

| Script | Result |
|---|---|
| Mandatory `V001__create_audit_trail` | pass |
| Mandatory `V002__partition_functions` | pass |
| Mandatory `V003__redaction_function` | pass |
| Immutability `V001__reject_changes` | pass |
| Immutability `V002__admit_redaction` | pass |
| `privileges.sql` | pass |
| Redaction privileges | pass |

## Failures

All five are one test theory in `tests/Pernix.AuditTrail.PostgreSql.Integration.Tests/ReadPlanTests.cs`.

| Test | SQLSTATE / message | Class |
|---|---|---|
| `ReadPlanTests.Every_plan_uses_only_the_read_index_family(read: "scopesUnscoped")` | `42P02: there is no parameter $1` | (c) |
| `ReadPlanTests.Every_plan_uses_only_the_read_index_family(read: "subject")` | `42P02: there is no parameter $1` | (c) |
| `ReadPlanTests.Every_plan_uses_only_the_read_index_family(read: "scopes")` | `42P02: there is no parameter $1` | (c) |
| `ReadPlanTests.Every_plan_uses_only_the_read_index_family(read: "prefix")` | `42P02: there is no parameter $1` | (c) |
| `ReadPlanTests.Every_plan_uses_only_the_read_index_family(read: "subjectType")` | `42P02: there is no parameter $1` | (c) |

Cause: `ReadPlanTests.ExplainAsync` with `generic: true` runs `EXPLAIN (GENERIC_PLAN, FORMAT JSON)`. `GENERIC_PLAN` exists from PostgreSQL 16. PG 13 plans the `$n` placeholders as real parameters and rejects them. This is a plan-shape test expectation, not package SQL.

## Inputs for later tasks

- Tasks 6–7, (b) Npgsql 8 test-source API: none. The PostgreSql test project compiled and ran against Npgsql 8.0.3.
- Tasks 6–7, (c) test-only expectation: the 5 `ReadPlanTests.Every_plan_uses_only_the_read_index_family` cases above (`EXPLAIN GENERIC_PLAN` needs PG 16+).
- Tasks 3–4, (d) wall-clock month flake: none observed in this run.
