using BaseCleanArchitecture.Infrastructure.Auth;
using Microsoft.Extensions.Options;

namespace BaseCleanArchitecture.WebAPI.Auth;

/// <summary>
/// CSRF protection. SameSite=Lax still lets sibling subdomains send the cookie (and None lets any site), so a
/// state-changing request that relies on it must come from an allowed origin. Requests with an Authorization header are not exposed to CSRF.
/// </summary>
public sealed class CookieOriginMiddleware
{
    private readonly RequestDelegate _next;
    private readonly string _cookieName;
    private readonly HashSet<string> _allowedOrigins;

    public CookieOriginMiddleware(RequestDelegate next, IOptions<AuthCookieOptions> cookie, IOptions<FrontendCorsOptions> cors)
    {
        _next = next;
        _cookieName = cookie.Value.AccessTokenName;
        _allowedOrigins = cors.Value.AllowedOrigins.Select(o => o.TrimEnd('/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public Task InvokeAsync(HttpContext context)
    {
        var request = context.Request;
        var isSafe = HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)
            || HttpMethods.IsOptions(request.Method) || HttpMethods.IsTrace(request.Method);

        if (isSafe
            || !string.IsNullOrEmpty(request.Headers.Authorization)
            || !request.Cookies.ContainsKey(_cookieName)
            || IsAllowed(request))
        {
            return _next(context);
        }

        return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Request origin is not allowed.")
            .ExecuteAsync(context);
    }

    private bool IsAllowed(HttpRequest request)
    {
        var origin = request.Headers.Origin.ToString();
        return _allowedOrigins.Contains(origin)
            || origin.Equals($"{request.Scheme}://{request.Host}", StringComparison.OrdinalIgnoreCase);
    }
}
