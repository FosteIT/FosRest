using System.Collections.Concurrent;
using System.Text;

namespace FosRest.Engine;

/// <summary>
/// One session per engine, so several APIs can be connected at once. Requests resolve their credential here, and
/// OAuth2 and expiring custom sessions are refreshed silently within 60 seconds of expiry. Thread-safe.
/// </summary>
public sealed class SessionManager
{
    private static readonly TimeSpan RefreshMargin = TimeSpan.FromSeconds(60);

    private readonly FosRestContext _context;
    private readonly ConcurrentDictionary<string, Session> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _connecting = new(StringComparer.OrdinalIgnoreCase);

    private static readonly TimeSpan AppReplicationDelay = TimeSpan.FromSeconds(10);
    private const int AppReplicationAttempts = 12;

    private readonly AppRegistrar _registrar;
    private readonly TokenCache _tokens;

    internal SessionManager(FosRestContext context)
    {
        _context = context;
        _registrar = new AppRegistrar(context);
        _tokens = new TokenCache(context);
    }

    /// <summary>
    /// A person's sign-in - in the browser (<paramref name="browser"/>, else or failing that a device code) - as the client
    /// given, the engine's <see cref="EngineConfig.AppRegistration"/> or its <see cref="EngineConfig.DefaultClientId"/>.
    /// A remembered sign-in for the same engine, client, tenant and scope is used instead when it still works. Without a
    /// tenant, Microsoft's <c>organizations</c> endpoint signs in, and the token's <c>tid</c> fills the tenant from then on.
    /// </summary>
    private async Task<SessionInfo> ConnectPersonAsync(EngineConfig config, ConnectOptions options, bool browser, IFosRestHost host, CancellationToken ct)
    {
        var http = _context.GetHttpClient(config.SkipCertificateCheck || options.SkipCertificateCheck);
        var template = options.TokenUrl ?? config.TokenUrl
            ?? throw new ArgumentException($"A token URL is required to sign in to engine '{config.Name}'.");
        // The base URL's other placeholders are checked now, not after someone has signed in.
        if (options.BaseUrl is null && string.IsNullOrEmpty(options.TenantId))
        {
            var probe = options.MemberwiseCloneOptions();
            probe.TenantId = "tenant";
            FillBaseUrl(config.BaseUrl, probe);
        }
        Task<TokenResult> SignIn(string tokenUrl, string clientId, string? scope, string? deviceCodeUrl = null) =>
            PersonTokenAsync(http, tokenUrl, deviceCodeUrl, clientId, options.ClientSecret, scope, browser, host, ct);

        // The client: given, the engine's own app in the tenant, or a public client every tenant has.
        AppRegistrar.Registration? registration = null;
        if (string.IsNullOrEmpty(options.ClientId))
        {
            if (config.AppRegistration is { } app)
            {
                registration = await _registrar.ResolveAsync(app, template, options.TenantId, refresh: false, http, (u, c, sc) => SignIn(u, c, sc), host, ct).ConfigureAwait(false);
                options = WithRegistration(options, registration);
            }
            else if (config.DefaultClientId is { } publicClient)
            {
                options = options.MemberwiseCloneOptions();
                options.ClientId = publicClient;
            }
            else throw new ArgumentException($"A client ID is required to sign in to engine '{config.Name}'.");
        }
        var clientId = options.ClientId!;
        var scope = WithOfflineAccess(options.Scope ?? config.DefaultScope);
        string TokenUrl(string? tenant) => template.Replace("{TenantId}", string.IsNullOrEmpty(tenant) ? "organizations" : tenant, StringComparison.OrdinalIgnoreCase);
        string? DeviceCodeUrl(string? tenant) => options.DeviceCodeUrl?.Replace("{TenantId}", string.IsNullOrEmpty(tenant) ? "organizations" : tenant, StringComparison.OrdinalIgnoreCase);

        // A remembered sign-in, if it still works.
        var cacheKey = TokenCache.Key(config.Name, clientId, options.TenantId, scope);
        TokenResult? token = null;
        string? tenantId = options.TenantId;
        if (_tokens.Get(cacheKey) is { } remembered)
        {
            try
            {
                tenantId ??= remembered.TenantId;
                token = await OAuth2.ExchangeAsync(http, TokenUrl(tenantId),
                    OAuth2.GrantForm(AuthScheme.OAuth2RefreshToken, clientId, options.ClientSecret, scope, remembered.RefreshToken), _context.Time, ct).ConfigureAwait(false);
                host.WriteVerbose($"Signed in to engine '{config.Name}' with the remembered sign-in (disconnecting forgets it).");
            }
            catch (FosRestAuthException ex)
            {
                host.WriteVerbose($"The remembered sign-in for engine '{config.Name}' no longer works ({ex.Message}); signing in again.");
                _tokens.Remove(cacheKey);
                tenantId = options.TenantId;
            }
        }

        if (token is null)
        {
            if (!_context.Options.Interactive) throw NotInteractive(config);
            // An app found or made here: make sure Entra knows it before anyone signs in - a browser shows its errors
            // without ever coming back.
            if (registration is not null)
                (registration, options) = await EnsureKnownAsync(config, registration, options, template, scope, http, (u, c, sc) => SignIn(u, c, sc), host, ct).ConfigureAwait(false);
            clientId = options.ClientId!;
            token = await SignIn(TokenUrl(options.TenantId), clientId, scope, DeviceCodeUrl(options.TenantId)).ConfigureAwait(false);
            tenantId = options.TenantId;
        }
        if (string.IsNullOrEmpty(token.RefreshToken))
            throw new FosRestAuthException($"Signing in to engine '{config.Name}' returned no refresh token, so the session couldn't last: the app registration may not allow 'offline_access'.");

        tenantId ??= AppRegistrar.TenantOf(token.AccessToken);
        if (string.IsNullOrEmpty(options.TenantId) && tenantId is not null)
        {
            options = options.MemberwiseCloneOptions();
            options.TenantId = tenantId;
        }
        // From here on it is an ordinary refresh-token session.
        var session = new Session
        {
            Engine = config.Name, AuthScheme = AuthScheme.OAuth2RefreshToken, SkipCertificateCheck = options.SkipCertificateCheck,
            BaseUrl = NormalizeBaseUrl(options.BaseUrl ?? FillBaseUrl(config.BaseUrl, options)),
            TokenUrl = TokenUrl(tenantId), TokenRequestJson = config.TokenRequestJson, ClientId = clientId, ClientSecret = options.ClientSecret, Scope = scope,
            CacheKey = cacheKey, CacheTenant = tenantId,
        };
        Apply(session, token);
        _tokens.Set(cacheKey, new TokenCache.Entry(session.RefreshToken!, tenantId));
        if (config.JsonRpc?.TokenExchangePath is not null) await ExchangeForSessionAsync(http, config, session, ct).ConfigureAwait(false);
        _sessions[config.Name] = session;
        return session.ToInfo();
    }

