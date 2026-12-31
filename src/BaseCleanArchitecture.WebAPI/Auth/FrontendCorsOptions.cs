namespace BaseCleanArchitecture.WebAPI.Auth;

public sealed class FrontendCorsOptions
{
    public const string SectionName = "Cors";

    /// <summary>Exact frontend origins (scheme, host and port). Wildcards cannot be combined with cookies.</summary>
    public string[] AllowedOrigins { get; init; } = [];
}
