using Microsoft.EntityFrameworkCore;

namespace Template.Infrastructure.Persistence;

public enum DatabaseProvider { Sqlite, Postgres, SqlServer }

public sealed class DatabaseOptions
{
    public DatabaseProvider Provider { get; set; } = DatabaseProvider.Sqlite;
    public string ConnectionString { get; set; } = "Data Source=template.db";
    /// <summary>Preparar o banco (migrations, papéis, administrador inicial) ao subir. Em produção: false, quem prepara é o comando <c>migrate</c>.</summary>
    public bool MigrateOnStartup { get; set; }

    /// <summary>Dono do banco: só o comando <c>migrate</c> usa (migrations e o usuário da aplicação). Sem ela, migra com <see cref="ConnectionString"/>.</summary>
    public string? AdminConnectionString { get; set; }

    /// <summary>Usuário de privilégio mínimo do Postgres que o <c>migrate</c> prepara (o mesmo da <see cref="ConnectionString"/>).</summary>
    public string AppUser { get; set; } = "template_app";

    public string? AppPassword { get; set; }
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
