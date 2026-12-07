using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Template.Application.Abstractions;
using Template.Application.Abstractions.Messaging;
using Template.Infrastructure;
using Template.Infrastructure.Messaging;
using Template.Infrastructure.Persistence;
using Template.Infrastructure.Services;
using Template.SharedKernel;
using Template.Users.Application;
using Template.Users.Infrastructure;
using Testcontainers.MsSql;
using Testcontainers.PostgreSql;

namespace Template.IntegrationTests;

/// <summary>Um banco de testes por provedor. Postgres/SQL Server sobem via Docker (Testcontainers).</summary>
public interface IDatabaseFixture
{
    DatabaseProvider Provider { get; }
    bool Available { get; }
    string SkipReason { get; }

    /// <summary>Connection string para um banco NOVO e vazio (isolamento por teste).</summary>
    string NewDatabase();
}

public sealed class SqliteFixture : IDatabaseFixture
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "template-tests", Guid.NewGuid().ToString("N"));

    public DatabaseProvider Provider => DatabaseProvider.Sqlite;
    public bool Available => true;
    public string SkipReason => string.Empty;

    public string NewDatabase()
    {
        Directory.CreateDirectory(_dir);
        return $"Data Source={Path.Combine(_dir, Guid.NewGuid().ToString("N"))}.db;Pooling=False";
    }
}

public abstract class ContainerFixture : IDatabaseFixture, IAsyncLifetime
{
    private string? _baseConnectionString;

    public abstract DatabaseProvider Provider { get; }
    public bool Available => _baseConnectionString is not null;
    public string SkipReason { get; private set; } = string.Empty;

    protected abstract Task<string> StartAsync();
    protected abstract string WithDatabase(string baseConnectionString, string database);
    protected abstract ValueTask StopAsync();

    public async ValueTask InitializeAsync()
    {
        try
        {
            _baseConnectionString = await StartAsync();
        }
        catch (Exception ex)
        {
            SkipReason = $"{Provider} indisponível (Docker não está rodando?): {ex.GetType().Name}: {ex.Message}";
        }
    }

    public string NewDatabase() => WithDatabase(_baseConnectionString!, "t" + Guid.NewGuid().ToString("N")[..12]);

    public async ValueTask DisposeAsync()
    {
        if (Available)
            await StopAsync();
    }
}

public sealed class PostgresFixture : ContainerFixture
{
    private PostgreSqlContainer? _container;
    public override DatabaseProvider Provider => DatabaseProvider.Postgres;

    protected override async Task<string> StartAsync()
    {
        _container = new PostgreSqlBuilder("postgres:17-alpine").Build();
        await _container.StartAsync();
        return _container.GetConnectionString();
    }

    protected override string WithDatabase(string cs, string db) =>
        new Npgsql.NpgsqlConnectionStringBuilder(cs) { Database = db }.ConnectionString;

    protected override ValueTask StopAsync() => _container!.DisposeAsync();
}

public sealed class SqlServerFixture : ContainerFixture
{
    private MsSqlContainer? _container;
    public override DatabaseProvider Provider => DatabaseProvider.SqlServer;

    protected override async Task<string> StartAsync()
    {
        _container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();
        await _container.StartAsync();
        return _container.GetConnectionString();
    }

    protected override string WithDatabase(string cs, string db) =>
        new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(cs) { InitialCatalog = db }.ConnectionString;

    protected override ValueTask StopAsync() => _container!.DisposeAsync();
}

public sealed class FakeClock : IClock
{
    // Com microssegundos: prova que a normalização portável não perde precisão útil.
    public DateTimeOffset UtcNow { get; set; } = new DateTimeOffset(2026, 12, 1, 12, 30, 45, TimeSpan.Zero).AddTicks(1_234_560);

    public void Advance(TimeSpan by) => UtcNow = UtcNow.Add(by);
}

/// <summary>Adapter de e-mail de teste: guarda as mensagens para inspeção.</summary>
public sealed class CapturingEmailSender : IEmailSender
{
    public ConcurrentQueue<EmailMessage> Sent { get; } = new();

    public Task SendAsync(EmailMessage message, CancellationToken ct)
    {
        Sent.Enqueue(message);
        return Task.CompletedTask;
    }

