using Template.Application.Abstractions;
using Template.Application.Abstractions.Messaging;
using Template.SharedKernel;
using Template.Users.Domain;
using Template.Users.IntegrationEvents;

namespace Template.Users.Application;

// ---------- Papéis (só o administrador) ----------

public sealed record CreateRoleCommand(string Name, string? Description) : ICommand<Result<Guid>>;
public sealed record AssignRoleCommand(Guid UserId, Guid RoleId) : ICommand<Result>;
public sealed record RevokeRoleCommand(Guid UserId, Guid RoleId) : ICommand<Result>;

/// <summary>
/// Admin cria (ou promove) um usuário já verificado, com o papel informado (criado se não
/// existir). Também usado pela preparação do banco para garantir o administrador inicial.
/// </summary>
public sealed record CreateMemberCommand(string Email, string Name, string Password, string Role) : ICommand<Result<Guid>>;

internal sealed class CreateRoleHandler(IRoleRepository roles, IUnitOfWork uow, ITenantContext tenant, IClock clock, IIdGenerator ids, IRequesterContext requester)
    : ICommandHandler<CreateRoleCommand, Result<Guid>>
{
    public async Task<Result<Guid>> Handle(CreateRoleCommand command, CancellationToken ct)
    {
        var allowed = requester.Current.RequireAdmin();
        if (allowed.IsFailure)
            return allowed.Error;

        var role = Role.Create(new RoleId(ids.NewId()), tenant.TenantId, command.Name, command.Description, clock.UtcNow);
        if (role.IsFailure)
            return role.Error;
        if (await roles.NameExistsAsync(role.Value.Name, ct))
            return RoleErrors.NameAlreadyInUse;

        roles.Add(role.Value);
        try
        {
            await uow.SaveChangesAsync(ct);
        }
        catch (DuplicateKeyException)
        {
            return RoleErrors.NameAlreadyInUse;
        }
        return role.Value.Id.Value;
    }
}

internal sealed class AssignRoleHandler(IUserRepository users, IRoleRepository roles, IUnitOfWork uow, IClock clock, IRequesterContext requester)
    : ICommandHandler<AssignRoleCommand, Result>
{
    public async Task<Result> Handle(AssignRoleCommand command, CancellationToken ct)
    {
        var allowed = requester.Current.RequireAdmin();
        if (allowed.IsFailure)
            return allowed;

        var user = await users.GetByIdAsync(new UserId(command.UserId), ct);
        if (user is null)
            return UserErrors.NotFound(command.UserId);
        var role = await roles.GetByIdAsync(new RoleId(command.RoleId), ct);
        if (role is null)
            return RoleErrors.NotFound(command.RoleId);

        var result = user.AssignRole(role, clock.UtcNow);
        if (result.IsFailure)
            return result;

        await uow.SaveChangesAsync(ct);
        return Result.Success();
    }
}

/// <summary>Retirar papel encerra as sessões abertas do usuário (regra do agregado).</summary>
internal sealed class RevokeRoleHandler(IUserRepository users, IUnitOfWork uow, IClock clock, IRequesterContext requester)
    : UserMutationHandler<RevokeRoleCommand>(users, uow, clock, requester)
{
    protected override Guid UserIdOf(RevokeRoleCommand c) => c.UserId;
    protected override Result Authorize(Requester r, RevokeRoleCommand c) => r.RequireAdmin();
    protected override Result Apply(User user, RevokeRoleCommand c, DateTimeOffset now) => user.RevokeRole(new RoleId(c.RoleId), now);
}

