using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FosRest.Engine;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FosRest.Extensions.DependencyInjection.Tests;

/// <summary>A generated client as far as dependency injection sees one: an engine with no host of its own, Basic auth.</summary>
public sealed class WidgetClient : IFosRestClient<WidgetClient>
{
    private WidgetClient(FosRestContext context)
    {
        Context = context;
        foreach (var engine in EngineDefinitions) context.Engines.TryRegister(engine);
    }

    public static WidgetClient Create(FosRestContext context, IFosRestHost? host = null) => new(context);
    public static IReadOnlyList<EngineConfig> EngineDefinitions { get; } =
        [new EngineConfig { Name = "Widgets", BaseUrl = "https://{widgets_host}", AuthScheme = AuthScheme.Basic, AuthHeaderValueTemplate = "Basic {0}" }];
    public FosRestContext Context { get; }

    public Task<JsonNode?> GetAsync(string resource) => Context.Client.SendAsync(new FosRestRequest { Engine = "Widgets", Resource = resource });
}

public class ClientFactoryTests
{
    private sealed class FakeHttp : HttpMessageHandler
    {
        public List<(string Url, string? Authorization)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Requests) Requests.Add((request.RequestUri!.ToString(), request.Headers.Authorization?.ToString()));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{"host":"{{request.RequestUri.Host}}"}""", Encoding.UTF8, "application/json"),
            });
        }
    }

    private static string Basic(string user, string password) => "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}"));

    private static (ServiceProvider Services, FakeHttp Http, IConfigurationRoot Configuration) Build(Dictionary<string, string?> settings, Action<FosRestBuilder, IConfiguration> add)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var http = new FakeHttp();
        var services = new ServiceCollection().AddLogging();
        add(services.AddFosRest(), configuration);
        services.AddHttpClient(FosRestHttp.ClientName).ConfigurePrimaryHttpMessageHandler(() => http);
        return (services.BuildServiceProvider(), http, configuration);
    }

    private static readonly Dictionary<string, string?> Customers = new()
    {
        ["Widgets:Customers:acme:BaseUrl"] = "https://acme.widgets.test",
        ["Widgets:Customers:acme:Username"] = "acme-api",
        ["Widgets:Customers:acme:Password"] = "acme-secret",
        ["Widgets:Customers:contoso:BaseUrl"] = "https://contoso.widgets.test/",
        ["Widgets:Customers:contoso:Username"] = "contoso-api",
        ["Widgets:Customers:contoso:Password"] = "contoso-secret",
    };

    [Fact]
    public async Task One_connection_from_a_section_is_the_injected_client()
    {
        var (services, http, _) = Build(new()
        {
            ["Widgets:BaseUrl"] = "https://one.widgets.test", ["Widgets:Username"] = "api", ["Widgets:Password"] = "secret",
        }, (fosRest, configuration) => fosRest.AddClient<WidgetClient>(configuration.GetSection("Widgets")));

        var answer = await services.GetRequiredService<WidgetClient>().GetAsync("/things");

        Assert.Equal("one.widgets.test", answer!["host"]!.GetValue<string>());
        Assert.Equal([("https://one.widgets.test/things", Basic("api", "secret"))], http.Requests);
    }

    [Fact]
    public async Task Each_customer_is_its_own_host_and_account_and_their_sessions_never_mix()
    {
        var (services, http, _) = Build(Customers, (fosRest, configuration) => fosRest.AddClient<WidgetClient>().AddConnections(configuration.GetSection("Widgets:Customers")));
        var factory = services.GetRequiredService<IFosRestClientFactory<WidgetClient>>();

        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => factory.For(i % 2 == 0 ? "acme" : "contoso").GetAsync($"/things/{i}")));

        Assert.Equal(20, http.Requests.Count);
        Assert.All(http.Requests, r => Assert.Equal(
            r.Url.StartsWith("https://acme.widgets.test/") ? Basic("acme-api", "acme-secret") : Basic("contoso-api", "contoso-secret"), r.Authorization));
        Assert.Equal(10, http.Requests.Count(r => r.Url.StartsWith("https://contoso.widgets.test/things/")));
        Assert.Same(factory.For("acme"), factory.For("ACME"));
        Assert.NotSame(factory.For("acme").Context, factory.For("contoso").Context);
        // Without a Default connection there is no client to inject - only the factory.
        Assert.Null(services.GetService<WidgetClient>());
    }

    [Fact]
    public async Task A_connection_no_one_knows_fails_without_sending_anything()
    {
        var (services, http, _) = Build(Customers, (fosRest, configuration) => fosRest.AddClient<WidgetClient>().AddConnections(configuration.GetSection("Widgets:Customers")));

        var ex = await Assert.ThrowsAsync<FosRestException>(() => services.GetRequiredService<IFosRestClientFactory<WidgetClient>>().For("initech").GetAsync("/things"));

        Assert.Contains("No connection 'initech' for WidgetClient", ex.Message);
        Assert.Empty(http.Requests);
    }

    [Fact]
    public async Task A_configuration_reload_takes_a_new_password_without_a_restart()
    {
        var (services, http, configuration) = Build(Customers, (fosRest, configuration) => fosRest.AddClient<WidgetClient>().AddConnections(configuration.GetSection("Widgets:Customers")));
        var factory = services.GetRequiredService<IFosRestClientFactory<WidgetClient>>();
        await factory.For("acme").GetAsync("/before");

        configuration["Widgets:Customers:acme:Password"] = "rotated";
        configuration.Reload();
        await factory.For("acme").GetAsync("/after");

        Assert.Equal(Basic("acme-api", "rotated"), http.Requests[^1].Authorization);
    }

    private sealed class CustomerDatabase : IFosRestConnectionSource
    {
        public Dictionary<string, string> Passwords { get; } = new() { ["acme"] = "from-db" };

        public ValueTask<ConnectOptions?> GetConnectionAsync(string connection, string engine, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Passwords.TryGetValue(connection, out var password)
                ? new ConnectOptions { BaseUrl = $"https://{connection}.db.test", Username = "db-api", Password = password }
                : null);
    }

    [Fact]
    public async Task Sources_of_your_own_are_asked_in_order_and_reset_by_name()
    {
        var (services, http, _) = Build(Customers, (fosRest, configuration) => fosRest.AddClient<WidgetClient>()
            .AddSource<CustomerDatabase>()
            .AddConnections(configuration.GetSection("Widgets:Customers")));
        var factory = services.GetRequiredService<IFosRestClientFactory<WidgetClient>>();

        await factory.For("acme").GetAsync("/a");
        await factory.For("contoso").GetAsync("/c");
        Assert.Equal(("https://acme.db.test/a", Basic("db-api", "from-db")), http.Requests[0]);
        Assert.Equal(("https://contoso.widgets.test/c", Basic("contoso-api", "contoso-secret")), http.Requests[1]);

        services.GetRequiredService<CustomerDatabase>().Passwords["acme"] = "changed";
        await factory.For("acme").GetAsync("/a");
        Assert.Equal(Basic("db-api", "from-db"), http.Requests[^1].Authorization);
        factory.Reset("acme");
        await factory.For("acme").GetAsync("/a");
        Assert.Equal(Basic("db-api", "changed"), http.Requests[^1].Authorization);
    }

    private sealed class Captured : ILoggerProvider, ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Entries) Entries.Add((logLevel, formatter(state, exception)));
        }
        public void Dispose() { }
    }

    [Fact]
    public async Task Requests_are_logged_with_their_connection_and_never_the_password()
    {
        var captured = new Captured();
        var (services, _, _) = Build(Customers, (fosRest, configuration) =>
        {
            fosRest.Services.AddLogging(l => l.AddProvider(captured).SetMinimumLevel(LogLevel.Debug));
            fosRest.AddClient<WidgetClient>().AddConnections(configuration.GetSection("Widgets:Customers"));
        });

        await services.GetRequiredService<IFosRestClientFactory<WidgetClient>>().For("acme").GetAsync("/things");

        Assert.Contains(captured.Entries, e => e.Level == LogLevel.Debug && e.Message == "[acme] [Widgets] GET https://acme.widgets.test/things");
        Assert.DoesNotContain(captured.Entries, e => e.Message.Contains("acme-secret"));
    }
}
