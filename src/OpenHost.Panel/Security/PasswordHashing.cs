using Microsoft.AspNetCore.Identity;
using OpenHost.Panel.Data;

namespace OpenHost.Panel.Security;

/// <summary>PBKDF2-SHA512 via ASP.NET Core Identity's hasher (100k+ iterations, salted, versioned).</summary>
public class PasswordHashing
{
    private readonly PasswordHasher<User> _hasher = new();

    public string Hash(string password) => _hasher.HashPassword(null!, password);

    public bool Verify(string hash, string password) =>
        _hasher.VerifyHashedPassword(null!, hash, password) != PasswordVerificationResult.Failed;
}
