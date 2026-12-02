namespace Template.SharedKernel;

/// <summary>Fato ocorrido dentro de um agregado. Interno ao bounded context.</summary>
public interface IDomainEvent
{
    DateTimeOffset OccurredAt { get; }
}

public interface IAggregateRoot
{
    /// <summary>Versão para concorrência otimista. Incrementada pela Unit of Work.</summary>
    int Version { get; }
    IReadOnlyCollection<IDomainEvent> DomainEvents { get; }
    void ClearDomainEvents();
}

/// <summary>Raiz de agregado: fronteira de consistência transacional.</summary>
public abstract class AggregateRoot<TId> : IAggregateRoot where TId : struct
{
    private readonly List<IDomainEvent> _domainEvents = [];

    protected AggregateRoot(TId id) => Id = id;

    // Exigido por adapters de persistência para materializar o objeto.
    protected AggregateRoot() { }

    public TId Id { get; private set; }
    public int Version { get; private set; }
    public IReadOnlyCollection<IDomainEvent> DomainEvents => _domainEvents.AsReadOnly();

    protected void Raise(IDomainEvent domainEvent) => _domainEvents.Add(domainEvent);
    public void ClearDomainEvents() => _domainEvents.Clear();
}

/// <summary>Todo agregado multi-tenant implementa. O adapter aplica o filtro global.</summary>
public interface ITenantOwned
{
    TenantId TenantId { get; }
}

public readonly record struct TenantId(Guid Value)
{
    public override string ToString() => Value.ToString();
}
