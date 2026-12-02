using Microsoft.EntityFrameworkCore;

using Template.Users.Infrastructure;
using Template.Infrastructure.Modules;
using Template.Infrastructure.Persistence;
using Template.Infrastructure.Services;

namespace Template.Composition;

public static class ModuleCatalog
{
    /// <summary>Todos os bounded contexts da aplicação. Novo módulo = nova linha aqui.</summary>
    public static IModule[] All() => [new UsersModule()];

    /// <summary>Cria um contexto fora da DI (design-time, ferramentas). Sem tenant: só use com IgnoreQueryFilters.</summary>
    public static AppDbContext CreateContext(DatabaseProvider provider, string connectionString)
    {
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseProvider(provider, connectionString);
        return new AppDbContext(builder.Options, All(), new TenantContext());
    }
}
