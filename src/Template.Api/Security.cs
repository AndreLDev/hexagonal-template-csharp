using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Template.Application.Abstractions;
using Template.Application.Abstractions.Messaging;
using Template.Infrastructure.Services;
using Template.Users.Application;

namespace Template.Api;

// Camada de proteção HTTP (vale para todas as rotas):
// - JWT (HS256) com a sessão conferida a cada requisição (papéis ATUAIS, revogação);
// - limite de requisições por origem, mais apertado em login e escritas públicas;
// - tempo máximo por requisição e tamanho máximo do corpo (Program.cs);
// - cabeçalhos de segurança em toda resposta.

/// <summary>Configuração do JWT (<c>Jwt:Secret</c>, 32+ caracteres; <c>Jwt:SessionHours</c>).</summary>
public sealed class JwtOptions
{
    public string? Secret { get; set; }
    public int SessionHours { get; set; } = 12;
}

internal static class Claims
{
    public const string Subject = "sub";
    public const string Tenant = "tid";
    public const string Name = "name";
    public const string Email = "email";
    public const string Role = "role";
    public const string IssuedAt = "iat";
}

/// <summary>Emite o token da sessão. A conferência fica no <see cref="SessionValidation"/>.</summary>
internal sealed class TokenIssuer(SymmetricSecurityKey key, JwtOptions options)
{
    public (string Token, long ExpiresAt) Issue(Guid tenant, UserDto user)
    {
        var now = DateTimeOffset.UtcNow;
        var expires = now.AddHours(options.SessionHours);
        var claims = new Dictionary<string, object>
        {
            [Claims.Subject] = user.Id.ToString(),
            [Claims.Tenant] = tenant.ToString(),
            [Claims.Name] = user.Name,
            [Claims.Email] = user.Email,
            [Claims.Role] = user.Roles.ToArray(),
        };
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Claims = claims,
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = expires.UtcDateTime,
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256),
        });
        return (token, expires.ToUnixTimeSeconds());
    }
}

internal static class JwtSetup
{
    public static SymmetricSecurityKey KeyFrom(JwtOptions options, ILogger logger)
    {
        var secret = options.Secret;
        if (string.IsNullOrWhiteSpace(secret))
        {
            logger.LogWarning("Jwt:Secret não definido: usando um segredo aleatório (sessões caem ao reiniciar). Defina em produção!");
            secret = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(48));
        }
        else if (secret.Length < 32)
        {
            throw new InvalidOperationException("Jwt:Secret precisa de 32+ caracteres.");
        }
        return new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret));
    }

    public static IServiceCollection AddJwtSessions(this IServiceCollection services, JwtOptions options, SymmetricSecurityKey key)
    {
        services.AddSingleton(options);
        services.AddSingleton(new TokenIssuer(key, options));
        services.AddMemoryCache(o => o.SizeLimit = SessionValidation.MaxEntries);
        services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(o =>
            {
                o.MapInboundClaims = false;
                o.TokenValidationParameters = new TokenValidationParameters
                {
                    IssuerSigningKey = key,
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                    ValidateIssuer = false,
                    ValidateAudience = false,
                    ClockSkew = TimeSpan.FromSeconds(30),
                    NameClaimType = Claims.Name,
                    RoleClaimType = Claims.Role,
                };
                o.Events = new JwtBearerEvents { OnTokenValidated = SessionValidation.OnTokenValidatedAsync };
            });
        return services;
    }
}

/// <summary>
/// Confere, a cada requisição autenticada, se a sessão do token ainda vale e troca os papéis do
/// token pelos ATUAIS. Um JWT sozinho não se revoga: trocar a senha, desativar a conta ou retirar
/// um papel precisa derrubar quem já estava logado. Um cache curto evita ir ao banco a cada
/// requisição; o preço é que uma revogação leva até <see cref="Ttl"/> para valer.
/// </summary>
internal static class SessionValidation
{
    public static readonly TimeSpan Ttl = TimeSpan.FromSeconds(30);
    public const int MaxEntries = 10_000;

    public static async Task OnTokenValidatedAsync(TokenValidatedContext context)
    {
        var services = context.HttpContext.RequestServices;
        var principal = context.Principal!;
        var tenant = services.GetRequiredService<ITenantContext>();
        if (!tenant.HasTenant || principal.FindFirstValue(Claims.Tenant) != tenant.TenantId.Value.ToString())
        {
            context.Fail("Token emitido para outro tenant.");
            return;
        }
        if (!Guid.TryParse(principal.FindFirstValue(Claims.Subject), out var userId)
            || !long.TryParse(principal.FindFirstValue(Claims.IssuedAt), out var issuedAt))
        {
            context.Fail("Token sem usuário ou emissão.");
            return;
        }

        var cache = services.GetRequiredService<IMemoryCache>();
        var key = (tenant.TenantId.Value, userId, issuedAt);
        if (!cache.TryGetValue(key, out IReadOnlyList<string>? roles))
        {
            roles = await services.GetRequiredService<IDispatcher>().Query(new SessionRolesQuery(userId, issuedAt), context.HttpContext.RequestAborted);
            cache.Set(key, roles, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = Ttl, Size = 1 });
        }
        if (roles is null)
        {
            context.Fail("Sessão encerrada.");
            return;
        }

        var identity = new ClaimsIdentity(
            principal.Claims.Where(c => c.Type != Claims.Role).Concat(roles.Select(r => new Claim(Claims.Role, r))),
            JwtBearerDefaults.AuthenticationScheme, Claims.Name, Claims.Role);
        context.Principal = new ClaimsPrincipal(identity);
    }
}

