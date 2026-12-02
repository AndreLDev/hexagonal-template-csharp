using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Template.Infrastructure.Messaging;

namespace Template.Infrastructure.Modules;

/// <summary>
/// Um bounded context se pluga na aplicação implementando este contrato.
/// A composition root lista os módulos; nenhum módulo conhece o outro.
/// </summary>
public interface IModule
{
    string Name { get; }

    /// <summary>Assembly com commands, queries e handlers (registrados por varredura).</summary>
    Assembly ApplicationAssembly { get; }

    /// <summary>Registra os adapters do módulo (repositórios, queries).</summary>
    void Register(IServiceCollection services);

    /// <summary>Mapeamento de persistência do módulo (Fluent API, nunca atributos no domínio).</summary>
    void ConfigureModel(ModelBuilder modelBuilder);

    /// <summary>Registra os nomes estáveis dos eventos de integração que o módulo publica.</summary>
    void RegisterIntegrationEvents(IntegrationEventRegistry registry);
}
