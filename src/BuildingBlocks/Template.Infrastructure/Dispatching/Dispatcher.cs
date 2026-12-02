using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Template.Application.Abstractions.Messaging;

namespace Template.Infrastructure.Dispatching;

internal sealed class Dispatcher(IServiceProvider services) : IDispatcher
{
    public Task<TResponse> Send<TResponse>(ICommand<TResponse> command, CancellationToken ct = default)
    {
        var handlerType = typeof(ICommandHandler<,>).MakeGenericType(command.GetType(), typeof(TResponse));
        return HandlerInvoker.InvokeAsync<TResponse>(handlerType, services.GetRequiredService(handlerType), command, ct);
    }

    public Task<TResponse> Query<TResponse>(IQuery<TResponse> query, CancellationToken ct = default)
    {
        var handlerType = typeof(IQueryHandler<,>).MakeGenericType(query.GetType(), typeof(TResponse));
        return HandlerInvoker.InvokeAsync<TResponse>(handlerType, services.GetRequiredService(handlerType), query, ct);
    }
}

/// <summary>Invoca <c>Handle(message, ct)</c> de um handler genérico, preservando a exceção original.</summary>
internal static class HandlerInvoker
{
    public static Task InvokeAsync(Type handlerType, object handler, object message, CancellationToken ct) =>
        (Task)Invoke(handlerType, handler, message, ct);

    public static Task<T> InvokeAsync<T>(Type handlerType, object handler, object message, CancellationToken ct) =>
        (Task<T>)Invoke(handlerType, handler, message, ct);

    private static object Invoke(Type handlerType, object handler, object message, CancellationToken ct)
    {
        var method = handlerType.GetMethod("Handle")!;
        try
        {
            return method.Invoke(handler, [message, ct])!;
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }
}

public static class HandlerRegistration
{
    private static readonly Type[] HandlerInterfaces =
    [
        typeof(ICommandHandler<,>),
        typeof(IQueryHandler<,>),
        typeof(IDomainEventHandler<>),
        typeof(IIntegrationEventHandler<>),
    ];

    /// <summary>Registra (scoped) todo handler concreto do assembly, inclusive os internos.</summary>
    public static IServiceCollection AddHandlersFrom(this IServiceCollection services, Assembly assembly)
    {
        var handlers = assembly.GetTypes().Where(t => t is { IsClass: true, IsAbstract: false, IsGenericTypeDefinition: false });
        foreach (var implementation in handlers)
        {
            foreach (var contract in implementation.GetInterfaces())
            {
                if (contract.IsGenericType && HandlerInterfaces.Contains(contract.GetGenericTypeDefinition()))
                    services.AddScoped(contract, implementation);
            }
        }
        return services;
    }
}
