using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Template.Application.Abstractions;
using Template.Application.Abstractions.Messaging;
using Template.Infrastructure.Persistence;

namespace Template.Infrastructure.Messaging;

public sealed class OutboxMessage
{
    private OutboxMessage() { }

    public Guid Id { get; private set; }
    public string Type { get; private set; } = default!;
    public string Payload { get; private set; } = default!;
    public Guid TenantId { get; private set; }
    public DateTimeOffset OccurredAt { get; private set; }
    public DateTimeOffset? ProcessedAt { get; private set; }
    public int Attempts { get; private set; }
    public string? LastError { get; private set; }

    public static OutboxMessage From(IIntegrationEvent e, string type) => new()
    {
        Id = e.EventId,
        Type = type,
        Payload = JsonSerializer.Serialize(e, e.GetType()),
        TenantId = e.TenantId,
        OccurredAt = e.OccurredAt,
    };

    public void MarkProcessed(DateTimeOffset at)
    {
        ProcessedAt = at;
        LastError = null;
    }

    public void MarkFailed(string error)
    {
        Attempts++;
        LastError = error.Length > 2000 ? error[..2000] : error;
    }
}

public sealed class InboxMessage
{
    private InboxMessage() { }

    public InboxMessage(Guid messageId, string consumer, DateTimeOffset processedAt)
    {
        MessageId = messageId;
        Consumer = consumer;
        ProcessedAt = processedAt;
    }

    public Guid MessageId { get; private set; }
    public string Consumer { get; private set; } = default!;
    public DateTimeOffset ProcessedAt { get; private set; }
}

internal sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> b)
    {
        b.ToTable("infra_outbox");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Type).HasMaxLength(200).IsRequired();
        b.Property(x => x.Payload).IsRequired();
        b.Property(x => x.LastError).HasMaxLength(2000);
        b.HasIndex(x => new { x.ProcessedAt, x.OccurredAt });
    }
}

internal sealed class InboxMessageConfiguration : IEntityTypeConfiguration<InboxMessage>
{
    public void Configure(EntityTypeBuilder<InboxMessage> b)
    {
        b.ToTable("infra_inbox");
        b.HasKey(x => new { x.MessageId, x.Consumer });
        b.Property(x => x.Consumer).HasMaxLength(200);
    }
}

internal sealed class EfOutbox(AppDbContext db, IntegrationEventRegistry registry) : IOutbox
{
    public void Enqueue(IIntegrationEvent integrationEvent) =>
        db.Set<OutboxMessage>().Add(OutboxMessage.From(integrationEvent, registry.NameOf(integrationEvent.GetType())));
}

internal sealed class EfInbox(AppDbContext db, IClock clock) : IInbox
{
    public async Task<bool> TryStartAsync(Guid messageId, string consumer, CancellationToken ct)
    {
        var alreadyProcessed = await db.Set<InboxMessage>()
            .AnyAsync(m => m.MessageId == messageId && m.Consumer == consumer, ct);
        if (alreadyProcessed)
            return false;

        // Gravado junto com o trabalho do handler (mesma Unit of Work). A PK composta
        // protege contra corrida entre duas entregas simultâneas.
        db.Set<InboxMessage>().Add(new InboxMessage(messageId, consumer, clock.UtcNow));
        return true;
    }
}
