using System.Net;
using FosRest.Engine;
using FosRest.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>FosRest after <c>services.AddFosRest()</c>: add clients to it.</summary>
public sealed class FosRestBuilder(IServiceCollection services)
{
    public IServiceCollection Services { get; } = services;
}

/// <summary>
/// <code>
/// // One TOPdesk: inject TOPdeskClient.
/// services.AddFosRest().AddClient&lt;TOPdeskClient&gt;(configuration.GetSection("TOPdesk"));
/// // A TOPdesk per customer: inject IFosRestClientFactory&lt;TOPdeskClient&gt;, then factory.For("acme").
/// services.AddFosRest().AddClient&lt;TOPdeskClient&gt;().AddConnections(configuration.GetSection("TOPdesk:Customers"));
/// </code>
/// </summary>
public static class FosRestServiceCollectionExtensions
{
    /// <summary>FosRest's HTTP clients and options. Safe to call more than once.</summary>
    public static FosRestBuilder AddFosRest(this IServiceCollection services, Action<FosRestServiceOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = services.AddOptions<FosRestServiceOptions>();
        if (configure is not null) options.Configure(configure);
        if (services.Any(d => d.ServiceType == typeof(FosRestMarker))) return new FosRestBuilder(services);
        services.AddSingleton<FosRestMarker>();

        var userAgent = $"FosRest/{typeof(FosRestContext).Assembly.GetName().Version?.ToString(3)}";
        void Configure(IServiceProvider sp, HttpClient client)
        {
            client.Timeout = sp.GetRequiredService<IOptions<FosRestServiceOptions>>().Value.Timeout;
            client.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        }
        services.AddHttpClient(FosRestHttp.ClientName, Configure)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All });
        services.AddHttpClient(FosRestHttp.InsecureClientName, Configure)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.All,
                SslOptions = new System.Net.Security.SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, _, _, _) => true },
            });
        return new FosRestBuilder(services);
    }

    /// <summary>A generated client, with connections still to add: <see cref="FosRestClientBuilder{TClient}.AddConnections"/>.</summary>
    public static FosRestClientBuilder<TClient> AddClient<TClient>(this FosRestBuilder builder) where TClient : class, IFosRestClient<TClient>
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        var registration = services.FirstOrDefault(d => d.ServiceType == typeof(FosRestClientRegistration<TClient>))?.ImplementationInstance as FosRestClientRegistration<TClient>;
        if (registration is null)
        {
            registration = new FosRestClientRegistration<TClient>();
            services.AddSingleton(registration);
            services.TryAddSingleton<IFosRestClientFactory<TClient>, FosRestClientFactory<TClient>>();
        }
        return new FosRestClientBuilder<TClient>(services, registration);
    }

    /// <summary>A generated client with one connection, <see cref="FosRestConnections.Default"/>, from <paramref name="section"/>: inject the client itself.</summary>
    public static FosRestClientBuilder<TClient> AddClient<TClient>(this FosRestBuilder builder, IConfiguration section) where TClient : class, IFosRestClient<TClient> =>
        builder.AddClient<TClient>().AddConnection(FosRestConnections.Default, section);

    private sealed class FosRestMarker;
}
