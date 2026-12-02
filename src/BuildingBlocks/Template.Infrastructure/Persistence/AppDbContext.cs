using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Template.Application.Abstractions;
using Template.Infrastructure.Messaging;
using Template.Infrastructure.Modules;
using Template.SharedKernel;

namespace Template.Infrastructure.Persistence;

/// <summary>
/// DbContext único do monólito modular. Cada módulo contribui com seu mapeamento
/// (tabelas prefixadas pelo módulo). O DbContext NUNCA é exposto à camada Application:
/// ela só enxerga os ports (repositórios, queries, unit of work).
/// </summary>
public sealed class AppDbContext : DbContext
{
    private static readonly MethodInfo ApplyTenantFilterMethod =
        typeof(AppDbContext).GetMethod(nameof(ApplyTenantFilter), BindingFlags.Instance | BindingFlags.NonPublic)!;

    private readonly IReadOnlyList<IModule> _modules;
    private readonly ITenantContext _tenant;

    public AppDbContext(DbContextOptions<AppDbContext> options, IEnumerable<IModule> modules, ITenantContext tenant)
        : base(options)
    {
        _modules = modules.ToList();
        _tenant = tenant;
    }

    /// <summary>Usado pelo filtro global; o EF parametriza o valor a cada consulta.</summary>
    public TenantId CurrentTenantId => _tenant.HasTenant ? _tenant.TenantId : default;

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Tipos portáveis entre provedores (ADR-06).
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcDateTimeOffsetConverter>();
        configurationBuilder.Properties<Enum>().HaveConversion<string>().HaveMaxLength(32);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new OutboxMessageConfiguration());
        modelBuilder.ApplyConfiguration(new InboxMessageConfiguration());

        foreach (var module in _modules)
            module.ConfigureModel(modelBuilder);

        foreach (var entityType in modelBuilder.Model.GetEntityTypes().ToList())
        {
            var clrType = entityType.ClrType;

            if (typeof(IAggregateRoot).IsAssignableFrom(clrType))
            {
                var entity = modelBuilder.Entity(clrType);
                entity.Ignore(nameof(IAggregateRoot.DomainEvents));
                // Concorrência otimista portável: coluna inteira, não rowversion/xmin.
                entity.Property(nameof(IAggregateRoot.Version)).IsConcurrencyToken();
            }

            if (typeof(ITenantOwned).IsAssignableFrom(clrType))
                ApplyTenantFilterMethod.MakeGenericMethod(clrType).Invoke(this, [modelBuilder]);
        }
    }

    private void ApplyTenantFilter<T>(ModelBuilder modelBuilder) where T : class, ITenantOwned =>
        modelBuilder.Entity<T>().HasQueryFilter(e => e.TenantId == CurrentTenantId);
}
