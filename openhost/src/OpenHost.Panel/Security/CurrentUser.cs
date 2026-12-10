using System.Security.Claims;
using OpenHost.Panel.Data;

namespace OpenHost.Panel.Security;

public static class CurrentUser
{
    public static Guid Id(this ClaimsPrincipal p) =>
        Guid.Parse(p.FindFirstValue(ClaimTypes.NameIdentifier) ?? p.FindFirstValue("sub")
            ?? throw new InvalidOperationException("No user id claim"));

    public static UserRole Role(this ClaimsPrincipal p) =>
        Enum.Parse<UserRole>(p.FindFirstValue(ClaimTypes.Role) ?? throw new InvalidOperationException("No role claim"));
}

public static class Policies
{
    public const string Admin = "admin";
    /// <summary>Admins and resellers: people who sell plans and manage customers.</summary>
    public const string Seller = "seller";
}
