# Benchmarks

What the Audit Trail allocates per append, per read page and per diff, and what the mandatory `V003` trigger and the read plans cost on PostgreSQL. Every number on this page is from 3 runs on `avataraps/spec-bench-docs` at `e9f55e3`, 2026-12-09. Earlier runs: [History](#history).

## What is measured and why

An audit row is written in the adopter's own transaction, next to the business write it records. The append is the hot path: every audited change pays it, on the adopter's connection, inside the adopter's transaction. Direction point 9 (`pernix-architecture/blocks/audit-trail.md`) asks for a baseline of write cost against snapshot size. Principle 4 (`pernix-architecture/PRINCIPLES.md`) requires a measurement behind any performance claim. The harness in [`benchmarks/Pernix.AuditTrail.Benchmarks`](benchmarks/Pernix.AuditTrail.Benchmarks) is that measurement. It is a local tool, not a CI gate.

The metric is allocated bytes per operation (BenchmarkDotNet `[MemoryDiagnoser]`). Bytes repeat across runs. Time depends on the machine, the container and what else runs, and is context only.

Two exceptions read time on purpose:

- **Trigger cost.** `<prefix>_reserve_record` (`V003`) runs inside PostgreSQL. Client allocations are the same with and without it, so B/op cannot show it. Its cost is the time delta between the same append with the trigger present and with it dropped (bench-only DDL, never shipped). Its `WHEN` clause skips PL/pgSQL for ordinary rows, so the delta is expected near noise.
- **Read plans.** Server work per page is read from `EXPLAIN (ANALYZE, BUFFERS)`: scan type, sort node, rows examined, buffers.

Every write iteration rolls back. The table size stays constant, so time does not drift with growth. The insert and the trigger still execute.

| Suite | Measures | Unit | Needs |
|---|---|---|---|
| `WriteBenchmarks` | `PostgreSqlAuditTrailWriter.AppendAsync` in a transaction that rolls back: one entry or a list of 10, snapshots of 256 B, 4 KiB and 64 KiB, `V003` trigger present or dropped. `EmptyTransaction` (begin + rollback) is the baseline. | B/op | PostgreSQL |
| `ReadBenchmarks` | `PostgreSqlAuditTrailReader` first and next page of a subject-id prefix read, first page of a scope read with and without the unscoped branch. Page size 50, 12-month window, 100k and 1M rows. | B/op | PostgreSQL |
| `plans` | `EXPLAIN (ANALYZE, BUFFERS)` of each read case at each dataset size, captured through `auto_explain`. | plan | PostgreSQL, superuser |
| `DiffBenchmarks` | `AuditDiff.CompareUtf8` and `AuditDiff.AreSameUtf8` on flat, nested, keyed-array and unkeyed-array documents of 1 KiB and 100 KiB, equal (members reordered), one leaf changed, 10% of leaves changed. | B/op | nothing |

## Results

Median of 3 runs, default BenchmarkDotNet job. Spread is max − min across the 3 runs, in brackets. Time is the BenchmarkDotNet mean of each run, in μs.

### Write

Trigger present (the shipped schema). `Append` includes the `EmptyTransaction` cost.

| Snapshot | Entries | `Append` (B/op) | `EmptyTransaction` (B/op) | `Append` time (μs) | `EmptyTransaction` time (μs) |
|---:|---:|---:|---:|---:|---:|
| 256 B | 1 | **5,856** (0) | 1,103 (0) | 235.1 (22.3) | 106.1 (4.9) |
| 256 B | 10 | **37,440** (41) | 1,021 (101) | 458.3 (18.6) | 109.0 (8.9) |
| 4 KiB | 1 | **5,856** (0) | 1,103 (0) | 268.4 (20.4) | 106.5 (23.6) |
| 4 KiB | 10 | **37,440** (25) | 1,103 (38) | 789.3 (173.0) | 110.2 (13.2) |
| 64 KiB | 1 | **5,856** (0) | 1,102 (2) | 811.8 (262.2) | 129.6 (21.1) |
| 64 KiB | 10 | **37,278** (81) | 1,103 (87) | 3,626.4 (503.7) | 114.5 (35.6) |

Allocations do not grow with snapshot size. Net of the empty transaction, one append allocates about 4.75 KB, a list of 10 about 36.3 KB (3.6 KB per entry). Snapshots are built once in setup (`AuditSnapshot.FromUtf8`), so their construction is not in these figures. Time grows with snapshot size: that is PostgreSQL writing and TOASTing the `jsonb` values.

### `V003` trigger

Same append with `<prefix>_reserve_record` present and dropped. Ordinary rows, never the reserved shape.

| Snapshot | Entries | Present (μs) | Dropped (μs) | Delta (μs) | Dropped `Append` (B/op) |
|---:|---:|---:|---:|---:|---:|
| 256 B | 1 | 235.1 (22.3) | 235.7 (105.3) | −0.6 | 5,856 (136) |
| 256 B | 10 | 458.3 (18.6) | 423.4 (33.6) | +34.9 | 37,440 (0) |
| 4 KiB | 1 | 268.4 (20.4) | 256.0 (3.7) | +12.4 | 5,856 (137) |
| 4 KiB | 10 | 789.3 (173.0) | 623.9 (83.9) | +165.4 | 37,361 (84) |
| 64 KiB | 1 | 811.8 (262.2) | 774.2 (262.8) | +37.6 | 5,773 (92) |
| 64 KiB | 10 | 3,626.4 (503.7) | 3,637.8 (1,357.5) | −11.4 | 37,232 (140) |

The trigger cost is within run-to-run noise. Deltas change sign across cells, and in 5 of 6 cells the present and dropped run ranges overlap. The exception is 256 B × 10 (present 457.4–476.0 μs, dropped 410.6–444.2 μs), at most about 3.5 μs per row. Client allocations match within the B/op noise of the other cells, as expected for a server-side trigger.

### Reads

Page size 50, `NewestFirst`, 12-month window over 12 monthly partitions. Dataset: 90% `order` / 10% `customer`, prefix `t7` with separator `/` matches 1% of `order`, 10% of rows unscoped, `after` about 512 B.

| Case | 100k rows (B/op) | 1M rows (B/op) | 100k time (μs) | 1M time (μs) |
|---|---:|---:|---:|---:|
| `PrefixFirstPage` | 50,822 (87) | 51,116 (222) | 801.2 (20.7) | 3,748.6 (83.9) |
| `PrefixNextPage` | 51,508 (511) | 51,540 (80) | 1,102.5 (133.4) | 3,984.4 (440.7) |
| `UnscopedFirstPage` | 50,071 (794) | 49,628 (141) | 885.9 (50.4) | 728.0 (270.1) |
| `ScopedFirstPage` | 50,427 (89) | 50,612 (65) | 471.0 (29.9) | 474.5 (363.9) |

A page allocates about 50 KB, about 1 KB per returned row, at both sizes.

Plan shape, one `plans` run:

| Case | Rows | Plan | Rows examined | Removed by filter | Shared buffers |
|---|---:|---|---:|---:|---:|
| `PrefixFirstPage` | 100k | Append of Bitmap Heap Scans (BitmapOr on the subject index) on all 12 partitions → top-N heapsort | 1,000 | 0 | 1,056 |
| `PrefixFirstPage` | 1M | same | 10,000 | 0 | 10,189 (9,459 read) |
| `PrefixNextPage` | 100k | same | 950 | 0 | 1,006 |
| `PrefixNextPage` | 1M | same | 9,950 | 0 | 10,139 |
| `UnscopedFirstPage` | 100k | Merge Append of the scoped branch (Index Scan Backward on the scope index) and the `scope IS NULL` branch (Index Scan Backward on the primary key, Filter `scope IS NULL`), newest partition only | 472 | 378 | 93 |
| `UnscopedFirstPage` | 1M | same | 472 | 378 | 91 |
| `ScopedFirstPage` | 100k | Nested Loop over `unnest` → Index Scan Backward on the scope index, newest partition only → quicksort | 51 | 0 | 53 |
| `ScopedFirstPage` | 1M | same | 51 | 0 | 54 |

The prefix read examines every matching row in the window and keeps the top 50, so rows examined and time grow with the number of matching rows (1,000 → 10,000, 801 → 3,749 μs). Scope reads stop after the first page in the newest partition at both sizes. The 1M `PrefixFirstPage` plan read 9,459 buffers from disk because `plans` ran right after seeding. The BenchmarkDotNet figures are warm.

### Unscoped branch

The finding rule is not met, so no finding is recorded and no index is proposed:

- Time ratio: `UnscopedFirstPage` mean at 1M ÷ at 100k = 728.0 ÷ 885.9 = 0.82. The threshold is 15.
- Filter: the `scope IS NULL` branch at 1M removes 378 rows by filter, the same as at 100k. The threshold is 5,000 (100 × page size).

The `scope IS NULL` branch walks the primary key `(created_at, id)` backward and filters. Its cost depends on how dense unscoped rows are near the window's newest end, not on table size. A dataset with few recent unscoped rows would examine more. That case is not measured here.

### Diff

`AreSameUtf8` allocates 0 B in every cell. `CompareUtf8` B/op below, spread 0 in every cell. These are the measured diff budgets.

| Shape | Size | Equal (B/op) | One leaf (B/op) | 10% of leaves (B/op) | `CompareUtf8` time, equal / one / 10% (μs) |
|---|---:|---:|---:|---:|---|
| Flat | 1 KiB | 0 | 136 | 696 | 9.7 / 9.9 / 11.3 |
| Flat | 100 KiB | 0 | 136 | 68,120 | 2,038.0 / 2,117.1 / 2,079.0 |
| Nested | 1 KiB | 0 | 144 | 624 | 10.8 / 10.8 / 11.0 |
| Nested | 100 KiB | 0 | 144 | 63,024 | 1,210.5 / 1,186.6 / 1,232.8 |
| KeyedArray | 1 KiB | 0 | 152 | 792 | 11.0 / 11.1 / 11.3 |
| KeyedArray | 100 KiB | 0 | 152 | 76,312 | 1,194.2 / 1,201.8 / 1,233.3 |
| UnkeyedArray | 1 KiB | 0 | 136 | 136 | 8.9 / 8.8 / 7.8 |
| UnkeyedArray | 100 KiB | 0 | 136 | 136 | 885.3 / 862.5 / 772.0 |

`CompareUtf8` allocates only for the changes it returns. Equal documents with reordered members cost 0 B. An unkeyed array that differs reports one change for the whole array, so its 10% cell matches its one-leaf cell.

## Environment

| Item | Value |
|---|---|
| Commit | `e9f55e3` (`avataraps/spec-bench-docs`), 2026-12-09. Run 1 and `plans` ran at `0235805`. The commits between change only docs, `.gitattributes` and the spec, so benchmark and package code are identical |
| Machine | Apple M6, 12 cores, 32 GB RAM, macOS 27.2.1 (26B131), arm64 |
| .NET | runtime 10.0.15, SDK 10.0.404, Release build |
| GC | workstation, concurrent |
| PostgreSQL | 17.11 (`postgres:17.11`) through Testcontainers, local Docker 29.10.1. One container per run |
| BenchmarkDotNet | 0.15.8, default job, `[MemoryDiagnoser]` |

Limits of this run:

- The machine was not idle. Other agent workloads ran: load average 3.6 at the start of run 1, 18.5–27.6 during runs 2 and 3. Allocated bytes did not move with the load. Time did, most visibly in the 64 KiB write cells and the 1M read spreads.
- PostgreSQL is a local container with default settings. The figures are client allocations and relative server cost, not production latency.
- Absolute figures depend on machine and runtime. Compare a change by running base and branch on one machine, not against these numbers.

## Method

Prerequisites: .NET SDK 10, and Docker running (Testcontainers starts `postgres:17.11`) or `AUDITTRAIL_BENCH_CONNECTION` set to a throwaway database. `plans` needs `LOAD 'auto_explain'`, which needs a superuser connection. The Testcontainers server and a local server as `postgres` have it. `DiffBenchmarks` needs no database. Every run prints a header with commit, CPU, cores, RAM, OS, architecture, runtime, GC mode and PostgreSQL version.

Suites run in Release only. The project is outside every release unit and outside CI.

```sh
dotnet build -c Release benchmarks/Pernix.AuditTrail.Benchmarks

# All suites, as recorded here. Run 3 times and take the median.
dotnet run -c Release --no-build --project benchmarks/Pernix.AuditTrail.Benchmarks -- --filter '*'

# One suite
dotnet run -c Release --no-build --project benchmarks/Pernix.AuditTrail.Benchmarks -- --filter '*WriteBenchmarks*'
dotnet run -c Release --no-build --project benchmarks/Pernix.AuditTrail.Benchmarks -- --filter '*ReadBenchmarks*'
dotnet run -c Release --no-build --project benchmarks/Pernix.AuditTrail.Benchmarks -- --filter '*DiffBenchmarks*'

# Read plans, once
dotnet run -c Release --no-build --project benchmarks/Pernix.AuditTrail.Benchmarks -- plans
```

One `--filter '*'` run took 57–78 minutes here: write about 30 minutes, diff about 19, read about 7. `plans` took 11 seconds including seeding. The read datasets live in schemas `bench_read_100000` and `bench_read_1000000`. They are reused while the row count matches, and seeded with one `INSERT … SELECT … FROM generate_series` followed by `ANALYZE`. Write benchmarks create and drop a `bench_<guid>` schema per case. All DDL goes through `AuditTrailSchema.Scripts`, except the bench-only `DROP TRIGGER <prefix>_reserve_record`.

## History

| Date | Commit | Machine | Runs | Note |
|---|---|---|---|---|
| 2026-12-09 | `e9f55e3` | Apple M6, 12 cores, 32 GB, macOS 27.2.1, `postgres:17.11` | 3 + `plans` | Baseline. No unscoped finding. Trigger delta within noise. Machine under load. |
