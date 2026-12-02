using Microsoft.EntityFrameworkCore.Design;
using Template.Composition;
using Template.Infrastructure.Persistence;

namespace Template.Migrations.Sqlite;

public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args) =>
        ModuleCatalog.CreateContext(DatabaseProvider.Sqlite, "Data Source=design.db");
}
