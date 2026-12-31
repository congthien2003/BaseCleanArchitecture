namespace BaseCleanArchitecture.WebAPI.Auth;

/// <summary>What the client sees after signing in. The access token is only sent as an HttpOnly cookie.</summary>
public sealed record AuthSessionResponse(string RefreshToken, DateTime ExpiresAt);
