namespace FosRest.Engine;

/// <summary>Settings for a <see cref="FosRestContext"/>.</summary>
public sealed class FosRestContextOptions
{
    /// <summary>
    /// Sends every request through this handler instead of FosRest's own - for tests, proxies or custom TLS.
    /// <see cref="EngineConfig.SkipCertificateCheck"/> is then the handler's business.
    /// </summary>
    public HttpMessageHandler? Handler { get; init; }
    /// <summary>Per-request timeout. Default 5 minutes.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(5);
    /// <summary>Start the engine registry with <see cref="BuiltInEngines"/>. Default true.</summary>
    public bool SeedBuiltInEngines { get; init; } = true;
    /// <summary>Where verbose, warning and prompt messages go when a call names no host. Default: standard error.</summary>
    public IFosRestHost Host { get; init; } = ConsoleFosRestHost.Instance;
    public TimeProvider Time { get; init; } = TimeProvider.System;
    /// <summary>How many times a throttled (429) or gateway-timed-out (504) request is retried. Default 10.</summary>
    public int MaxRetries { get; init; } = 10;
    /// <summary>Wait after a 429 without a Retry-After header. Default 300 seconds.</summary>
    public TimeSpan DefaultThrottleDelay { get; init; } = TimeSpan.FromSeconds(300);
    /// <summary>Wait after a 504. Default 60 seconds.</summary>
    public TimeSpan GatewayTimeoutDelay { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// The HttpClient for each request, given whether the engine skips the certificate check - e.g. from
    /// <c>IHttpClientFactory</c>, which then owns the connections, timeout and handlers. Overrides <see cref="Handler"/>
    /// and <see cref="Timeout"/>; the context disposes nothing it got from here.
    /// </summary>
    public Func<bool, HttpClient>? HttpClientFactory { get; init; }

    /// <summary>
    /// Connects on demand: when a request needs an engine that has no session, the engine's connect options come from
    /// here (null: none, the request fails as it would without). For contexts that hold one connection each - a
    /// customer's TOPdesk - so credentials are read only when first needed, and again after a disconnect.
    /// </summary>
    public Func<string, CancellationToken, ValueTask<ConnectOptions?>>? Connector { get; init; }

    /// <summary>
    /// Whether a person may be asked to sign in (device code). Off for servers: connecting that would need it fails
    /// instead of waiting for someone to enter a code. Default true.
    /// </summary>
    public bool Interactive { get; init; } = true;

    /// <summary>
    /// The file remembering the client IDs of apps <see cref="EngineConfig.AppRegistration"/> found or made, per tenant, so
    /// only the first connect in a tenant goes through Microsoft Graph. Default
    /// <c>%LOCALAPPDATA%/FosRest/app-registrations.json</c>; null: remember nothing.
    /// </summary>
    public string? AppRegistrationCache { get; init; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FosRest", "app-registrations.json");

    /// <summary>
    /// The file remembering interactive sign-ins (browser or device code): their refresh tokens, so a new process connects
    /// without signing in again until a disconnect. Encrypted for the current user on Windows, owner-only elsewhere.
    /// Default <c>%LOCALAPPDATA%/FosRest/sign-ins.dat</c>; null: remember nothing.
    /// </summary>
    public string? TokenCache { get; init; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FosRest", "sign-ins.dat");

    /// <summary>
    /// Opens a sign-in page in the user's browser; false when there is no browser to open (then a device code is used).
    /// Default: the system browser, but not over SSH or on Linux without a display.
    /// </summary>
    public Func<Uri, bool>? OpenBrowser { get; init; }
}

/// <summary>
/// Everything FosRest keeps between calls: registered engines, auth plugins, sessions and the HTTP connections.
/// <see cref="Default"/> is process-wide, so every generated client and PowerShell module in a process sees the
/// same engines and sessions - including PowerShell runspaces, such as <c>ForEach-Object -Parallel</c>.
/// Create your own instance to keep them apart.
/// </summary>
public sealed class FosRestContext : IDisposable
{
    private static readonly Lazy<FosRestContext> LazyDefault = new(() => new FosRestContext());

    private readonly FosRestContextOptions _options;
    private readonly Lazy<HttpClient> _secureClient;
    private readonly Lazy<HttpClient> _insecureClient;

    public FosRestContext(FosRestContextOptions? options = null)
    {
        _options = options ?? new FosRestContextOptions();
        Engines = new EngineRegistry(_options.SeedBuiltInEngines);
        AuthPlugins = new AuthPluginRegistry();
        Sessions = new SessionManager(this);
        Host = _options.Host;
        Client = new FosRestClient(this);
        _secureClient = new(() => CreateClient(skipCertificateCheck: false));
        _insecureClient = new(() => _options.Handler is null ? CreateClient(skipCertificateCheck: true) : _secureClient.Value);
    }

    /// <summary>The process-wide context.</summary>
    public static FosRestContext Default => LazyDefault.Value;

    public EngineRegistry Engines { get; }
    public AuthPluginRegistry AuthPlugins { get; }
    public SessionManager Sessions { get; }
    /// <summary>Sends requests through this context.</summary>
    public FosRestClient Client { get; }
    /// <summary>Where messages go when a call names no host.</summary>
    public IFosRestHost Host { get; set; }

    internal TimeProvider Time => _options.Time;
    internal FosRestContextOptions Options => _options;

    /// <summary>The shared HttpClient, or the one that accepts any server certificate.</summary>
    public HttpClient GetHttpClient(bool skipCertificateCheck) =>
        _options.HttpClientFactory is { } factory ? factory(skipCertificateCheck)
        : skipCertificateCheck ? _insecureClient.Value : _secureClient.Value;

    private HttpClient CreateClient(bool skipCertificateCheck)
    {
        HttpMessageHandler handler = _options.Handler ?? new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            SslOptions = skipCertificateCheck
                ? new System.Net.Security.SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, _, _, _) => true }
                : new System.Net.Security.SslClientAuthenticationOptions(),
        };
        var client = new HttpClient(handler, disposeHandler: _options.Handler is null) { Timeout = _options.Timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"FosRest/{typeof(FosRestContext).Assembly.GetName().Version?.ToString(3)}");
        return client;
    }

    public void Dispose()
    {
        if (_secureClient.IsValueCreated) _secureClient.Value.Dispose();
        if (_insecureClient.IsValueCreated && _options.Handler is null) _insecureClient.Value.Dispose();
    }
}
