using Microsoft.EntityFrameworkCore;
using Template.Api;
using Template.Composition;
using Template.Infrastructure;
using Template.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);

// O banco é escolhido por configuração (appsettings / variáveis de ambiente):
//   Database__Provider=Postgres  Database__ConnectionString="Host=..."
var database = builder.Configuration.GetSection("Database").Get<DatabaseOptions>() ?? new DatabaseOptions();

builder.Services
    .AddTemplateInfrastructure(database, ModuleCatalog.All())
    .AddOutboxProcessor()
    .AddProblemDetails();

var app = builder.Build();

if (database.MigrateOnStartup)
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
}

app.UseExceptionHandler();
app.UseMiddleware<TenantMiddleware>();
app.MapUserEndpoints();
app.MapGet("/health", () => Results.Ok(new { status = "ok", provider = database.Provider.ToString() }));

app.Run();

public partial class Program;