internal sealed class CreateMemberHandler(
    IUserRepository users, IRoleRepository roles, IUnitOfWork uow, ITenantContext tenant, IClock clock,
    IIdGenerator ids, IPasswordHasher hasher, ISecureTokenGenerator tokens, IRequesterContext requester)
    : ICommandHandler<CreateMemberCommand, Result<Guid>>
{
    public async Task<Result<Guid>> Handle(CreateMemberCommand command, CancellationToken ct)
    {
        var allowed = requester.Current.RequireAdmin();
        if (allowed.IsFailure)
            return allowed.Error;

        var email = Email.Create(command.Email);
        if (email.IsFailure)
            return email.Error;
        var roleName = Role.NormalizeName(command.Role);
        if (roleName.IsFailure)
            return roleName.Error;

        var now = clock.UtcNow;
        var role = await roles.GetByNameAsync(roleName.Value, ct);
        if (role is null)
        {
            var created = Role.Create(new RoleId(ids.NewId()), tenant.TenantId, roleName.Value, null, now);
            if (created.IsFailure)
                return created.Error;
            role = created.Value;
            roles.Add(role);
        }

        var user = await users.GetByEmailAsync(email.Value, ct);
        if (user is null)
        {
            var policy = PasswordPolicy.Validate(command.Password);
            if (policy.IsFailure)
                return policy.Error;
            var token = tokens.Generate();
            var registered = User.Register(
                new UserId(ids.NewId()), tenant.TenantId, email.Value, command.Name,
                hasher.Hash(command.Password), ids.NewId(), token, now);
            if (registered.IsFailure)
                return registered.Error;
            user = registered.Value;
            user.VerifyEmail(token, now);
            // Conta criada pelo administrador: não envia e-mail de verificação.
            user.ClearDomainEvents();
            users.Add(user);
        }

        var assigned = user.AssignRole(role, now);
        if (assigned.IsFailure && assigned.Error != UserErrors.RoleAlreadyAssigned)
            return assigned.Error;

        try
        {
            await uow.SaveChangesAsync(ct);
        }
        catch (DuplicateKeyException)
        {
            return UserErrors.EmailAlreadyInUse;
        }
        return user.Id.Value;
    }
}

// ---------- Queries ----------

public sealed record GetUserQuery(Guid UserId) : IQuery<Result<UserDto>>;
public sealed record ListUsersQuery(int Page = 1, int PageSize = 20, string? Search = null, UserStatus? Status = null)
    : IQuery<Result<PagedResult<UserSummaryDto>>>;
public sealed record ListRolesQuery : IQuery<Result<IReadOnlyList<RoleDto>>>;

/// <summary>
/// Papéis ATUAIS de uma sessão, ou <c>null</c> se ela não vale mais (conta desativada, senha
/// trocada ou papel retirado depois de <paramref name="IssuedAt"/>). Usado pelo adapter HTTP a
/// cada requisição autenticada, para não confiar nos papéis gravados no token.
/// </summary>
public sealed record SessionRolesQuery(Guid UserId, long IssuedAt) : IQuery<IReadOnlyList<string>?>;

/// <summary>O próprio usuário, ou o administrador.</summary>
internal sealed class GetUserHandler(IUserQueries queries, IRequesterContext requester) : IQueryHandler<GetUserQuery, Result<UserDto>>
{
    public async Task<Result<UserDto>> Handle(GetUserQuery query, CancellationToken ct)
    {
        var allowed = requester.Current.RequireSelfOrAdmin(query.UserId);
        if (allowed.IsFailure)
            return allowed.Error;
        return await queries.GetByIdAsync(query.UserId, ct) is { } dto ? dto : UserErrors.NotFound(query.UserId);
    }
}

internal sealed class ListUsersHandler(IUserQueries queries, IRequesterContext requester)
    : IQueryHandler<ListUsersQuery, Result<PagedResult<UserSummaryDto>>>
{
    public const int MaxPageSize = 100;

    public async Task<Result<PagedResult<UserSummaryDto>>> Handle(ListUsersQuery q, CancellationToken ct)
    {
        var allowed = requester.Current.RequireAdmin();
        if (allowed.IsFailure)
            return allowed.Error;
        return await queries.ListAsync(new UserListFilter(Math.Max(1, q.Page), Math.Clamp(q.PageSize, 1, MaxPageSize), q.Search, q.Status), ct);
    }
}