/// <summary>
/// Adapter primário: passa quem está autenticado para o escopo da requisição. A permissão é
/// decidida nos casos de uso, a partir do <see cref="Requester"/>.
/// </summary>
internal sealed class RequesterMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context, RequesterContext requester)
    {
        var user = context.User;
        if (user.Identity?.IsAuthenticated == true && Guid.TryParse(user.FindFirstValue(Claims.Subject), out var id))
            requester.Set(new Requester(id, user.FindAll(Claims.Role).Select(c => c.Value).ToList()));
        return next(context);
    }
}

/// <summary>
/// Quais rotas são sensíveis. Cada grupo de endpoints declara as suas (ver
/// <see cref="Endpoints"/>); o limitador é genérico.
/// </summary>
internal sealed class RoutePolicy
{
    public enum Class { General, PublicWrite, Auth }

    private readonly HashSet<string> _auth = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<(string Method, string Path)> _publicWrite = [];

    /// <summary>Rotas de autenticação (qualquer método): alvo de força bruta.</summary>
    public RoutePolicy Auth(params string[] paths)
    {
        _auth.UnionWith(paths);
        return this;
    }

    /// <summary>Escrita pública sem login (ex.: um formulário de contato).</summary>
    public RoutePolicy PublicWrite(string method, string path)
    {
        _publicWrite.Add((method.ToUpperInvariant(), path.ToLowerInvariant()));
        return this;
    }

    public Class Classify(string method, string path)
    {
        var normalized = path.TrimEnd('/');
        if (_auth.Contains(normalized))
            return Class.Auth;
        return _publicWrite.Contains((method.ToUpperInvariant(), normalized.ToLowerInvariant())) ? Class.PublicWrite : Class.General;
    }
}

/// <summary>Quantas requisições cada classe aceita por minuto e por origem.</summary>
public sealed class RateLimitOptions
{
    public int AuthPerMinute { get; set; } = 10;
    public int PublicWritePerMinute { get; set; } = 20;
    public int GeneralPerMinute { get; set; } = 600;
}

internal static class RateLimiting
{
    /// <summary>
    /// IP do cliente, colocado por quem está na frente da API: o Caddy SOBRESCREVE este cabeçalho
    /// com o IP real (ver deploy/Caddyfile). A API só é alcançável pela rede interna do compose,
    /// então ninguém de fora consegue forjá-lo direto.
    /// </summary>
    public const string ClientIpHeader = "X-Client-Ip";

    /// <summary>
    /// Origem para o limite: o IPv4 inteiro ou o prefixo /64 do IPv6 (quem tem um /64 tem
    /// bilhões de endereços; contar por endereço deixaria contornar o limite).
    /// <c>null</c> = chamada interna (healthcheck, um BFF montando páginas).
    /// </summary>
    public static string? ClientOrigin(HttpContext context)
    {
        if (!IPAddress.TryParse(context.Request.Headers[ClientIpHeader].ToString().Trim(), out var ip))
            return null;
        if (ip.IsIPv4MappedToIPv6)
            ip = ip.MapToIPv4();
        if (ip.AddressFamily == AddressFamily.InterNetwork)
            return ip.ToString();
        var bytes = ip.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
    }

    public static IServiceCollection AddPerOriginRateLimit(this IServiceCollection services, RoutePolicy policy, RateLimitOptions limits)
    {
        services.AddRateLimiter(o =>
        {
            o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            {
                var cls = policy.Classify(context.Request.Method, context.Request.Path);
                var origin = ClientOrigin(context);
                // Sem IP = chamada interna: fica fora do limite geral. Login e escritas
                // públicas contam sempre, mesmo sem IP.
                if (origin is null && cls == RoutePolicy.Class.General)
                    return RateLimitPartition.GetNoLimiter("interno");

                var permits = cls switch
                {
                    RoutePolicy.Class.Auth => limits.AuthPerMinute,
                    RoutePolicy.Class.PublicWrite => limits.PublicWritePerMinute,
                    _ => limits.GeneralPerMinute,
                };
                return RateLimitPartition.GetFixedWindowLimiter($"{cls}:{origin ?? "interno"}", _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = permits,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                });
            });
            o.OnRejected = async (rejected, ct) =>
            {
                var context = rejected.HttpContext;
                var retryAfter = rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) ? (int)Math.Ceiling(wait.TotalSeconds) : 60;
                context.Response.Headers.RetryAfter = retryAfter.ToString(System.Globalization.CultureInfo.InvariantCulture);
                context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("RateLimit")
                    .LogWarning("Limite de requisições atingido: {Origin} {Path}", ClientOrigin(context) ?? "interno", context.Request.Path);
                await Results.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: "rate_limited",
                    detail: "Muitas tentativas em pouco tempo. Aguarde um minuto e tente de novo.").ExecuteAsync(context);
            };
        });
        return services;
    }
}

/// <summary>Cabeçalhos de segurança em toda resposta da API (nada em iframe; JSON nunca vai para cache).</summary>
internal sealed class SecurityHeadersMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        context.Response.OnStarting(() =>
        {
            var h = context.Response.Headers;
            h.XContentTypeOptions = "nosniff";
            h.XFrameOptions = "DENY";
            h["Referrer-Policy"] = "no-referrer";
            h.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'";
            h["Cross-Origin-Resource-Policy"] = "same-origin";
            // Padrão: nada em cache. Só rotas que dizem o contrário ficam em cache.
            if (!h.ContainsKey("Cache-Control"))
                h.CacheControl = "no-store";
            return Task.CompletedTask;
        });
        return next(context);
    }
}
