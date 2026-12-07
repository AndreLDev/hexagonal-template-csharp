using Microsoft.EntityFrameworkCore;
using Template.Application.Abstractions;
using Template.Infrastructure.Persistence;
using Template.Users.Application;
using Template.Users.Domain;

namespace Template.Users.Infrastructure.Persistence;

internal sealed class UserRepository(AppDbContext db) : IUserRepository
{
    // Agregado completo: papéis + apenas tokens ainda não usados (os usados são histórico).
    private IQueryable<User> Aggregate => db.Set<User>()
        .Include(u => u.Roles)
        .Include(u => u.Tokens.Where(t => t.UsedAt == null))
        .AsSplitQuery();

    public Task<User?> GetByIdAsync(UserId id, CancellationToken ct) =>
        Aggregate.FirstOrDefaultAsync(u => u.Id == id, ct);

    public Task<User?> GetByEmailAsync(Email email, CancellationToken ct) =>
        Aggregate.FirstOrDefaultAsync(u => u.Email == email.Value, ct);

    public Task<bool> EmailExistsAsync(Email email, CancellationToken ct) =>
        db.Set<User>().AnyAsync(u => u.Email == email.Value, ct);

    public void Add(User user) => db.Set<User>().Add(user);
}

internal sealed class RoleRepository(AppDbContext db) : IRoleRepository
{
    public Task<Role?> GetByIdAsync(RoleId id, CancellationToken ct) =>
        db.Set<Role>().FirstOrDefaultAsync(r => r.Id == id, ct);

    public Task<bool> NameExistsAsync(string normalizedName, CancellationToken ct) =>
        db.Set<Role>().AnyAsync(r => r.Name == normalizedName, ct);

    public Task<Role?> GetByNameAsync(string normalizedName, CancellationToken ct) =>
        db.Set<Role>().FirstOrDefaultAsync(r => r.Name == normalizedName, ct);

    public void Add(Role role) => db.Set<Role>().Add(role);
}

/// <summary>Adapter de LEITURA: projeções sem tracking, direto para DTO.</summary>
internal sealed class UserQueries(AppDbContext db) : IUserQueries
{
    public async Task<UserDto?> GetByIdAsync(Guid id, CancellationToken ct)
    {
        var userId = new UserId(id);
        var user = await db.Set<User>().AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new
            {
                u.Id, u.Email, u.Name, u.Status, u.CreatedAt, u.EmailVerifiedAt,
                u.LastLoginAt, u.LockedUntil, u.DeactivatedAt, u.Version,
            })
            .FirstOrDefaultAsync(ct);
        if (user is null)
            return null;

        var roles = await (
                from ur in db.Set<UserRole>()
                join r in db.Set<Role>() on ur.RoleId equals r.Id
                where ur.UserId == userId
                orderby r.Name
                select r.Name)
            .ToListAsync(ct);

        return new UserDto(user.Id.Value, user.Email, user.Name, user.Status.ToString(), user.CreatedAt,
            user.EmailVerifiedAt, user.LastLoginAt, user.LockedUntil, user.DeactivatedAt, roles, user.Version);
    }

    public async Task<PagedResult<UserSummaryDto>> ListAsync(UserListFilter filter, CancellationToken ct)
    {
        var query = db.Set<User>().AsNoTracking();

        if (filter.Status is { } status)
            query = query.Where(u => u.Status == status);

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            // ToLower nos dois lados: comparação sem acento de caixa igual em qualquer banco.
            var term = filter.Search.Trim().ToLowerInvariant();
            query = query.Where(u => u.Name.ToLower().Contains(term) || u.Email.Contains(term));
        }

        var total = await query.CountAsync(ct);
        var page = await query
            .OrderBy(u => u.Name).ThenBy(u => u.Email)
            .Skip((filter.Page - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .Select(u => new { u.Id, u.Email, u.Name, u.Status, u.CreatedAt, u.LastLoginAt })
            .ToListAsync(ct);

        // Papéis da página numa consulta só (sem N+1).
        var ids = page.Select(u => u.Id).ToList();
        var roles = (await (
                from ur in db.Set<UserRole>()
                join r in db.Set<Role>() on ur.RoleId equals r.Id
                where ids.Contains(ur.UserId)
                select new { ur.UserId, r.Name })
            .ToListAsync(ct))
            .ToLookup(x => x.UserId, x => x.Name);

        var items = page
            .Select(u => new UserSummaryDto(u.Id.Value, u.Email, u.Name, u.Status.ToString(), u.CreatedAt, u.LastLoginAt,
                roles[u.Id].Order(StringComparer.Ordinal).ToList()))
            .ToList();
        return new PagedResult<UserSummaryDto>(items, filter.Page, filter.PageSize, total);
    }

    public async Task<SessionInfo?> GetSessionAsync(Guid id, CancellationToken ct)
    {
        var userId = new UserId(id);
        var user = await db.Set<User>().AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.Status, u.SessionsValidAfter })
            .FirstOrDefaultAsync(ct);
        if (user is null)
            return null;

        var roles = await (
                from ur in db.Set<UserRole>()
                join r in db.Set<Role>() on ur.RoleId equals r.Id
                where ur.UserId == userId
                orderby r.Name
                select r.Name)
            .ToListAsync(ct);
        return new SessionInfo(user.Status, user.SessionsValidAfter, roles);
    }
}

internal sealed class RoleQueries(AppDbContext db) : IRoleQueries
{
    public async Task<IReadOnlyList<RoleDto>> ListAsync(CancellationToken ct)
    {
        var roles = await db.Set<Role>().AsNoTracking()
            .OrderBy(r => r.Name)
            .Select(r => new { r.Id, r.Name, r.Description })
            .ToListAsync(ct);
        return roles.Select(r => new RoleDto(r.Id.Value, r.Name, r.Description)).ToList();
    }
}
