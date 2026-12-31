using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BaseCleanArchitecture.Application.Common.Models;
using BaseCleanArchitecture.Application.Features.Auth.Commands;
using BaseCleanArchitecture.Infrastructure.Auth;
using BaseCleanArchitecture.Tests.TestSupport;
using BaseCleanArchitecture.WebAPI.Auth;
using BaseCleanArchitecture.WebAPI.Controllers.Features;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace BaseCleanArchitecture.Tests.Features.Auth;

/// <summary>The real AuthController, JWT, CORS and CSRF pipeline over the real auth service.</summary>
public class AuthCookieHttpTests
{
    private const string Frontend = "https://app.example.com";

    private static async Task<IHost> StartAsync(AuthTestHarness h)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Issuer"] = "test",
                ["Jwt:Audience"] = "test",
                ["Jwt:SecretKey"] = "test-secret-key-with-minimum-32-characters!!",
                ["Cors:AllowedOrigins:0"] = Frontend
            })
            .Build();

        var host = new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(services =>
                {
                    services.AddControllers().AddApplicationPart(typeof(AuthController).Assembly);
                    services.AddAuthServices(config);
                    services.AddFrontendAuth(config);
                    services.AddSingleton<IMediator>(new AuthMediator(h));
                })
                .Configure(app =>
                {
                    app.UseFrontendAuth();
                    app.UseRouting();
                    app.UseAuthentication();
                    app.UseAuthorization();
                    app.UseEndpoints(endpoints =>
                    {
                        endpoints.MapControllers();
                        endpoints.MapGet("/me", () => "ok").RequireAuthorization();
                        endpoints.MapPost("/me", () => "ok").RequireAuthorization();
                    });
                }))
            .Build();

        await host.StartAsync();
        return host;
    }

    private static Task<HttpResponseMessage> SendAsync(
        IHost host, HttpMethod method, string path, object? body = null, string? cookie = null, string? origin = null, string? bearer = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (body is not null) request.Content = JsonContent.Create(body);
        if (cookie is not null) request.Headers.Add("Cookie", $"access_token={cookie}");
        if (origin is not null) request.Headers.Add("Origin", origin);
        if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return host.GetTestClient().SendAsync(request);
    }

    private static string SetCookie(HttpResponseMessage response) => Assert.Single(response.Headers.GetValues("Set-Cookie"));

    private static async Task<string> AssertSessionAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);

        var cookie = SetCookie(response).ToLowerInvariant();
        Assert.StartsWith("access_token=ey", cookie);
        Assert.Contains("; httponly", cookie);
        Assert.Contains("; secure", cookie);
        Assert.Contains("; samesite=lax", cookie);
        Assert.Contains("; path=/", cookie);
        Assert.Contains("; expires=", cookie);

        var json = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("accessToken", json, StringComparison.OrdinalIgnoreCase);
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("data").GetProperty("refreshToken").GetString()!;
    }

    [Fact]
    public async Task Register_Login_And_Refresh_Put_The_Access_Token_Only_In_The_Cookie()
    {
        await using var h = await AuthTestHarness.CreateAsync();
        using var host = await StartAsync(h);

        await AssertSessionAsync(await SendAsync(host, HttpMethod.Post, "/api/auth/register", new
        {
            username = "alice", email = "alice@example.com", password = AuthTestHarness.Password, fullName = "Alice Example"
        }), HttpStatusCode.Created);

        var refreshToken = await AssertSessionAsync(await SendAsync(host, HttpMethod.Post, "/api/auth/login",
            new { email = "alice@example.com", password = AuthTestHarness.Password }), HttpStatusCode.OK);

        await AssertSessionAsync(await SendAsync(host, HttpMethod.Post, "/api/auth/refresh-token",
            new { refreshToken }), HttpStatusCode.OK);
    }

    [Fact]
    public async Task Failed_Login_Sets_No_Cookie()
    {
        await using var h = await AuthTestHarness.CreateAsync();
        using var host = await StartAsync(h);

        var response = await SendAsync(host, HttpMethod.Post, "/api/auth/login",
            new { email = "alice@example.com", password = "wrong" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.False(response.Headers.Contains("Set-Cookie"));
    }

    [Fact]
    public async Task Cookie_Authenticates_And_The_Authorization_Header_Takes_Precedence()
    {
        await using var h = await AuthTestHarness.CreateAsync();
        using var host = await StartAsync(h);
        var token = (await h.Auth.RegisterAsync(AuthTestHarness.NewUser())).Data!.AccessToken;

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(host, HttpMethod.Get, "/me", cookie: token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(host, HttpMethod.Get, "/me", cookie: "bad", bearer: token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(host, HttpMethod.Get, "/me", cookie: token, bearer: "bad")).StatusCode);
    }

    [Fact]
    public async Task Logout_Deletes_The_Cookie()
    {
        await using var h = await AuthTestHarness.CreateAsync();
        using var host = await StartAsync(h);
        var tokens = (await h.Auth.RegisterAsync(AuthTestHarness.NewUser())).Data!;

        var response = await SendAsync(host, HttpMethod.Post, "/api/auth/logout",
            new { refreshToken = tokens.RefreshToken }, cookie: tokens.AccessToken, origin: Frontend);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookie = SetCookie(response).ToLowerInvariant();
        Assert.StartsWith("access_token=;", cookie);
        Assert.Contains("expires=thu, 01 jan 1970", cookie);
        Assert.Contains("; secure", cookie);
        Assert.Contains("; samesite=lax", cookie);
    }

    [Theory]
    [InlineData(Frontend, HttpStatusCode.OK)]
    [InlineData("http://localhost", HttpStatusCode.OK)] // the API's own origin (Scalar)
    [InlineData("https://evil.example", HttpStatusCode.Forbidden)]
    [InlineData("null", HttpStatusCode.Forbidden)]
    [InlineData(null, HttpStatusCode.Forbidden)]
    public async Task Unsafe_Cookie_Request_Needs_An_Allowed_Origin(string? origin, HttpStatusCode expected)
    {
        await using var h = await AuthTestHarness.CreateAsync();
        using var host = await StartAsync(h);
        var token = (await h.Auth.RegisterAsync(AuthTestHarness.NewUser())).Data!.AccessToken;

        Assert.Equal(expected, (await SendAsync(host, HttpMethod.Post, "/me", cookie: token, origin: origin)).StatusCode);
    }

    [Fact]
    public async Task Bearer_Request_Needs_No_Origin()
    {
        await using var h = await AuthTestHarness.CreateAsync();
        using var host = await StartAsync(h);
        var token = (await h.Auth.RegisterAsync(AuthTestHarness.NewUser())).Data!.AccessToken;

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(host, HttpMethod.Post, "/me", bearer: token)).StatusCode);
    }

    [Theory]
    [InlineData(Frontend, true)]
    [InlineData("https://evil.example", false)]
    public async Task Preflight_Allows_Credentials_Only_For_Configured_Origins(string origin, bool allowed)
    {
        await using var h = await AuthTestHarness.CreateAsync();
        using var host = await StartAsync(h);
        var request = new HttpRequestMessage(HttpMethod.Options, "/api/auth/login");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "content-type");

        var response = await host.GetTestClient().SendAsync(request);

        Assert.Equal(allowed, response.Headers.Contains("Access-Control-Allow-Origin"));
        Assert.Equal(allowed, response.Headers.Contains("Access-Control-Allow-Credentials"));
    }

    /// <summary>Routes the auth commands to their real handlers without the rest of the MediatR setup.</summary>
    private sealed class AuthMediator(AuthTestHarness h) : IMediator
    {
        public async Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            object result = request switch
            {
                RegisterCommand c => await new RegisterCommandHandler(h.Auth).Handle(c, cancellationToken),
                LoginCommand c => await new LoginCommandHandler(h.Auth).Handle(c, cancellationToken),
                RefreshTokenCommand c => await new RefreshTokenCommandHandler(h.Auth).Handle(c, cancellationToken),
                LogoutCommand c => await new LogoutCommandHandler(h.Auth).Handle(c, cancellationToken),
                _ => throw new NotSupportedException(request.GetType().Name)
            };
            return (TResponse)result;
        }

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest => throw new NotSupportedException();
        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task Publish(object notification, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task Publish<TNotification>(TNotification notification, CancellationToken cancellationToken = default) where TNotification : INotification => throw new NotSupportedException();
    }
}
