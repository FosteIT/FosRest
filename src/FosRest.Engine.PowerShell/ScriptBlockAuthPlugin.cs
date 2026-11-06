using System.Collections;
using System.Management.Automation;

namespace FosRest.Engine.PowerShell;

/// <summary>
/// An auth plugin written as PowerShell script blocks - the contract of <c>Register-FosRestAuthPlugin</c>.
/// <c>-Login</c> gets the connect call's <c>-PluginParams</c>; <c>-Refresh</c> and <c>-Logout</c> get the State the
/// last login or refresh returned. Login and refresh return <c>@{ AccessToken; ExpiresOn; State }</c>.
/// </summary>
/// <remarks>
/// Script blocks run on the pipeline thread of the cmdlet that needed them, in the runspace that registered them.
/// A refresh needed by a cmdlet in another runspace (e.g. <c>ForEach-Object -Parallel</c>) runs there instead.
/// </remarks>
public sealed class ScriptBlockAuthPlugin : AuthPlugin
{
    private readonly ScriptBlock _login;
    private readonly ScriptBlock? _refresh;
    private readonly ScriptBlock? _logout;

    public ScriptBlockAuthPlugin(string name, ScriptBlock login, ScriptBlock? refresh, ScriptBlock? logout) : base(name)
    {
        _login = login ?? throw new ArgumentNullException(nameof(login));
        _refresh = refresh;
        _logout = logout;
    }

    public override bool CanRefresh => _refresh is not null;

    public override async Task<AuthResult> LoginAsync(AuthPluginContext context, object? parameters) =>
        ToResult(await InvokeAsync(context, _login, parameters).ConfigureAwait(false), "Login");

    public override async Task<AuthResult> RefreshAsync(AuthPluginContext context, object? state) =>
        _refresh is null
            ? await base.RefreshAsync(context, state).ConfigureAwait(false)
            : ToResult(await InvokeAsync(context, _refresh, state).ConfigureAwait(false), "Refresh");

    public override async Task LogoutAsync(AuthPluginContext context, object? state)
    {
        if (_logout is not null) await InvokeAsync(context, _logout, state).ConfigureAwait(false);
    }

    private static Task<object?> InvokeAsync(AuthPluginContext context, ScriptBlock block, object? argument)
    {
        object? Run() => block.Invoke(argument).LastOrDefault();
        return context.Host is IPipelineInvoker pipeline ? pipeline.InvokeAsync(Run) : Task.FromResult(Run());
    }

    private AuthResult ToResult(object? output, string step)
    {
        object? Get(string name) => output switch
        {
            null => null,
            PSObject { BaseObject: IDictionary dict } => Lookup(dict, name),
            IDictionary dict => Lookup(dict, name),
            PSObject pso => pso.Properties[name]?.Value,
            _ => PSObject.AsPSObject(output).Properties[name]?.Value,
        };

        var token = Unwrap(Get("AccessToken"))?.ToString();
        if (string.IsNullOrEmpty(token))
            throw new FosRestAuthException($"Auth plugin '{Name}' -{step} did not return an AccessToken.");
        return new AuthResult(token, ToExpiry(Unwrap(Get("ExpiresOn"))), Unwrap(Get("State")));
    }

    private static object? Lookup(IDictionary dict, string name)
    {
        foreach (DictionaryEntry entry in dict)
        {
            if (string.Equals(entry.Key?.ToString(), name, StringComparison.OrdinalIgnoreCase)) return entry.Value;
        }
        return null;
    }

    private static object? Unwrap(object? value) => value is PSObject pso && pso.BaseObject is not PSCustomObject ? pso.BaseObject : value;

    /// <summary>A plugin's ExpiresOn: a DateTime is taken as UTC unless it says otherwise.</summary>
    private static DateTimeOffset? ToExpiry(object? value) => value switch
    {
        null => null,
        DateTimeOffset dto => dto,
        DateTime { Kind: DateTimeKind.Unspecified } dt => new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc)),
        DateTime dt => new DateTimeOffset(dt),
        string s when DateTimeOffset.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed) => parsed,
        _ => throw new FosRestAuthException($"ExpiresOn '{value}' is not a date."),
    };
}
