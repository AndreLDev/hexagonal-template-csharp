using Template.SharedKernel;

namespace Template.Application.Abstractions.Messaging;

// ---------- Ports de ENTRADA (driving): CQRS ----------

public interface ICommand<TResponse>;

public interface ICommandHandler<in TCommand, TResponse> where TCommand : ICommand<TResponse>
{
    Task<TResponse> Handle(TCommand command, CancellationToken ct);
}

public interface IQuery<TResponse>;

public interface IQueryHandler<in TQuery, TResponse> where TQuery : IQuery<TResponse>
{
    Task<TResponse> Handle(TQuery query, CancellationToken ct);
}

/// <summary>Dispatcher próprio (sem MediatR). Adapters primários só conhecem isto.</summary>
public interface IDispatcher
{
    Task<TResponse> Send<TResponse>(ICommand<TResponse> command, CancellationToken ct = default);
    Task<TResponse> Query<TResponse>(IQuery<TResponse> query, CancellationToken ct = default);
}

// ---------- Eventos ----------

/// <summary>Reação in-process a um evento de domínio, na MESMA transação do comando.</summary>
public interface IDomainEventHandler<in TEvent> where TEvent : IDomainEvent
{
    Task Handle(TEvent domainEvent, CancellationToken ct);
}

/// <summary>
/// Contrato público entre bounded contexts (published language): só tipos primitivos,
/// versionado no nome, nunca referencia o domínio.
/// </summary>
public interface IIntegrationEvent
{
    Guid EventId { get; }
    Guid TenantId { get; }
    DateTimeOffset OccurredAt { get; }
}

public interface IIntegrationEventHandler<in TEvent> where TEvent : IIntegrationEvent
{
    Task Handle(TEvent integrationEvent, CancellationToken ct);
}

/// <summary>Port de saída: grava o evento de integração na mesma transação do agregado.</summary>
public interface IOutbox
{
    void Enqueue(IIntegrationEvent integrationEvent);
}

/// <summary>Port de saída: garante processamento idempotente de mensagens recebidas.</summary>
public interface IInbox
{
    /// <returns><c>false</c> se a mensagem já foi processada por este consumidor.</returns>
    Task<bool> TryStartAsync(Guid messageId, string consumer, CancellationToken ct);
}

public sealed record OutgoingMessage(Guid Id, string Type, string Payload, Guid TenantId);

/// <summary>Port de saída para o transporte (memória, RabbitMQ, SQS, ...).</summary>
public interface IMessagePublisher
{
    Task PublishAsync(OutgoingMessage message, CancellationToken ct);
}
