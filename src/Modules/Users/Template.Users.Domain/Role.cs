using Template.SharedKernel;

namespace Template.Users.Domain;

public sealed record RoleCreated(RoleId RoleId, TenantId TenantId, string Name, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>Papel (ex.: admin, financeiro). Agregado próprio: o usuário só guarda a referência (RoleId).</summary>
public sealed class Role : AggregateRoot<RoleId>, ITenantOwned
{
    public const int NameMaxLength = 50;
    public const int DescriptionMaxLength = 250;

    private Role() { }

    private Role(RoleId id, TenantId tenantId, string name, string? description, DateTimeOffset now) : base(id)
    {
        TenantId = tenantId;
        Name = name;
        Description = description;
        CreatedAt = now;
    }

    public TenantId TenantId { get; private set; }
    public string Name { get; private set; } = default!;
    public string? Description { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Nomes são normalizados (minúsculas) para unicidade por tenant.</summary>
    public static Result<string> NormalizeName(string? raw)
    {
        var name = raw?.Trim().ToLowerInvariant() ?? string.Empty;
        if (name.Length == 0)
            return RoleErrors.NameRequired;
        if (name.Length > NameMaxLength || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            return RoleErrors.NameInvalid;
        return name;
    }

    public static Result<Role> Create(RoleId id, TenantId tenantId, string? name, string? description, DateTimeOffset now)
    {
        var normalized = NormalizeName(name);
        if (normalized.IsFailure)
            return normalized.Error;

        var role = new Role(id, tenantId, normalized.Value, Truncate(description), now);
        role.Raise(new RoleCreated(id, tenantId, role.Name, now));
        return role;
    }

    private static string? Truncate(string? description) =>
        string.IsNullOrWhiteSpace(description) ? null : description.Trim()[..Math.Min(description.Trim().Length, DescriptionMaxLength)];
}
