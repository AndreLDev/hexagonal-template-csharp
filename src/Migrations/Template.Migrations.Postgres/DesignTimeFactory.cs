using Microsoft.EntityFrameworkCore.Design;
using Template.Composition;
using Template.Infrastructure.Persistence;

namespace Template.Migrations.Postgres;

public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    // Não conecta: gerar migrations não exige banco rodando.
    public AppDbContext CreateDbContext(string[] args) =>
        ModuleCatalog.CreateContext(DatabaseProvider.Postgres, "Host=localhost;Database=template;Username=postgres;Password=postgres");
}
