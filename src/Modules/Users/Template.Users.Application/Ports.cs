using Template.Application.Abstractions;
using Template.Users.Domain;

namespace Template.Users.Application;

// Ports de SAÍDA do contexto Users: definidos pelo núcleo, implementados na Infrastructure.

// ---------- Escrita (agregados completos) ----------

public interface IUserRepository
{
    /// <summary>Carrega o agregado inteiro (papéis e tokens ainda utilizáveis).</summary>
    Task<User?> GetByIdAsync(UserId id, CancellationToken ct);
    Task<User?> GetByEmailAsync(Email email, CancellationToken ct);
    Task<bool> EmailExistsAsync(Email email, CancellationToken ct);
    void Add(User user);
}

public interface IRoleRepository
{
    Task<Role?> GetByIdAsync(RoleId id, CancellationToken ct);
    Task<bool> NameExistsAsync(string normalizedName, CancellationToken ct);
    Task<Role?> GetByNameAsync(string normalizedName, CancellationToken ct);
    void Add(Role role);
}

// ---------- Leitura (CQRS: DTOs prontos, sem domínio) ----------

public interface IUserQueries
{
    Task<UserDto?> GetByIdAsync(Guid id, CancellationToken ct);
    Task<PagedResult<UserSummaryDto>> ListAsync(UserListFilter filter, CancellationToken ct);

    /// <summary>Estado da sessão (status, encerramento e nomes dos papéis atuais), sem carregar o agregado.</summary>
    Task<SessionInfo?> GetSessionAsync(Guid id, CancellationToken ct);
}

public interface IRoleQueries
{
    Task<IReadOnlyList<RoleDto>> ListAsync(CancellationToken ct);
}

public sealed record UserListFilter(int Page, int PageSize, string? Search, UserStatus? Status);

public sealed record UserDto(
    Guid Id, string Email, string Name, string Status,
    DateTimeOffset CreatedAt, DateTimeOffset? EmailVerifiedAt, DateTimeOffset? LastLoginAt,
    DateTimeOffset? LockedUntil, DateTimeOffset? DeactivatedAt,
    IReadOnlyList<string> Roles, int Version);

/// <param name="Roles">Nomes dos papéis, em ordem alfabética.</param>
public sealed record UserSummaryDto(Guid Id, string Email, string Name, string Status, DateTimeOffset CreatedAt, DateTimeOffset? LastLoginAt, IReadOnlyList<string> Roles);

public sealed record SessionInfo(UserStatus Status, DateTimeOffset? SessionsValidAfter, IReadOnlyList<string> Roles);

public sealed record RoleDto(Guid Id, string Name, string? Description);

// ---------- Serviços técnicos ----------

/// <summary>Algoritmo de hash é detalhe de infraestrutura (PBKDF2 hoje, Argon2 amanhã).</summary>
public interface IPasswordHasher
{
    PasswordHash Hash(string password);
    bool Verify(string password, PasswordHash hash);
}

/// <summary>Gera tokens aleatórios criptograficamente seguros (verificação, reset).</summary>
public interface ISecureTokenGenerator
{
    string Generate();
}

public sealed record EmailMessage(string To, string Subject, string Body);

/// <summary>Envio de e-mail: SMTP, SES, SendGrid ou log (dev) são adapters intercambiáveis.</summary>
public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken ct);
}