    /// <summary>
    /// Waits until Entra knows the app (AADSTS700016 for one made moments ago: it is still replicating), or finds or makes
    /// it again when a remembered one is gone.
    /// </summary>
    private async Task<(AppRegistrar.Registration, ConnectOptions)> EnsureKnownAsync(EngineConfig config, AppRegistrar.Registration registration, ConnectOptions options,
        string template, string? scope, HttpClient http, Func<string, string, string, Task<TokenResult>> signIn, IFosRestHost host, CancellationToken ct)
    {
        var deviceCodeUrl = DeriveUrl(template.Replace("{TenantId}", options.TenantId ?? "organizations", StringComparison.OrdinalIgnoreCase), "/devicecode");
        if (deviceCodeUrl is null) return (registration, options);
        var lookedAgain = false;
        for (var attempt = 1; ; attempt++)
        {
            var error = await OAuth2.ProbeClientAsync(http, deviceCodeUrl, options.ClientId!, scope, ct).ConfigureAwait(false);
            if (error is null || !error.Contains("AADSTS700016", StringComparison.Ordinal)) return (registration, options);
            if (registration.Created && attempt < AppReplicationAttempts)
            {
                host.WriteInformation($"Entra doesn't know the new app registration yet; trying again in {AppReplicationDelay.TotalSeconds:0} seconds.");
                await Task.Delay(AppReplicationDelay, _context.Time, ct).ConfigureAwait(false);
                continue;
            }
            if (registration.Created || lookedAgain)
                throw new FosRestAuthException($"Entra doesn't know the app registration '{config.AppRegistration!.DisplayName}' ({options.ClientId}): {error}");
            lookedAgain = true;
            registration = await _registrar.ResolveAsync(config.AppRegistration!, template, options.TenantId, refresh: true, http, signIn, host, ct).ConfigureAwait(false);
            options = WithRegistration(options, registration);
        }
    }

