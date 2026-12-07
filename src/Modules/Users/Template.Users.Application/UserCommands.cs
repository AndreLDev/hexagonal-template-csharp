using Template.Application.Abstractions;
using Template.Application.Abstractions.Messaging;
using Template.SharedKernel;
using Template.Users.Domain;

namespace Template.Users.Application;

public sealed record RegisterUserCommand(string Email, string Name, string Password) : ICommand<Result<Guid>>;
public sealed record VerifyEmailCommand(string Email, string Token) : ICommand<Result>;
public sealed record LoginCommand(string Email, string Password) : ICommand<Result<Guid>>;
/// <summary>A própria pessoa troca a senha (o usuário é quem está pedindo: <see cref="IRequesterContext"/>).</summary>
public sealed record ChangePasswordCommand(string CurrentPassword, string NewPassword) : ICommand<Result>;
public sealed record RequestPasswordResetCommand(string Email) : ICommand<Result>;
public sealed record ResetPasswordCommand(string Email, string Token, string NewPassword) : ICommand<Result>;
public sealed record RenameUserCommand(Guid UserId, string Name) : ICommand<Result>;
public sealed record DeactivateUserCommand(Guid UserId) : ICommand<Result>;
public sealed record ReactivateUserCommand(Guid UserId) : ICommand<Result>;

internal sealed class RegisterUserHandler(
    IUserRepository users, IUnitOfWork uow, ITenantContext tenant, IClock clock, IIdGenerator ids,
    IPasswordHasher hasher, ISecureTokenGenerator tokens)
    : ICommandHandler<RegisterUserCommand, Result<Guid>>
{
    public async Task<Result<Guid>> Handle(RegisterUserCommand command, CancellationToken ct)
    {
        var email = Email.Create(command.Email);
        if (email.IsFailure)
            return email.Error;

        var policy = PasswordPolicy.Validate(command.Password);
        if (policy.IsFailure)
            return policy.Error;

        // Verificação amigável; a garantia final é o índice único (tenant, e-mail) no banco.
        if (await users.EmailExistsAsync(email.Value, ct))
            return UserErrors.EmailAlreadyInUse;

        var user = User.Register(
            new UserId(ids.NewId()), tenant.TenantId, email.Value, command.Name,
            hasher.Hash(command.Password), ids.NewId(), tokens.Generate(), clock.UtcNow);
        if (user.IsFailure)
            return user.Error;

        users.Add(user.Value);
        try
        {
            await uow.SaveChangesAsync(ct);
        }
        catch (DuplicateKeyException)
        {
            return UserErrors.EmailAlreadyInUse;
        }
        return user.Value.Id.Value;
    }
}

internal sealed class VerifyEmailHandler(IUserRepository users, IUnitOfWork uow, IClock clock)
    : ICommandHandler<VerifyEmailCommand, Result>
{
    public async Task<Result> Handle(VerifyEmailCommand command, CancellationToken ct)
    {
        var email = Email.Create(command.Email);
        var user = email.IsSuccess ? await users.GetByEmailAsync(email.Value, ct) : null;
        if (user is null)
            return UserErrors.InvalidToken;

        var result = user.VerifyEmail(command.Token, clock.UtcNow);
        if (result.IsFailure)
            return result;

        await uow.SaveChangesAsync(ct);
        return Result.Success();
    }
}

internal sealed class LoginHandler(IUserRepository users, IUnitOfWork uow, IClock clock, IPasswordHasher hasher)
    : ICommandHandler<LoginCommand, Result<Guid>>
{
    public async Task<Result<Guid>> Handle(LoginCommand command, CancellationToken ct)
    {
        var email = Email.Create(command.Email);
        var user = email.IsSuccess ? await users.GetByEmailAsync(email.Value, ct) : null;
        if (user is null)
        {
            // Gasta o mesmo tempo de um hash real: a resposta não revela se o e-mail existe.
            hasher.Hash(command.Password ?? string.Empty);
            return UserErrors.InvalidCredentials;
        }

        var now = clock.UtcNow;
        // Bloqueado: nem confere a senha (não dá pista a quem está tentando adivinhar).
        var matches = !user.IsLocked(now) && hasher.Verify(command.Password ?? string.Empty, user.PasswordHash);
        var result = user.RegisterLoginAttempt(matches, now);

        // Grava inclusive em caso de falha: o contador de tentativas faz parte da regra.
        await uow.SaveChangesAsync(ct);
        return result.IsSuccess ? user.Id.Value : result.Error;
    }
}

internal sealed class ChangePasswordHandler(
    IUserRepository users, IUnitOfWork uow, IClock clock, IPasswordHasher hasher, IRequesterContext requester)
    : ICommandHandler<ChangePasswordCommand, Result>
{
    public async Task<Result> Handle(ChangePasswordCommand command, CancellationToken ct)
    {
        var allowed = requester.Current.RequireAuthenticated();
        if (allowed.IsFailure)
            return allowed;

        var userId = requester.Current.UserId;
        var user = await users.GetByIdAsync(new UserId(userId), ct);
        if (user is null)
            return UserErrors.NotFound(userId);

        var policy = PasswordPolicy.Validate(command.NewPassword);
        if (policy.IsFailure)
            return policy;

        var result = user.ChangePassword(
            currentPasswordMatches: hasher.Verify(command.CurrentPassword ?? string.Empty, user.PasswordHash),
            newPasswordEqualsCurrent: hasher.Verify(command.NewPassword, user.PasswordHash),
            newHash: hasher.Hash(command.NewPassword),
            now: clock.UtcNow);
        if (result.IsFailure)
            return result;

        await uow.SaveChangesAsync(ct);
        return Result.Success();
    }
}

