using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Template.Application.Abstractions;
using Template.Application.Abstractions.Messaging;
using Template.Infrastructure.Dispatching;
using Template.SharedKernel;

namespace Template.Infrastructure.Persistence;

/// <summary>
/// Unit of Work sobre o EF Core:
/// 1. despacha eventos de domínio para handlers in-process (que podem enfileirar no outbox);
/// 2. incrementa a versão de todo agregado alterado — inclusive quando só uma entidade filha
///    mudou (ex.: papel atribuído), pois todo comportamento do agregado emite um evento;
/// 3. grava tudo numa única transação (agregados + outbox + inbox);
/// 4. traduz erros do driver para exceções neutras da aplicação.
/// </summary>
internal sealed class EfUnitOfWork(AppDbContext db, IServiceProvider services) : IUnitOfWork
{
    private const int MaxDispatchRounds = 10;

    public async Task SaveChangesAsync(CancellationToken ct)
    {
        var touched = await DispatchDomainEventsAsync(ct);
        BumpVersions(touched);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ConcurrencyConflictException("O registro foi alterado por outra operação. Recarregue e tente novamente.", ex);
        }
        catch (DbUpdateException ex) when (UniqueViolation.IsUniqueViolation(ex))
        {
            throw new DuplicateKeyException("Registro duplicado.", ex);
        }
    }

    private async Task<HashSet<IAggregateRoot>> DispatchDomainEventsAsync(CancellationToken ct)
    {
        var touched = new HashSet<IAggregateRoot>(ReferenceEqualityComparer.Instance);

        // Handlers podem gerar novos eventos; repete até estabilizar.
        for (var round = 0; round < MaxDispatchRounds; round++)
        {
            var events = new List<IDomainEvent>();
            foreach (var entry in db.ChangeTracker.Entries<IAggregateRoot>().ToList())
            {
                if (entry.Entity.DomainEvents.Count == 0)
                    continue;
                touched.Add(entry.Entity);
                events.AddRange(entry.Entity.DomainEvents);
                entry.Entity.ClearDomainEvents();
            }

            if (events.Count == 0)
                return touched;

            foreach (var domainEvent in events)
            {
                var handlerType = typeof(IDomainEventHandler<>).MakeGenericType(domainEvent.GetType());
                foreach (var handler in services.GetServices(handlerType))
                    await HandlerInvoker.InvokeAsync(handlerType, handler!, domainEvent, ct);
            }
        }

        throw new InvalidOperationException($"Eventos de domínio não estabilizaram após {MaxDispatchRounds} rodadas.");
    }

    private void BumpVersions(HashSet<IAggregateRoot> touched)
    {
        foreach (var entry in db.ChangeTracker.Entries<IAggregateRoot>())
        {
            var version = entry.Property(nameof(IAggregateRoot.Version));
            switch (entry.State)
            {
                case EntityState.Added:
                    version.CurrentValue = 1;
                    break;
                case EntityState.Modified:
                case EntityState.Unchanged when touched.Contains(entry.Entity):
                    // O EF usa OriginalValue no WHERE: se outro escritor mudou, 0 linhas → conflito.
                    version.CurrentValue = (int)version.OriginalValue! + 1;
                    break;
            }
        }
    }
}

/// <summary>
/// Único lugar que conhece os códigos de erro de cada driver: recurso específico de banco
/// fica confinado ao adapter (ADR-06).
/// </summary>
internal static class UniqueViolation
{
    public static bool IsUniqueViolation(DbUpdateException ex) => ex.InnerException switch
    {
        Npgsql.PostgresException pg => pg.SqlState == Npgsql.PostgresErrorCodes.UniqueViolation,
        Microsoft.Data.SqlClient.SqlException sql => sql.Number is 2601 or 2627,
        Microsoft.Data.Sqlite.SqliteException lite => lite.SqliteErrorCode == 19 && lite.SqliteExtendedErrorCode is 2067 or 1555,
        _ => false,
    };
}
