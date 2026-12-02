using Microsoft.EntityFrameworkCore;
using Template.Composition;
using Template.DataMigrator;
using Template.Infrastructure.Persistence;
using Template.Users.Application;

namespace Template.IntegrationTests;

public sealed class DataMigratorTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    [Fact]
    public async Task Verificacao_detecta_divergencia_apos_a_copia()
    {
        var fixture = new SqliteFixture();
        await using var source = await TestApp.StartAsync(DatabaseProvider.Sqlite, fixture.NewDatabase());
        await source.Send(Tenant, new RegisterUserCommand("ana@exemplo.com", "Ana", "SenhaForte123"));

        var targetCs = fixture.NewDatabase();
        await using (var sourceDb = ModuleCatalog.CreateContext(DatabaseProvider.Sqlite, source.ConnectionString))
        await using (var targetDb = ModuleCatalog.CreateContext(DatabaseProvider.Sqlite, targetCs))
            Assert.True((await new DatabaseCopier().CopyAsync(sourceDb, targetDb)).Success);

        // Alguém altera um valor no destino "por fora": a verificação precisa acusar.
        await using (var targetDb = ModuleCatalog.CreateContext(DatabaseProvider.Sqlite, targetCs))
            await targetDb.Database.ExecuteSqlRawAsync("UPDATE users_user SET Name = 'Ana Alterada'");

        await using (var sourceDb = ModuleCatalog.CreateContext(DatabaseProvider.Sqlite, source.ConnectionString))
        await using (var targetDb = ModuleCatalog.CreateContext(DatabaseProvider.Sqlite, targetCs))
        {
            var report = await new DatabaseCopier().VerifyAsync(sourceDb, targetDb);
            Assert.False(report.Success);
            Assert.False(report.Tables.Single(t => t.Table == "users_user").Matches);
            Assert.True(report.Tables.Single(t => t.Table == "users_user_token").Matches);
        }
    }

    [Fact]
    public async Task Copia_recusa_destino_que_nao_esta_vazio()
    {
        var fixture = new SqliteFixture();
        await using var source = await TestApp.StartAsync(DatabaseProvider.Sqlite, fixture.NewDatabase());
        await source.Send(Tenant, new RegisterUserCommand("ana@exemplo.com", "Ana", "SenhaForte123"));

        await using var sourceDb = ModuleCatalog.CreateContext(DatabaseProvider.Sqlite, source.ConnectionString);
        await using var sameDb = ModuleCatalog.CreateContext(DatabaseProvider.Sqlite, source.ConnectionString);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new DatabaseCopier().CopyAsync(sourceDb, sameDb));
    }
}
