using Microsoft.EntityFrameworkCore;

namespace Template.Infrastructure.Persistence;

public enum DatabaseProvider { Sqlite, Postgres, SqlServer }

public sealed class DatabaseOptions
{
    public DatabaseProvider Provider { get; set; } = DatabaseProvider.Sqlite;
    public string ConnectionString { get; set; } = "Data Source=template.db";
    public bool MigrateOnStartup { get; set; }
}

public static class DatabaseProviderExtensions
{
    /// <summary>Assembly de migrations de cada provedor (ADR-07: migrations por provedor).</summary>
    public static string MigrationsAssembly(this DatabaseProvider provider) => $"Template.Migrations.{provider}";

    /// <summary>
    /// ÚNICO ponto que conhece os drivers. Trocar de banco = trocar configuração.
    /// </summary>
    public static DbContextOptionsBuilder UseProvider(
        this DbContextOptionsBuilder builder, DatabaseProvider provider, string connectionString)
    {
        var migrations = provider.MigrationsAssembly();
        return provider switch
        {
            DatabaseProvider.Sqlite => builder.UseSqlite(connectionString, o => o.MigrationsAssembly(migrations)),
            DatabaseProvider.Postgres => builder.UseNpgsql(connectionString, o => o.MigrationsAssembly(migrations)),
            DatabaseProvider.SqlServer => builder.UseSqlServer(connectionString, o => o.MigrationsAssembly(migrations)),
            _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, "Provedor não suportado."),
        };
    }
}
