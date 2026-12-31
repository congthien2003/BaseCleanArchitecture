namespace BaseCleanArchitecture.WebAPI.Auth;

public static class FrontendAuthExtensions
{
    /// <summary>Lets the configured frontend origins call the API with the access token cookie.</summary>
    public static IServiceCollection AddFrontendAuth(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(FrontendCorsOptions.SectionName);
        services.Configure<FrontendCorsOptions>(section);
        var origins = (section.Get<FrontendCorsOptions>() ?? new FrontendCorsOptions()).AllowedOrigins
            .Select(o => o.TrimEnd('/'))
            .ToArray();

        return services.AddCors(options => options.AddDefaultPolicy(policy => policy
            .WithOrigins(origins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials()));
    }

    /// <summary>CORS, then the CSRF origin check. Register before HTTPS redirection: preflights cannot follow redirects.</summary>
    public static IApplicationBuilder UseFrontendAuth(this IApplicationBuilder app) =>
        app.UseCors().UseMiddleware<CookieOriginMiddleware>();
}
