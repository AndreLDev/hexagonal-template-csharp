using Template.Application.Abstractions;
using Template.Application.Abstractions.Messaging;
using Template.Infrastructure.Services;
using Template.SharedKernel;
using Template.Users.Application;
using Template.Users.Domain;

namespace Template.Api;

/// <summary>Adapter primário: extrai o tenant do cabeçalho e o coloca no escopo da requisição.</summary>
internal sealed class TenantMiddleware(RequestDelegate next)
{
    public const string Header = "X-Tenant-Id";

    public async Task InvokeAsync(HttpContext context, TenantContext tenant)
    {
        if (context.Request.Path.StartsWithSegments("/api"))
        {
            if (!Guid.TryParse(context.Request.Headers[Header], out var tenantId) || tenantId == Guid.Empty)
            {
                await Results.Problem(statusCode: 400, title: $"Cabeçalho {Header} ausente ou inválido.").ExecuteAsync(context);
                return;
            }
            tenant.Set(new TenantId(tenantId));
        }

        try
        {
            await next(context);
        }
        catch (ConcurrencyConflictException ex)
        {
            await Results.Problem(statusCode: 409, title: "Conflito de concorrência", detail: ex.Message).ExecuteAsync(context);
        }
        catch (DuplicateKeyException ex)
        {
            await Results.Problem(statusCode: 409, title: "Registro duplicado", detail: ex.Message).ExecuteAsync(context);
        }
    }
}

internal static class ResultHttpExtensions
{
    public static IResult ToProblem(this Error error) => Results.Problem(
        statusCode: error.Type switch
        {
            ErrorType.Validation => StatusCodes.Status400BadRequest,
            ErrorType.NotFound => StatusCodes.Status404NotFound,
            ErrorType.Conflict => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status500InternalServerError,
        },
        title: error.Code,
        detail: error.Message);

    public static IResult ToHttp(this Result result) => result.IsSuccess ? Results.NoContent() : result.Error.ToProblem();
}

/// <summary>
/// Endpoints HTTP: só traduzem HTTP ↔ commands/queries. Nenhuma regra de negócio aqui.
/// Autenticação (JWT/cookie) é outro adapter: o login devolve o ID do usuário e a emissão
/// do token fica a cargo da borda.
/// </summary>
internal static class Endpoints
{
    public sealed record RegisterRequest(string Email, string Name, string Password);
    public sealed record VerifyEmailRequest(string Email, string Token);
    public sealed record LoginRequest(string Email, string Password);
    public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);
    public sealed record ForgotPasswordRequest(string Email);
    public sealed record ResetPasswordRequest(string Email, string Token, string NewPassword);
    public sealed record RenameRequest(string Name);
    public sealed record CreateRoleRequest(string Name, string? Description);

    public static void MapUserEndpoints(this IEndpointRouteBuilder app)
    {
        var auth = app.MapGroup("/api/auth");

        auth.MapPost("/register", async (RegisterRequest body, IDispatcher d, CancellationToken ct) =>
        {
            var result = await d.Send(new RegisterUserCommand(body.Email, body.Name, body.Password), ct);
            return result.IsSuccess ? Results.Created($"/api/users/{result.Value}", new { id = result.Value }) : result.Error.ToProblem();
        });

        auth.MapPost("/verify-email", async (VerifyEmailRequest body, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new VerifyEmailCommand(body.Email, body.Token), ct)).ToHttp());

        auth.MapPost("/login", async (LoginRequest body, IDispatcher d, CancellationToken ct) =>
        {
            var result = await d.Send(new LoginCommand(body.Email, body.Password), ct);
            return result.IsSuccess ? Results.Ok(new { userId = result.Value }) : result.Error.ToProblem();
        });

        // Sempre 202: não revela se o e-mail existe.
        auth.MapPost("/forgot-password", async (ForgotPasswordRequest body, IDispatcher d, CancellationToken ct) =>
        {
            await d.Send(new RequestPasswordResetCommand(body.Email), ct);
            return Results.Accepted();
        });

        auth.MapPost("/reset-password", async (ResetPasswordRequest body, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new ResetPasswordCommand(body.Email, body.Token, body.NewPassword), ct)).ToHttp());

        var users = app.MapGroup("/api/users");

        users.MapGet("/", async (int? page, int? pageSize, string? search, UserStatus? status, IDispatcher d, CancellationToken ct) =>
            Results.Ok(await d.Query(new ListUsersQuery(page ?? 1, pageSize ?? 20, search, status), ct)));

        users.MapGet("/{id:guid}", async (Guid id, IDispatcher d, CancellationToken ct) =>
        {
            var result = await d.Query(new GetUserQuery(id), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : result.Error.ToProblem();
        });

        users.MapPut("/{id:guid}/name", async (Guid id, RenameRequest body, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new RenameUserCommand(id, body.Name), ct)).ToHttp());

        users.MapPost("/{id:guid}/change-password", async (Guid id, ChangePasswordRequest body, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new ChangePasswordCommand(id, body.CurrentPassword, body.NewPassword), ct)).ToHttp());

        users.MapPost("/{id:guid}/deactivate", async (Guid id, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new DeactivateUserCommand(id), ct)).ToHttp());

        users.MapPost("/{id:guid}/reactivate", async (Guid id, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new ReactivateUserCommand(id), ct)).ToHttp());

        users.MapPost("/{id:guid}/roles/{roleId:guid}", async (Guid id, Guid roleId, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new AssignRoleCommand(id, roleId), ct)).ToHttp());

        users.MapDelete("/{id:guid}/roles/{roleId:guid}", async (Guid id, Guid roleId, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new RevokeRoleCommand(id, roleId), ct)).ToHttp());

        var roles = app.MapGroup("/api/roles");

        roles.MapGet("/", async (IDispatcher d, CancellationToken ct) => Results.Ok(await d.Query(new ListRolesQuery(), ct)));

        roles.MapPost("/", async (CreateRoleRequest body, IDispatcher d, CancellationToken ct) =>
        {
            var result = await d.Send(new CreateRoleCommand(body.Name, body.Description), ct);
            return result.IsSuccess ? Results.Created($"/api/roles/{result.Value}", new { id = result.Value }) : result.Error.ToProblem();
        });
    }
}
