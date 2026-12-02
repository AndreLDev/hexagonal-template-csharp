using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Template.Application.Abstractions;
using Template.Application.Abstractions.Messaging;
using Template.Infrastructure.Dispatching;
using Template.Infrastructure.Persistence;
using Template.Infrastructure.Services;
using Template.SharedKernel;

namespace Template.Infrastructure.Messaging;

/// <summary>Nome estável (versionado) ↔ tipo CLR. O nome é o contrato; o tipo pode mudar.</summary>
public sealed class IntegrationEventRegistry
{
    private readonly Dictionary<string, Type> _byName = new(StringComparer.Ordinal);
    private readonly Dictionary<Type, string> _byType = [];

    public void Register<T>(string name) where T : IIntegrationEvent
    {
        _byName[name] = typeof(T);
        _byType[typeof(T)] = name;
    }

    public string NameOf(Type type) =>
        _byType.TryGetValue(type, out var name) ? name : throw new InvalidOperationException($"Evento {type.Name} não registrado.");

    public Type TypeOf(string name) =>
        _byName.TryGetValue(name, out var type) ? type : throw new InvalidOperationException($"Evento '{name}' não registrado.");
}

/// <summary>
/// Adapter de transporte em memória (monólito modular). Trocar por RabbitMQ/SQS/NATS
/// é implementar <see cref="IMessagePublisher"/> + um consumidor que faça o mesmo despacho.
/// Cada handler roda no próprio escopo (própria transação), com o tenant da mensagem.
/// </summary>
internal sealed class InMemoryMessageBus(IServiceScopeFactory scopes, IntegrationEventRegistry registry) : IMessagePublisher
{
    public async Task PublishAsync(OutgoingMessage message, CancellationToken ct)
    {
        var eventType = registry.TypeOf(message.Type);
        var integrationEvent = JsonSerializer.Deserialize(message.Payload, eventType)
            ?? throw new InvalidOperationException($"Payload inválido para '{message.Type}'.");
        var handlerType = typeof(IIntegrationEventHandler<>).MakeGenericType(eventType);

        int handlerCount;
        await using (var probe = scopes.CreateAsyncScope())
            handlerCount = probe.ServiceProvider.GetServices(handlerType).Count();

        for (var i = 0; i < handlerCount; i++)
        {
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<TenantContext>().Set(new TenantId(message.TenantId));
            var handler = scope.ServiceProvider.GetServices(handlerType).ElementAt(i)!;
            await HandlerInvoker.InvokeAsync(handlerType, handler, integrationEvent, ct);
        }
    }
}

/// <summary>Lê o outbox e publica. Falhas ficam registradas e são reprocessadas (at-least-once).</summary>
public sealed class OutboxDispatcher(AppDbContext db, IMessagePublisher publisher, IClock clock, ILogger<OutboxDispatcher> logger)
{
    public const int MaxAttempts = 10;

    public async Task<int> DispatchPendingAsync(int batchSize = 50, CancellationToken ct = default)
    {
        var pending = await db.Set<OutboxMessage>()
            .Where(m => m.ProcessedAt == null && m.Attempts < MaxAttempts)
            .OrderBy(m => m.OccurredAt)
            .Take(batchSize)
            .ToListAsync(ct);

        var published = 0;
        foreach (var message in pending)
        {
            try
            {
                await publisher.PublishAsync(new OutgoingMessage(message.Id, message.Type, message.Payload, message.TenantId), ct);
                message.MarkProcessed(clock.UtcNow);
                published++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Falha ao publicar mensagem {MessageId} ({Type})", message.Id, message.Type);
                message.MarkFailed(ex.Message);
            }
        }

        await db.SaveChangesAsync(ct);
        return published;
    }
}

internal sealed class OutboxProcessor(IServiceScopeFactory scopes, ILogger<OutboxProcessor> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<OutboxDispatcher>().DispatchPendingAsync(ct: stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Erro no processamento do outbox");
            }
        }
    }
}
