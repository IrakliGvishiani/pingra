using Pingra.Application.Auth;

namespace Pingra.Api.Auth;

/// <summary>The only place where the refresh token leaves or enters the API (ADR 0008).</summary>
public static class RefreshCookie
{
    public const string Name = "pingra_rt";
    public const string Path = "/api/v1/auth";

    public static string? Read(HttpContext context) => context.Request.Cookies[Name];

    public static void Write(HttpContext context, SessionTokens session) =>
        context.Response.Cookies.Append(Name, session.RefreshToken, Options(session.RefreshTokenExpiresAt));

    public static void Delete(HttpContext context) => context.Response.Cookies.Delete(Name, Options(null));

    private static CookieOptions Options(DateTimeOffset? expires) => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Strict,
        Path = Path,
        IsEssential = true,
        Expires = expires,
    };
}
