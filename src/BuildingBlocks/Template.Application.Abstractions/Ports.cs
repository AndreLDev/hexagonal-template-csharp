using Template.SharedKernel;

namespace Template.Application.Abstractions;

/// <summary>Fronteira transacional: despacha eventos de domínio e persiste tudo atomicamente.</summary>
public interface IUnitOfWork
{
    /// <exception cref="ConcurrencyConflictException">Outro escritor alterou o agregado.</exception>
    Task SaveChangesAsync(CancellationToken ct);
}

public sealed class ConcurrencyConflictException(string message, Exception? inner = null)
    : Exception(message, inner);

/// <summary>
/// Violação de unicidade detectada pelo banco (ex.: dois cadastros simultâneos com o mesmo e-mail).
/// Cada adapter traduz o código de erro do seu driver para esta exceção neutra.
/// </summary>
public sealed class DuplicateKeyException(string message, Exception? inner = null)
    : Exception(message, inner);

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int Total);

/// <summary>Relógio como port: testes controlam o tempo.</summary>
public interface IClock
{
    DateTimeOffset UtcNow { get; }
}

/// <summary>IDs gerados pela aplicação (UUID v7), nunca pelo banco: dados migram 1:1 entre bancos.</summary>
public interface IIdGenerator
{
    Guid NewId();
}

public interface ITenantContext
{
    bool HasTenant { get; }

    /// <exception cref="MissingTenantException">Nenhum tenant definido no escopo atual.</exception>
    TenantId TenantId { get; }
}

public sealed class MissingTenantException() : Exception("Nenhum tenant definido para a operação atual.");
