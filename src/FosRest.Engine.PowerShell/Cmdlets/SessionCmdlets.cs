using System.Collections;
using System.Management.Automation;
using System.Net;
using System.Security;

namespace FosRest.Engine.PowerShell.Cmdlets;

/// <summary>Credential parameters shared by Connect-FosRestSession and Get-FosRestAccessToken.</summary>
public abstract class CredentialCmdletBase : AsyncPSCmdlet
{
    /// <summary><para type="description">The API key (auth scheme ApiKey).</para></summary>
    [Parameter] public string? ApiKey { get; set; }
    /// <summary><para type="description">Basic, OAuth2Password or JsonRpcLogin username. Prefer -Credential.</para></summary>
    [Parameter] public string? Username { get; set; }
    /// <summary><para type="description">Basic, OAuth2Password or JsonRpcLogin password. Prefer -Credential.</para></summary>
    [Parameter] public string? Password { get; set; }
    /// <summary><para type="description">Basic auth or OAuth2Password username and password.</para></summary>
    [Parameter] [Credential] public PSCredential? Credential { get; set; }
    /// <summary><para type="description">Overrides the engine's OAuth2 token endpoint. May contain {TenantId}.</para></summary>
    [Parameter] public string? TokenUrl { get; set; }
    /// <summary><para type="description">Fills the {TenantId} in the token URL (Microsoft's identity platform), and in the engine's base URL. Found from the sign-in when the engine registers its own app.</para></summary>
    [Parameter] public string? TenantId { get; set; }
    /// <summary><para type="description">The OAuth2 client (application) ID. A device code connect to an engine with an app registration (Business Central) needs none: it finds or makes the app in your tenant, through Microsoft Graph the first time.</para></summary>
    [Parameter] public string? ClientId { get; set; }
    /// <summary><para type="description">Only for confidential app registrations.</para></summary>
    [Parameter] public SecureString? ClientSecret { get; set; }
    /// <summary><para type="description">Overrides the engine's default scope.</para></summary>
    [Parameter] public string? Scope { get; set; }
    /// <summary><para type="description">An OAuth2 refresh token (auth scheme OAuth2RefreshToken). Don't have one? Device code sign-in gets one.</para></summary>
    [Parameter] public string? RefreshToken { get; set; }

    protected ConnectOptions BuildOptions(AuthScheme? scheme) => new()
    {
        AuthScheme = scheme,
        ApiKey = ApiKey,
        Username = Credential?.UserName ?? Username,
        Password = Credential is null ? Password : new NetworkCredential(string.Empty, Credential.Password).Password,
        TokenUrl = TokenUrl,
        TenantId = TenantId,
        ClientId = ClientId,
        ClientSecret = ClientSecret is null ? null : new NetworkCredential(string.Empty, ClientSecret).Password,
        Scope = Scope,
        RefreshToken = RefreshToken,
    };
}

/// <summary>
/// <para type="synopsis">Signs in to an engine and keeps the session, so requests to it need no -AccessToken.</para>
/// <para type="description">One session per engine, so several APIs can be connected at once. OAuth2 sessions refresh silently
/// within 60 seconds of expiry. When the engine defaults to OAuth2RefreshToken and no -RefreshToken is given, this falls back to
/// device code sign-in - unless -AuthScheme OAuth2RefreshToken was given explicitly.</para>
/// </summary>
/// <example><code>Connect-FosRestSession -Engine Graph -TenantId $tenant -ClientId $app -AuthScheme OAuth2DeviceCode</code></example>
/// <example><code>Connect-FosRestSession -Engine Meraki -ApiKey $env:MERAKI_KEY</code></example>
[Cmdlet(VerbsCommunications.Connect, "FosRestSession")]
[OutputType(typeof(SessionInfo))]
public sealed class ConnectFosRestSessionCommand : ConnectSessionCmdletBase
{
    /// <summary><para type="description">The registered engine to sign in to (see Register-FosRestEngine).</para></summary>
    [Parameter(Mandatory = true, Position = 0)]
    [ValidateNotNullOrEmpty]
    public string Engine { get; set; } = null!;

    protected override string TargetEngine => Engine;
}

/// <summary>Connect-FosRestSession's behaviour, for generated <c>Connect-&lt;Prefix&gt;&lt;Engine&gt;</c> cmdlets with the engine fixed.</summary>
public abstract class ConnectSessionCmdletBase : CredentialCmdletBase
{
    /// <summary>The engine to connect.</summary>
    protected abstract string TargetEngine { get; }

    /// <summary><para type="description">Overrides the engine's auth scheme.</para></summary>
    [Parameter] public AuthScheme AuthScheme { get; set; }
    /// <summary><para type="description">Device authorization endpoint. Defaults to -TokenUrl with /token replaced by /devicecode.</para></summary>
    [Parameter] public string? DeviceCodeUrl { get; set; }
    /// <summary><para type="description">This session's base URL, for APIs where every customer has their own host, e.g. https://yourcompany.topdesk.net.</para></summary>
    [Parameter] public string? BaseUrl { get; set; }
    /// <summary><para type="description">Don't validate this session's TLS certificates, for a device on a self-signed certificate, e.g. a UniFi console on its local address.</para></summary>
    [Parameter] public SwitchParameter SkipCertificateCheck { get; set; }
    /// <summary><para type="description">Fills {Environment} in the engine's base URL, as -TenantId fills {TenantId}: a Business Central environment's name, e.g. Production or Sandbox.</para></summary>
    [Parameter] public string? Environment { get; set; }
    /// <summary><para type="description">For auth scheme Custom; defaults to the engine's.</para></summary>
    [Parameter] public string? AuthPluginName { get; set; }
    /// <summary><para type="description">For auth scheme Custom: passed untouched to the plugin's -Login.</para></summary>
    [Parameter] public Hashtable? PluginParams { get; set; }
    /// <summary><para type="description">Return the session (without secrets).</para></summary>
    [Parameter] public SwitchParameter PassThru { get; set; }

