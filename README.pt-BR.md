# Template C# — Arquitetura Hexagonal

[English](README.md) | **Português**

[![CI](https://github.com/AndreLDev/hexagonal-template-csharp/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/AndreLDev/hexagonal-template-csharp/actions/workflows/ci.yml)

Template de referência em **.NET 10** seguindo Explicit Architecture (DDD + Hexagonal + Onion +
Clean + CQRS). Domínio de exemplo: **Usuários** — cadastro, verificação de e-mail, login com bloqueio
por tentativas, troca/reset de senha, papéis, autorização e multi-tenant.

Banco agnóstico via **EF Core 10**: o mesmo mapeamento roda em **SQLite, PostgreSQL e SQL Server**,
com migrations por provedor e uma ferramenta de migração de dados entre bancos verificada por checksum.

**Pronto para produção desde o início:** autorização nos casos de uso, sessões JWT revogáveis, limite
de requisições, cabeçalhos de segurança, usuário do banco com privilégio mínimo, `docker compose`
endurecido (Caddy + HTTPS, backups criptografados) e um CI que fixa as actions, audita dependências e
publica imagens. Tudo isso veio de levar para produção um projeto feito a partir destes templates; veja
[O que a produção ensinou](#o-que-a-produção-ensinou).

Decisões de arquitetura: [docs/ARCHITECTURE.pt-BR.md](docs/ARCHITECTURE.pt-BR.md). Deploy e backups:
[docs/OPERATIONS.pt-BR.md](docs/OPERATIONS.pt-BR.md).
Existe uma implementação equivalente em Rust, [hexagonal-template-rust](https://github.com/AndreLDev/hexagonal-template-rust),
com o mesmo schema, a mesma API e o mesmo formato de hash de senha.

## Estrutura

```
src/BuildingBlocks/
  Template.SharedKernel             Result/Error, AggregateRoot, TenantId, nomes de papéis (sem dependências)
  Template.Application.Abstractions ports: CQRS, UnitOfWork, Outbox, Inbox, Clock, IdGenerator, Tenant, Requester
  Template.Infrastructure           EF Core, outbox/inbox, dispatcher, barramento em memória, endurecimento do Postgres
src/Modules/Users/
  Template.Users.Domain             User, Role, Email, política de senha, tokens, regra de sessão
  Template.Users.Application        commands, queries (com autorização), ports do módulo
  Template.Users.IntegrationEvents  contrato público do módulo
  Template.Users.Infrastructure     mapeamentos, repositórios, hash PBKDF2, e-mail (tudo internal)
src/Migrations/                     um assembly de migrations por provedor
src/Template.Composition            catálogo de módulos
src/Template.Api                    composition root + HTTP (Minimal API): JWT, limite, cabeçalhos, `migrate`
tools/Template.DataMigrator         copia dados entre bancos e verifica
tests/                              UnitTests · ArchitectureTests · IntegrationTests
deploy/                             Caddyfile e o contêiner de backup criptografado
```

## Rodando

```powershell
dotnet run --project src/Template.Api
```

SQLite por padrão (`appsettings.json`); na subida aplica as migrations, cria o papel `admin` e, com
`Admin__Email`/`Admin__Password`, o primeiro administrador. Trocar de banco é só configuração:

```powershell
$env:Database__Provider="Postgres"; $env:Database__ConnectionString="Host=localhost;Database=app;Username=postgres;Password=postgres"; dotnet run --project src/Template.Api
```

Configurações principais (em variáveis de ambiente, com `__`): `Database:*`, `Jwt:Secret` (32+
caracteres), `Admin:Email`/`Admin:Password`, `Users:OpenRegistration` (true), `Users:LogEmailBody`
(false), `Tenancy:DefaultTenantId`, `RateLimit:*`. Em produção, `Template.Api migrate` prepara o banco e
sai, e o servidor roda com `Database:MigrateOnStartup=false` (é o que o `docker-compose.yml` faz).

## Testes

```powershell
dotnet test --solution Template.slnx
```

Com o Docker rodando, Postgres e SQL Server sobem sozinhos (Testcontainers) e a suíte de contrato roda
nos três bancos; sem Docker esses testes são pulados e o SQLite continua rodando.

## Deploy

Uma VM com `docker compose`: Postgres, a API, Caddy (HTTPS automático) e backups diários
criptografados. O CI publica as imagens no GHCR, então o servidor nunca compila:

```bash
cp .env.example .env   # e preencha
docker compose pull && docker compose up -d
```

Passo a passo, backups e restauração: [docs/OPERATIONS.pt-BR.md](docs/OPERATIONS.pt-BR.md).

## Migrations

Gere para os três provedores:

```powershell
dotnet tool restore
dotnet ef migrations add NomeDaMudanca --project src/Migrations/Template.Migrations.Postgres --startup-project src/Migrations/Template.Migrations.Postgres --output-dir Migrations
```

O CI falha se o modelo do EF mudar e algum provedor ficar sem migration.

## Migração de dados entre bancos

```powershell
dotnet run --project tools/Template.DataMigrator -- copy Sqlite "Data Source=template.db" Postgres "Host=localhost;Database=app;Username=postgres;Password=postgres"
```

Exige destino vazio, aplica as migrations, copia tudo e confere contagem + checksum por tabela.

## API

`X-Tenant-Id: <guid>` escolhe o tenant; sem ele, vale o tenant padrão da instalação
(`Tenancy:DefaultTenantId`). Rotas autenticadas recebem `Authorization: Bearer <token>`. Erros seguem
Problem Details (401 = entre na conta, 403 = sem permissão).

| Método | Rota | Quem | |
|---|---|---|---|
| POST | `/api/auth/register` | qualquer um (se `Users:OpenRegistration`) | `{ email, name, password }` → 201 |
| POST | `/api/auth/verify-email` | qualquer um | `{ email, token }` |
| POST | `/api/auth/login` | qualquer um | `{ email, password }` → `{ token, expiresAt, user }` |
| GET | `/api/auth/me` | logado | os próprios dados |
| POST | `/api/auth/change-password` | logado | `{ currentPassword, newPassword }`; encerra as outras sessões |
| POST | `/api/auth/forgot-password` | qualquer um | `{ email }` → sempre 202 |
| POST | `/api/auth/reset-password` | qualquer um | `{ email, token, newPassword }` |
| GET | `/api/users?page&pageSize&search&status` | admin | lista paginada com papéis |
| GET | `/api/users/{id}` | o próprio ou admin | detalhes com papéis |
| PUT | `/api/users/{id}/name` | o próprio ou admin | `{ name }` |
| POST | `/api/users/{id}/deactivate` · `/reactivate` | admin | desativar encerra as sessões |
| POST/DELETE | `/api/users/{id}/roles/{roleId}` | admin | atribuir / revogar papel |
| GET/POST | `/api/roles` | admin | `{ name, description }` |
| POST | `/api/admin/users` | admin | `{ email, name, password, role }`: conta já verificada |
| GET | `/health` | qualquer um | `{ "status": "ok" }` |

## Criando um novo módulo

1. Copie `src/Modules/Users` como ponto de partida.
2. Domínio e aplicação **sem** dependências de infraestrutura; ports ficam na camada de aplicação.
3. **Autorização no caso de uso:** injete `IRequesterContext` e faça da primeira linha de cada handler
   protegido uma checagem `Require*` (`RequireAdmin`, `RequireSelfOrAdmin`...). O adapter HTTP só monta
   o requester a partir do JWT. Nomes de papéis que o código usa para decidir vão em `SharedKernel.Roles`.
4. Mantenha os adapters `internal`; exponha só o `IModule` e registre no `ModuleCatalog`.
5. Prefixe as tabelas com o nome do módulo; gere migrations para todos os provedores. Tabelas de
   histórico (livros-razão, auditoria) entram em `PostgresHardening.AppendOnly`.
6. Declare as rotas sensíveis numa `RoutePolicy` (login, escritas públicas) e encadeie no `Program.cs`.
7. Inclua os assemblies nos testes de arquitetura e os cenários (inclusive de permissão) na suíte de contrato.

## O que a produção ensinou

Um projeto real (site e painel de uma loja) foi feito a partir destes templates e posto em produção.
O que ele precisou e os templates não tinham agora está aqui:

| Lição | Onde ficou |
|---|---|
| Nenhuma rota pode ficar aberta por esquecimento: autorização é do caso de uso, coberta por teste de contrato | `Requester` + `IRequesterContext`; cenário `So_o_admin_gerencia_usuarios_e_papeis` |
| JWT sozinho não se revoga: trocar senha, desativar ou perder papel tem que derrubar sessões abertas | `User.SessionsValidAfter` + conferência a cada requisição (cache de 30 s) |
| Login e formulários públicos sofrem força bruta | limite por IP (IPv6 por /64), `Retry-After`, `RoutePolicy` |
| Uma falha na API não pode apagar o banco nem reescrever o histórico | comando `migrate` com o dono; API com usuário de privilégio mínimo (`PostgresHardening`) |
| Segredos vazam em log | corpo de e-mail só com `Users:LogEmailBody` (desenvolvimento) |
| Cadeia de suprimentos | actions fixadas por SHA, Dependabot agrupado, `dotnet list package --vulnerable` no CI |
| VMs pequenas (1 GB) | `Maximum Pool Size` na connection string, imagens montadas pelo CI (amd64 + arm64) |
| Backups que ninguém lê se o servidor vazar | `pg_dump` diário criptografado com `age` (chave pública no servidor) |
