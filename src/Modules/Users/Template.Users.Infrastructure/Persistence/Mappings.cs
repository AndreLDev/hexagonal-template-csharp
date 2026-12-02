using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Template.SharedKernel;
using Template.Users.Domain;

namespace Template.Users.Infrastructure.Persistence;

// Mapeamento portável (ADR-06): tabelas prefixadas pelo módulo, IDs como GUID gerado pela
// aplicação, enums como texto, nada específico de um banco. O domínio não tem atributos de EF.

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> b)
    {
        b.ToTable("users_user");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasConversion(id => id.Value, v => new UserId(v)).ValueGeneratedNever();
        b.Property(x => x.TenantId).HasConversion(t => t.Value, v => new TenantId(v)).IsRequired();
        b.Property(x => x.Email).HasMaxLength(Email.MaxLength).IsRequired();
        b.Property(x => x.Name).HasMaxLength(User.NameMaxLength).IsRequired();
        b.Property(x => x.PasswordHash).HasConversion(h => h.Value, v => new PasswordHash(v)).HasMaxLength(256).IsRequired();

        // Garantia definitiva de unicidade; o handler só faz a checagem amigável antes.
        b.HasIndex(x => new { x.TenantId, x.Email }).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.CreatedAt });

        b.HasMany(x => x.Roles).WithOne().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
        b.HasMany(x => x.Tokens).WithOne().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Roles).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.Navigation(x => x.Tokens).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class UserRoleConfiguration : IEntityTypeConfiguration<UserRole>
{
    public void Configure(EntityTypeBuilder<UserRole> b)
    {
        b.ToTable("users_user_role");
        b.Property(x => x.UserId).HasConversion(id => id.Value, v => new UserId(v));
        b.Property(x => x.RoleId).HasConversion(id => id.Value, v => new RoleId(v));
        b.HasKey(x => new { x.UserId, x.RoleId });
        // Integridade referencial com o agregado Role (não apaga papel em uso).
        b.HasOne<Role>().WithMany().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class UserTokenConfiguration : IEntityTypeConfiguration<UserToken>
{
    public void Configure(EntityTypeBuilder<UserToken> b)
    {
        b.ToTable("users_user_token");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.UserId).HasConversion(id => id.Value, v => new UserId(v));
        b.Property(x => x.TokenHash).HasMaxLength(UserToken.HashLength).IsRequired();
        b.HasIndex(x => x.TokenHash);
    }
}

internal sealed class RoleConfiguration : IEntityTypeConfiguration<Role>
{
    public void Configure(EntityTypeBuilder<Role> b)
    {
        b.ToTable("users_role");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasConversion(id => id.Value, v => new RoleId(v)).ValueGeneratedNever();
        b.Property(x => x.TenantId).HasConversion(t => t.Value, v => new TenantId(v)).IsRequired();
        b.Property(x => x.Name).HasMaxLength(Role.NameMaxLength).IsRequired();
        b.Property(x => x.Description).HasMaxLength(Role.DescriptionMaxLength);
        b.HasIndex(x => new { x.TenantId, x.Name }).IsUnique();
    }
}
