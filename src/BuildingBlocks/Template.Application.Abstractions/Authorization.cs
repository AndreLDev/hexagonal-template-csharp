using Template.SharedKernel;

namespace Template.Application.Abstractions;

/// <summary>
/// Quem está pedindo a operação. Montado pelo adapter de entrada (HTTP: a partir do JWT, com os
/// papéis ATUAIS já conferidos) e lido pelos handlers.
/// </summary>
/// <remarks>
/// A autorização é decidida nos CASOS DE USO, não no HTTP: qualquer adapter novo (fila, CLI,
/// gRPC) recebe a mesma proteção, e a suíte de contrato cobre as permissões sem subir servidor.
/// Padrão para um módulo novo: a primeira linha de cada handler protegido chama um
/// <c>Require*</c> e devolve o erro se falhar.
/// </remarks>
public sealed record Requester(Guid UserId, IReadOnlyList<string> Roles)
{
    /// <summary>Ninguém autenticado.</summary>
    public static readonly Requester Anonymous = new(Guid.Empty, []);

    /// <summary>A própria aplicação (preparar o banco, criar o administrador inicial).</summary>
    public static Requester System() => new(Guid.Empty, [SharedKernel.Roles.Admin]);

    public bool IsAuthenticated => UserId != Guid.Empty || Roles.Count > 0;

    public bool Has(string role) => Roles.Contains(role);

    public bool IsAdmin => Has(SharedKernel.Roles.Admin);

    /// <summary>Qualquer pessoa autenticada.</summary>
    public Result RequireAuthenticated() => IsAuthenticated ? Result.Success() : AuthErrors.Required;

    /// <summary>Usuários e papéis: só o administrador.</summary>
    public Result RequireAdmin()
    {
        if (!IsAuthenticated)
            return AuthErrors.Required;
        return IsAdmin ? Result.Success() : AuthErrors.Forbidden;
    }

    /// <summary>Os próprios dados, ou qualquer um se for administrador.</summary>
    public Result RequireSelfOrAdmin(Guid userId)
    {
        if (!IsAuthenticated)
            return AuthErrors.Required;
        return UserId == userId || IsAdmin ? Result.Success() : AuthErrors.Forbidden;
    }
}

public static class AuthErrors
{
    public static readonly Error Required = Error.Unauthorized("auth.required", "Entre na sua conta para continuar.");
    public static readonly Error Forbidden = Error.Forbidden("auth.forbidden", "Você não tem permissão para esta operação.");
}

/// <summary>Port: quem está pedindo, no escopo atual (requisição, mensagem, comando).</summary>
public interface IRequesterContext
{
    Requester Current { get; }
}
