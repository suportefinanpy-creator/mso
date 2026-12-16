using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using Mso.Api.Data;
using Mso.Api.Domain;

namespace Mso.Api.Security;

public record AuthResult(string AccessToken, string RefreshToken, int ExpiresInSeconds);

public class TokenService
{
    private readonly IConfiguration _cfg;
    private readonly MsoDbContext _db;
    public TokenService(IConfiguration cfg, MsoDbContext db) { _cfg = cfg; _db = db; }

    public async Task<AuthResult> IssueAsync(
        User user,
        Tenant tenant,
        CancellationToken cancellationToken = default)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_cfg["Jwt:Key"]!));
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim("tenant_id", tenant.Id.ToString()),
            new Claim(ClaimTypes.Role, user.Role),
            new Claim("plan", tenant.Plan.ToString()),
        };
        var jwt = new JwtSecurityToken(_cfg["Jwt:Issuer"], _cfg["Jwt:Audience"], claims,
            expires: DateTime.UtcNow.AddMinutes(15),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));

        var raw = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
        _db.RefreshTokens.Add(new RefreshToken { UserId = user.Id, TokenHash = Hash(raw), ExpiresAt = DateTime.UtcNow.AddDays(7) });
        await _db.SaveChangesAsync(cancellationToken);
        return new AuthResult(new JwtSecurityTokenHandler().WriteToken(jwt), raw, 900);
    }

    public static string Hash(string raw) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
}
