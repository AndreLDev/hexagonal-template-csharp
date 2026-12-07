using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Template.Application.Abstractions;
using Template.Application.Abstractions.Messaging;
using Template.Composition;
using Template.DataMigrator;
using Template.Infrastructure.Messaging;
using Template.Infrastructure.Persistence;
using Template.SharedKernel;
using Template.Users.Application;
using Template.Users.Domain;

namespace Template.IntegrationTests;

/// <summary>
/// SUÍTE DE CONTRATO: o mesmo conjunto de testes roda contra TODO provedor de banco.
/// Um provedor novo só é aceito se passar aqui — é isso que torna o banco trocável.
/// </summary>
public abstract class PersistenceContractTests<TFixture>(TFixture fixture) where TFixture : IDatabaseFixture
{
    private static readonly Guid TenantA = Guid.Parse("0193a000-0000-7000-8000-00000000000a");
    private static readonly Guid TenantB = Guid.Parse("0193a000-0000-7000-8000-00000000000b");

    private async Task<TestApp> StartAsync()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        return await TestApp.StartAsync(fixture.Provider, fixture.NewDatabase());
    }

    [Fact]
    public async Task Fluxo_completo_cadastro_email_verificacao_login()
    {
        await using var app = await StartAsync();
        var created = app.Clock.UtcNow;

        var id = (await app.Send(TenantA, new RegisterUserCommand(" Ana@Exemplo.com ", "Ana Souza", "SenhaForte123"))).Value;

        // Pendente: não loga, e o e-mail só sai quando o outbox é processado (consistência eventual).
        Assert.Equal(UserErrors.NotVerified, (await app.Send(TenantA, new LoginCommand("ana@exemplo.com", "SenhaForte123"))).Error);
        Assert.Empty(app.Email.Sent);
        Assert.Equal(1, await app.DispatchOutboxAsync());

        var token = app.Email.LastTokenFor("ana@exemplo.com");
        Assert.True((await app.Send(TenantA, new VerifyEmailCommand("ana@exemplo.com", token))).IsSuccess);
        Assert.Equal(id, (await app.Send(TenantA, new LoginCommand("ANA@exemplo.com", "SenhaForte123"))).Value);

        var dto = (await app.Query(TenantA, new GetUserQuery(id))).Value;
        Assert.Equal("ana@exemplo.com", dto.Email);
        Assert.Equal("Ana Souza", dto.Name);
        Assert.Equal("Active", dto.Status);
        Assert.Equal(created, dto.CreatedAt);
        Assert.Equal(app.Clock.UtcNow, dto.LastLoginAt);
    }

    [Fact]
    public async Task Email_e_unico_por_tenant_mas_pode_repetir_em_outro_tenant()
    {
        await using var app = await StartAsync();
        Assert.True((await app.Send(TenantA, new RegisterUserCommand("dup@exemplo.com", "Um", "SenhaForte123"))).IsSuccess);
        Assert.Equal(UserErrors.EmailAlreadyInUse, (await app.Send(TenantA, new RegisterUserCommand("DUP@exemplo.com", "Dois", "SenhaForte123"))).Error);
        Assert.True((await app.Send(TenantB, new RegisterUserCommand("dup@exemplo.com", "Três", "SenhaForte123"))).IsSuccess);
    }

    [Fact]
    public async Task Indice_unico_do_banco_vira_DuplicateKeyException_neutra()
    {
        await using var app = await StartAsync();
        await app.Send(TenantA, new CreateRoleCommand("admin", null));

        // Pula a checagem do handler e grava direto: quem barra é o banco, traduzido pelo adapter.
        await Assert.ThrowsAsync<DuplicateKeyException>(() => app.InScope(TenantA, async sp =>
        {
            sp.GetRequiredService<IRoleRepository>().Add(Role.Create(new RoleId(Guid.NewGuid()), new TenantId(TenantA), "admin", null, app.Clock.UtcNow).Value);
            await sp.GetRequiredService<IUnitOfWork>().SaveChangesAsync(default);
        }));
    }

    [Fact]
    public async Task Bloqueio_por_tentativas_persiste_entre_requisicoes()
    {
        await using var app = await StartAsync();
        await app.RegisterActiveUserAsync(TenantA, "bob@exemplo.com");

        for (var i = 0; i < User.MaxFailedLogins; i++)
            Assert.Equal(UserErrors.InvalidCredentials, (await app.Send(TenantA, new LoginCommand("bob@exemplo.com", "errada"))).Error);

        Assert.Equal("user.locked", (await app.Send(TenantA, new LoginCommand("bob@exemplo.com", "SenhaForte123"))).Error.Code);
        app.Clock.Advance(User.LockoutDuration + TimeSpan.FromSeconds(1));
        Assert.True((await app.Send(TenantA, new LoginCommand("bob@exemplo.com", "SenhaForte123"))).IsSuccess);
    }

    [Fact]
    public async Task Reset_de_senha_por_email_sem_revelar_existencia()
    {
        await using var app = await StartAsync();
        await app.RegisterActiveUserAsync(TenantA, "carla@exemplo.com");

        // E-mail inexistente: mesma resposta, nenhum e-mail enviado.
        var before = app.Email.Sent.Count;
        Assert.True((await app.Send(TenantA, new RequestPasswordResetCommand("ninguem@exemplo.com"))).IsSuccess);
        Assert.True((await app.Send(TenantA, new RequestPasswordResetCommand("carla@exemplo.com"))).IsSuccess);
        await app.DispatchOutboxAsync();
        Assert.Equal(before + 1, app.Email.Sent.Count);

        var token = app.Email.LastTokenFor("carla@exemplo.com");
        Assert.True((await app.Send(TenantA, new ResetPasswordCommand("carla@exemplo.com", token, "NovaSenha456"))).IsSuccess);
        Assert.Equal(UserErrors.InvalidToken, (await app.Send(TenantA, new ResetPasswordCommand("carla@exemplo.com", token, "OutraSenha789"))).Error);

        Assert.True((await app.Send(TenantA, new LoginCommand("carla@exemplo.com", "NovaSenha456"))).IsSuccess);
        Assert.Equal(UserErrors.InvalidCredentials, (await app.Send(TenantA, new LoginCommand("carla@exemplo.com", "SenhaForte123"))).Error);
    }

    [Fact]
    public async Task Papeis_sao_atribuidos_revogados_e_aparecem_na_consulta()
    {
        await using var app = await StartAsync();
        var userId = await app.RegisterActiveUserAsync(TenantA, "dani@exemplo.com");
        var admin = (await app.Send(TenantA, new CreateRoleCommand("Admin", "Acesso total"))).Value;
        var finance = (await app.Send(TenantA, new CreateRoleCommand("financeiro", null))).Value;
        Assert.Equal(RoleErrors.NameAlreadyInUse, (await app.Send(TenantA, new CreateRoleCommand("ADMIN", null))).Error);

        await app.Send(TenantA, new AssignRoleCommand(userId, admin));
        await app.Send(TenantA, new AssignRoleCommand(userId, finance));
        Assert.Equal(UserErrors.RoleAlreadyAssigned, (await app.Send(TenantA, new AssignRoleCommand(userId, admin))).Error);
        Assert.Equal(["admin", "financeiro"], (await app.Query(TenantA, new GetUserQuery(userId))).Value.Roles);

        await app.Send(TenantA, new RevokeRoleCommand(userId, admin));
        var dto = (await app.Query(TenantA, new GetUserQuery(userId))).Value;
        Assert.Equal(["financeiro"], dto.Roles);
        Assert.True(dto.Version > 1, "Mudar só a entidade filha também incrementa a versão do agregado.");
    }

    [Fact]
    public async Task Conflito_de_concorrencia_e_detectado()
    {
        await using var app = await StartAsync();
        var id = await app.RegisterActiveUserAsync(TenantA, "eva@exemplo.com");

        await app.InScope(TenantA, async first =>
        {
            // Dois administradores abrem o mesmo usuário ao mesmo tempo.
            var userA = (await first.GetRequiredService<IUserRepository>().GetByIdAsync(new UserId(id), default))!;

            await app.InScope(TenantA, async second =>
            {
                var userB = (await second.GetRequiredService<IUserRepository>().GetByIdAsync(new UserId(id), default))!;
                userB.Rename("Eva Lima", app.Clock.UtcNow);
                await second.GetRequiredService<IUnitOfWork>().SaveChangesAsync(default);
            });

            userA.Deactivate(app.Clock.UtcNow);
            await Assert.ThrowsAsync<ConcurrencyConflictException>(
                () => first.GetRequiredService<IUnitOfWork>().SaveChangesAsync(default));
        });
    }

    [Fact]
    public async Task Tenant_nao_enxerga_dados_de_outro_tenant()
    {
        await using var app = await StartAsync();
        var id = (await app.Send(TenantA, new RegisterUserCommand("fabio@exemplo.com", "Fábio", "SenhaForte123"))).Value;

        Assert.Equal(1, (await app.Query(TenantA, new ListUsersQuery())).Value.Total);
        Assert.Equal(0, (await app.Query(TenantB, new ListUsersQuery())).Value.Total);
        Assert.Equal(ErrorType.NotFound, (await app.Query(TenantB, new GetUserQuery(id))).Error.Type);
        Assert.Equal(UserErrors.InvalidCredentials, (await app.Send(TenantB, new LoginCommand("fabio@exemplo.com", "SenhaForte123"))).Error);
    }

    [Fact]
    public async Task Listagem_pagina_e_busca_sem_diferenciar_maiusculas()
    {
        await using var app = await StartAsync();
        foreach (var name in new[] { "Ana Paula", "Bruno", "Carlos", "Mariana", "Paulo" })
            await app.Send(TenantA, new RegisterUserCommand($"{name.Replace(" ", "").ToLowerInvariant()}@exemplo.com", name, "SenhaForte123"));

        var page2 = await app.Query(TenantA, new ListUsersQuery(Page: 2, PageSize: 2));
        Assert.Equal(5, page2.Value.Total);
        Assert.Equal(["Carlos", "Mariana"], page2.Value.Items.Select(u => u.Name));

        var search = await app.Query(TenantA, new ListUsersQuery(Search: "PAUL"));
        Assert.Equal(["Ana Paula", "Paulo"], search.Value.Items.Select(u => u.Name));
    }

    [Fact]
    public async Task Entrega_duplicada_do_outbox_nao_envia_email_duas_vezes()
    {
        await using var app = await StartAsync();
        await app.Send(TenantA, new RegisterUserCommand("gil@exemplo.com", "Gil", "SenhaForte123"));
        await app.DispatchOutboxAsync();

        var message = await app.InScope(null, sp => sp.GetRequiredService<AppDbContext>().Set<OutboxMessage>().SingleAsync());
        await app.InScope(null, sp => sp.GetRequiredService<IMessagePublisher>()
            .PublishAsync(new OutgoingMessage(message.Id, message.Type, message.Payload, message.TenantId), default));

        Assert.Single(app.Email.Sent);
    }

    [Fact]
    public async Task Dados_migram_de_SQLite_para_este_provedor_sem_perdas()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        // Origem: SQLite com 2 tenants, usuários em vários estados, papéis, tokens, outbox e inbox.
        await using var source = await TestApp.StartAsync(DatabaseProvider.Sqlite, new SqliteFixture().NewDatabase());
        foreach (var tenant in new[] { TenantA, TenantB })
        {
            var role = (await source.Send(tenant, new CreateRoleCommand("admin", "Administração"))).Value;
            for (var i = 0; i < 3; i++)
            {
                var id = await source.RegisterActiveUserAsync(tenant, $"user{i}@exemplo.com", name: $"Usuário {i} ção/ü");
                await source.Send(tenant, new AssignRoleCommand(id, role));
                source.Clock.Advance(TimeSpan.FromTicks(1_234_560));
            }
            await source.Send(tenant, new RegisterUserCommand("pendente@exemplo.com", "Pendente", "SenhaForte123"));
        }
        await source.DispatchOutboxAsync();

        await using var sourceDb = ModuleCatalog.CreateContext(DatabaseProvider.Sqlite, source.ConnectionString);
        await using var targetDb = ModuleCatalog.CreateContext(fixture.Provider, fixture.NewDatabase());
        var report = await new DatabaseCopier().CopyAsync(sourceDb, targetDb);

        Assert.True(report.Success, string.Join("\n", report.Tables));
        Assert.Contains(report.Tables, t => t.Table == "users_user" && t.TargetCount == 8);
        Assert.Contains(report.Tables, t => t.Table == "users_user_role" && t.TargetCount == 6);
        Assert.Contains(report.Tables, t => t.Table == "users_user_token" && t.TargetCount == 8);

        // A aplicação funciona normalmente no banco novo (login com a senha migrada).
        await using var migrated = await TestApp.StartAsync(fixture.Provider, targetDb.Database.GetConnectionString()!);
        Assert.True((await migrated.Send(TenantA, new LoginCommand("user0@exemplo.com", "SenhaForte123"))).IsSuccess);
    }

    // ---------- Autorização (nos casos de uso, não no HTTP) ----------

    [Fact]
    public async Task So_o_admin_gerencia_usuarios_e_papeis()
    {
        await using var app = await StartAsync();
        var alice = await app.RegisterActiveUserAsync(TenantA, "alice@exemplo.com", name: "Alice");
        var bob = await app.RegisterActiveUserAsync(TenantA, "bob@exemplo.com", name: "Bob");
        var member = new Requester(alice, ["suporte"]);
        var admin = new Requester(bob, [Roles.Admin]);

        // Ninguém autenticado: 401, não 403.
        Assert.Equal(AuthErrors.Required, (await app.QueryAs(Requester.Anonymous, TenantA, new ListUsersQuery())).Error);

        // Quem não é admin: só os próprios dados.
        Assert.True((await app.QueryAs(member, TenantA, new GetUserQuery(alice))).IsSuccess);
        Assert.True((await app.SendAs(member, TenantA, new RenameUserCommand(alice, "Alice Souza"))).IsSuccess);
        Assert.Equal(AuthErrors.Forbidden, (await app.QueryAs(member, TenantA, new GetUserQuery(bob))).Error);
        Assert.Equal(AuthErrors.Forbidden, (await app.SendAs(member, TenantA, new RenameUserCommand(bob, "Outro"))).Error);
        Assert.Equal(AuthErrors.Forbidden, (await app.QueryAs(member, TenantA, new ListUsersQuery())).Error);
        Assert.Equal(AuthErrors.Forbidden, (await app.QueryAs(member, TenantA, new ListRolesQuery())).Error);
        Assert.Equal(AuthErrors.Forbidden, (await app.SendAs(member, TenantA, new DeactivateUserCommand(bob))).Error);
        Assert.Equal(AuthErrors.Forbidden, (await app.SendAs(member, TenantA, new CreateRoleCommand("auditoria", null))).Error);

        // Admin: gerencia todos, mas não desativa a si mesmo (não fica sem administrador por engano).
        var role = (await app.SendAs(admin, TenantA, new CreateRoleCommand("auditoria", null))).Value;
        Assert.True((await app.SendAs(admin, TenantA, new AssignRoleCommand(alice, role))).IsSuccess);
        Assert.Equal(2, (await app.QueryAs(admin, TenantA, new ListUsersQuery())).Value.Total);
        Assert.Equal(UserErrors.CannotDeactivateSelf, (await app.SendAs(admin, TenantA, new DeactivateUserCommand(bob))).Error);
        Assert.True((await app.SendAs(admin, TenantA, new DeactivateUserCommand(alice))).IsSuccess);

        // Conta criada pelo admin já nasce verificada e com o papel (sem e-mail de verificação).
        var sent = app.Email.Sent.Count;
        var carol = (await app.SendAs(admin, TenantA, new CreateMemberCommand("carol@exemplo.com", "Carol", "SenhaForte123", "suporte"))).Value;
        Assert.Equal(["suporte"], (await app.QueryAs(admin, TenantA, new GetUserQuery(carol))).Value.Roles);
        Assert.True((await app.Send(TenantA, new LoginCommand("carol@exemplo.com", "SenhaForte123"))).IsSuccess);
        await app.DispatchOutboxAsync();
        Assert.Equal(sent, app.Email.Sent.Count);
        Assert.Equal(AuthErrors.Forbidden, (await app.SendAs(member, TenantA, new CreateMemberCommand("dan@exemplo.com", "Dan", "SenhaForte123", "suporte"))).Error);
    }

    [Fact]
    public async Task Sessoes_antigas_caem_ao_trocar_senha_desativar_ou_perder_papel()
    {
        await using var app = await StartAsync();
        var gil = await app.RegisterActiveUserAsync(TenantA, "gil@exemplo.com", name: "Gil");
        var role = (await app.Send(TenantA, new CreateRoleCommand("vendas", null))).Value;
        await app.Send(TenantA, new AssignRoleCommand(gil, role));
        var oldToken = app.Clock.UtcNow.ToUnixTimeSeconds();
        Assert.Equal(["vendas"], await app.Query(TenantA, new SessionRolesQuery(gil, oldToken)));

        // Trocou a senha: o token de antes deixa de valer; um login novo vale.
        app.Clock.Advance(TimeSpan.FromSeconds(5));
        var me = new Requester(gil, ["vendas"]);
        Assert.True((await app.SendAs(me, TenantA, new ChangePasswordCommand("SenhaForte123", "NovaSenha456"))).IsSuccess);
        Assert.Null(await app.Query(TenantA, new SessionRolesQuery(gil, oldToken)));
        var newToken = app.Clock.UtcNow.ToUnixTimeSeconds();
        Assert.NotNull(await app.Query(TenantA, new SessionRolesQuery(gil, newToken)));

        // Perdeu o papel: a sessão cai (os papéis do token não valem mais).
        app.Clock.Advance(TimeSpan.FromSeconds(5));
        await app.Send(TenantA, new RevokeRoleCommand(gil, role));
        Assert.Null(await app.Query(TenantA, new SessionRolesQuery(gil, newToken)));
        var afterRevoke = app.Clock.UtcNow.ToUnixTimeSeconds();
        Assert.Equal([], await app.Query(TenantA, new SessionRolesQuery(gil, afterRevoke)) ?? ["nulo"]);

        // Desativado: nenhuma sessão vale. Usuário inexistente também não.
        await app.Send(TenantA, new DeactivateUserCommand(gil));
        Assert.Null(await app.Query(TenantA, new SessionRolesQuery(gil, afterRevoke + 60)));
        Assert.Null(await app.Query(TenantA, new SessionRolesQuery(Guid.NewGuid(), afterRevoke)));
    }
}

public sealed class SqliteContractTests(SqliteFixture f) : PersistenceContractTests<SqliteFixture>(f), IClassFixture<SqliteFixture>;

public sealed class PostgresContractTests(PostgresFixture f) : PersistenceContractTests<PostgresFixture>(f), IClassFixture<PostgresFixture>;

public sealed class SqlServerContractTests(SqlServerFixture f) : PersistenceContractTests<SqlServerFixture>(f), IClassFixture<SqlServerFixture>;
