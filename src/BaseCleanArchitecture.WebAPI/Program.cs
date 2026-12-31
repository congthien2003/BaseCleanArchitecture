using BaseCleanArchitecture.Application;
using BaseCleanArchitecture.Application.Abstractions.Authentication;
using BaseCleanArchitecture.Application.Behaviors;
using BaseCleanArchitecture.Infrastructure;
using BaseCleanArchitecture.Infrastructure.Auth;
using BaseCleanArchitecture.Persistence;
using BaseCleanArchitecture.WebAPI.Auth;
using BaseCleanArchitecture.WebAPI.Middleware;
using BaseCleanArchitecture.WebAPI.Middleware.AuditLogging;
using MediatR;
using Scalar.AspNetCore;
using Serilog;
using System.Reflection;
using System.Text.Json.Serialization;

// Configure Serilog
Log.Logger = new LoggerConfiguration()
    .ReadFrom.Configuration(new ConfigurationBuilder()
        .AddJsonFile("appsettings.json")
        .Build())
    .CreateLogger();

try
{
    Log.Information("Starting web application");

    var builder = WebApplication.CreateBuilder(args);

    // Add Serilog
    builder.Host.UseSerilog((context, services, configuration) => configuration
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        .WriteTo.Console()
        .WriteTo.File(
            path: "logs/log-.txt",
            rollingInterval: RollingInterval.Day,
            outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}{Exception}"));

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
