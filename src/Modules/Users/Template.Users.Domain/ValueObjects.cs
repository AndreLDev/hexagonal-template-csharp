using System.Security.Cryptography;
using System.Text;
using Template.SharedKernel;

namespace Template.Users.Domain;

public readonly record struct UserId(Guid Value)
{
    public override string ToString() => Value.ToString();
}

public readonly record struct RoleId(Guid Value)
{
    public override string ToString() => Value.ToString();
}

/// <summary>E-mail normalizado (minúsculas, sem espaços). Único por tenant.</summary>
public sealed record Email
{
    public const int MaxLength = 254;

    private Email(string value) => Value = value;

    public string Value { get; }

    public static Result<Email> Create(string? raw)
    {
        var value = raw?.Trim().ToLowerInvariant() ?? string.Empty;
        if (value.Length == 0)
            return UserErrors.EmailRequired;
        if (value.Length > MaxLength)
            return UserErrors.EmailInvalid;

        var at = value.IndexOf('@');
        var valid = at > 0
            && at == value.LastIndexOf('@')
            && value.IndexOf('.', at) > at + 1
            && !value.EndsWith('.')
            && !value.Any(char.IsWhiteSpace);
        return valid ? new Email(value) : UserErrors.EmailInvalid;
    }

    public override string ToString() => Value;
}

/// <summary>Regras de senha. A senha em texto puro nunca sai da camada de aplicação.</summary>
public static class PasswordPolicy
{
    public const int MinLength = 8;
    public const int MaxLength = 128;

    public static Result Validate(string? password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinLength)
            return UserErrors.PasswordTooShort;
        if (password.Length > MaxLength)
            return UserErrors.PasswordTooLong;
        if (!password.Any(char.IsUpper) || !password.Any(char.IsLower) || !password.Any(char.IsDigit))
            return UserErrors.PasswordTooWeak;
        return Result.Success();
    }
}

/// <summary>Hash da senha produzido pelo port IPasswordHasher. O domínio só o guarda.</summary>
public sealed record PasswordHash(string Value);

/// <summary>Tokens (verificação de e-mail, reset de senha) são guardados como SHA-256, nunca em claro.</summary>
public static class TokenHash
{
    public static string Of(string rawToken) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));
}
