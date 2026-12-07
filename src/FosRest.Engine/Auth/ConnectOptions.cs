namespace FosRest.Engine;

/// <summary>
/// Credentials for <see cref="SessionManager.ConnectAsync"/> and <see cref="SessionManager.AcquireTokenAsync"/>.
/// Anything left null falls back to the engine's registration (<see cref="EngineConfig.AuthScheme"/>,
/// <see cref="EngineConfig.TokenUrl"/>, <see cref="EngineConfig.DefaultScope"/>).
/// </summary>
public sealed class ConnectOptions
{
    /// <summary>Overrides the engine's scheme. When the engine's default is <see cref="Engine.AuthScheme.OAuth2RefreshToken"/>
    /// and no refresh token is given, connecting falls back to device code sign-in - unless this is set explicitly.</summary>
    public AuthScheme? AuthScheme { get; set; }

    /// <summary>
    /// This session's base URL, overriding the engine's - for APIs where every customer has their own host
    /// (<c>https://yourcompany.topdesk.net</c>). Requests to the engine use it while the session lasts.
    /// </summary>
    public string? BaseUrl { get; set; }

    /// <summary>
    /// Don't validate this session's TLS certificates - for a device on a self-signed certificate (a UniFi console on
    /// its local address). Other sessions of the engine, and the engine itself, keep validating.
    /// </summary>
    public bool SkipCertificateCheck { get; set; }

    public string? ApiKey { get; set; }

    public string? Username { get; set; }
    public string? Password { get; set; }

    /// <summary>May contain <c>{TenantId}</c>.</summary>
    public string? TokenUrl { get; set; }
    /// <summary>Device authorization endpoint. Defaults to <see cref="TokenUrl"/> with its trailing <c>/token</c> replaced by <c>/devicecode</c> (Microsoft's layout).</summary>
    public string? DeviceCodeUrl { get; set; }
    /// <summary>Substituted for <c>{TenantId}</c> in the token and device code URLs, and in the engine's base URL.</summary>
    public string? TenantId { get; set; }
    /// <summary>
    /// Substituted for <c>{Environment}</c> in the engine's base URL: Business Central's
    /// <c>https://api.businesscentral.dynamics.com/v2.0/{TenantId}/{Environment}/api</c>, e.g. Production or Sandbox.
    /// </summary>
    public string? Environment { get; set; }
    public string? ClientId { get; set; }
    /// <summary>Only for confidential clients; device code and most refresh-token clients are public and have none.</summary>
    public string? ClientSecret { get; set; }
    public string? Scope { get; set; }
    public string? RefreshToken { get; set; }

    /// <summary>For <see cref="Engine.AuthScheme.Custom"/>: overrides <see cref="EngineConfig.AuthPluginName"/>.</summary>
    public string? AuthPluginName { get; set; }
    /// <summary>For <see cref="Engine.AuthScheme.Custom"/>: passed untouched to the plugin's login.</summary>
    public object? PluginParameters { get; set; }

    /// <summary>A shallow copy, to change without touching the caller's.</summary>
    internal ConnectOptions MemberwiseCloneOptions() => (ConnectOptions)MemberwiseClone();
}

/// <summary>A connected session as callers may see it - no secrets.</summary>
public sealed record SessionInfo(string Engine, AuthScheme AuthScheme, DateTimeOffset? ExpiresOn, bool HasRefreshToken, string? AuthPluginName, string? BaseUrl = null,
    bool SkipCertificateCheck = false);
