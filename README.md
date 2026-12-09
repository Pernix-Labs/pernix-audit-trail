# Pernix Audit Trail

**Record who changed what, when and why, in the same transaction as the change.**

Audit Trail is an intent-level, append-only history of aggregates for .NET and PostgreSQL. The application writes an audit entry with the actor, the action and the before and after state inside its own business transaction. Entries are read back by subject, type or scope with a structural diff.

[![CI](https://github.com/Pernix-Labs/pernix-audit-trail/actions/workflows/ci.yml/badge.svg)](https://github.com/Pernix-Labs/pernix-audit-trail/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
[![.NET](https://img.shields.io/badge/.NET-8.0-purple.svg)](https://dotnet.microsoft.com/)

> **Status:** in development. `Pernix.AuditTrail` (contracts, read contract, diff engine) is implemented. `Pernix.AuditTrail.PostgreSql` has the writer, the query service (reader) and schema scripts, including the redaction function for personal data. `Pernix.AuditTrail.EntityFrameworkCore` has the commit-time queue, interceptor and DbContext overloads. No package is released yet.

## Packages

| Package | Contains | Dependencies |
|---|---|---|
| `Pernix.AuditTrail` | Contracts, diff engine | None |
| `Pernix.AuditTrail.PostgreSql` | Writer, query service, schema scripts | `Pernix.AuditTrail`, Npgsql, DI abstractions |
| `Pernix.AuditTrail.EntityFrameworkCore` | Commit-time queue, interceptor, `DbContext` overloads | `Pernix.AuditTrail`, EF Core Relational |

## Development

```shell
dotnet build -c Release
dotnet test        # PostgreSQL tests need Docker
```

Decisions are recorded in [`docs/adr/`](docs/adr/).

## License

[MIT](LICENSE)
