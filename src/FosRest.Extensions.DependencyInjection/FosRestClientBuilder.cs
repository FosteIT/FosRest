using FosRest.Engine;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FosRest.Extensions.DependencyInjection;

/// <summary>A client's connections, from <see cref="FosRestServiceCollectionExtensions.AddClient{TClient}(FosRestBuilder)"/>.</summary>
public sealed class FosRestClientBuilder<TClient> where TClient : class, IFosRestClient<TClient>
{
    internal FosRestClientBuilder(IServiceCollection services, FosRestClientRegistration<TClient> registration)
    {
        Services = services;
        Registration = registration;
    }

    public IServiceCollection Services { get; }
    internal FosRestClientRegistration<TClient> Registration { get; }

    /// <summary>
    /// One connection from a configuration section. Named <see cref="FosRestConnections.Default"/>, it is also what an
    /// injected <typeparamref name="TClient"/> calls.
    /// </summary>
    public FosRestClientBuilder<TClient> AddConnection(string name, IConfiguration section)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(section);
        return AddSource(_ => new ConfigurationConnectionSource(section, name), name);
    }

    /// <summary>One connection given in code.</summary>
    public FosRestClientBuilder<TClient> AddConnection(string name, ConnectOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(options);
        return AddSource(_ => new FixedConnectionSource(name, options), name);
    }

    /// <summary>Every child of a configuration section as a connection named after it: <c>TOPdesk:Customers:acme</c> is <c>acme</c>.</summary>
    public FosRestClientBuilder<TClient> AddConnections(IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(section);
        return AddSource(_ => new ConfigurationConnectionSource(section));
    }

    /// <summary>Connections from a source of your own (a customer database), made by dependency injection. Asked in the order added.</summary>
    public FosRestClientBuilder<TClient> AddSource<TSource>() where TSource : class, IFosRestConnectionSource
    {
        Services.AddSingleton<TSource>();
        return AddSource(sp => sp.GetRequiredService<TSource>());
    }

    /// <summary>Connections from a source made by <paramref name="create"/>. Asked in the order added.</summary>
    public FosRestClientBuilder<TClient> AddSource(Func<IServiceProvider, IFosRestConnectionSource> create) => AddSource(create, null);

    private FosRestClientBuilder<TClient> AddSource(Func<IServiceProvider, IFosRestConnectionSource> create, string? name)
    {
        Registration.Sources.Add(create);
        if (string.Equals(name, FosRestConnections.Default, StringComparison.OrdinalIgnoreCase))
            Services.TryAddTransient(sp => sp.GetRequiredService<IFosRestClientFactory<TClient>>().Default);
        return this;
    }
}

/// <summary>What <see cref="FosRestClientBuilder{TClient}"/> collected, for the factory.</summary>
internal sealed class FosRestClientRegistration<TClient>
{
    public List<Func<IServiceProvider, IFosRestConnectionSource>> Sources { get; } = [];
}

/// <summary>Connection names.</summary>
public static class FosRestConnections
{
    /// <summary>The connection an injected client calls: <c>Default</c>.</summary>
    public const string Default = "Default";
}
