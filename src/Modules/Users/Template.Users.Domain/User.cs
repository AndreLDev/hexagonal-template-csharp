using Template.SharedKernel;

namespace Template.Users.Domain;

public enum UserStatus { PendingVerification, Active, Deactivated }

public enum TokenPurpose { EmailVerification, PasswordReset }

// ---------- Eventos de domínio ----------

public sealed record UserRegistered(UserId UserId, TenantId TenantId, string Email, string Name, string VerificationToken, DateTimeOffset OccurredAt) : IDomainEvent;
public sealed record UserEmailVerified(UserId UserId, TenantId TenantId, DateTimeOffset OccurredAt) : IDomainEvent;
public sealed record UserLoggedIn(UserId UserId, TenantId TenantId, DateTimeOffset OccurredAt) : IDomainEvent;
public sealed record UserLoginFailed(UserId UserId, TenantId TenantId, int FailedAttempts, DateTimeOffset OccurredAt) : IDomainEvent;
public sealed record UserLockedOut(UserId UserId, TenantId TenantId, DateTimeOffset LockedUntil, DateTimeOffset OccurredAt) : IDomainEvent;
public sealed record UserPasswordChanged(UserId UserId, TenantId TenantId, DateTimeOffset OccurredAt) : IDomainEvent;
public sealed record PasswordResetRequested(UserId UserId, TenantId TenantId, string Email, string ResetToken, DateTimeOffset OccurredAt) : IDomainEvent;
public sealed record UserRenamed(UserId UserId, TenantId TenantId, string Name, DateTimeOffset OccurredAt) : IDomainEvent;
public sealed record UserDeactivated(UserId UserId, TenantId TenantId, DateTimeOffset OccurredAt) : IDomainEvent;
public sealed record UserReactivated(UserId UserId, TenantId TenantId, DateTimeOffset OccurredAt) : IDomainEvent;
public sealed record RoleAssigned(UserId UserId, TenantId TenantId, RoleId RoleId, DateTimeOffset OccurredAt) : IDomainEvent;
public sealed record RoleRevoked(UserId UserId, TenantId TenantId, RoleId RoleId, DateTimeOffset OccurredAt) : IDomainEvent;

// ---------- Entidades filhas (só existem dentro do agregado User) ----------

/// <summary>Atribuição de papel ao usuário.</summary>
public sealed class UserRole
{
    private UserRole() { }

    internal UserRole(UserId userId, RoleId roleId, DateTimeOffset assignedAt)
    {
        UserId = userId;
        RoleId = roleId;
        AssignedAt = assignedAt;
    }

    public UserId UserId { get; private set; }
    public RoleId RoleId { get; private set; }
    public DateTimeOffset AssignedAt { get; private set; }
}

/// <summary>Token de uso único (verificação de e-mail / reset de senha), guardado como hash.</summary>
public sealed class UserToken
{
    public const int HashLength = 64;

    private UserToken() { }

    internal UserToken(Guid id, UserId userId, TokenPurpose purpose, string tokenHash, DateTimeOffset createdAt, DateTimeOffset expiresAt)
    {
        Id = id;
        UserId = userId;
        Purpose = purpose;
        TokenHash = tokenHash;
        CreatedAt = createdAt;
        ExpiresAt = expiresAt;
    }

    public Guid Id { get; private set; }
    public UserId UserId { get; private set; }
    public TokenPurpose Purpose { get; private set; }
    public string TokenHash { get; private set; } = default!;
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? UsedAt { get; private set; }

    internal bool IsUsable(DateTimeOffset now) => UsedAt is null && now < ExpiresAt;
    internal void Consume(DateTimeOffset now) => UsedAt = now;
}

/// <summary>
/// Agregado Usuário. Concentra as regras: cadastro, verificação de e-mail, login com bloqueio
/// por tentativas, troca/reset de senha, ativação/desativação e papéis.
/// Não sabe fazer hash de senha nem gerar aleatoriedade: recebe isso pronto dos ports.
/// </summary>
public sealed class User : AggregateRoot<UserId>, ITenantOwned
{
    public const int NameMaxLength = 150;
    public const int MaxFailedLogins = 5;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan VerificationTokenLifetime = TimeSpan.FromHours(24);
    public static readonly TimeSpan ResetTokenLifetime = TimeSpan.FromHours(1);

    private readonly List<UserRole> _roles = [];
    private readonly List<UserToken> _tokens = [];

    private User() { }

    private User(UserId id, TenantId tenantId, Email email, string name, PasswordHash passwordHash, DateTimeOffset now) : base(id)
    {
        TenantId = tenantId;
        Email = email.Value;
        Name = name;
        PasswordHash = passwordHash;
        Status = UserStatus.PendingVerification;
        CreatedAt = now;
    }

    public TenantId TenantId { get; private set; }

