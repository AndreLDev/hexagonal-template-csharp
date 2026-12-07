using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Template.Application.Abstractions;
using Template.Application.Abstractions.Messaging;
using Template.Infrastructure.Dispatching;
using Template.Infrastructure.Messaging;
using Template.Infrastructure.Modules;
using Template.Infrastructure.Persistence;
using Template.Infrastructure.Services;

namespace Template.Infrastructure;

public static class DependencyInjection
{
    /// <summary>Liga os ports aos adapters. Chamado apenas pela composition root.</summary>
    public static IServiceCollection AddTemplateInfrastructure(
        this IServiceCollection services, DatabaseOptions database, params IModule[] modules)
    {
        var registry = new IntegrationEventRegistry();
        services.AddSingleton(registry);

        foreach (var module in modules)
        {
            services.AddSingleton(module);
            module.Register(services);
            module.RegisterIntegrationEvents(registry);
            services.AddHandlersFrom(module.ApplicationAssembly);
        }

        services.AddDbContext<AppDbContext>(o => o.UseProvider(database.Provider, database.ConnectionString));

        services.AddSingleton<IClock, SystemClock>();
        services.AddSingleton<IIdGenerator, UuidV7IdGenerator>();
        services.AddScoped<TenantContext>();
        services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());
        services.AddScoped<RequesterContext>();
        services.AddScoped<IRequesterContext>(sp => sp.GetRequiredService<RequesterContext>());
        services.AddScoped<IUnitOfWork, EfUnitOfWork>();
        services.AddScoped<IOutbox, EfOutbox>();
        services.AddScoped<IInbox, EfInbox>();
        services.AddScoped<IDispatcher, Dispatcher>();
        services.AddScoped<OutboxDispatcher>();
        services.AddSingleton<IMessagePublisher, InMemoryMessageBus>();

        return services;
    }

    public static IServiceCollection AddOutboxProcessor(this IServiceCollection services) =>
        services.AddHostedService<OutboxProcessor>();
}
