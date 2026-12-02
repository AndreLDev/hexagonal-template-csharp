using Microsoft.EntityFrameworkCore.Design;
using Template.Composition;
using Template.Infrastructure.Persistence;

namespace Template.Migrations.SqlServer;

public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    // Não conecta: gerar migrations não exige banco rodando.
    public AppDbContext CreateDbContext(string[] args) =>
        ModuleCatalog.CreateContext(DatabaseProvider.SqlServer, "Server=localhost;Database=template;User Id=sa;Password=Your_password123;TrustServerCertificate=true");
}
