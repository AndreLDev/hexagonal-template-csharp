using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Template.Infrastructure.Messaging;
using Template.Infrastructure.Modules;
using Template.Users.Application;
using Template.Users.Infrastructure.Persistence;
using Template.Users.Infrastructure.Security;
using Template.Users.IntegrationEvents;

namespace Template.Users.Infrastructure;

/// <param name="passwordHashIterations">Custo do PBKDF2. Só reduza em testes.</param>
/// <param name="logEmailBody">Escrever o corpo dos e-mails no log (só em desenvolvimento: contém códigos de acesso).</param>
public sealed class UsersModule(int passwordHashIterations = UsersModule.DefaultPasswordHashIterations, bool logEmailBody = false) : IModule
{
    /// <summary>Recomendação OWASP para PBKDF2-SHA256.</summary>
    public const int DefaultPasswordHashIterations = 600_000;

    public string Name => "users";
    public Assembly ApplicationAssembly => typeof(IUserRepository).Assembly;

    public void Register(IServiceCollection services)
    {
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IRoleRepository, RoleRepository>();
        services.AddScoped<IUserQueries, UserQueries>();
        services.AddScoped<IRoleQueries, RoleQueries>();
        services.TryAddSingleton<IPasswordHasher>(new Pbkdf2PasswordHasher(passwordHashIterations));
        services.TryAddSingleton<ISecureTokenGenerator, SecureTokenGenerator>();
        // Adapter de desenvolvimento: escreve o e-mail no log. Troque por SMTP/SES em produção.
        services.TryAddSingleton<IEmailSender>(sp =>
            new LoggingEmailSender(sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<LoggingEmailSender>>(), logEmailBody));
    }

    public void ConfigureModel(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new UserConfiguration());
        modelBuilder.ApplyConfiguration(new UserRoleConfiguration());
        modelBuilder.ApplyConfiguration(new UserTokenConfiguration());
        modelBuilder.ApplyConfiguration(new RoleConfiguration());
    }

    public void RegisterIntegrationEvents(IntegrationEventRegistry registry)
    {
        registry.Register<UserRegisteredIntegrationEvent>(UserRegisteredIntegrationEvent.EventName);
        registry.Register<PasswordResetRequestedIntegrationEvent>(PasswordResetRequestedIntegrationEvent.EventName);
        registry.Register<UserDeactivatedIntegrationEvent>(UserDeactivatedIntegrationEvent.EventName);
    }
}
