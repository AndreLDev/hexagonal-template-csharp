using Template.Application.Abstractions;
using Template.SharedKernel;

namespace Template.Infrastructure.Services;

/// <summary>Relógio do sistema, truncado em µs para ser idêntico em qualquer banco.</summary>
public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow
    {
        get
        {
            var now = DateTimeOffset.UtcNow;
            return now.AddTicks(-(now.Ticks % 10));
        }
    }
}

/// <summary>UUID v7: ordenável por tempo (bom para índices) e gerado na aplicação.</summary>
public sealed class UuidV7IdGenerator : IIdGenerator
{
    public Guid NewId() => Guid.CreateVersion7();
}

/// <summary>
/// Quem está pedindo, no escopo atual. Definido pelo adapter de entrada; sem definição, é
/// <see cref="Requester.Anonymous"/> (nunca "pode tudo" por esquecimento).
/// </summary>
public sealed class RequesterContext : IRequesterContext
{
    public Requester Current { get; private set; } = Requester.Anonymous;

    public void Set(Requester requester) => Current = requester;
}

/// <summary>Tenant do escopo atual. Definido pelo adapter de entrada (HTTP, consumidor de fila).</summary>
public sealed class TenantContext : ITenantContext
{
    private TenantId? _tenantId;

    public bool HasTenant => _tenantId is not null;
    public TenantId TenantId => _tenantId ?? throw new MissingTenantException();

    public void Set(TenantId tenantId)
    {
        if (tenantId.Value == Guid.Empty)
            throw new ArgumentException("Tenant inválido.", nameof(tenantId));
        _tenantId = tenantId;
    }
}
