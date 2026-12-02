namespace Tit.ToolContracts;

/// <summary>
/// Shared identity of the browser-facing token. Gateway issues it; agent validates it.
/// Kept here so neither service has to reference the other's issuing code.
/// </summary>
public static class ClientTokenDefaults
{
    public const string Issuer = "tit-gateway";
    public const string Audience = "tit-clients";
    public const string DefaultKey = "tit-gateway-client-development-key";
}
