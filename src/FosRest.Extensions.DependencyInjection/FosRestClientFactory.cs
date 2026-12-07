using System.Collections.Concurrent;
using FosRest.Engine;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace FosRest.Extensions.DependencyInjection;

/// <summary>
/// A client per named connection: <c>factory.For("acme")</c> calls acme's TOPdesk with acme's API account. Each
/// connection has a <see cref="FosRestContext"/> of its own, so sessions never cross between them; all of them share
/// the HTTP connections of <c>IHttpClientFactory</c>. A name no source knows fails the first request - there is no
/// fallback to another connection.
/// </summary>
public interface IFosRestClientFactory<TClient> where TClient : class, IFosRestClient<TClient>
{
    /// <summary>The client for connection <paramref name="connection"/>; the same instance until <see cref="Reset"/>.</summary>
    TClient For(string connection);

    /// <summary>The <see cref="FosRestConnections.Default"/> connection's client.</summary>
    TClient Default => For(FosRestConnections.Default);

    /// <summary>
    /// Forgets a connection's session (null: every connection's), so the next request reads its settings again - after
    /// a customer's app password changed in your own source. Configuration reloads do this by themselves.
    /// </summary>
    void Reset(string? connection = null);
}

internal sealed class FosRestClientFactory<TClient> : IFosRestClientFactory<TClient>, IDisposable where TClient : class, IFosRestClient<TClient>
{
    private readonly ConcurrentDictionary<string, Lazy<TClient>> _clients = new(StringComparer.OrdinalIgnoreCase);
    private readonly IReadOnlyList<IFosRestConnectionSource> _sources;
    private readonly IHttpClientFactory _http;
    private readonly ILogger _logger;
    private readonly FosRestServiceOptions _options;
    private readonly List<IDisposable> _watches = [];

    public FosRestClientFactory(IServiceProvider services, FosRestClientRegistration<TClient> registration, IHttpClientFactory http,
        ILoggerFactory loggers, IOptions<FosRestServiceOptions> options)
    {
        _sources = registration.Sources.Select(create => create(services)).ToList();
        _http = http;
        _logger = loggers.CreateLogger("FosRest." + typeof(TClient).Name);
        _options = options.Value;
        foreach (var section in _sources.OfType<ConfigurationConnectionSource>().Select(s => s.Section).Distinct())
            _watches.Add(ChangeToken.OnChange(section.GetReloadToken, () => Reset()));
    }

    public TClient For(string connection)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connection);
        return _clients.GetOrAdd(connection, name => new Lazy<TClient>(() => Create(name))).Value;
    }

    public void Reset(string? connection = null)
    {
        if (connection is null) _clients.Clear();
        else _clients.TryRemove(connection, out _);
    }

    private TClient Create(string connection)
    {
        var context = new FosRestContext(new FosRestContextOptions
        {
            HttpClientFactory = skipCertificateCheck => _http.CreateClient(skipCertificateCheck ? FosRestHttp.InsecureClientName : FosRestHttp.ClientName),
            Host = new LoggerFosRestHost(_logger, connection),
            MaxRetries = _options.MaxRetries,
            DefaultThrottleDelay = _options.DefaultThrottleDelay,
            GatewayTimeoutDelay = _options.GatewayTimeoutDelay,
            Interactive = false,
            // A server remembers nobody's sign-in on its disk.
            TokenCache = null,
            AppRegistrationCache = null,
            Connector = (engine, ct) => ConnectionAsync(connection, engine, ct),
        });
        return TClient.Create(context);
    }

    private async ValueTask<ConnectOptions?> ConnectionAsync(string connection, string engine, CancellationToken ct)
    {
        foreach (var source in _sources)
        {
            if (await source.GetConnectionAsync(connection, engine, ct).ConfigureAwait(false) is { } options)
            {
                _logger.LogDebug("[{Connection}] Connecting {Engine} to {BaseUrl}", connection, engine, options.BaseUrl ?? "its own host");
                return options;
            }
        }
        throw new FosRestException($"No connection '{connection}' for {typeof(TClient).Name} (engine '{engine}'): configure it, or check the name.");
    }

    public void Dispose()
    {
        foreach (var watch in _watches) watch.Dispose();
    }
}

/// <summary>Engine messages to an <see cref="ILogger"/>, tagged with the connection: verbose as Debug, prompts as Information.</summary>
internal sealed class LoggerFosRestHost(ILogger logger, string connection) : IFosRestHost
{
    public void WriteVerbose(string message) => logger.LogDebug("[{Connection}] {Message}", connection, message);
    public void WriteWarning(string message) => logger.LogWarning("[{Connection}] {Message}", connection, message);
    public void WriteInformation(string message) => logger.LogInformation("[{Connection}] {Message}", connection, message);
}

/// <summary>The named HttpClients FosRest asks <c>IHttpClientFactory</c> for - configure them further with <c>services.AddHttpClient(name)</c>.</summary>
public static class FosRestHttp
{
    public const string ClientName = "FosRest";
    /// <summary>For engines that skip the server certificate check (an appliance's self-signed certificate).</summary>
    public const string InsecureClientName = "FosRest.SkipCertificateCheck";
}
