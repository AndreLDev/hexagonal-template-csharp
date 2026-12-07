using Microsoft.AspNetCore.Http.Timeouts;
using Template.Api;
using Template.Composition;
using Template.Infrastructure;
using Template.Infrastructure.Persistence;

// Composition root. Dois modos:
// - `Template.Api` (servidor): atende HTTP. Em produção roda SÓ com o usuário de privilégio
//   mínimo do banco e Database__MigrateOnStartup=false;
// - `Template.Api migrate`: prepara o banco e sai (migrations com o dono do banco, usuário de
//   privilégio mínimo, papéis e administrador inicial). No compose roda num contêiner à parte.

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

// O banco é escolhido por configuração (appsettings / variáveis de ambiente):
//   Database__Provider=Postgres  Database__ConnectionString="Host=..."
var database = config.GetSection("Database").Get<DatabaseOptions>() ?? new DatabaseOptions();
var tenancy = config.GetSection("Tenancy").Get<TenancyOptions>() ?? new TenancyOptions();
var jwt = config.GetSection("Jwt").Get<JwtOptions>() ?? new JwtOptions();
var limits = config.GetSection("RateLimit").Get<RateLimitOptions>() ?? new RateLimitOptions();
var admin = config.GetSection("Admin").Get<AdminSeedOptions>() ?? new AdminSeedOptions();
var openRegistration = config.GetValue("Users:OpenRegistration", true);
var logEmailBody = config.GetValue("Users:LogEmailBody", false);

// Cada grupo de endpoints diz quais rotas dele são sensíveis; a proteção é genérica.
var routePolicy = new RoutePolicy().UserRoutePolicy();

builder.WebHost.ConfigureKestrel(k =>
{
    k.AddServerHeader = false;
    // Formulários e JSON são pequenos: corpo grande demais é recusado na hora.
    k.Limits.MaxRequestBodySize = 256 * 1024;
});

using var startupLogs = LoggerFactory.Create(l => l.AddConsole());
var logger = startupLogs.CreateLogger("Template.Api");

builder.Services
    .AddTemplateInfrastructure(database, ModuleCatalog.All(logEmailBody))
    .AddOutboxProcessor()
    .AddProblemDetails()
    .AddSingleton(tenancy)
    .AddJwtSessions(jwt, JwtSetup.KeyFrom(jwt, logger))
    .AddPerOriginRateLimit(routePolicy, limits)
    .AddRequestTimeouts(o => o.DefaultPolicy = new RequestTimeoutPolicy
    {
        // Uma consulta travada não segura a conexão para sempre.
        Timeout = TimeSpan.FromSeconds(30),
        TimeoutStatusCode = StatusCodes.Status503ServiceUnavailable,
    });

var app = builder.Build();

if (args is ["migrate", ..])
{
    await Setup.RunAsync(app.Services, database, tenancy, admin, logger);
    logger.LogInformation("Banco preparado");
    return;
}

if (database.MigrateOnStartup)
    await Setup.RunAsync(app.Services, database, tenancy, admin, logger);

// Ordem importa: cabeçalhos em tudo; tenant antes da autenticação (o token é conferido contra
// ele); limite por origem antes de qualquer trabalho; quem pede vai para o escopo por último.
app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseExceptionHandler();
app.UseMiddleware<TenantMiddleware>();
app.UseRateLimiter();
app.UseRequestTimeouts();
app.UseAuthentication();
app.UseMiddleware<RequesterMiddleware>();
app.MapUserEndpoints(openRegistration);
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.Run();

public partial class Program;
