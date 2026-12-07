using System.Collections.Concurrent;

namespace FosRest.Engine;

/// <summary>
/// The engines a <see cref="FosRestContext"/> knows, by name (case-insensitive). Thread-safe.
/// Seeded with the Microsoft engines in <see cref="BuiltInEngines"/>, registered the same way as any other.
/// </summary>
public sealed class EngineRegistry
{
    private readonly ConcurrentDictionary<string, EngineConfig> _engines = new(StringComparer.OrdinalIgnoreCase);

    public EngineRegistry(bool seedBuiltIns = true)
    {
        if (seedBuiltIns)
        {
            foreach (var engine in BuiltInEngines.All) Register(engine);
        }
    }

    /// <summary>Adds an engine, or replaces the one with the same name.</summary>
    public void Register(EngineConfig engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentException.ThrowIfNullOrWhiteSpace(engine.Name);
        ArgumentException.ThrowIfNullOrWhiteSpace(engine.BaseUrl);
        _engines[engine.Name] = engine;
    }

    /// <summary>Adds an engine unless one with that name exists - what a generated client does, so a richer hand-registered config wins.</summary>
    public bool TryRegister(EngineConfig engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        return _engines.TryAdd(engine.Name, engine);
    }

    public bool Contains(string name) => _engines.ContainsKey(name);

    public bool TryGet(string name, out EngineConfig engine) => _engines.TryGetValue(name, out engine!);

    public EngineConfig Get(string name) =>
        _engines.TryGetValue(name, out var engine)
            ? engine
            : throw new FosRestException(
                $"Engine '{name}' is not registered. Register it first. Known engines: {string.Join(", ", Names)}");

    public bool Unregister(string name) => _engines.TryRemove(name, out _);

    public IReadOnlyList<string> Names => _engines.Keys.Order(StringComparer.OrdinalIgnoreCase).ToList();
}

/// <summary>The Microsoft engines every registry starts with.</summary>
public static class BuiltInEngines
{
    private const string MicrosoftTokenUrl = "https://login.microsoftonline.com/{TenantId}/oauth2/v2.0/token";
    /// <summary>Microsoft Graph Command Line Tools, the public client Connect-MgGraph signs in as.</summary>
    public const string GraphCommandLineTools = "14d82eec-204b-4c2f-b7e8-296a70dab67e";

    public static EngineConfig Graph { get; } = new()
    {
        Name = "Graph",
        BaseUrl = "https://graph.microsoft.com",
        ApiVersionMode = ApiVersionMode.PathSegment,
        ApiVersionDefault = "v1.0",
        ApiVersionValidateSet = ["Beta", "v1.0"],
        AddConsistencyLevel = true,
        NextLinkPath = ["@odata.nextLink"],
        ItemsPaths = ["value"],
        EmptyCountPath = ["@odata.count"],
        ErrorMessagePath = ["error", "message"],
        ErrorCodePath = ["error", "code"],
        AuthScheme = AuthScheme.OAuth2RefreshToken,
        TokenUrl = MicrosoftTokenUrl,
        DefaultScope = "https://graph.microsoft.com/.default",
        // Microsoft Graph Command Line Tools (Connect-MgGraph's app): a person signs in with no app registration of their own.
        DefaultClientId = GraphCommandLineTools,
    };

    public static EngineConfig Azure { get; } = new()
    {
        Name = "Azure",
        BaseUrl = "https://management.azure.com",
        ApiVersionMode = ApiVersionMode.QueryParam,
        ApiVersionRequired = true,
        NextLinkPath = ["nextLink"],
        ItemsPaths = ["value"],
        EmptyCountPath = ["count"],
        ErrorMessagePath = ["error", "message"],
        ErrorCodePath = ["error", "code"],
        AuthScheme = AuthScheme.OAuth2RefreshToken,
        TokenUrl = MicrosoftTokenUrl,
        DefaultScope = "https://management.azure.com/.default",
        // Azure PowerShell (Connect-AzAccount's app): a person signs in with no app registration of their own.
        DefaultClientId = "1950a258-227b-4e31-a9cf-717495945fc2",
    };

    public static EngineConfig PartnerCenter { get; } = new()
    {
        Name = "PartnerCenter",
        BaseUrl = "https://api.partnercenter.microsoft.com",
        ApiVersionMode = ApiVersionMode.PathSegment,
        ApiVersionDefault = "v1",
        ApiVersionValidateSet = ["v1"],
        EncodeFilter = true,
        NextLinkPath = ["links", "next", "uri"],
        NextLinkIsRelative = true,
        ItemsPaths = ["items", "value"],
        EmptyCountPath = ["totalCount"],
        ErrorMessagePath = ["description"],
        ErrorCodePath = ["errorCode"],
        NotFoundBehavior = NotFoundBehavior.EmptyResult,
        AuthScheme = AuthScheme.OAuth2RefreshToken,
        TokenUrl = MicrosoftTokenUrl,
        DefaultScope = "https://api.partnercenter.microsoft.com/.default",
    };

    public static EngineConfig Defender { get; } = new()
    {
        Name = "Defender",
        BaseUrl = "https://api.securitycenter.microsoft.com/api",
        EncodeFilter = true,
        NextLinkPath = ["@odata.nextLink"],
        ItemsPaths = ["value"],
        EmptyCountPath = ["@odata.count"],
        ErrorMessagePath = ["error", "message"],
        ErrorCodePath = ["error", "code"],
        AuthScheme = AuthScheme.OAuth2RefreshToken,
        TokenUrl = MicrosoftTokenUrl,
        DefaultScope = "https://api.securitycenter.microsoft.com/.default",
    };

    public static EngineConfig PowerBI { get; } = new()
    {
        Name = "PowerBI",
        BaseUrl = "https://api.powerbi.com/v1.0/myorg",
        EncodeFilter = true,
        NextLinkPath = ["@odata.nextLink"],
        ItemsPaths = ["value"],
        EmptyCountPath = ["@odata.count"],
        ErrorMessagePath = ["error", "message"],
        ErrorCodePath = ["error", "code"],
        NotFoundBehavior = NotFoundBehavior.EmptyResultWithWarning,
        NotFoundMessage = "The account may have no Power BI Pro or Premium Per User licence, or the Power BI service is not enabled in this tenant.",
        AuthScheme = AuthScheme.OAuth2RefreshToken,
        TokenUrl = MicrosoftTokenUrl,
        DefaultScope = "https://analysis.windows.net/powerbi/api/.default",
    };

    public static IReadOnlyList<EngineConfig> All { get; } = [Graph, Azure, PartnerCenter, Defender, PowerBI];

    public static bool IsBuiltIn(string name) => All.Any(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
}
