using BaseCleanArchitecture.Application;
using BaseCleanArchitecture.Application.Abstractions.Authentication;
using BaseCleanArchitecture.Application.Behaviors;
using BaseCleanArchitecture.Infrastructure;
using BaseCleanArchitecture.Infrastructure.Auth;
using BaseCleanArchitecture.Infrastructure.Security;
using Microsoft.AspNetCore.HttpOverrides;
using System.Net;
using BaseCleanArchitecture.Persistence;
using BaseCleanArchitecture.WebAPI.Auth;
using BaseCleanArchitecture.WebAPI.Middleware;
using BaseCleanArchitecture.WebAPI.Middleware.AuditLogging;
using MediatR;
using Scalar.AspNetCore;
using Serilog;
using Serilog.Events;
using System.Reflection;
using System.Text.Json.Serialization;

// Bootstrap logger, used until the host is built. Console only: a file sink here would keep the daily log file
// locked and push the real logger into a second file.
Log.Logger = new LoggerConfiguration()
    .WriteTo.Console(outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
    .CreateLogger();

try
{
    Log.Information("Starting web application");

    var builder = WebApplication.CreateBuilder(args);

    // Add Serilog
    builder.Host.UseSerilog((context, services, configuration) => configuration
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()); // sinks (console, file) are declared in appsettings.json

    // Add services to the container.

    builder.Services.AddControllers()
        .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
    // Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
    builder.Services.AddOpenApi();

    builder.Services.AddProblemDetails();
    builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

    builder.Services
        .AddApplication(builder.Configuration)
        .AddInfrastructure(builder.Configuration, builder.Logging)
        .AddPersistenceServices(builder.Configuration)
        .AddFrontendAuth(builder.Configuration);

    builder.Services.AddSingleton(typeof(IPipelineBehavior<,>), typeof(LoggingBehavior<,>));

    // Trust X-Forwarded-For only from configured proxies (loopback is trusted by default),
    // so AdaptiveSecurityMiddleware sees the real client IP and clients cannot spoof it.
    var adaptiveSecurity = builder.Configuration
        .GetSection(AdaptiveSecurityOptions.SectionName)
        .Get<AdaptiveSecurityOptions>() ?? new AdaptiveSecurityOptions();

    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.ForwardLimit = 1;

        foreach (var proxy in adaptiveSecurity.TrustedProxies)
        {
            options.KnownProxies.Add(IPAddress.Parse(proxy));
        }

        foreach (var network in adaptiveSecurity.TrustedNetworks)
        {
            options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
        }
    });

    var app = builder.Build();

    // Sync permissions declared in code, then the initial Admin from the AdminSeed section (needs the migrations
    // applied; the API still starts if not).
    try
    {
        using var scope = app.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IPermissionSeeder>().SeedAsync();
        await scope.ServiceProvider.GetRequiredService<IAdminSeeder>().SeedAsync();
    }
    catch (Exception ex)
    {
        Log.Error(ex, "Seeding failed. Apply the database migrations, then restart.");
    }

    // Configure the HTTP request pipeline.
    if (app.Environment.IsDevelopment())
    {
        app.MapOpenApi();
        app.MapScalarApiReference(options =>
        {
            options
                .WithTitle("BaseCleanArchitecture API")
                .WithTheme(ScalarTheme.Mars)
                .WithDefaultHttpClient(ScalarTarget.CSharp, ScalarClient.HttpClient);
        });
    }

    // First: resolve the real client IP, then reject blocked IPs before any other work happens.
    app.UseForwardedHeaders();

    // One summary line per request, including the ones AdaptiveSecurityMiddleware rejects. Bodies and query strings
    // are left out on purpose: they can carry credentials (bodies are kept, encrypted, in the audit log).
    app.UseSerilogRequestLogging(options =>
    {
        options.MessageTemplate =
            "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0} ms | IP {ClientIp} | User {UserId}";
        options.GetLevel = (context, _, exception) =>
            exception is not null || context.Response.StatusCode >= 500 ? LogEventLevel.Error
            : context.Response.StatusCode >= 400 ? LogEventLevel.Warning
            : LogEventLevel.Information;
        options.EnrichDiagnosticContext = (diagnostics, context) =>
        {
            diagnostics.Set("ClientIp", context.Connection.RemoteIpAddress?.ToString() ?? "-");
            diagnostics.Set("UserId", context.User.FindFirst(AuthClaimTypes.Subject)?.Value ?? "-");
        };
    });

    app.UseMiddleware<AdaptiveSecurityMiddleware>();

    // Before the exception handler so the audit log sees the final response (and the handled exception).
    app.UseMiddleware<AuditLoggingMiddleware>();

    app.UseExceptionHandler();

    app.UseFrontendAuth();

    app.UseHttpsRedirection();

    app.UseAuthentication();

    app.UseAuthorization();

    app.MapControllers();

    // Redirect root to Scalar API documentation
    app.MapGet("/", () => Results.Redirect("/scalar/v1")).ExcludeFromDescription();

    app.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Application terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}
