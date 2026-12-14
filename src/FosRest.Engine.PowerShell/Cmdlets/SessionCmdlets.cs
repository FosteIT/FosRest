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
    /// <summary><para type="description">The OAuth2 client (application) ID. A person's sign-in to an engine with an app registration (Business Central) or a default client (Graph, Azure) needs none.</para></summary>
    [Parameter] public string? ClientId { get; set; }
    /// <summary><para type="description">Only for confidential app registrations.</para></summary>
    [Parameter] public SecureString? ClientSecret { get; set; }
    /// <summary><para type="description">Overrides the engine's default scope.</para></summary>
    [Parameter] public string? Scope { get; set; }
    /// <summary><para type="description">An OAuth2 refresh token (auth scheme OAuth2RefreshToken). Don't have one? A person's sign-in (OAuth2Interactive or OAuth2DeviceCode) gets one.</para></summary>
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
/// within 60 seconds of expiry. When the engine defaults to OAuth2RefreshToken and no -RefreshToken is given, a person signs in:
/// in the browser, or with a device code (-UseDeviceCode, or where no browser can open) - unless -AuthScheme OAuth2RefreshToken
/// was given explicitly. A person's sign-in is remembered for later processes until a disconnect.</para>
/// </summary>
/// <example><code>Connect-FosRestSession -Engine Graph -UseDeviceCode</code></example>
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
    /// <summary><para type="description">Sign in with a device code - a code to enter on another device's browser - rather than in this one's browser.</para></summary>
    [Parameter] public SwitchParameter UseDeviceCode { get; set; }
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
        AuthScheme? scheme = MyInvocation.BoundParameters.ContainsKey(nameof(AuthScheme)) ? AuthScheme
            : UseDeviceCode ? Engine.AuthScheme.OAuth2DeviceCode
            // A client secret to an engine a person signs in to: the app signs in itself.
            : ClientSecret is not null && RefreshToken is null && FosRest.Engines.TryGet(TargetEngine, out var config)
                && config.AuthScheme is Engine.AuthScheme.OAuth2RefreshToken or Engine.AuthScheme.OAuth2Interactive or Engine.AuthScheme.OAuth2DeviceCode
                ? Engine.AuthScheme.OAuth2ClientCredentials : null;
        var options = BuildOptions(scheme);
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
/// For generated <c>Connect-&lt;Prefix&gt;&lt;Engine&gt;</c> cmdlets that declare only the parameters their engine's sign-in
/// methods take - an API key, a credential, a client ID - each method a parameter set. The cmdlet turns them into the
/// connect's options; this connects and keeps the session. Connect-FosRestSession takes everything, for what they don't.
/// </summary>
public abstract class ConnectCmdletBase : AsyncPSCmdlet
{
    /// <summary>The engine to connect.</summary>
    protected abstract string TargetEngine { get; }

    /// <summary>The connect's options, from the cmdlet's parameters.</summary>
    protected abstract ConnectOptions Options();

    /// <summary><para type="description">Return the session (without secrets).</para></summary>
    [Parameter] public SwitchParameter PassThru { get; set; }

    protected override async Task ProcessRecordAsync()
    {
        var session = await FosRest.Sessions.ConnectAsync(TargetEngine, Options(), EngineHost, CancellationToken);
        if (PassThru) WriteObject(session);
    }

    /// <summary>A secure string's text, for the connect's options.</summary>
    protected static string? Plain(SecureString? value) => value is null ? null : new NetworkCredential(string.Empty, value).Password;
}

/// <summary>
/// Connect for Microsoft APIs (Entra ID sign-in), for generated <c>Connect-&lt;Prefix&gt;&lt;Engine&gt;</c> cmdlets: three ways in,
/// as parameter sets - a person in the browser (the default), a person with a device code (-UseDeviceCode), or an app with
/// its secret (-ClientSecret) - plus a refresh token you already have.
/// </summary>
public abstract class EntraConnectCmdletBase : AsyncPSCmdlet
{
    private const string Interactive = "Interactive", DeviceCode = "DeviceCode", Secret = "ClientSecret", Refresh = "RefreshToken";

