namespace Template.SharedKernel;

/// <summary>
/// Papéis que o CÓDIGO conhece: vocabulário comum aos módulos (Users cria e atribui; cada
/// módulo decide permissões a partir deles; o JWT os carrega). Um lugar só para os nomes,
/// nada de <c>"admin"</c> espalhado pelo código.
/// </summary>
/// <remarks>
/// Papéis do negócio (ex.: "vendas", "estoque") entram aqui quando algum caso de uso precisar
/// decidir por eles; os demais existem só como dados (agregado Role).
/// </remarks>
public static class Roles
{
    /// <summary>Administrador da instalação: pode tudo.</summary>
    public const string Admin = "admin";

    /// <summary>Papéis criados pela preparação do banco (comando <c>migrate</c>).</summary>
    public static readonly IReadOnlyList<string> BuiltIn = [Admin];
}