    /// <summary>A person's token: in the browser when <paramref name="browser"/> and one opens, else with a device code.</summary>
    private async Task<TokenResult> PersonTokenAsync(HttpClient http, string tokenUrl, string? deviceCodeUrl, string clientId, string? clientSecret, string? scope,
        bool browser, IFosRestHost host, CancellationToken ct)
    {
        if (browser && DeriveUrl(tokenUrl, "/authorize") is { } authorizeUrl)
        {
            var token = await BrowserSignIn.SignInAsync(http, authorizeUrl, tokenUrl, clientId, clientSecret, scope, host,
                _context.Options.OpenBrowser ?? BrowserSignIn.OpenSystemBrowser, _context.Time, ct).ConfigureAwait(false);
            if (token is not null) return token;
            host.WriteInformation("No browser to sign in with here: signing in with a device code instead.");
        }
        deviceCodeUrl ??= DeriveUrl(tokenUrl, "/devicecode")
            ?? throw new ArgumentException($"Cannot derive a device code URL from token URL '{tokenUrl}'; give one explicitly.");
        return await OAuth2.DeviceCodeAsync(http, deviceCodeUrl, tokenUrl, clientId, clientSecret, scope, host, _context.Time, ct).ConfigureAwait(false);
    }

    /// <summary>Microsoft's layout: the authorize and device code endpoints beside <c>.../token</c>.</summary>
    private static string? DeriveUrl(string tokenUrl, string replacement) =>
        tokenUrl.EndsWith("/token", StringComparison.Ordinal) ? tokenUrl[..^"/token".Length] + replacement : null;

    /// <summary>A refresh token is what keeps the session going, and OpenID providers (Microsoft's) only give one for offline_access.</summary>
    private static string? WithOfflineAccess(string? scope) =>
        string.IsNullOrEmpty(scope) || scope.Split(' ').Contains("offline_access") ? scope : scope + " offline_access";

    private static FosRestException NotInteractive(EngineConfig config) => new(
        $"Engine '{config.Name}' would need someone to sign in, and no one is here to: this context isn't interactive. " +
        "Connect with a refresh token, client credentials or another scheme.");

    /// <summary>The options with the app registration's client ID, and its tenant when none was given.</summary>
    private static ConnectOptions WithRegistration(ConnectOptions options, AppRegistrar.Registration registration)
    {
        var copy = options.MemberwiseCloneOptions();
        copy.ClientId = registration.ClientId;
        if (string.IsNullOrEmpty(copy.TenantId)) copy.TenantId = registration.TenantId;
        return copy;
    }

