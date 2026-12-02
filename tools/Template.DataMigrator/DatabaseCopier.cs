using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Template.Infrastructure.Persistence;

namespace Template.DataMigrator;

public sealed record TableReport(string Table, long SourceCount, long TargetCount, ulong SourceChecksum, ulong TargetChecksum)
{
    public bool Matches => SourceCount == TargetCount && SourceChecksum == TargetChecksum;
}

public sealed record MigrationReport(IReadOnlyList<TableReport> Tables)
{
    public bool Success => Tables.All(t => t.Matches);
}

/// <summary>
/// Migração de dados entre provedores (ADR-08). Usa o PRÓPRIO modelo do EF como formato
/// canônico, então qualquer par de bancos suportados funciona (SQLite → Postgres, SQL Server → Postgres, ...).
/// </summary>
public sealed class DatabaseCopier(TextWriter? log = null)
{
    private const int BatchSize = 500;

    private static readonly MethodInfo CopyMethod = typeof(DatabaseCopier).GetMethod(nameof(CopyEntityAsync), BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly MethodInfo DigestMethod = typeof(DatabaseCopier).GetMethod(nameof(DigestAsync), BindingFlags.Static | BindingFlags.NonPublic)!;

    private readonly TextWriter _log = log ?? TextWriter.Null;

    public async Task<MigrationReport> CopyAsync(AppDbContext source, AppDbContext target, CancellationToken ct = default)
    {
        _log.WriteLine("Aplicando migrations no destino...");
        await target.Database.MigrateAsync(ct);

        var entityTypes = OrderByDependencies(source.Model);

        foreach (var entityType in entityTypes)
        {
            var (count, _) = await DigestFor(target, entityType, ct);
            if (count > 0)
                throw new InvalidOperationException($"Destino não está vazio: tabela {entityType.GetTableName()} tem {count} linhas.");
        }

        foreach (var entityType in entityTypes)
        {
            var copied = await (Task<long>)CopyMethod.MakeGenericMethod(entityType.ClrType).Invoke(this, [source, target, ct])!;
            _log.WriteLine($"  {entityType.GetTableName()}: {copied} linhas copiadas");
        }

        return await VerifyAsync(source, target, ct);
    }

    /// <summary>Compara contagem e checksum de cada tabela. Pode rodar sozinho antes do cutover.</summary>
    public async Task<MigrationReport> VerifyAsync(AppDbContext source, AppDbContext target, CancellationToken ct = default)
    {
        var reports = new List<TableReport>();
        foreach (var entityType in OrderByDependencies(source.Model))
        {
            var (sourceCount, sourceSum) = await DigestFor(source, entityType, ct);
            var (targetCount, targetSum) = await DigestFor(target, entityType, ct);
            var report = new TableReport(entityType.GetTableName()!, sourceCount, targetCount, sourceSum, targetSum);
            _log.WriteLine($"  {(report.Matches ? "OK  " : "FALHA")} {report.Table}: {sourceCount}/{targetCount} linhas, checksum {sourceSum:x16}/{targetSum:x16}");
            reports.Add(report);
        }
        return new MigrationReport(reports);
    }

    private async Task<long> CopyEntityAsync<T>(AppDbContext source, AppDbContext target, CancellationToken ct) where T : class
    {
        long total = 0;
        var batch = new List<T>(BatchSize);

        await foreach (var entity in source.Set<T>().IgnoreQueryFilters().AsNoTracking().AsAsyncEnumerable().WithCancellation(ct))
        {
            batch.Add(entity);
            if (batch.Count == BatchSize)
                total += await FlushAsync(target, batch, ct);
        }
        total += await FlushAsync(target, batch, ct);
        return total;
    }

    private static async Task<long> FlushAsync<T>(AppDbContext target, List<T> batch, CancellationToken ct) where T : class
    {
        if (batch.Count == 0)
            return 0;
        target.Set<T>().AddRange(batch);
        await target.SaveChangesAsync(ct);
        target.ChangeTracker.Clear();
        var count = batch.Count;
        batch.Clear();
        return count;
    }

    private static Task<(long Count, ulong Checksum)> DigestFor(AppDbContext db, IEntityType entityType, CancellationToken ct) =>
        (Task<(long, ulong)>)DigestMethod.MakeGenericMethod(entityType.ClrType).Invoke(null, [db, entityType, ct])!;

    /// <summary>
    /// Checksum de MULTICONJUNTO: soma (mod 2^64) do hash de cada linha normalizada.
    /// Independe da ordem — cada banco ordena GUID de um jeito diferente.
    /// </summary>
    private static async Task<(long, ulong)> DigestAsync<T>(AppDbContext db, IEntityType entityType, CancellationToken ct) where T : class
    {
        var properties = Flatten(entityType);
        long count = 0;
        ulong checksum = 0;

        await foreach (var entity in db.Set<T>().IgnoreQueryFilters().AsNoTracking().AsAsyncEnumerable().WithCancellation(ct))
        {
            var row = new StringBuilder();
            foreach (var (name, getter) in properties)
                row.Append(name).Append('=').Append(Normalize(getter(entity))).Append('\u001f');

            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(row.ToString()));
            unchecked { checksum += BitConverter.ToUInt64(hash, 0); }
            count++;
        }
        return (count, checksum);
    }

    private static List<(string Name, Func<object, object?> Getter)> Flatten(IEntityType entityType)
    {
        var result = entityType.GetProperties()
            .Select(p => (p.Name, (Func<object, object?>)(e => p.GetGetter().GetClrValueUsingContainingEntity(e))))
            .ToList();

        foreach (var complex in entityType.GetComplexProperties())
        {
            var complexGetter = complex.GetGetter();
            foreach (var inner in complex.ComplexType.GetProperties())
            {
                var innerProperty = inner.PropertyInfo!;
                result.Add(($"{complex.Name}.{inner.Name}", e => innerProperty.GetValue(complexGetter.GetClrValueUsingContainingEntity(e))));
            }
        }
        return result.OrderBy(p => p.Item1, StringComparer.Ordinal).ToList();
    }

    private static string Normalize(object? value) => value switch
    {
        null => "∅",
        DateTimeOffset dto => dto.UtcTicks.ToString(CultureInfo.InvariantCulture),
        DateTime dt => dt.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    /// <summary>Tabelas referenciadas por FK vêm antes das que as referenciam.</summary>
    private static List<IEntityType> OrderByDependencies(IModel model)
    {
        var pending = model.GetEntityTypes().Where(t => !t.IsOwned() && t.FindPrimaryKey() is not null).ToList();
        var ordered = new List<IEntityType>();
        while (pending.Count > 0)
        {
            var ready = pending
                .Where(t => t.GetForeignKeys().All(fk => fk.PrincipalEntityType == t || ordered.Contains(fk.PrincipalEntityType)))
                .ToList();
            if (ready.Count == 0)
                throw new InvalidOperationException("Ciclo de chaves estrangeiras detectado.");
            ordered.AddRange(ready);
            pending.RemoveAll(ready.Contains);
        }
        return ordered;
    }
}
