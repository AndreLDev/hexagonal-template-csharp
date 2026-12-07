using Template.Application.Abstractions;
using Template.Application.Abstractions.Messaging;
using Template.Infrastructure.Services;
using Template.SharedKernel;
using Template.Users.Application;
using Template.Users.Domain;

namespace Template.Api;

/// <summary>Tenant padrão da instalação, usado quando a requisição não informa <c>X-Tenant-Id</c>.</summary>
public sealed class TenancyOptions
{
    public Guid DefaultTenantId { get; set; } = Guid.Parse("00000000-0000-0000-0000-000000000001");
}

/// <summary>Adapter primário: extrai o tenant do cabeçalho (ou o padrão) e o coloca no escopo da requisição.</summary>
internal sealed class TenantMiddleware(RequestDelegate next, TenancyOptions options)
{
    public const string Header = "X-Tenant-Id";

    public async Task InvokeAsync(HttpContext context, TenantContext tenant)
    {
        if (context.Request.Path.StartsWithSegments("/api"))
        {
            var raw = context.Request.Headers[Header].ToString();
            if (string.IsNullOrEmpty(raw))
            {
                tenant.Set(new TenantId(options.DefaultTenantId));
            }
            else if (Guid.TryParse(raw, out var tenantId) && tenantId != Guid.Empty)
            {
                tenant.Set(new TenantId(tenantId));
            }
            else
            {
                await Results.Problem(statusCode: 400, title: "tenant.invalid", detail: $"Cabeçalho {Header} inválido.").ExecuteAsync(context);
                return;
            }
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
            ErrorType.Unauthorized => StatusCodes.Status401Unauthorized,
            ErrorType.Forbidden => StatusCodes.Status403Forbidden,
            ErrorType.NotFound => StatusCodes.Status404NotFound,
            ErrorType.Conflict => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status500InternalServerError,
        },
        title: error.Code,
        detail: error.Message);

    public static IResult ToHttp(this Result result) => result.IsSuccess ? Results.NoContent() : result.Error.ToProblem();

    public static IResult ToHttp<T>(this Result<T> result) => result.IsSuccess ? Results.Ok(result.Value) : result.Error.ToProblem();
}

/// <summary>
/// Endpoints HTTP: só traduzem HTTP ↔ commands/queries e emitem o JWT no login. Nenhuma regra
/// de negócio nem de permissão aqui: quem decide é o caso de uso (ver <see cref="Requester"/>).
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
    public sealed record CreateMemberRequest(string Email, string Name, string Password, string Role);

    /// <summary>Rotas deste grupo que precisam de limite apertado (força bruta e robôs).</summary>
    public static RoutePolicy UserRoutePolicy(this RoutePolicy policy) => policy.Auth(
        "/api/auth/login",
        "/api/auth/register",
        "/api/auth/forgot-password",
        "/api/auth/reset-password",
        "/api/auth/change-password",
        "/api/auth/verify-email");

    /// <param name="openRegistration">Cadastro aberto. Desligado, só o administrador cria contas (<c>POST /api/admin/users</c>).</param>
    public static void MapUserEndpoints(this IEndpointRouteBuilder app, bool openRegistration)
    {
        var auth = app.MapGroup("/api/auth");

        if (openRegistration)
        {
            auth.MapPost("/register", async (RegisterRequest body, IDispatcher d, CancellationToken ct) =>
            {
                var result = await d.Send(new RegisterUserCommand(body.Email, body.Name, body.Password), ct);
                return result.IsSuccess ? Results.Created($"/api/users/{result.Value}", new { id = result.Value }) : result.Error.ToProblem();
            });
        }

        auth.MapPost("/verify-email", async (VerifyEmailRequest body, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new VerifyEmailCommand(body.Email, body.Token), ct)).ToHttp());

        // Login: devolve o JWT da sessão + dados do usuário.
        auth.MapPost("/login", async (LoginRequest body, IDispatcher d, RequesterContext requester, ITenantContext tenant, TokenIssuer issuer, CancellationToken ct) =>
        {
            var login = await d.Send(new LoginCommand(body.Email, body.Password), ct);
            if (login.IsFailure)
                return login.Error.ToProblem();

            // Acabou de provar quem é: lê os próprios dados para montar a sessão.
            requester.Set(new Requester(login.Value, []));
            var user = await d.Query(new GetUserQuery(login.Value), ct);
            if (user.IsFailure)
                return user.Error.ToProblem();

            var (token, expiresAt) = issuer.Issue(tenant.TenantId.Value, user.Value);
            var u = user.Value;
            return Results.Ok(new { token, expiresAt, user = new { u.Id, u.Name, u.Email, u.Roles } });
        });

        auth.MapGet("/me", async (IDispatcher d, IRequesterContext requester, CancellationToken ct) =>
            (await d.Query(new GetUserQuery(requester.Current.UserId), ct)).ToHttp());

        // Encerra as outras sessões: o cliente entra de novo com a senha nova.
        auth.MapPost("/change-password", async (ChangePasswordRequest body, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new ChangePasswordCommand(body.CurrentPassword, body.NewPassword), ct)).ToHttp());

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
            (await d.Query(new ListUsersQuery(page ?? 1, pageSize ?? 20, search, status), ct)).ToHttp());

        users.MapGet("/{id:guid}", async (Guid id, IDispatcher d, CancellationToken ct) =>
            (await d.Query(new GetUserQuery(id), ct)).ToHttp());

        users.MapPut("/{id:guid}/name", async (Guid id, RenameRequest body, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new RenameUserCommand(id, body.Name), ct)).ToHttp());

        users.MapPost("/{id:guid}/deactivate", async (Guid id, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new DeactivateUserCommand(id), ct)).ToHttp());

        users.MapPost("/{id:guid}/reactivate", async (Guid id, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new ReactivateUserCommand(id), ct)).ToHttp());

        users.MapPost("/{id:guid}/roles/{roleId:guid}", async (Guid id, Guid roleId, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new AssignRoleCommand(id, roleId), ct)).ToHttp());

        users.MapDelete("/{id:guid}/roles/{roleId:guid}", async (Guid id, Guid roleId, IDispatcher d, CancellationToken ct) =>
            (await d.Send(new RevokeRoleCommand(id, roleId), ct)).ToHttp());

        var roles = app.MapGroup("/api/roles");

        roles.MapGet("/", async (IDispatcher d, CancellationToken ct) => (await d.Query(new ListRolesQuery(), ct)).ToHttp());

        roles.MapPost("/", async (CreateRoleRequest body, IDispatcher d, CancellationToken ct) =>
        {
            var result = await d.Send(new CreateRoleCommand(body.Name, body.Description), ct);
            return result.IsSuccess ? Results.Created($"/api/roles/{result.Value}", new { id = result.Value }) : result.Error.ToProblem();
        });

        // Admin cria (ou promove) uma conta já verificada, com o papel informado.
        app.MapPost("/api/admin/users", async (CreateMemberRequest body, IDispatcher d, CancellationToken ct) =>
        {
            var result = await d.Send(new CreateMemberCommand(body.Email, body.Name, body.Password, body.Role), ct);
            return result.IsSuccess ? Results.Created($"/api/users/{result.Value}", new { id = result.Value }) : result.Error.ToProblem();
        });
    }
}