    protected override async Task ProcessRecordAsync()
    {
        var options = BuildOptions(MyInvocation.BoundParameters.ContainsKey(nameof(AuthScheme)) ? AuthScheme : null);
        options.DeviceCodeUrl = DeviceCodeUrl;
        options.BaseUrl = BaseUrl;
        options.Environment = Environment;
        options.SkipCertificateCheck = SkipCertificateCheck;
        options.AuthPluginName = AuthPluginName;
        options.PluginParameters = PluginParams;
        var session = await FosRest.Sessions.ConnectAsync(TargetEngine, options, EngineHost, CancellationToken);
        if (PassThru) WriteObject(session);
    }
}

/// <summary>
/// <para type="synopsis">Ends an engine's session, calling a custom auth plugin's -Logout first.</para>
/// </summary>
[Cmdlet(VerbsCommunications.Disconnect, "FosRestSession")]
public sealed class DisconnectFosRestSessionCommand : AsyncPSCmdlet
{
    /// <summary><para type="description">The engine whose session to end.</para></summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipelineByPropertyName = true)]
    public string Engine { get; set; } = null!;

    protected override Task ProcessRecordAsync() => FosRest.Sessions.DisconnectAsync(Engine, EngineHost, CancellationToken);
}

/// <summary>Disconnect-FosRestSession with the engine fixed, for generated <c>Disconnect-&lt;Prefix&gt;&lt;Engine&gt;</c> cmdlets.</summary>
public abstract class DisconnectSessionCmdletBase : AsyncPSCmdlet
{
    protected abstract string TargetEngine { get; }

    protected override Task ProcessRecordAsync() => FosRest.Sessions.DisconnectAsync(TargetEngine, EngineHost, CancellationToken);
}

/// <summary>
/// <para type="synopsis">Gets an engine's connected session, or every session, without secrets.</para>
/// </summary>
[Cmdlet(VerbsCommon.Get, "FosRestSession")]
[OutputType(typeof(SessionInfo))]
public sealed class GetFosRestSessionCommand : PSCmdlet
{
    /// <summary><para type="description">The engine whose session to show. Without it, every connected session.</para></summary>
    [Parameter(Position = 0)]
    public string? Engine { get; set; }

    protected override void ProcessRecord()
    {
        var sessions = FosRestContext.Default.Sessions;
        if (Engine is null)
        {
            foreach (var session in sessions.GetAll()) WriteObject(session);
        }
        else if (sessions.Get(Engine) is { } session)
        {
            WriteObject(session);
        }
    }
}

/// <summary>
/// <para type="synopsis">Gets the raw credential of an engine's session, refreshing it first if it is about to expire.</para>
/// <para type="description">For code that has to place the token itself, e.g. a JSON-RPC body's session field.</para>
/// </summary>
[Cmdlet(VerbsCommon.Get, "FosRestSessionAccessToken")]
[OutputType(typeof(string))]
public sealed class GetFosRestSessionAccessTokenCommand : AsyncPSCmdlet
{
    /// <summary><para type="description">The engine whose credential to get.</para></summary>
    [Parameter(Mandatory = true, Position = 0)]
    public string Engine { get; set; } = null!;

    protected override async Task ProcessRecordAsync() =>
        WriteObject(await FosRest.Sessions.GetAccessTokenAsync(Engine, EngineHost, CancellationToken));
}

/// <summary>
/// <para type="synopsis">Obtains a credential - API key, Basic value or OAuth2 access token - without storing a session.</para>
/// <para type="description">With -Engine, the auth scheme, token URL and scope default to that engine's.</para>
/// </summary>
[Cmdlet(VerbsCommon.Get, "FosRestAccessToken", DefaultParameterSetName = "Manual")]
[OutputType(typeof(string))]
public sealed class GetFosRestAccessTokenCommand : CredentialCmdletBase
{
    /// <summary><para type="description">The kind of credential to obtain. With -Engine, defaults to the engine's.</para></summary>
    [Parameter(ParameterSetName = "Manual")]
    [Parameter(ParameterSetName = "ByEngine")]
    [ValidateSet("ApiKey", "Basic", "OAuth2ClientCredentials", "OAuth2RefreshToken")]
    public AuthScheme AuthScheme { get; set; }

    /// <summary><para type="description">Take the auth scheme, token URL and scope from this registered engine.</para></summary>
    [Parameter(Mandatory = true, ParameterSetName = "ByEngine")]
    public string Engine { get; set; } = null!;

    protected override async Task ProcessRecordAsync()
    {
        var scheme = MyInvocation.BoundParameters.ContainsKey(nameof(AuthScheme)) ? AuthScheme : (AuthScheme?)null;
        WriteObject(await FosRest.Sessions.AcquireTokenAsync(BuildOptions(scheme), ParameterSetName == "ByEngine" ? Engine : null, CancellationToken));
    }
}