    /// <summary>The engine to connect.</summary>
    protected abstract string TargetEngine { get; }

    /// <summary><para type="description">Your Entra tenant: its ID or a domain, e.g. contoso.onmicrosoft.com. Without it, a person signs in to their own.</para></summary>
    [Parameter(ParameterSetName = Interactive)]
    [Parameter(ParameterSetName = DeviceCode)]
    [Parameter(ParameterSetName = Refresh)]
    [Parameter(ParameterSetName = Secret, Mandatory = true)]
    public string? TenantId { get; set; }

    /// <summary><para type="description">The app registration (client) ID. A person needs none: the engine's own app (found or made in your tenant) or Microsoft's public client signs them in. An app signing in with -ClientSecret is required.</para></summary>
    [Parameter(ParameterSetName = Interactive)]
    [Parameter(ParameterSetName = DeviceCode)]
    [Parameter(ParameterSetName = Refresh)]
    [Parameter(ParameterSetName = Secret, Mandatory = true)]
    public string? ClientId { get; set; }

    /// <summary><para type="description">Sign in with a device code - a code to enter in a browser anywhere - rather than in this computer's browser. For SSH sessions and other places without one.</para></summary>
    [Parameter(ParameterSetName = DeviceCode, Mandatory = true)]
    public SwitchParameter UseDeviceCode { get; set; }

    /// <summary><para type="description">The app registration's client secret: the app signs in as itself, with no person (client credentials). Needs -TenantId and -ClientId.</para></summary>
    [Parameter(ParameterSetName = Secret, Mandatory = true)]
    public SecureString? ClientSecret { get; set; }

    /// <summary><para type="description">A refresh token you already have, e.g. from an earlier sign-in elsewhere.</para></summary>
    [Parameter(ParameterSetName = Refresh, Mandatory = true)]
    public string? RefreshToken { get; set; }

    /// <summary><para type="description">The permissions to ask for, instead of the engine's default (the API's .default: whatever has been consented).</para></summary>
    [Parameter] public string? Scope { get; set; }
    /// <summary><para type="description">Fills {Environment} in the engine's base URL: a Business Central environment's name, e.g. Production or Sandbox.</para></summary>
    [Parameter] public string? Environment { get; set; }
    /// <summary><para type="description">This session's base URL instead of the engine's.</para></summary>
    [Parameter] public string? BaseUrl { get; set; }
    /// <summary><para type="description">Overrides the engine's OAuth2 token endpoint. May contain {TenantId}.</para></summary>
    [Parameter] public string? TokenUrl { get; set; }
    /// <summary><para type="description">Return the session (without secrets).</para></summary>
    [Parameter] public SwitchParameter PassThru { get; set; }

    protected override async Task ProcessRecordAsync()
    {
        var options = new ConnectOptions
        {
            AuthScheme = ParameterSetName switch
            {
                DeviceCode => AuthScheme.OAuth2DeviceCode,
                Secret => AuthScheme.OAuth2ClientCredentials,
                Refresh => AuthScheme.OAuth2RefreshToken,
                _ => AuthScheme.OAuth2Interactive,
            },
            TenantId = TenantId,
            ClientId = ClientId,
            ClientSecret = ClientSecret is null ? null : new NetworkCredential(string.Empty, ClientSecret).Password,
            RefreshToken = RefreshToken,
            Scope = Scope,
            Environment = Environment,
            BaseUrl = BaseUrl,
            TokenUrl = TokenUrl,
        };
        var session = await FosRest.Sessions.ConnectAsync(TargetEngine, options, EngineHost, CancellationToken);
        if (PassThru) WriteObject(session);
    }
}

/// <summary>
/// <para type="synopsis">Ends an engine's session, calling a custom auth plugin's -Logout first.</para>
/// <para type="description">Also forgets the engine's remembered sign-ins, so the next connect signs in again.</para>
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
