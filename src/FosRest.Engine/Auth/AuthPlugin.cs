using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace FosRest.Engine;

/// <summary>What a login or refresh hands back.</summary>
/// <param name="AccessToken">The credential sent with each request.</param>
/// <param name="ExpiresOn">When it expires; null means never.</param>
/// <param name="State">Opaque state passed back to <see cref="AuthPlugin.RefreshAsync"/> and <see cref="AuthPlugin.LogoutAsync"/>.</param>
public sealed record AuthResult(string AccessToken, DateTimeOffset? ExpiresOn = null, object? State = null);

/// <summary>What a plugin is given on each call.</summary>
public sealed record AuthPluginContext(string Engine, FosRestContext FosRest, IFosRestHost Host, CancellationToken CancellationToken)
{
    /// <summary>An HttpClient honouring the engine's certificate setting, for the plugin's own login calls.</summary>
    public HttpClient Http => FosRest.GetHttpClient(FosRest.Engines.TryGet(Engine, out var e) && e.SkipCertificateCheck);
}

/// <summary>
/// A login flow that fits none of the built-in schemes: a token in a request body, a multi-step exchange,
/// cookies, a vendor's own SSO. Used by <see cref="AuthScheme.Custom"/> sessions.
/// </summary>
public abstract class AuthPlugin
{
    /// <param name="name">Namespaced as <c>Engine.Plugin</c> (e.g. <c>FortiManager.OnPrem</c>) - plugins share one registry across modules.</param>
    protected AuthPlugin(string name)
    {
        AuthPluginRegistry.ValidateName(name);
        Name = name;
    }

    public string Name { get; }

    /// <param name="parameters">Whatever the connect call passed as plugin parameters, untouched.</param>
    public abstract Task<AuthResult> LoginAsync(AuthPluginContext context, object? parameters);

    /// <summary>Whether <see cref="RefreshAsync"/> is implemented. Without it an expired token asks the user to reconnect.</summary>
    public virtual bool CanRefresh => false;

    /// <summary>Called when the token is within 60 seconds of expiry.</summary>
    public virtual Task<AuthResult> RefreshAsync(AuthPluginContext context, object? state) =>
        throw new NotSupportedException($"Auth plugin '{Name}' does not support refresh.");

    /// <summary>A server-side logout, called before the session is dropped. Failures are reported as warnings.</summary>
    public virtual Task LogoutAsync(AuthPluginContext context, object? state) => Task.CompletedTask;
}

/// <summary>An <see cref="AuthPlugin"/> made of delegates.</summary>
public sealed class DelegateAuthPlugin : AuthPlugin
{
    private readonly Func<AuthPluginContext, object?, Task<AuthResult>> _login;
    private readonly Func<AuthPluginContext, object?, Task<AuthResult>>? _refresh;
    private readonly Func<AuthPluginContext, object?, Task>? _logout;

    public DelegateAuthPlugin(
        string name,
        Func<AuthPluginContext, object?, Task<AuthResult>> login,
        Func<AuthPluginContext, object?, Task<AuthResult>>? refresh = null,
        Func<AuthPluginContext, object?, Task>? logout = null) : base(name)
    {
        _login = login ?? throw new ArgumentNullException(nameof(login));
        _refresh = refresh;
        _logout = logout;
    }

    public override Task<AuthResult> LoginAsync(AuthPluginContext context, object? parameters) => _login(context, parameters);
    public override bool CanRefresh => _refresh is not null;
    public override Task<AuthResult> RefreshAsync(AuthPluginContext context, object? state) =>
        _refresh is null ? base.RefreshAsync(context, state) : _refresh(context, state);
    public override Task LogoutAsync(AuthPluginContext context, object? state) =>
        _logout is null ? Task.CompletedTask : _logout(context, state);
}

/// <summary>The registered auth plugins, by name (case-insensitive). Thread-safe.</summary>
public sealed partial class AuthPluginRegistry
{
    private readonly ConcurrentDictionary<string, AuthPlugin> _plugins = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Adds a plugin, or replaces the one with the same name.</summary>
    public void Register(AuthPlugin plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        _plugins[plugin.Name] = plugin;
    }

    public bool Contains(string name) => _plugins.ContainsKey(name);

    public AuthPlugin Get(string name) =>
        _plugins.TryGetValue(name, out var plugin)
            ? plugin
            : throw new FosRestException(
                $"Auth plugin '{name}' is not registered. Known plugins: {string.Join(", ", Names)}");

    public bool Unregister(string name) => _plugins.TryRemove(name, out _);

    public IReadOnlyList<string> Names => _plugins.Keys.Order(StringComparer.OrdinalIgnoreCase).ToList();

    internal static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || !NameRegex().IsMatch(name))
            throw new ArgumentException(
                $"Auth plugin name '{name}' must be namespaced as '<Engine>.<PluginName>' (e.g. 'FortiManager.OnPrem') so plugins from different modules don't collide.",
                nameof(name));
    }

    [GeneratedRegex(@"^\S+\.\S+$")]
    private static partial Regex NameRegex();
}
