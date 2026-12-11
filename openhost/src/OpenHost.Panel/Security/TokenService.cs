using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using OpenHost.Panel.Data;

namespace OpenHost.Panel.Security;

public class TokenService(IOptions<PanelOptions> options)
{
    public static SymmetricSecurityKey SigningKey(string key) => new(Encoding.UTF8.GetBytes(key));

    public (string Token, DateTimeOffset ExpiresAt) Issue(User user)
    {
        var jwt = options.Value.Jwt;
        var expires = DateTimeOffset.UtcNow.AddMinutes(jwt.AccessTokenMinutes);
        var token = new JwtSecurityToken(
            issuer: jwt.Issuer,
            audience: jwt.Issuer,
            claims:
            [
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new Claim(ClaimTypes.Name, user.Username),
                new Claim(ClaimTypes.Role, user.Role.ToString()),
            ],
            expires: expires.UtcDateTime,
            signingCredentials: new SigningCredentials(SigningKey(jwt.Key), SecurityAlgorithms.HmacSha256));
        return (new JwtSecurityTokenHandler().WriteToken(token), expires);
    }
}
