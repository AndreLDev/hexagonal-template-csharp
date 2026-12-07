using System.Text.RegularExpressions;
using Npgsql;

namespace Template.Infrastructure.Persistence;

/// <summary>
/// Endurecimento do Postgres: a API roda com um usuário de <b>privilégio mínimo</b>.
/// </summary>
/// <remarks>
/// O dono do banco (o do <c>POSTGRES_USER</c>, superusuário na imagem oficial) só é usado pelo
/// comando <c>migrate</c>, para aplicar as migrations e (re)criar o usuário da aplicação. Em
/// funcionamento a API usa o usuário da aplicação, que:
/// <list type="bullet">
/// <item>não é superusuário, não cria bancos nem papéis;</item>
/// <item>não cria, altera nem apaga tabelas, nem faz <c>TRUNCATE</c>;</item>
/// <item>não altera nem apaga as tabelas de histórico (<see cref="AppendOnly"/>);</item>
/// <item>não mexe no controle de migrations; tem tempo máximo de consulta.</item>
/// </list>
/// Assim, mesmo que alguém explore uma falha na API, não consegue apagar o banco nem reescrever o histórico.
/// </remarks>
public static partial class PostgresHardening
{
    /// <summary>
    /// Tabelas de histórico: a API só insere e lê. Ao criar um livro-razão (movimentos,
    /// lançamentos, auditoria), acrescente aqui — e confira que o adapter nunca faz UPDATE/DELETE nela.
    /// </summary>
    public static readonly IReadOnlyList<string> AppendOnly = ["infra_inbox"];

    [GeneratedRegex("^[a-z_][a-z0-9_]{0,39}$")]
    private static partial Regex RoleName();

    public static async Task ProvisionAppRoleAsync(string adminConnectionString, string role, string password, CancellationToken ct = default)
    {
        if (!RoleName().IsMatch(role))
            throw new ArgumentException("Database:AppUser inválido (use letras minúsculas, números e _).", nameof(role));
        if (password.Length < 16 || password.Contains('\0'))
            throw new ArgumentException("Database:AppPassword precisa de 16+ caracteres.", nameof(password));

        // Identificador validado acima; a senha vira literal SQL com aspas escapadas
        // (CREATE/ALTER ROLE não aceitam parâmetros).
        var pass = password.Replace("'", "''", StringComparison.Ordinal);
        string[] statements =
        [
            $"DO $$ BEGIN IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = '{role}') THEN CREATE ROLE {role} LOGIN; END IF; END $$",
            $"ALTER ROLE {role} WITH LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS CONNECTION LIMIT 40 PASSWORD '{pass}'",
            "REVOKE ALL ON SCHEMA public FROM PUBLIC",
            $"REVOKE CREATE ON SCHEMA public FROM {role}",
            $"GRANT USAGE ON SCHEMA public TO {role}",
            $"REVOKE ALL ON ALL TABLES IN SCHEMA public FROM {role}",
            $"GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO {role}",
            $"GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO {role}",
            // Ninguém esvazia tabela inteira pela API.
            $"REVOKE TRUNCATE ON ALL TABLES IN SCHEMA public FROM {role}",
            // Histórico: só inserir e ler.
            $"REVOKE UPDATE, DELETE ON {string.Join(", ", AppendOnly)} FROM {role}",
            $"REVOKE ALL ON \"__EFMigrationsHistory\" FROM {role}",
            // Tempo máximo de consulta e de transação parada: evita travar o banco.
            $"ALTER ROLE {role} SET statement_timeout = '15s'",
            $"ALTER ROLE {role} SET idle_in_transaction_session_timeout = '30s'",
        ];

        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync(ct);
        foreach (var sql in statements)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            try
            {
                await command.ExecuteNonQueryAsync(ct);
            }
            catch (PostgresException ex)
            {
                // Não mostra a senha: só diz qual passo falhou.
                var step = string.Join(' ', sql.Split(' ').Take(3));
                throw new InvalidOperationException($"preparar usuário da aplicação ({step}): {ex.MessageText}", ex);
            }
        }
    }

    /// <summary>A conexão do dia a dia é de um superusuário? (configuração insegura)</summary>
    public static async Task<bool> IsSuperuserAsync(string connectionString, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("SELECT rolsuper FROM pg_roles WHERE rolname = current_user", connection);
        return await command.ExecuteScalarAsync(ct) is true;
    }
}
