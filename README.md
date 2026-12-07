# C# Template — Hexagonal Architecture

**English** | [Português](README.pt-BR.md)

[![CI](https://github.com/AndreLDev/hexagonal-template-csharp/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/AndreLDev/hexagonal-template-csharp/actions/workflows/ci.yml)

Reference template in **.NET 10** following Explicit Architecture (DDD + Hexagonal + Onion +
Clean + CQRS). Example domain: **Users** — sign-up, email verification, login with lockout after
failed attempts, password change/reset, roles, authorization and multi-tenancy.

Database-agnostic through **EF Core 10**: the same mapping runs on **SQLite, PostgreSQL and SQL Server**,
with per-provider migrations and a tool that migrates data between databases, verified by checksum.

**Production-ready from day one:** authorization in the use cases, revocable JWT sessions, rate
limiting, security headers, a least-privilege database user, a hardened `docker compose` (Caddy +
HTTPS, encrypted backups) and a CI that pins actions, audits dependencies and publishes images.
These came from taking a project built on these templates to production; see
[What production taught us](#what-production-taught-us).

Architecture decisions: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md). Deploy and backups:
[docs/OPERATIONS.md](docs/OPERATIONS.md).
There is an equivalent Rust implementation, [hexagonal-template-rust](https://github.com/AndreLDev/hexagonal-template-rust),
with the same schema, the same API and the same password-hash format.

## Structure

```
src/BuildingBlocks/
  Template.SharedKernel             Result/Error, AggregateRoot, TenantId, role names (no dependencies)
  Template.Application.Abstractions ports: CQRS, UnitOfWork, Outbox, Inbox, Clock, IdGenerator, Tenant, Requester
  Template.Infrastructure           EF Core, outbox/inbox, dispatcher, in-memory bus, Postgres hardening
src/Modules/Users/
  Template.Users.Domain             User, Role, Email, password policy, tokens, session rule
  Template.Users.Application        commands, queries (with authorization), module ports
  Template.Users.IntegrationEvents  the module's public contract
  Template.Users.Infrastructure     mappings, repositories, PBKDF2 hashing, email (all internal)
src/Migrations/                     one migrations assembly per provider
src/Template.Composition            module catalog
src/Template.Api                    composition root + HTTP (Minimal API): JWT, rate limit, headers, `migrate`
tools/Template.DataMigrator         copies data between databases and verifies it
tests/                              UnitTests · ArchitectureTests · IntegrationTests
deploy/                             Caddyfile and the encrypted backup container
```

## Running

```powershell
dotnet run --project src/Template.Api
```

SQLite by default (`appsettings.json`); on startup it applies migrations, creates the `admin` role
and, with `Admin__Email`/`Admin__Password`, the first administrator. Switching databases is
configuration only:

```powershell
$env:Database__Provider="Postgres"; $env:Database__ConnectionString="Host=localhost;Database=app;Username=postgres;Password=postgres"; dotnet run --project src/Template.Api
```

Main settings (environment variables use `__`): `Database:*`, `Jwt:Secret` (32+ characters),
`Admin:Email`/`Admin:Password`, `Users:OpenRegistration` (true), `Users:LogEmailBody` (false),
`Tenancy:DefaultTenantId`, `RateLimit:*`. In production `Template.Api migrate` prepares the database
and exits, and the server runs with `Database:MigrateOnStartup=false` (that is what
`docker-compose.yml` does).

## Tests

```powershell
dotnet test --solution Template.slnx
```

With Docker running, Postgres and SQL Server start automatically (Testcontainers) and the contract
suite runs against all three databases; without Docker those tests are skipped and SQLite still runs.

## Deploy

One VM with `docker compose`: Postgres, the API, Caddy (automatic HTTPS) and daily encrypted
backups. CI publishes the images to the GHCR, so the server never compiles:

```bash
cp .env.example .env   # fill it in
docker compose pull && docker compose up -d
```

Step by step, backups and restore: [docs/OPERATIONS.md](docs/OPERATIONS.md).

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

`X-Tenant-Id: <guid>` selects the tenant; without it, the installation's default tenant
(`Tenancy:DefaultTenantId`) is used. Authenticated routes take `Authorization: Bearer <token>`.
Errors follow Problem Details (401 = sign in, 403 = no permission).

| Method | Route | Who | |
|---|---|---|---|
| POST | `/api/auth/register` | anyone (if `Users:OpenRegistration`) | `{ email, name, password }` → 201 |
| POST | `/api/auth/verify-email` | anyone | `{ email, token }` |
| POST | `/api/auth/login` | anyone | `{ email, password }` → `{ token, expiresAt, user }` |
| GET | `/api/auth/me` | signed in | own data |
| POST | `/api/auth/change-password` | signed in | `{ currentPassword, newPassword }`; ends the other sessions |
| POST | `/api/auth/forgot-password` | anyone | `{ email }` → always 202 |
| POST | `/api/auth/reset-password` | anyone | `{ email, token, newPassword }` |
| GET | `/api/users?page&pageSize&search&status` | admin | paged list with roles |
| GET | `/api/users/{id}` | self or admin | details with roles |
| PUT | `/api/users/{id}/name` | self or admin | `{ name }` |
| POST | `/api/users/{id}/deactivate` · `/reactivate` | admin | deactivating ends the sessions |
| POST/DELETE | `/api/users/{id}/roles/{roleId}` | admin | assign / revoke role |
| GET/POST | `/api/roles` | admin | `{ name, description }` |
| POST | `/api/admin/users` | admin | `{ email, name, password, role }`: account already verified |
| GET | `/health` | anyone | `{ "status": "ok" }` |

## Adding a new module

1. Copy `src/Modules/Users` as a starting point.
2. Domain and application **without** infrastructure dependencies; ports live in the application layer.
3. **Authorization in the use case:** inject `IRequesterContext` and make the first line of every
   protected handler a `Require*` check (`RequireAdmin`, `RequireSelfOrAdmin`...). The HTTP adapter
   only builds the requester from the JWT. Role names the code decides on go into `SharedKernel.Roles`.
4. Keep adapters `internal`; expose only the `IModule` and register it in `ModuleCatalog`.
5. Prefix tables with the module name; generate migrations for every provider. History tables
   (ledgers, audit) go into `PostgresHardening.AppendOnly`.
6. Declare the sensitive routes in a `RoutePolicy` (login, public writes) and chain it in `Program.cs`.
7. Add the assemblies to the architecture tests and the scenarios (including permissions) to the contract suite.

## What production taught us

A real project (a store's site and back office) was built from these templates and put in
production. What it needed and the templates did not have is now here:

| Lesson | Where it lives now |
|---|---|
| No route can be left open by forgetting a check: authorization belongs to the use case, covered by contract tests | `Requester` + `IRequesterContext`; scenario `So_o_admin_gerencia_usuarios_e_papeis` |
| A JWT alone cannot be revoked: changing the password, deactivating or losing a role must end open sessions | `User.SessionsValidAfter` + session check on every request (cached 30 s) |
| Login and public forms get brute-forced | per-IP rate limit (IPv6 by /64), `Retry-After`, `RoutePolicy` |
| A bug in the API must not be able to drop the database or rewrite history | `migrate` command with the owner; API with a least-privilege user (`PostgresHardening`) |
| Secrets end up in logs | email body only logged with `Users:LogEmailBody` (dev) |
| Supply chain | actions pinned by SHA, Dependabot grouped, `dotnet list package --vulnerable` in CI |
| Small VMs (1 GB) | `Maximum Pool Size` in the connection string, images built by CI (amd64 + arm64) |
| Backups that nobody can read if the server leaks | daily `pg_dump` encrypted with `age` (public key on the server) |