    /// <summary>Sempre normalizado: só entra aqui via <see cref="Domain.Email"/>.</summary>
    public string Email { get; private set; } = default!;
    public string Name { get; private set; } = default!;
    public PasswordHash PasswordHash { get; private set; } = default!;
    public UserStatus Status { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? EmailVerifiedAt { get; private set; }
    public DateTimeOffset? LastLoginAt { get; private set; }
    public int FailedLoginAttempts { get; private set; }
    public DateTimeOffset? LockedUntil { get; private set; }
    public DateTimeOffset? DeactivatedAt { get; private set; }

    /// <summary>
    /// Sessões (JWT) emitidas antes deste instante deixam de valer: troca ou reset de senha,
    /// desativação ou papel retirado encerram os acessos abertos na hora.
    /// </summary>
    public DateTimeOffset? SessionsValidAfter { get; private set; }

    public IReadOnlyCollection<UserRole> Roles => _roles.AsReadOnly();
    public IReadOnlyCollection<UserToken> Tokens => _tokens.AsReadOnly();

    public bool IsLocked(DateTimeOffset now) => LockedUntil is { } until && until > now;

    /// <summary>Uma sessão emitida em <paramref name="issuedAt"/> (segundos Unix, como o <c>iat</c> do JWT) ainda vale?</summary>
    public bool AcceptsSession(long issuedAt) => SessionAccepted(Status, SessionsValidAfter, issuedAt);

    /// <summary>
    /// Regra de validade de sessão, também usada pelo lado de leitura (sem carregar o agregado).
    /// Comparação em segundos inteiros: um login feito no mesmo segundo do encerramento vale.
    /// </summary>
    public static bool SessionAccepted(UserStatus status, DateTimeOffset? sessionsValidAfter, long issuedAt) =>
        status == UserStatus.Active && (sessionsValidAfter is not { } after || issuedAt >= after.ToUnixTimeSeconds());

    public static Result<string> NormalizeName(string? raw)
    {
        var name = raw?.Trim() ?? string.Empty;
        if (name.Length == 0)
            return UserErrors.NameRequired;
        if (name.Length > NameMaxLength)
            return UserErrors.NameTooLong;
        return name;
    }

    /// <param name="verificationToken">Token aleatório em claro: vai por e-mail, só o hash é guardado.</param>
    public static Result<User> Register(
        UserId id, TenantId tenantId, Email email, string? name, PasswordHash passwordHash,
        Guid tokenId, string verificationToken, DateTimeOffset now)
    {
        var normalizedName = NormalizeName(name);
        if (normalizedName.IsFailure)
            return normalizedName.Error;

        var user = new User(id, tenantId, email, normalizedName.Value, passwordHash, now);
        user.IssueToken(tokenId, TokenPurpose.EmailVerification, verificationToken, VerificationTokenLifetime, now);
        user.Raise(new UserRegistered(id, tenantId, email.Value, user.Name, verificationToken, now));
        return user;
    }

    public Result VerifyEmail(string? rawToken, DateTimeOffset now)
    {
        if (Status != UserStatus.PendingVerification)
            return UserErrors.AlreadyVerified;

        var consumed = ConsumeToken(TokenPurpose.EmailVerification, rawToken, now);
        if (consumed.IsFailure)
            return consumed;

        Status = UserStatus.Active;
        EmailVerifiedAt = now;
        Raise(new UserEmailVerified(Id, TenantId, now));
        return Result.Success();
    }

    /// <summary>
    /// Regra de login. A conferência da senha é feita pelo port IPasswordHasher; o domínio decide
    /// o que acontece com o resultado (contador de falhas, bloqueio, status).
    /// </summary>
    public Result RegisterLoginAttempt(bool passwordMatches, DateTimeOffset now)
    {
        if (Status == UserStatus.Deactivated)
            return UserErrors.Deactivated;
        if (IsLocked(now))
            return UserErrors.Locked(LockedUntil!.Value);

        if (!passwordMatches)
        {
            FailedLoginAttempts++;
            Raise(new UserLoginFailed(Id, TenantId, FailedLoginAttempts, now));
            if (FailedLoginAttempts >= MaxFailedLogins)
            {
                LockedUntil = now.Add(LockoutDuration);
                FailedLoginAttempts = 0;
                Raise(new UserLockedOut(Id, TenantId, LockedUntil.Value, now));
            }
            return UserErrors.InvalidCredentials;
        }

        if (Status == UserStatus.PendingVerification)
            return UserErrors.NotVerified;

        FailedLoginAttempts = 0;
        LockedUntil = null;
        LastLoginAt = now;
        Raise(new UserLoggedIn(Id, TenantId, now));
        return Result.Success();
    }

    /// <param name="currentPasswordMatches">Resultado da conferência da senha atual (port IPasswordHasher).</param>
    /// <param name="newPasswordEqualsCurrent">Se a nova senha confere com o hash atual.</param>
    public Result ChangePassword(bool currentPasswordMatches, bool newPasswordEqualsCurrent, PasswordHash newHash, DateTimeOffset now)
    {
        if (Status == UserStatus.Deactivated)
            return UserErrors.Deactivated;
        if (!currentPasswordMatches)
            return UserErrors.InvalidCredentials;
        if (newPasswordEqualsCurrent)
            return UserErrors.PasswordReused;

        SetPassword(newHash, now);
        return Result.Success();
    }

    public Result RequestPasswordReset(Guid tokenId, string resetToken, DateTimeOffset now)
    {
        if (Status == UserStatus.Deactivated)
            return UserErrors.Deactivated;

        // Um novo pedido invalida os anteriores.
        foreach (var token in _tokens.Where(t => t.Purpose == TokenPurpose.PasswordReset && t.IsUsable(now)))
            token.Consume(now);

        IssueToken(tokenId, TokenPurpose.PasswordReset, resetToken, ResetTokenLifetime, now);
        Raise(new PasswordResetRequested(Id, TenantId, Email, resetToken, now));
        return Result.Success();
    }

    public Result ResetPassword(string? rawToken, PasswordHash newHash, DateTimeOffset now)
    {
        if (Status == UserStatus.Deactivated)
            return UserErrors.Deactivated;

        var consumed = ConsumeToken(TokenPurpose.PasswordReset, rawToken, now);
        if (consumed.IsFailure)
            return consumed;

        SetPassword(newHash, now);
        // Quem recebeu o link no e-mail provou ser dono da conta: desbloqueia.
        LockedUntil = null;
        FailedLoginAttempts = 0;
        return Result.Success();
    }

    public Result Rename(string? name, DateTimeOffset now)
    {
        var normalized = NormalizeName(name);
        if (normalized.IsFailure)
            return normalized.Error;
        if (normalized.Value == Name)
            return Result.Success();

        Name = normalized.Value;
        Raise(new UserRenamed(Id, TenantId, Name, now));
        return Result.Success();
    }

    public Result Deactivate(DateTimeOffset now)
    {
        if (Status == UserStatus.Deactivated)
            return UserErrors.InvalidTransition(Status, "desativar");

        Status = UserStatus.Deactivated;
        DeactivatedAt = now;
        EndSessions(now);
        Raise(new UserDeactivated(Id, TenantId, now));
        return Result.Success();
    }

    public Result Reactivate(DateTimeOffset now)
    {
        if (Status != UserStatus.Deactivated)
            return UserErrors.InvalidTransition(Status, "reativar");

        // Volta para o estado que tinha antes: verificado ou pendente de verificação.
        Status = EmailVerifiedAt is null ? UserStatus.PendingVerification : UserStatus.Active;
        DeactivatedAt = null;
        Raise(new UserReactivated(Id, TenantId, now));
        return Result.Success();
    }

    public Result AssignRole(Role role, DateTimeOffset now)
    {
        if (role.TenantId != TenantId)
            return UserErrors.RoleFromOtherTenant;
        if (_roles.Any(r => r.RoleId == role.Id))
            return UserErrors.RoleAlreadyAssigned;

        _roles.Add(new UserRole(Id, role.Id, now));
        Raise(new RoleAssigned(Id, TenantId, role.Id, now));
        return Result.Success();
    }

    public Result RevokeRole(RoleId roleId, DateTimeOffset now)
    {
        var assignment = _roles.FirstOrDefault(r => r.RoleId == roleId);
        if (assignment is null)
            return UserErrors.RoleNotAssigned;

        _roles.Remove(assignment);
        EndSessions(now);
        Raise(new RoleRevoked(Id, TenantId, roleId, now));
        return Result.Success();
    }

    private void SetPassword(PasswordHash newHash, DateTimeOffset now)
    {
        PasswordHash = newHash;
        EndSessions(now);
        Raise(new UserPasswordChanged(Id, TenantId, now));
    }

    /// <summary>Encerra todas as sessões abertas (os JWT emitidos até agora deixam de valer).</summary>
    private void EndSessions(DateTimeOffset now) => SessionsValidAfter = now;

    private void IssueToken(Guid tokenId, TokenPurpose purpose, string rawToken, TimeSpan lifetime, DateTimeOffset now) =>
        _tokens.Add(new UserToken(tokenId, Id, purpose, TokenHash.Of(rawToken), now, now.Add(lifetime)));

    private Result ConsumeToken(TokenPurpose purpose, string? rawToken, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(rawToken))
            return UserErrors.InvalidToken;

        var hash = TokenHash.Of(rawToken);
        var token = _tokens.FirstOrDefault(t => t.Purpose == purpose && t.TokenHash == hash);
        if (token is null || !token.IsUsable(now))
            return UserErrors.InvalidToken;

        token.Consume(now);
        return Result.Success();
    }
}
