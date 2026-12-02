using Template.Application.Abstractions;
using Template.Application.Abstractions.Messaging;
using Template.SharedKernel;
using Template.Users.Domain;
using Template.Users.IntegrationEvents;

namespace Template.Users.Application;

// ---------- Papéis ----------

public sealed record CreateRoleCommand(string Name, string? Description) : ICommand<Result<Guid>>;
public sealed record AssignRoleCommand(Guid UserId, Guid RoleId) : ICommand<Result>;
public sealed record RevokeRoleCommand(Guid UserId, Guid RoleId) : ICommand<Result>;

internal sealed class CreateRoleHandler(IRoleRepository roles, IUnitOfWork uow, ITenantContext tenant, IClock clock, IIdGenerator ids)
    : ICommandHandler<CreateRoleCommand, Result<Guid>>
{
    public async Task<Result<Guid>> Handle(CreateRoleCommand command, CancellationToken ct)
    {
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

internal sealed class AssignRoleHandler(IUserRepository users, IRoleRepository roles, IUnitOfWork uow, IClock clock)
    : ICommandHandler<AssignRoleCommand, Result>
{
    public async Task<Result> Handle(AssignRoleCommand command, CancellationToken ct)
    {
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

internal sealed class RevokeRoleHandler(IUserRepository users, IUnitOfWork uow, IClock clock)
    : UserMutationHandler<RevokeRoleCommand>(users, uow, clock)
{
    protected override Guid UserIdOf(RevokeRoleCommand c) => c.UserId;
    protected override Result Apply(User user, RevokeRoleCommand c, DateTimeOffset now) => user.RevokeRole(new RoleId(c.RoleId), now);
}

// ---------- Queries ----------

public sealed record GetUserQuery(Guid UserId) : IQuery<Result<UserDto>>;
public sealed record ListUsersQuery(int Page = 1, int PageSize = 20, string? Search = null, UserStatus? Status = null)
    : IQuery<PagedResult<UserSummaryDto>>;
public sealed record ListRolesQuery : IQuery<IReadOnlyList<RoleDto>>;

internal sealed class GetUserHandler(IUserQueries queries) : IQueryHandler<GetUserQuery, Result<UserDto>>
{
    public async Task<Result<UserDto>> Handle(GetUserQuery query, CancellationToken ct) =>
        await queries.GetByIdAsync(query.UserId, ct) is { } dto ? dto : UserErrors.NotFound(query.UserId);
}

internal sealed class ListUsersHandler(IUserQueries queries) : IQueryHandler<ListUsersQuery, PagedResult<UserSummaryDto>>
{
    public const int MaxPageSize = 100;

    public Task<PagedResult<UserSummaryDto>> Handle(ListUsersQuery q, CancellationToken ct) =>
        queries.ListAsync(new UserListFilter(Math.Max(1, q.Page), Math.Clamp(q.PageSize, 1, MaxPageSize), q.Search, q.Status), ct);
}

internal sealed class ListRolesHandler(IRoleQueries queries) : IQueryHandler<ListRolesQuery, IReadOnlyList<RoleDto>>
{
    public Task<IReadOnlyList<RoleDto>> Handle(ListRolesQuery query, CancellationToken ct) => queries.ListAsync(ct);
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
