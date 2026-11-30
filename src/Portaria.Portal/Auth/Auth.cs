using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Portaria.Portal.Domain;

namespace Portaria.Portal.Auth;

public static class Claims
{
    public const string UserId = "uid";
    public const string OfficeId = "office";
    public const string Stamp = "stamp";
}

public static class Policies
{
    public const string Admin = "admin";
    /// <summary>Portaria e administradores.</summary>
    public const string Portaria = "portaria";
    public const string Consultorio = "consultorio";
}

public sealed class JwtService(IOptions<JwtOptions> options)
{
    private readonly JwtOptions _o = options.Value;

    public static SymmetricSecurityKey SigningKey(string key) => new(Encoding.UTF8.GetBytes(key));

    public string Issue(AppUser user)
    {
        var claims = new List<Claim>
        {
            new(Claims.UserId, user.Id.ToString()),
            new(ClaimTypes.Name, user.DisplayName),
            new(ClaimTypes.Role, user.Role.ToString()),
            new(Claims.Stamp, user.SecurityStamp.ToString()),
        };
        if (user.OfficeId is { } officeId)
            claims.Add(new Claim(Claims.OfficeId, officeId.ToString()));

        var token = new JwtSecurityToken(
            issuer: _o.Issuer,
            audience: _o.Issuer,
            claims: claims,
            expires: DateTime.UtcNow.AddHours(_o.ExpiryHours),
            signingCredentials: new SigningCredentials(SigningKey(_o.Key), SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}

public static class Passwords
{
    private static readonly PasswordHasher<AppUser> Hasher = new();
    private static readonly string DummyHash = Hasher.HashPassword(new AppUser(), "dummy-timing-guard");

    public static string Hash(AppUser user, string password) => Hasher.HashPassword(user, password);

    public static bool Verify(AppUser? user, string password)
    {
        if (user is null)
        {
            // Mesmo custo quando o usuário não existe: não vaza por tempo de resposta se o login existe.
            Hasher.VerifyHashedPassword(new AppUser(), DummyHash, password);
            return false;
        }
        return Hasher.VerifyHashedPassword(user, user.PasswordHash, password) != PasswordVerificationResult.Failed;
    }

    /// <summary>Regra mínima: 8+ caracteres. Retorna a mensagem de erro, ou null se ok.</summary>
    public static string? Validate(string? password) =>
        string.IsNullOrWhiteSpace(password) || password.Length < 8
            ? "A senha precisa ter pelo menos 8 caracteres."
            : null;
}

/// <summary>Atalhos sobre o usuário logado.</summary>
public static class CurrentUser
{
    public static Guid Id(this ClaimsPrincipal p) => Guid.Parse(p.FindFirstValue(Claims.UserId)!);
    public static string Name(this ClaimsPrincipal p) => p.FindFirstValue(ClaimTypes.Name) ?? "?";
    public static UserRole Role(this ClaimsPrincipal p) => Enum.Parse<UserRole>(p.FindFirstValue(ClaimTypes.Role)!);
    public static Guid? OfficeId(this ClaimsPrincipal p) =>
        Guid.TryParse(p.FindFirstValue(Claims.OfficeId), out var id) ? id : null;
    public static bool IsPortaria(this ClaimsPrincipal p) => p.Role() is UserRole.Portaria or UserRole.Admin;

    /// <summary>Portaria/admin enxergam todos os consultórios; consultório só o próprio.</summary>
    public static bool CanSeeOffice(this ClaimsPrincipal p, Guid officeId) =>
        p.IsPortaria() || p.OfficeId() == officeId;
}