    /// <summary>Signs in to <paramref name="engine"/> and stores the session, replacing any earlier one.</summary>
    public async Task<SessionInfo> ConnectAsync(string engine, ConnectOptions options, IFosRestHost? host = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        host ??= _context.Host;
        var config = _context.Engines.Get(engine);
        var r = Resolve(config, options);

        var scheme = r.Scheme;
        if (scheme == AuthScheme.OAuth2RefreshToken && string.IsNullOrEmpty(options.RefreshToken) && options.AuthScheme is null)
        {
            host.WriteVerbose($"No refresh token for engine '{config.Name}': signing in interactively (set the auth scheme to OAuth2RefreshToken to require one).");
            scheme = AuthScheme.OAuth2Interactive;
        }
        if (scheme is AuthScheme.OAuth2Interactive or AuthScheme.OAuth2DeviceCode)
            return await ConnectPersonAsync(config, options, scheme == AuthScheme.OAuth2Interactive, host, ct).ConfigureAwait(false);

        var http = _context.GetHttpClient(config.SkipCertificateCheck || options.SkipCertificateCheck);
        var session = new Session { Engine = config.Name, AuthScheme = scheme, BaseUrl = NormalizeBaseUrl(options.BaseUrl ?? FillBaseUrl(config.BaseUrl, options)), SkipCertificateCheck = options.SkipCertificateCheck };

        switch (scheme)
        {
            case AuthScheme.None:
                break;

            case AuthScheme.ApiKey:
                session.AccessToken = Require(options.ApiKey, "An API key is required for auth scheme 'ApiKey'.");
                break;

            case AuthScheme.Basic:
                if (string.IsNullOrEmpty(options.Username) || options.Password is null)
                    throw new ArgumentException("A username and password are required for auth scheme 'Basic'.");
                session.AccessToken = EncodeBasic(options.Username, options.Password);
                break;

            case AuthScheme.OAuth2ClientCredentials:
                if (r.TokenUrl is null || string.IsNullOrEmpty(options.ClientId) || string.IsNullOrEmpty(options.ClientSecret))
                    throw new ArgumentException("A token URL, client ID and client secret are required for auth scheme 'OAuth2ClientCredentials'.");
                FillOAuth2(session, r, options, config);
                Apply(session, await Exchange(http, session, ct).ConfigureAwait(false));
                break;

            case AuthScheme.OAuth2RefreshToken:
                if (r.TokenUrl is null || string.IsNullOrEmpty(options.ClientId) || string.IsNullOrEmpty(options.RefreshToken))
                    throw new ArgumentException(
                        "A token URL, client ID and refresh token are required for auth scheme 'OAuth2RefreshToken' (a client secret only for a " +
                        "confidential app registration). No refresh token yet? Use auth scheme 'OAuth2Interactive' or 'OAuth2DeviceCode' to sign in.");
                FillOAuth2(session, r, options, config);
                session.RefreshToken = options.RefreshToken;
                Apply(session, await Exchange(http, session, ct).ConfigureAwait(false));
                break;

            case AuthScheme.OAuth2Password:
                // An API user signs in to a client the service fixes (FortiCloud's fortiztp): the engine's, when none is named.
                if (string.IsNullOrEmpty(options.ClientId) && config.DefaultClientId is { } fixedClient)
                {
                    options = options.MemberwiseCloneOptions();
                    options.ClientId = fixedClient;
                }
                if (r.TokenUrl is null || string.IsNullOrEmpty(options.ClientId) || string.IsNullOrEmpty(options.Username) || options.Password is null)
                    throw new ArgumentException("A token URL, client ID, username and password are required for auth scheme 'OAuth2Password'.");
                FillOAuth2(session, r, options, config);
                session.Username = options.Username;
                session.Password = options.Password;
                Apply(session, await Exchange(http, session, ct).ConfigureAwait(false));
                // With a refresh token, refresh with it rather than sending the password again.
                if (!string.IsNullOrEmpty(session.RefreshToken))
                {
                    session.AuthScheme = AuthScheme.OAuth2RefreshToken;
                    session.Username = null;
                    session.Password = null;
                }
                break;

            case AuthScheme.JsonRpcLogin:
                var rpc = config.JsonRpc ?? throw new ArgumentException($"Auth scheme 'JsonRpcLogin' needs a JSON-RPC engine; '{config.Name}' isn't one.");
                if (string.IsNullOrEmpty(options.Username) || options.Password is null)
                    throw new ArgumentException("A username and password are required for auth scheme 'JsonRpcLogin'.");
                var login = new System.Text.Json.Nodes.JsonObject { [rpc.LoginUserField] = options.Username, [rpc.LoginPasswordField] = options.Password };
                var answer = await JsonRpc.PostAsync(http, Endpoint(config, session), rpc, "exec", rpc.LoginUrl, login, null, $"Signing in to engine '{config.Name}'", ct).ConfigureAwait(false);
                session.AccessToken = JsonRpc.Session(rpc, answer)
                    ?? throw new FosRestAuthException($"Signing in to engine '{config.Name}' returned no session.");
                session.SessionInBody = true;
                break;

            case AuthScheme.Custom:
                var pluginName = options.AuthPluginName ?? config.AuthPluginName
                    ?? throw new ArgumentException($"An auth plugin name is required for auth scheme 'Custom' (or register engine '{config.Name}' with a default one).");
                var plugin = _context.AuthPlugins.Get(pluginName);
                var result = await plugin.LoginAsync(new AuthPluginContext(config.Name, _context, host, ct), options.PluginParameters).ConfigureAwait(false);
                if (result is null || string.IsNullOrEmpty(result.AccessToken))
                    throw new FosRestAuthException($"Auth plugin '{pluginName}' login returned no access token for engine '{config.Name}'.");
                session.AuthPluginName = pluginName;
                Apply(session, result);
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(options), scheme, "Unknown auth scheme.");
        }