internal sealed class RequestPasswordResetHandler(
    IUserRepository users, IUnitOfWork uow, IClock clock, IIdGenerator ids, ISecureTokenGenerator tokens)
    : ICommandHandler<RequestPasswordResetCommand, Result>
{
    public async Task<Result> Handle(RequestPasswordResetCommand command, CancellationToken ct)
    {
        var email = Email.Create(command.Email);
        var user = email.IsSuccess ? await users.GetByEmailAsync(email.Value, ct) : null;

        // Sempre "sucesso": a resposta não revela se o e-mail está cadastrado.
        if (user is null || user.RequestPasswordReset(ids.NewId(), tokens.Generate(), clock.UtcNow).IsFailure)
            return Result.Success();

        await uow.SaveChangesAsync(ct);
        return Result.Success();
    }
}

internal sealed class ResetPasswordHandler(IUserRepository users, IUnitOfWork uow, IClock clock, IPasswordHasher hasher)
    : ICommandHandler<ResetPasswordCommand, Result>
{
    public async Task<Result> Handle(ResetPasswordCommand command, CancellationToken ct)
    {
        var policy = PasswordPolicy.Validate(command.NewPassword);
        if (policy.IsFailure)
            return policy;

        var email = Email.Create(command.Email);
        var user = email.IsSuccess ? await users.GetByEmailAsync(email.Value, ct) : null;
        if (user is null)
            return UserErrors.InvalidToken;

        var result = user.ResetPassword(command.Token, hasher.Hash(command.NewPassword), clock.UtcNow);
        if (result.IsFailure)
            return result;

        await uow.SaveChangesAsync(ct);
        return Result.Success();
    }
}

/// <summary>Base para comandos simples "autoriza → carrega → executa regra → grava".</summary>
internal abstract class UserMutationHandler<TCommand>(
    IUserRepository users, IUnitOfWork uow, IClock clock, IRequesterContext requester)
    : ICommandHandler<TCommand, Result> where TCommand : ICommand<Result>
{
    protected abstract Guid UserIdOf(TCommand command);

    /// <summary>Primeira coisa que o caso de uso faz: quem pede pode fazer isto?</summary>
    protected abstract Result Authorize(Requester requester, TCommand command);

    protected abstract Result Apply(User user, TCommand command, DateTimeOffset now);

    public async Task<Result> Handle(TCommand command, CancellationToken ct)
    {
        var allowed = Authorize(requester.Current, command);
        if (allowed.IsFailure)
            return allowed;

        var id = UserIdOf(command);
        var user = await users.GetByIdAsync(new UserId(id), ct);
        if (user is null)
            return UserErrors.NotFound(id);

        var result = Apply(user, command, clock.UtcNow);
        if (result.IsFailure)
            return result;

        await uow.SaveChangesAsync(ct);
        return Result.Success();
    }
}

/// <summary>O próprio usuário, ou o administrador.</summary>
internal sealed class RenameUserHandler(IUserRepository users, IUnitOfWork uow, IClock clock, IRequesterContext requester)
    : UserMutationHandler<RenameUserCommand>(users, uow, clock, requester)
{
    protected override Guid UserIdOf(RenameUserCommand c) => c.UserId;
    protected override Result Authorize(Requester r, RenameUserCommand c) => r.RequireSelfOrAdmin(c.UserId);
    protected override Result Apply(User user, RenameUserCommand c, DateTimeOffset now) => user.Rename(c.Name, now);
}

/// <summary>Só o administrador, e nunca a si mesmo (não fica sem administrador por engano).</summary>
internal sealed class DeactivateUserHandler(IUserRepository users, IUnitOfWork uow, IClock clock, IRequesterContext requester)
    : UserMutationHandler<DeactivateUserCommand>(users, uow, clock, requester)
{
    protected override Guid UserIdOf(DeactivateUserCommand c) => c.UserId;

    protected override Result Authorize(Requester r, DeactivateUserCommand c)
    {
        var admin = r.RequireAdmin();
        if (admin.IsFailure)
            return admin;
        return r.UserId == c.UserId ? UserErrors.CannotDeactivateSelf : Result.Success();
    }

    protected override Result Apply(User user, DeactivateUserCommand c, DateTimeOffset now) => user.Deactivate(now);
}

internal sealed class ReactivateUserHandler(IUserRepository users, IUnitOfWork uow, IClock clock, IRequesterContext requester)
    : UserMutationHandler<ReactivateUserCommand>(users, uow, clock, requester)
{
    protected override Guid UserIdOf(ReactivateUserCommand c) => c.UserId;
    protected override Result Authorize(Requester r, ReactivateUserCommand c) => r.RequireAdmin();
    protected override Result Apply(User user, ReactivateUserCommand c, DateTimeOffset now) => user.Reactivate(now);
}
