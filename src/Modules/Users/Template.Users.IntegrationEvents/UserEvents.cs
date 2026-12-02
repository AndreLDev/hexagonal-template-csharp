using Template.Application.Abstractions.Messaging;

namespace Template.Users.IntegrationEvents;

// Contratos públicos: só primitivos, versionados no nome. Mudança incompatível = v2.
//
// ATENÇÃO (trade-off do template): os tokens de verificação/reset viajam no payload para o
// handler que envia o e-mail, e portanto ficam gravados no outbox. Eles expiram rápido e
// o banco guarda só o hash no usuário. Em produção, considere criptografar o payload do
// outbox ou expurgar mensagens processadas.

public sealed record UserRegisteredIntegrationEvent(
    Guid EventId, Guid TenantId, DateTimeOffset OccurredAt,
    Guid UserId, string Email, string Name, string VerificationToken) : IIntegrationEvent
{
    public const string EventName = "users.user_registered.v1";
}

public sealed record PasswordResetRequestedIntegrationEvent(
    Guid EventId, Guid TenantId, DateTimeOffset OccurredAt,
    Guid UserId, string Email, string ResetToken) : IIntegrationEvent
{
    public const string EventName = "users.password_reset_requested.v1";
}

public sealed record UserDeactivatedIntegrationEvent(
    Guid EventId, Guid TenantId, DateTimeOffset OccurredAt, Guid UserId) : IIntegrationEvent
{
    public const string EventName = "users.user_deactivated.v1";
}
