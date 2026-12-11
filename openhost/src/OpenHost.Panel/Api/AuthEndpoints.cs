using Microsoft.EntityFrameworkCore;
using OpenHost.Panel.Data;
using OpenHost.Panel.Security;

namespace OpenHost.Panel.Api;

public static class AuthEndpoints
{
    public static void MapAuth(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/auth/login", async (LoginRequest req, PanelDbContext db, PasswordHashing hashing, TokenService tokens, Audit audit) =>
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.Username == req.Username);
            if (user is null || !user.IsActive || !hashing.Verify(user.PasswordHash, req.Password))
            {
                await audit.WriteAsync(user?.Id, "auth.login_failed", req.Username);
                return Results.Unauthorized();
            }
            var (token, expires) = tokens.Issue(user);
            await audit.WriteAsync(user.Id, "auth.login", user.Username);
            return Results.Ok(new LoginResponse(token, expires, UserDto.From(user)));
        }).AllowAnonymous().RequireRateLimiting("login");

        app.MapGet("/api/me", async (System.Security.Claims.ClaimsPrincipal p, PanelDbContext db) =>
        {
            var user = await db.Users.FindAsync(p.Id());
            return user is null ? Results.NotFound() : Results.Ok(UserDto.From(user));
        }).RequireAuthorization();
    }
}