internal sealed class ListRolesHandler(IRoleQueries queries, IRequesterContext requester)
    : IQueryHandler<ListRolesQuery, Result<IReadOnlyList<RoleDto>>>
{
    public async Task<Result<IReadOnlyList<RoleDto>>> Handle(ListRolesQuery query, CancellationToken ct)
    {
        var allowed = requester.Current.RequireAdmin();
        if (allowed.IsFailure)
            return allowed.Error;
        return Result<IReadOnlyList<RoleDto>>.Success(await queries.ListAsync(ct));
    }
}

internal sealed class SessionRolesHandler(IUserQueries queries) : IQueryHandler<SessionRolesQuery, IReadOnlyList<string>?>
{
    public async Task<IReadOnlyList<string>?> Handle(SessionRolesQuery query, CancellationToken ct)
    {
        var session = await queries.GetSessionAsync(query.UserId, ct);
        return session is not null && User.SessionAccepted(session.Status, session.SessionsValidAfter, query.IssuedAt)
            ? session.Roles
            : null;
    }
}

// ---------- Evento de domínio → evento de integração (outbox, mesma transação) ----------

internal sealed class PublishUserRegistered(IOutbox outbox, IIdGenerator ids) : IDomainEventHandler<UserRegistered>
{
    public Task Handle(UserRegistered e, CancellationToken ct)
    {
        outbox.Enqueue(new UserRegisteredIntegrationEvent(
            ids.NewId(), e.TenantId.Value, e.OccurredAt, e.UserId.Value, e.Email, e.Name, e.VerificationToken));
        return Task.CompletedTask;
    }
}

internal sealed class PublishPasswordResetRequested(IOutbox outbox, IIdGenerator ids) : IDomainEventHandler<PasswordResetRequested>
{
    public Task Handle(PasswordResetRequested e, CancellationToken ct)
    {
        outbox.Enqueue(new PasswordResetRequestedIntegrationEvent(
            ids.NewId(), e.TenantId.Value, e.OccurredAt, e.UserId.Value, e.Email, e.ResetToken));
        return Task.CompletedTask;
    }
}

internal sealed class PublishUserDeactivated(IOutbox outbox, IIdGenerator ids) : IDomainEventHandler<UserDeactivated>
{
    public Task Handle(UserDeactivated e, CancellationToken ct)
    {
        outbox.Enqueue(new UserDeactivatedIntegrationEvent(ids.NewId(), e.TenantId.Value, e.OccurredAt, e.UserId.Value));
        return Task.CompletedTask;
    }
}

// ---------- Efeitos colaterais assíncronos (consumidores do outbox, idempotentes via Inbox) ----------

internal sealed class SendVerificationEmail(IEmailSender email, IInbox inbox, IUnitOfWork uow)
    : IIntegrationEventHandler<UserRegisteredIntegrationEvent>
{
    public async Task Handle(UserRegisteredIntegrationEvent e, CancellationToken ct)
    {
        if (!await inbox.TryStartAsync(e.EventId, nameof(SendVerificationEmail), ct))
            return;

        await email.SendAsync(new EmailMessage(e.Email, "Confirme seu e-mail",
            $"Olá, {e.Name}! Seu código de verificação é: {e.VerificationToken}"), ct);
        await uow.SaveChangesAsync(ct);
    }
}

internal sealed class SendPasswordResetEmail(IEmailSender email, IInbox inbox, IUnitOfWork uow)
    : IIntegrationEventHandler<PasswordResetRequestedIntegrationEvent>
{
    public async Task Handle(PasswordResetRequestedIntegrationEvent e, CancellationToken ct)
    {
        if (!await inbox.TryStartAsync(e.EventId, nameof(SendPasswordResetEmail), ct))
            return;

        await email.SendAsync(new EmailMessage(e.Email, "Redefinição de senha",
            $"Use o código a seguir para redefinir sua senha (válido por 1 hora): {e.ResetToken}"), ct);
        await uow.SaveChangesAsync(ct);
    }
}
