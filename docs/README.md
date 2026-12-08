# docs/

Pernix Audit Trail: intent-level, append-only history of aggregates, written inside the caller's transaction to PostgreSQL and read back with a structural diff. The package table is in the [repository README](../README.md).

| Folder | Kind | When to write |
|---|---|---|
| [`adr/`](./adr/) | Architecture Decision Records, immutable once accepted | Whenever a decision closes off a plausible alternative. See [`adr/README.md`](./adr/README.md). |
