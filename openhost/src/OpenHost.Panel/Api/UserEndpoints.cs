using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using OpenHost.Panel.Data;
using OpenHost.Panel.Security;

namespace OpenHost.Panel.Api;

public static class UserEndpoints
{
    public static void MapUsers(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/users").RequireAuthorization(Policies.Seller);

        g.MapGet("/", async (ClaimsPrincipal p, PanelDbContext db, AccessControl acl) =>
        {
            var subtree = await acl.SubtreeAsync(p.Id(), p.Role());
            var q = db.Users.AsQueryable();
            if (subtree is not null) q = q.Where(u => subtree.Contains(u.Id));
            var users = await q.OrderBy(u => u.Username).ToListAsync();
            return users.Select(UserDto.From);
        });

        g.MapGet("/{id:guid}", async (Guid id, ClaimsPrincipal p, PanelDbContext db, AccessControl acl) =>
        {
            if (!await acl.CanAccessUserAsync(p.Id(), p.Role(), id)) return Results.NotFound();
            var u = await db.Users.FindAsync(id);
            return u is null ? Results.NotFound() : Results.Ok(UserDto.From(u));
        });

        g.MapPost("/", async (CreateUserRequest req, ClaimsPrincipal p, PanelDbContext db, AccessControl acl, PasswordHashing hashing, Audit audit) =>
        {
            var actorRole = p.Role();
            var parentId = req.ParentId ?? p.Id();

            if (!Validation.IsValidUsername(req.Username))
                return Validation.Problem("username", "3-32 chars: lowercase letters, digits, '.', '_' or '-', starting with a letter.");
            if (!Validation.IsStrongEnough(req.Password))
                return Validation.Problem("password", "At least 10 characters.");
            if (req.Role == UserRole.Admin && actorRole != UserRole.Admin)
                return Results.Forbid();
            if (!await acl.CanAccessUserAsync(p.Id(), actorRole, parentId))
                return Results.Forbid();

            var parent = await db.Users.FindAsync(parentId);
            if (parent is null) return Validation.Problem("parentId", "Parent not found.");
            if (parent.Role == UserRole.Customer) return Validation.Problem("parentId", "Customers cannot own users.");
            if (await db.Users.AnyAsync(u => u.Username == req.Username)) return Validation.Problem("username", "Already taken.");

            var user = new User
            {
                Username = req.Username,
                Email = req.Email,
                Role = req.Role,
                ParentId = req.Role == UserRole.Admin ? null : parentId,
                PasswordHash = hashing.Hash(req.Password),
            };
            db.Users.Add(user);
            await db.SaveChangesAsync();
            await audit.WriteAsync(p.Id(), "user.create", user.Username);
            return Results.Created($"/api/users/{user.Id}", UserDto.From(user));
        });
    }
}
