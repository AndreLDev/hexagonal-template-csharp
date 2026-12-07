using Microsoft.EntityFrameworkCore;
using Template.Application.Abstractions;
using Template.Application.Abstractions.Messaging;
using Template.Composition;
using Template.Infrastructure.Persistence;
using Template.Infrastructure.Services;
using Template.SharedKernel;
using Template.Users.Application;
using Template.Users.Domain;

namespace Template.Api;

/// <summary>Administrador inicial (<c>Admin:Email</c>, <c>Admin:Password</c>, <c>Admin:Name</c>).</summary>
public sealed class AdminSeedOptions
{
    public string? Email { get; set; }
    public string? Password { get; set; }
    public string Name { get; set; } = "Administrador";
}

/// <summary>
/// Prepara o banco: migrations, usuário de privilégio mínimo (Postgres), papéis e administrador
/// inicial. Idempotente: pode rodar a cada deploy.
/// </summary>
/// <remarks>
/// Em produção roda pelo comando <c>migrate</c>, num contêiner à parte, com o dono do banco
/// (<see cref="DatabaseOptions.AdminConnectionString"/>); a API sobe depois só com o usuário de
/// privilégio mínimo e <c>MigrateOnStartup=false</c>. A senha do dono do banco nunca fica no
/// processo que atende a internet.
/// </remarks>
internal static class Setup
{
    public static async Task RunAsync(IServiceProvider services, DatabaseOptions database, TenancyOptions tenancy, AdminSeedOptions admin, ILogger logger)
    {
        var adminConnection = database.AdminConnectionString ?? database.ConnectionString;
        await using (var context = ModuleCatalog.CreateContext(database.Provider, adminConnection))
            await context.Database.MigrateAsync();

        if (database.Provider == DatabaseProvider.Postgres)
        {
            if (database.AdminConnectionString is not null && !string.IsNullOrEmpty(database.AppPassword))
            {
                await PostgresHardening.ProvisionAppRoleAsync(database.AdminConnectionString, database.AppUser, database.AppPassword);
                logger.LogInformation("Usuário do banco com privilégio mínimo pronto: {User}", database.AppUser);
            }
            else if (await PostgresHardening.IsSuperuserAsync(database.ConnectionString))
            {
                logger.LogWarning("A API está usando um SUPERUSUÁRIO do Postgres. Defina Database:AdminConnectionString e Database:AppPassword para rodar com privilégio mínimo.");
            }
        }

        // A própria aplicação (pode tudo) garante os papéis e o administrador inicial.
        await using var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Set(new TenantId(tenancy.DefaultTenantId));
        scope.ServiceProvider.GetRequiredService<RequesterContext>().Set(Requester.System());
        var dispatcher = scope.ServiceProvider.GetRequiredService<IDispatcher>();

        foreach (var role in Roles.BuiltIn)
        {
            var created = await dispatcher.Send(new CreateRoleCommand(role, null));
            if (created.IsFailure && created.Error != RoleErrors.NameAlreadyInUse)
                throw new InvalidOperationException(created.Error.Message);
        }

        if (!string.IsNullOrWhiteSpace(admin.Email) && !string.IsNullOrEmpty(admin.Password))
        {
            var created = await dispatcher.Send(new CreateMemberCommand(admin.Email, admin.Name, admin.Password, Roles.Admin));
            if (created.IsFailure)
                throw new InvalidOperationException($"administrador inicial: {created.Error.Message}");
            logger.LogInformation("Administrador garantido: {Email}", admin.Email);
        }
    }
}
