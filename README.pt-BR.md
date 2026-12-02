# Template C# — Arquitetura Hexagonal

[English](README.md) | **Português**

[![CI](https://github.com/AndreLDev/hexagonal-template-csharp/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/AndreLDev/hexagonal-template-csharp/actions/workflows/ci.yml)

Template de referência em **.NET 10** seguindo Explicit Architecture (DDD + Hexagonal + Onion +
Clean + CQRS). Domínio de exemplo: **Usuários** — cadastro, verificação de e-mail, login com
bloqueio por tentativas, troca/reset de senha, papéis e multi-tenant.

Banco agnóstico via **EF Core 10**: o mesmo mapeamento roda em **SQLite, PostgreSQL e SQL Server**,
com migrations por provedor e uma ferramenta de migração de dados entre bancos verificada por checksum.

Decisões de arquitetura: [docs/ARCHITECTURE.pt-BR.md](docs/ARCHITECTURE.pt-BR.md).
Existe uma implementação equivalente em Rust, [hexagonal-template-rust](https://github.com/AndreLDev/hexagonal-template-rust), com o mesmo schema, a mesma API e o mesmo formato de hash de senha.

## Estrutura

```
src/BuildingBlocks/
  Template.SharedKernel             Result/Error, AggregateRoot, TenantId (sem dependências)
  Template.Application.Abstractions ports: CQRS, UnitOfWork, Outbox, Inbox, Clock, IdGenerator, Tenant
  Template.Infrastructure           EF Core, outbox/inbox, dispatcher, barramento em memória
src/Modules/Users/
  Template.Users.Domain             User, Role, Email, política de senha, tokens
  Template.Users.Application        commands, queries, ports do módulo
  Template.Users.IntegrationEvents  contrato público do módulo
  Template.Users.Infrastructure     mapeamentos, repositórios, hash PBKDF2, e-mail (internos)
src/Migrations/                     uma assembly de migrations por provedor
src/Template.Composition            catálogo de módulos
src/Template.Api                    composition root + HTTP (Minimal API)
tools/Template.DataMigrator         copia dados entre bancos e verifica
tests/                              UnitTests · ArchitectureTests · IntegrationTests
```

## Rodando

```powershell
dotnet run --project src/Template.Api
```

SQLite por padrão (`appsettings.json`). Trocar de banco é só configuração:

```powershell
$env:Database__Provider="Postgres"; $env:Database__ConnectionString="Host=localhost;Database=app;Username=postgres;Password=postgres"; dotnet run --project src/Template.Api
```

## Testes

```powershell
dotnet test --solution Template.slnx
```

Com o Docker rodando, Postgres e SQL Server sobem sozinhos (Testcontainers) e a suíte de contrato roda
contra os três bancos; sem Docker, esses testes são ignorados e o SQLite continua rodando.

## Migrations

Gere para os três provedores:

```powershell
dotnet tool restore
dotnet ef migrations add NomeDaMudanca --project src/Migrations/Template.Migrations.Postgres --startup-project src/Migrations/Template.Migrations.Postgres --output-dir Migrations
```

## Migração de dados entre bancos

```powershell
dotnet run --project tools/Template.DataMigrator -- copy Sqlite "Data Source=template.db" Postgres "Host=localhost;Database=app;Username=postgres;Password=postgres"
```

Exige destino vazio, aplica as migrations, copia e verifica contagem + checksum por tabela.

## API

Todas as rotas `/api/*` exigem `X-Tenant-Id: <guid>`. Erros seguem Problem Details.

| Método | Rota | |
|---|---|---|
| POST | `/api/auth/register` | `{ email, name, password }` → 201 |
| POST | `/api/auth/verify-email` | `{ email, token }` |
| POST | `/api/auth/login` | `{ email, password }` → `{ userId }` |
| POST | `/api/auth/forgot-password` | `{ email }` → sempre 202 |
| POST | `/api/auth/reset-password` | `{ email, token, newPassword }` |
| GET | `/api/users?page&pageSize&search&status` | lista paginada |
| GET | `/api/users/{id}` | detalhe com papéis |
| PUT | `/api/users/{id}/name` | `{ name }` |
| POST | `/api/users/{id}/change-password` | `{ currentPassword, newPassword }` |
| POST | `/api/users/{id}/deactivate` · `/reactivate` | |
| POST/DELETE | `/api/users/{id}/roles/{roleId}` | atribuir / revogar papel |
| GET/POST | `/api/roles` | `{ name, description }` |

## Criando um novo módulo

1. Copie `src/Modules/Users` como base.
2. Domínio e aplicação **sem** dependência de infraestrutura; ports na aplicação.
3. Adapters `internal`; exponha só o `IModule` e registre-o em `ModuleCatalog`.
4. Tabelas prefixadas com o nome do módulo; gere migrations para todos os provedores.
5. Inclua os assemblies nos testes de arquitetura e rode a suíte de contrato.
