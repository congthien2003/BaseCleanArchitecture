using Microsoft.AspNetCore.Http;

namespace BaseCleanArchitecture.Infrastructure.Auth;

public sealed class AuthCookieOptions
{
    public const string SectionName = "AuthCookie";

    public string AccessTokenName { get; init; } = "access_token";

    /// <summary>Lax: the frontend shares the API's site (example.com and api.example.com). Another site needs None.</summary>
    public SameSiteMode SameSite { get; init; } = SameSiteMode.Lax;
}