        if (config.JsonRpc?.TokenExchangePath is not null && session.TokenUrl is not null) await ExchangeForSessionAsync(http, config, session, ct).ConfigureAwait(false);

        _sessions[config.Name] = session;
        return session.ToInfo();
    }

    /// <summary>A JSON-RPC engine's endpoint, under the session's base URL or the engine's.</summary>
    private static string Endpoint(EngineConfig config, Session session) =>
        (session.BaseUrl ?? config.BaseUrl).TrimEnd('/') + "/" + config.JsonRpc!.Endpoint.TrimStart('/');

    /// <summary>
    /// An OAuth2 access token traded for a JSON-RPC session at <see cref="JsonRpcConfig.TokenExchangePath"/> (FortiManager
    /// Cloud, after a FortiCloud IAM sign-in): <c>{ "access_token": ... }</c> in, <c>{ "session": ... }</c> out.
    /// </summary>
    private static async Task ExchangeForSessionAsync(HttpClient http, EngineConfig config, Session session, CancellationToken ct)
    {
        var rpc = config.JsonRpc!;
        var url = (session.BaseUrl ?? config.BaseUrl).TrimEnd('/') + "/" + rpc.TokenExchangePath!.TrimStart('/');
        var body = new System.Text.Json.Nodes.JsonObject { ["access_token"] = session.AccessToken };
        using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await http.PostAsync(url, content, ct).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        System.Text.Json.Nodes.JsonNode? answer = null;
        try { answer = System.Text.Json.Nodes.JsonNode.Parse(text); } catch (System.Text.Json.JsonException) { }
        var sessionId = JsonRpc.Session(rpc, answer);
        if (!response.IsSuccessStatusCode || sessionId is null)
        {
            var (_, code, message) = JsonRpc.Read(rpc, answer);
            throw new FosRestAuthException($"Exchanging the access token for a session of engine '{config.Name}' failed: " +
                (message ?? (text.Length > 500 ? text[..500] : text)) + (code is null ? "" : $" (code {code})"));
        }
        session.AccessToken = sessionId;
        session.SessionInBody = true;
    }

    /// <summary>Whether the engine's session goes in a JSON-RPC envelope rather than a header: a JSON-RPC sign-in's.</summary>
    public bool SendsSessionInBody(string engine) => _sessions.TryGetValue(engine, out var s) && s.SessionInBody;

    /// <summary>Stores a credential obtained some other way, e.g. by a hand-written login cmdlet.</summary>
    public SessionInfo SetSession(string engine, string accessToken, DateTimeOffset? expiresOn = null, string? baseUrl = null)
    {
        var config = _context.Engines.Get(engine);
        var session = new Session { Engine = config.Name, AuthScheme = AuthScheme.None, AccessToken = accessToken, ExpiresOn = expiresOn, BaseUrl = NormalizeBaseUrl(baseUrl) };
        _sessions[config.Name] = session;
        return session.ToInfo();
    }

    /// <summary>Drops the session, calling a custom plugin's logout first. A failing logout is a warning, not an error.</summary>
    public async Task DisconnectAsync(string engine, IFosRestHost? host = null, CancellationToken ct = default)
    {
        host ??= _context.Host;
        // Signing out: forget the engine's remembered sign-ins too, connected in this process or not.
        if (_context.Engines.TryGet(engine, out var registered)) _tokens.RemoveEngine(registered.Name);
        if (!_sessions.TryRemove(engine, out var session)) return;
        if (session.AuthScheme == AuthScheme.JsonRpcLogin && _context.Engines.TryGet(session.Engine, out var config) && config.JsonRpc?.LogoutUrl is { } logoutUrl)
        {
            try
            {
                var http = _context.GetHttpClient(session.SkipCertificateCheck || config.SkipCertificateCheck);
                await JsonRpc.PostAsync(http, Endpoint(config, session), config.JsonRpc, "exec", logoutUrl, null, session.AccessToken, $"Logging out of engine '{engine}'", ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                host.WriteWarning($"Logging out of engine '{engine}' failed: {ex.Message}");
            }
            return;
        }
        if (session.AuthScheme != AuthScheme.Custom || session.AuthPluginName is null) return;
        try
        {
            var plugin = _context.AuthPlugins.Get(session.AuthPluginName);
            await plugin.LogoutAsync(new AuthPluginContext(session.Engine, _context, host, ct), session.PluginState).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            host.WriteWarning($"Auth plugin '{session.AuthPluginName}' logout failed for engine '{engine}': {ex.Message}");
        }
    }

    public bool IsConnected(string engine) => _sessions.ContainsKey(engine);

    /// <summary>The context's <see cref="FosRestContextOptions.Connector"/>'s options, connected once however many requests wait.</summary>
    private async Task ConnectOnDemandAsync(string engine, IFosRestHost? host, CancellationToken ct)
    {
        var gate = _connecting.GetOrAdd(engine, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_sessions.ContainsKey(engine)) return;
            var options = await _context.Options.Connector!(engine, ct).ConfigureAwait(false);
            if (options is not null) await ConnectAsync(engine, options, host, ct).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>The base URL the engine's session was connected with, or null to use the engine's own.</summary>
    public string? GetBaseUrl(string engine) => _sessions.TryGetValue(engine, out var s) ? s.BaseUrl : null;

    /// <summary>Whether the engine's session was connected with <see cref="ConnectOptions.SkipCertificateCheck"/>.</summary>
    public bool SkipsCertificateCheck(string engine) => _sessions.TryGetValue(engine, out var s) && s.SkipCertificateCheck;

    /// <summary>
    /// The engine's base URL with its <c>{TenantId}</c> and <c>{Environment}</c> filled from the connect options, when it
    /// has them and they fill all its placeholders; else null (the engine's own).
    /// </summary>
    private static string? FillBaseUrl(string baseUrl, ConnectOptions options)
    {
        if (!baseUrl.Contains('{')) return null;
        var filled = baseUrl;
        if (!string.IsNullOrEmpty(options.TenantId)) filled = filled.Replace("{TenantId}", Uri.EscapeDataString(options.TenantId), StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(options.Environment)) filled = filled.Replace("{Environment}", Uri.EscapeDataString(options.Environment), StringComparison.OrdinalIgnoreCase);
        if (filled.Contains('{'))
        {
            var missing = System.Text.RegularExpressions.Regex.Matches(filled, @"\{(\w+)\}").Select(m => "-" + m.Groups[1].Value);
            if (filled != baseUrl) throw new ArgumentException($"The base URL '{baseUrl}' also needs {string.Join(", ", missing)}.");
            return null;
        }
        return filled;
    }

    private static string? NormalizeBaseUrl(string? baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl)) return null;
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            throw new ArgumentException($"Base URL '{baseUrl}' is not an absolute http(s) URL.");
        return baseUrl.TrimEnd('/');
    }

    public SessionInfo? Get(string engine) => _sessions.TryGetValue(engine, out var s) ? s.ToInfo() : null;

    public IReadOnlyList<SessionInfo> GetAll() => _sessions.Values.Select(s => s.ToInfo()).OrderBy(s => s.Engine, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// The current credential for <paramref name="engine"/>, refreshed first if it is about to expire. Null for an
    /// engine with auth scheme None and no session. Throws when another engine has no session.
    /// </summary>
    public async Task<string?> GetAccessTokenAsync(string engine, IFosRestHost? host = null, CancellationToken ct = default)
    {
        if (!_sessions.ContainsKey(engine) && _context.Options.Connector is not null) await ConnectOnDemandAsync(engine, host, ct).ConfigureAwait(false);
        if (!_sessions.TryGetValue(engine, out var session))
        {
            if (_context.Engines.TryGet(engine, out var config) && config.AuthScheme == AuthScheme.None) return null;
            throw new FosRestException($"No active session for engine '{engine}'. Connect first, or pass an access token explicitly.");
        }

        if (!NeedsRefresh(session)) return session.AccessToken;

        await session.Lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (NeedsRefresh(session)) await RefreshAsync(session, host ?? _context.Host, ct).ConfigureAwait(false);
            return session.AccessToken;
        }
        finally
        {
            session.Lock.Release();
        }
    }

    /// <summary>
    /// Obtains a credential without storing a session - API key, Basic value or OAuth2 access token. With
    /// <paramref name="engine"/>, the scheme, token URL and scope default to that engine's.
    /// </summary>
    public async Task<string> AcquireTokenAsync(ConnectOptions options, string? engine = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var config = engine is null ? null : _context.Engines.Get(engine);
        var r = Resolve(config, options);
        switch (r.Scheme)
        {
            case AuthScheme.ApiKey:
                return Require(options.ApiKey, "An API key is required for auth scheme 'ApiKey'.");
            case AuthScheme.Basic:
                if (string.IsNullOrEmpty(options.Username) || options.Password is null)
                    throw new ArgumentException("A username and password are required for auth scheme 'Basic'.");
                return EncodeBasic(options.Username, options.Password);
            case AuthScheme.OAuth2ClientCredentials or AuthScheme.OAuth2RefreshToken or AuthScheme.OAuth2Password:
                if (r.TokenUrl is null || string.IsNullOrEmpty(options.ClientId))
                    throw new ArgumentException($"A token URL and client ID are required for auth scheme '{r.Scheme}'.");
                if (r.Scheme == AuthScheme.OAuth2ClientCredentials && string.IsNullOrEmpty(options.ClientSecret))
                    throw new ArgumentException("A client secret is required for auth scheme 'OAuth2ClientCredentials'.");
                if (r.Scheme == AuthScheme.OAuth2RefreshToken && string.IsNullOrEmpty(options.RefreshToken))
                    throw new ArgumentException("A refresh token is required for auth scheme 'OAuth2RefreshToken'.");
                var form = OAuth2.GrantForm(r.Scheme, options.ClientId, options.ClientSecret, r.Scope, options.RefreshToken, options.Username, options.Password);
                var http = _context.GetHttpClient(config?.SkipCertificateCheck ?? false);
                return (await OAuth2.ExchangeAsync(http, r.TokenUrl, form, _context.Time, ct, config?.TokenRequestJson ?? false).ConfigureAwait(false)).AccessToken;
            default:
                throw new ArgumentException($"Auth scheme '{r.Scheme}' cannot be acquired as a one-off token; use ApiKey, Basic, OAuth2ClientCredentials, OAuth2RefreshToken or OAuth2Password.");
        }
    }

    private bool NeedsRefresh(Session session) =>
        session.ExpiresOn is { } expires
        && session.AuthScheme is AuthScheme.OAuth2ClientCredentials or AuthScheme.OAuth2RefreshToken or AuthScheme.OAuth2Password or AuthScheme.Custom
        && expires <= _context.Time.GetUtcNow() + RefreshMargin;

    private async Task RefreshAsync(Session session, IFosRestHost host, CancellationToken ct)
    {
        if (session.AuthScheme == AuthScheme.Custom)
        {
            var plugin = _context.AuthPlugins.Get(session.AuthPluginName!);
            if (!plugin.CanRefresh)
                throw new FosRestAuthException(
                    $"The access token for engine '{session.Engine}' expired and auth plugin '{plugin.Name}' cannot refresh it. Connect again to re-authenticate.");
            var result = await plugin.RefreshAsync(new AuthPluginContext(session.Engine, _context, host, ct), session.PluginState).ConfigureAwait(false);
            if (result is null || string.IsNullOrEmpty(result.AccessToken))
                throw new FosRestAuthException($"Auth plugin '{plugin.Name}' refresh returned no access token for engine '{session.Engine}'.");
            Apply(session, result);
            return;
        }

        host.WriteVerbose($"[{session.Engine}] Access token expires {session.ExpiresOn:u}; refreshing.");
        var http = _context.GetHttpClient(session.SkipCertificateCheck || (_context.Engines.TryGet(session.Engine, out var c) && c.SkipCertificateCheck));
        try
        {
            Apply(session, await Exchange(http, session, ct).ConfigureAwait(false));
            if (session.CacheKey is not null) _tokens.Set(session.CacheKey, new TokenCache.Entry(session.RefreshToken!, session.CacheTenant));
            if (session.SessionInBody && _context.Engines.TryGet(session.Engine, out var config) && config.JsonRpc?.TokenExchangePath is not null)
                await ExchangeForSessionAsync(http, config, session, ct).ConfigureAwait(false);
        }
        catch (FosRestAuthException ex)
        {
            throw new FosRestAuthException(
                $"Failed to silently refresh the access token for engine '{session.Engine}': {ex.Message} Connect again to re-authenticate.", ex.ErrorCode, ex);
        }
    }

    private Task<TokenResult> Exchange(HttpClient http, Session s, CancellationToken ct) =>
        OAuth2.ExchangeAsync(http, s.TokenUrl!, OAuth2.GrantForm(s.AuthScheme, s.ClientId!, s.ClientSecret, s.Scope, s.RefreshToken, s.Username, s.Password),
            _context.Time, ct, s.TokenRequestJson);

    private static void FillOAuth2(Session session, Resolved r, ConnectOptions options, EngineConfig config)
    {
        session.TokenUrl = r.TokenUrl;
        session.TokenRequestJson = config.TokenRequestJson;
        session.ClientId = options.ClientId;
        session.ClientSecret = options.ClientSecret;
        session.Scope = r.Scope;
    }

    private static void Apply(Session session, TokenResult token)
    {
        session.AccessToken = token.AccessToken;
        session.ExpiresOn = token.ExpiresOn;
        // Token endpoints may rotate the refresh token; keep the old one when they don't.
        if (!string.IsNullOrEmpty(token.RefreshToken)) session.RefreshToken = token.RefreshToken;
    }

    private static void Apply(Session session, AuthResult result)
    {
        session.AccessToken = result.AccessToken;
        session.ExpiresOn = result.ExpiresOn;
        session.PluginState = result.State;
    }

    private static string EncodeBasic(string username, string password) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"));

    private static string Require(string? value, string message) =>
        string.IsNullOrEmpty(value) ? throw new ArgumentException(message) : value;

    private sealed record Resolved(AuthScheme Scheme, string? TokenUrl, string? DeviceCodeUrl, string? Scope);

    private static Resolved Resolve(EngineConfig? config, ConnectOptions options)
    {
        var scheme = options.AuthScheme ?? config?.AuthScheme
            ?? throw new ArgumentException("Could not determine the auth scheme. Give one, or name an engine registered with one.");
        return new Resolved(
            scheme,
            WithTenant(options.TokenUrl ?? config?.TokenUrl, options.TenantId),
            WithTenant(options.DeviceCodeUrl, options.TenantId),
            options.Scope ?? config?.DefaultScope);
    }

    private static string? WithTenant(string? url, string? tenantId) =>
        url is null || string.IsNullOrEmpty(tenantId) ? url : url.Replace("{TenantId}", tenantId, StringComparison.OrdinalIgnoreCase);

    private sealed class Session
    {
        public required string Engine { get; init; }
        public AuthScheme AuthScheme { get; set; }
        public string? AccessToken { get; set; }
        public DateTimeOffset? ExpiresOn { get; set; }
        public string? RefreshToken { get; set; }
        public string? TokenUrl { get; set; }
        public string? ClientId { get; set; }
        public string? ClientSecret { get; set; }
        public string? Scope { get; set; }
        public bool TokenRequestJson { get; set; }
        /// <summary>A JSON-RPC session: it goes in the envelope, not a header.</summary>
        public bool SessionInBody { get; set; }
        /// <summary>The password grant's, kept to sign in again when no refresh token came back.</summary>
        public string? Username { get; set; }
        public string? Password { get; set; }
        public string? AuthPluginName { get; set; }
        public string? BaseUrl { get; init; }
        public bool SkipCertificateCheck { get; init; }
        public object? PluginState { get; set; }
        /// <summary>A person's sign-in: where it is remembered (<see cref="TokenCache"/>), and its tenant.</summary>
        public string? CacheKey { get; init; }
        public string? CacheTenant { get; init; }
        public SemaphoreSlim Lock { get; } = new(1, 1);

        public SessionInfo ToInfo() => new(Engine, AuthScheme, ExpiresOn, !string.IsNullOrEmpty(RefreshToken), AuthPluginName, BaseUrl, SkipCertificateCheck);
    }
}
