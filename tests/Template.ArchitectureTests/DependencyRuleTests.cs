using System.Reflection;
using NetArchTest.Rules;

namespace Template.ArchitectureTests;

/// <summary>
/// Regra de dependência da arquitetura hexagonal, verificada a cada execução dos testes.
/// Se alguém importar EF no domínio, ou expor um adapter, o teste quebra.
/// Ao criar um módulo novo, acrescente os assemblies dele nas listas abaixo.
/// </summary>
public sealed class DependencyRuleTests
{
    private static readonly string[] InfrastructureNamespaces =
    [
        "Microsoft.EntityFrameworkCore",
        "Npgsql",
        "Microsoft.Data.SqlClient",
        "Microsoft.Data.Sqlite",
        "Microsoft.AspNetCore",
        "Microsoft.Extensions.DependencyInjection",
        "Template.Infrastructure",
    ];

    private static Assembly Load(string name) => Assembly.Load(name);

    public static TheoryData<string> CoreAssemblies =>
    [
        "Template.SharedKernel",
        "Template.Application.Abstractions",
        "Template.Users.Domain",
        "Template.Users.Application",
        "Template.Users.IntegrationEvents",
    ];

    [Theory]
    [MemberData(nameof(CoreAssemblies))]
    public void Nucleo_nao_depende_de_infraestrutura(string assembly)
    {
        var result = Types.InAssembly(Load(assembly)).ShouldNot().HaveDependencyOnAny(InfrastructureNamespaces).GetResult();
        Assert.True(result.IsSuccessful, Describe(result));
    }

    [Fact]
    public void Dominio_nao_depende_da_camada_de_aplicacao()
    {
        var result = Types.InAssembly(Load("Template.Users.Domain"))
            .ShouldNot().HaveDependencyOnAny("Template.Application.Abstractions", "Template.Users.Application").GetResult();
        Assert.True(result.IsSuccessful, Describe(result));
    }

    [Fact]
    public void Eventos_de_integracao_nao_expoem_tipos_de_dominio()
    {
        var result = Types.InAssembly(Load("Template.Users.IntegrationEvents"))
            .ShouldNot().HaveDependencyOnAny("Template.SharedKernel", "Template.Users.Domain").GetResult();
        Assert.True(result.IsSuccessful, Describe(result));
    }

    [Fact]
    public void Adapters_sao_internos_ao_modulo()
    {
        // Só o IModule é público; repositórios, queries, hasher e mapeamentos ficam escondidos.
        var result = Types.InAssembly(Load("Template.Users.Infrastructure"))
            .That().DoNotImplementInterface(typeof(Template.Infrastructure.Modules.IModule))
            .Should().NotBePublic().GetResult();
        Assert.True(result.IsSuccessful, Describe(result));
    }

    [Fact]
    public void Handlers_da_aplicacao_sao_internos()
    {
        // Adapters primários usam o IDispatcher, nunca um handler concreto.
        var result = Types.InAssembly(Load("Template.Users.Application"))
            .That().HaveNameEndingWith("Handler")
            .Should().NotBePublic().GetResult();
        Assert.True(result.IsSuccessful, Describe(result));
    }

    private static string Describe(NetArchTest.Rules.TestResult result) =>
        "Violações: " + string.Join(", ", result.FailingTypeNames ?? []);
}