    /// <summary>Extrai o código enviado no último e-mail para o destinatário.</summary>
    public string LastTokenFor(string email) =>
        Sent.Last(m => m.To == email).Body.Split(' ').Last();
}

/// <summary>A aplicação real (mesma DI da API), sem HTTP, apontando para o banco escolhido.</summary>
public sealed class TestApp : IAsyncDisposable
{
    private readonly ServiceProvider _services;

    private TestApp(ServiceProvider services, DatabaseProvider provider, string connectionString)
    {
        _services = services;
        Provider = provider;
        ConnectionString = connectionString;
    }

    public DatabaseProvider Provider { get; }
    public string ConnectionString { get; }
    public FakeClock Clock => (FakeClock)_services.GetRequiredService<IClock>();
    public CapturingEmailSender Email => (CapturingEmailSender)_services.GetRequiredService<IEmailSender>();

    public static async Task<TestApp> StartAsync(DatabaseProvider provider, string connectionString)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        // Substituições de teste registradas ANTES: o módulo usa TryAdd e respeita.
        services.AddSingleton<IEmailSender, CapturingEmailSender>();
        services.AddTemplateInfrastructure(
            new DatabaseOptions { Provider = provider, ConnectionString = connectionString },
            new UsersModule(passwordHashIterations: 1_000));
        services.AddSingleton<IClock>(new FakeClock());

        var app = new TestApp(services.BuildServiceProvider(validateScopes: true), provider, connectionString);
        await app.InScope(null, sp => sp.GetRequiredService<AppDbContext>().Database.MigrateAsync());
        return app;
    }

    public Task InScope(Guid? tenant, Func<IServiceProvider, Task> action) =>
        InScope<object?>(tenant, async sp => { await action(sp); return null; });

    /// <param name="as">Quem está pedindo. Padrão: a própria aplicação (pode tudo), para preparar os cenários.</param>
    public async Task<T> InScope<T>(Guid? tenant, Func<IServiceProvider, Task<T>> action, Requester? @as = null)
    {
        await using var scope = _services.CreateAsyncScope();
        if (tenant is { } id)
            scope.ServiceProvider.GetRequiredService<TenantContext>().Set(new TenantId(id));
        scope.ServiceProvider.GetRequiredService<RequesterContext>().Set(@as ?? Requester.System());
        return await action(scope.ServiceProvider);
    }

    public Task<T> Send<T>(Guid tenant, ICommand<T> command) =>
        InScope(tenant, sp => sp.GetRequiredService<IDispatcher>().Send(command));

    public Task<T> Query<T>(Guid tenant, IQuery<T> query) =>
        InScope(tenant, sp => sp.GetRequiredService<IDispatcher>().Query(query));

    /// <summary>Como <see cref="Send{T}"/>, mas pedido por <paramref name="requester"/> (testes de permissão).</summary>
    public Task<T> SendAs<T>(Requester requester, Guid tenant, ICommand<T> command) =>
        InScope(tenant, sp => sp.GetRequiredService<IDispatcher>().Send(command), requester);

    public Task<T> QueryAs<T>(Requester requester, Guid tenant, IQuery<T> query) =>
        InScope(tenant, sp => sp.GetRequiredService<IDispatcher>().Query(query), requester);

    public Task<int> DispatchOutboxAsync() =>
        InScope(null, sp => sp.GetRequiredService<OutboxDispatcher>().DispatchPendingAsync());

    /// <summary>Cadastra, entrega o e-mail (outbox) e verifica: devolve um usuário ativo.</summary>
    public async Task<Guid> RegisterActiveUserAsync(Guid tenant, string email, string password = "SenhaForte123", string name = "Usuário Teste")
    {
        var id = (await Send(tenant, new RegisterUserCommand(email, name, password))).Value;
        await DispatchOutboxAsync();
        var verified = await Send(tenant, new VerifyEmailCommand(email, Email.LastTokenFor(email)));
        Assert.True(verified.IsSuccess, verified.IsFailure ? verified.Error.Message : null);
        return id;
    }

    public ValueTask DisposeAsync() => _services.DisposeAsync();
}
