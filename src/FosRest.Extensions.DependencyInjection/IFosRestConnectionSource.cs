using FosRest.Engine;
using Microsoft.Extensions.Configuration;

namespace FosRest.Extensions.DependencyInjection;

/// <summary>
/// Where a named connection's host and credentials come from: <c>acme</c> → <c>https://acme.topdesk.net</c>, its API
/// account and app password. Configuration is built in (<see cref="FosRestClientBuilder{TClient}.AddConnections"/>);
/// implement this for a customer database or a vault.
/// </summary>
public interface IFosRestConnectionSource
{
    /// <summary>
    /// The connection's settings for <paramref name="engine"/> (<c>TOPdesk</c>), or null when this source doesn't know
    /// the connection. Asked the first time a connection's client sends a request, and again after
    /// <see cref="IFosRestClientFactory{TClient}.Reset"/>.
    /// </summary>
    ValueTask<ConnectOptions?> GetConnectionAsync(string connection, string engine, CancellationToken cancellationToken);
}

/// <summary>
/// Connections from configuration, read when needed so a reload (a rotated app password) takes effect: one section
/// for one named connection, or a section whose every child is one. A section holds <see cref="ConnectOptions"/>
/// (<c>BaseUrl</c>, <c>Username</c>, <c>Password</c>, ...); a client calling several engines gives each a child section
/// named after it.
/// </summary>
public sealed class ConfigurationConnectionSource : IFosRestConnectionSource
{
    private readonly string? _name;

    /// <param name="name">The connection <paramref name="section"/> holds; null when every child of it is a connection.</param>
    public ConfigurationConnectionSource(IConfiguration section, string? name = null)
    {
        Section = section;
        _name = name;
    }

    public IConfiguration Section { get; }

    public ValueTask<ConnectOptions?> GetConnectionAsync(string connection, string engine, CancellationToken cancellationToken)
    {
        IConfiguration? section = _name is null
            ? Section.GetSection(connection) is { } child && child.Exists() ? child : null
            : string.Equals(_name, connection, StringComparison.OrdinalIgnoreCase) ? Section : null;
        if (section is null) return ValueTask.FromResult<ConnectOptions?>(null);
        if (section.GetSection(engine) is { } perEngine && perEngine.Exists()) section = perEngine;

        var options = new ConnectOptions();
        section.Bind(options);
        return ValueTask.FromResult<ConnectOptions?>(options);
    }
}

/// <summary>Connections given in code: tests, or settings an app builds itself.</summary>
public sealed class FixedConnectionSource(string name, ConnectOptions options) : IFosRestConnectionSource
{
    public ValueTask<ConnectOptions?> GetConnectionAsync(string connection, string engine, CancellationToken cancellationToken) =>
        ValueTask.FromResult(string.Equals(name, connection, StringComparison.OrdinalIgnoreCase) ? options : null);
}
