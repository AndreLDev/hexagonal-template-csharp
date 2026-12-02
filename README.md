# C# Template — Hexagonal Architecture

**English** | [Português](README.pt-BR.md)

[![CI](https://github.com/AndreLDev/hexagonal-template-csharp/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/AndreLDev/hexagonal-template-csharp/actions/workflows/ci.yml)

Reference template in **.NET 10** following Explicit Architecture (DDD + Hexagonal + Onion +
Clean + CQRS). Example domain: **Users** — sign-up, email verification, login with lockout after
failed attempts, password change/reset, roles and multi-tenancy.

Database-agnostic through **EF Core 10**: the same mapping runs on **SQLite, PostgreSQL and SQL Server**,
with per-provider migrations and a tool that migrates data between databases, verified by checksum.

Architecture decisions: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) (in Portuguese).
There is an equivalent Rust implementation, [hexagonal-template-rust](https://github.com/AndreLDev/hexagonal-template-rust),
with the same schema, the same API and the same password-hash format.

## Structure

```
src/BuildingBlocks/
  Template.SharedKernel             Result/Error, AggregateRoot, TenantId (no dependencies)
  Template.Application.Abstractions ports: CQRS, UnitOfWork, Outbox, Inbox, Clock, IdGenerator, Tenant
  Template.Infrastructure           EF Core, outbox/inbox, dispatcher, in-memory message bus
src/Modules/Users/
  Template.Users.Domain             User, Role, Email, password policy, tokens
  Template.Users.Application        commands, queries, module ports
  Template.Users.IntegrationEvents  the module's public contract
  Template.Users.Infrastructure     mappings, repositories, PBKDF2 hashing, email (all internal)
src/Migrations/                     one migrations assembly per provider
src/Template.Composition            module catalog
src/Template.Api                    composition root + HTTP (Minimal API)
tools/Template.DataMigrator         copies data between databases and verifies it
tests/                              UnitTests · ArchitectureTests · IntegrationTests
```

## Running

```powershell
dotnet run --project src/Template.Api
```

SQLite by default (`appsettings.json`). Switching databases is configuration only:

```powershell
$env:Database__Provider="Postgres"; $env:Database__ConnectionString="Host=localhost;Database=app;Username=postgres;Password=postgres"; dotnet run --project src/Template.Api
```

## Tests

```powershell
dotnet test --solution Template.slnx
```

With Docker running, Postgres and SQL Server start automatically (Testcontainers) and the contract
suite runs against all three databases; without Docker those tests are skipped and SQLite still runs.

## Migrations

Generate them for all three providers:

```powershell
dotnet tool restore
dotnet ef migrations add ChangeName --project src/Migrations/Template.Migrations.Postgres --startup-project src/Migrations/Template.Migrations.Postgres --output-dir Migrations
```

CI fails if the EF model changes and a provider is missing its migration.

## Migrating data between databases

```powershell
dotnet run --project tools/Template.DataMigrator -- copy Sqlite "Data Source=template.db" Postgres "Host=localhost;Database=app;Username=postgres;Password=postgres"
```

Requires an empty target, applies migrations, copies everything and verifies row count + checksum per table.

## API

Every `/api/*` route requires `X-Tenant-Id: <guid>`. Errors follow Problem Details.

| Method | Route | |
|---|---|---|
| POST | `/api/auth/register` | `{ email, name, password }` → 201 |
| POST | `/api/auth/verify-email` | `{ email, token }` |
| POST | `/api/auth/login` | `{ email, password }` → `{ userId }` |
| POST | `/api/auth/forgot-password` | `{ email }` → always 202 |
| POST | `/api/auth/reset-password` | `{ email, token, newPassword }` |
| GET | `/api/users?page&pageSize&search&status` | paged list |
| GET | `/api/users/{id}` | details with roles |
| PUT | `/api/users/{id}/name` | `{ name }` |
| POST | `/api/users/{id}/change-password` | `{ currentPassword, newPassword }` |
| POST | `/api/users/{id}/deactivate` · `/reactivate` | |
| POST/DELETE | `/api/users/{id}/roles/{roleId}` | assign / revoke role |
| GET/POST | `/api/roles` | `{ name, description }` |

## Adding a new module

1. Copy `src/Modules/Users` as a starting point.
2. Domain and application **without** infrastructure dependencies; ports live in the application layer.
3. Keep adapters `internal`; expose only the `IModule` and register it in `ModuleCatalog`.
4. Prefix tables with the module name; generate migrations for every provider.
5. Add the assemblies to the architecture tests and run the contract suite.
