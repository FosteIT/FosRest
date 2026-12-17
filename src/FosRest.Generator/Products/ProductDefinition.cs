using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using FosRest.Engine;
using FosRest.Generator.Drafting;

namespace FosRest.Generator.Products;

/// <summary>
/// A family of generated modules - one API, or one vendor's several - as declarative JSON: where its specs come from,
/// its engine, and how resources become modules and nouns. What a family's build script used to spell out.
/// </summary>
public sealed class ProductDefinition
{
    /// <summary>The family's name, e.g. <c>Graph</c>.</summary>
    public required string Name { get; init; }
    /// <summary>Cmdlet prefix: <c>Get-FosTOPdeskIncident</c>.</summary>
    public string Prefix { get; init; } = "Fos";
    /// <summary>Version stamped on every module and package.</summary>
    public string Version { get; init; } = "0.1.0";
    public string? Description { get; init; }
    public string Author { get; init; } = "Birk Føste";
    public string CompanyName { get; init; } = "Foste IT ApS";
    /// <summary>The modules' project page, in their manifests (the PowerShell Gallery links it).</summary>
    public string? ProjectUri { get; init; }
    /// <summary>The modules' license, in their manifests.</summary>
    public string? LicenseUri { get; init; }
    /// <summary>The license as an SPDX expression (<c>MIT</c>): the client packages' license.</summary>
    public string? License { get; init; }
    /// <summary>
    /// A file of notices the specs' licenses ask for (<c>THIRD-PARTY-NOTICES.txt</c>), relative to the product file: copied
    /// into every module and packed into every client package. <see cref="Load"/> makes it a full path.
    /// </summary>
    public string? Notices { get; set; }
    /// <summary>The modules' release notes in their manifests: text, or a link; <c>{version}</c> is the product's version.</summary>
    public string? ReleaseNotes { get; init; }
    /// <summary>Gallery tags beside <c>FosRest</c>, <c>REST</c>, <c>API</c>, <c>PSEdition_Core</c> and the family's name.</summary>
    public List<string> Tags { get; init; } = [];
    /// <summary>
    /// Client package and namespace prefix. A module named <c>{PackagePrefix}.X</c> (<c>Fos.TOPdesk</c>) gets the client package of the
    /// same name, and the module assembly <c>Fos.TOPdesk.PowerShell</c>; any other module name <c>X</c> (or <c>PS.X</c>) gets <c>{PackagePrefix}.X</c>.
    /// </summary>
    public string PackagePrefix { get; init; } = "Fos";

    /// <summary>
    /// Cmdlets declare the shape of what they write, from the typed models (<see cref="SourceDefinition.Models"/>): each
    /// model is a PowerShell type of its JSON property names (<c>Fos.TOPdesk.Incident</c>, in the module's
    /// <c>Types.ps1xml</c>) and each cmdlet's <c>[OutputType]</c> names it, so tab completion offers
    /// <c>(Get-FosTOPdeskIncident).operator.name</c> before anything runs. The objects themselves stay as they were.
    /// </summary>
    public bool OutputTypes { get; init; }

    /// <summary>
    /// The names the cmdlets' objects have: <c>Api</c> (the default), as the API sends them; or <c>PascalCase</c>, the
    /// typed models' (<see cref="SourceDefinition.Models"/>) - <c>created_on</c> is <c>CreatedOn</c>, <c>source-ip</c>
    /// <c>SourceIp</c>. Each cmdlet then declares its model as a class of the module, so tab completion knows every
    /// property with nothing to load on import; a property the spec doesn't describe keeps the API's name, and objects
    /// sent back (<c>-Body</c>, a hashtable parameter) go under the API's names again.
    /// </summary>
    public PropertyNameStyle PropertyNames { get; init; }

    /// <summary>
    /// The engine: a registered engine's name (one of FosRest.Engine's built-ins, e.g. <c>Graph</c>), or a full engine
    /// definition, which generated modules register on import.
    /// </summary>
    [JsonConverter(typeof(EngineReferenceConverter))]
    public required EngineReference Engine { get; init; }

    public required List<SourceDefinition> Sources { get; init; }

    /// <summary>The engine a source's resources call: its own (<see cref="SourceDefinition.Engine"/>), else the product's.</summary>
    public EngineReference EngineOf(SourceDefinition source) => source.Engine ?? Engine;

    /// <summary>The product's engine and every source's own, by name - the definition, where one source defines it and others name it.</summary>
    public EngineReference? FindEngine(string name) =>
        new[] { Engine }.Concat(Sources.Select(s => s.Engine).OfType<EngineReference>())
            .Where(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.Definition is null)
            .FirstOrDefault();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static ProductDefinition Load(string path)
    {
        var product = JsonSerializer.Deserialize<ProductDefinition>(File.ReadAllText(path), JsonOptions)
            ?? throw new InvalidDataException($"'{path}' is empty.");
        if (!string.IsNullOrEmpty(product.Notices))
            product.Notices = Path.GetFullPath(product.Notices, Path.GetDirectoryName(Path.GetFullPath(path))!);
        return product;
    }
}

/// <summary>The names of the properties cmdlets write (<see cref="ProductDefinition.PropertyNames"/>).</summary>
public enum PropertyNameStyle
{
    /// <summary>As the API sends them.</summary>
    Api,
    /// <summary>The typed models' C# names, with each model a class of the module for tab completion.</summary>
    PascalCase,
}

/// <summary>Where resources come from, and how they are named and grouped into modules.</summary>
/// <remarks>
/// Name templates take <c>{Engine}</c>, <c>{Service}</c> (an Azure service, PascalCase), <c>{Tag}</c> (the operation's
/// first tag, PascalCase), <c>{Singular}</c> (the collection's last segment, singular, PascalCase) and
/// <c>{Resource}</c> (the same, not singularized) and <c>{Parent}</c> (the parent segment, singular, PascalCase; empty at the top
/// level or when the noun already starts with it).
/// </remarks>
public sealed class SourceDefinition
{
    public required SourceKind Kind { get; init; }

    /// <summary>
    /// This source's own engine, like the product's: a name or a definition. For a family whose APIs live on different
    /// hosts or take different credentials - UniFi's cloud Site Manager beside the Network API every console serves.
    /// </summary>
    [JsonConverter(typeof(EngineReferenceConverter))]
    public EngineReference? Engine { get; init; }

    /// <summary>The spec: a URL (downloaded into the product's api-docs folder) or a path relative to the product file.</summary>
    public string? Spec { get; init; }
    /// <summary>The downloaded spec's file name in api-docs.</summary>
    public string? CacheFile { get; init; }
    /// <summary>
    /// The spec's <c>{Service}</c>, e.g. <c>Network</c>. Default: each file's name for a folder of specs, else the product's name.
    /// </summary>
    public string? Service { get; init; }
    /// <summary>For <see cref="SourceKind.AzureCatalog"/>: the services to take (wildcards allowed). Null takes all.</summary>
    public List<string>? Services { get; init; }

    /// <summary>Path placeholders a top-level resource may have besides its id. Default: Azure's subscriptionId and resourceGroupName.</summary>
    public List<string>? ScopeTokens { get; init; }
    public CrudConvention Convention { get; init; } = CrudConvention.Arm;
    /// <summary>Server URL variables kept as path placeholders instead of filled from their defaults.</summary>
    public List<string> ServerVariableParams { get; init; } = [];
    /// <summary>Which of the spec's <c>servers</c> paths start with (0, the first, by default) - one whose path fits every host.</summary>
    public int Server { get; init; }
    /// <summary>For <see cref="SourceKind.OpenApiTopLevel"/>: only collections with a POST.</summary>
    public bool RequirePost { get; init; }
    /// <summary>How an item path relates to its collection, besides <c>{list}/{id}</c>: e.g. <c>{list}/id/{id}</c>.</summary>
    public List<string> ItemPathPatterns { get; init; } = [];
    /// <summary><c>Full</c> (default): paths start with the spec's whole server URL. <c>PathOnly</c>: only its path; the host comes from the engine or the session.</summary>
    public ServerUrlMode ServerUrl { get; init; } = ServerUrlMode.Full;
    /// <summary>
    /// The path every resource path starts with, overriding the spec's <c>basePath</c>: where an OData <c>$metadata</c>'s
    /// service lives below the engine's base URL - Business Central's API v2.0 at <c>/v2.0</c>, its Automation API at
    /// <c>/microsoft/automation/v2.0</c>.
    /// </summary>
    public string? BasePath { get; init; }
    /// <summary><c>Spec</c> (default): Get cmdlets take the query parameters the spec declares. <c>OData</c>: -Select/-Expand/-Filter/-PageSize/-OrderBy.</summary>
    public string QueryParameters { get; init; } = Model.QueryStyles.Spec;
    /// <summary>Declared query parameters to leave out, e.g. a paging offset the engine sets itself.</summary>
    public List<string> HiddenQueryParameters { get; init; } = [];
    /// <summary>Offset parameters (e.g. <c>pageStart</c>, <c>start</c>): hidden like those above, and the one a list declares is the engine's way to page through 206 Partial Content.</summary>
    public List<string> OffsetParameters { get; init; } = [];
    /// <summary>
    /// Also resources under an item (<c>/incidents/id/{id}/actions</c>: <c>Get-FosTOPdeskIncidentAction -IncidentId</c>),
    /// and every other GET path with placeholders as a Get cmdlet taking them. Off: top-level resources only, other
    /// placeholders allowed only as <see cref="ScopeTokens"/> (Azure's subscription and resource group).
    /// </summary>
    public bool NestedResources { get; init; }
    /// <summary>
    /// A cmdlet for every other write too - actions (<c>/incidents/id/{id}/archive</c>: <c>Invoke-FosTOPdeskIncidentArchive</c>),
    /// uploads, links, a PATCH beside a resource's PUT - whatever New/Set/Remove don't cover. SwaggerTopLevel sources
    /// only. <see cref="Verbs"/> switches them like a verb: <c>Operations</c>.
    /// </summary>
    public bool OperationCmdlets { get; init; }
    /// <summary>
    /// Typed models for the .NET client from the response schemas: <c>client.Incident.GetAsync(id)</c> returns an
    /// <c>Incident</c>, with <c>GetJsonAsync</c> beside it for the JSON. PowerShell cmdlets are unaffected. SwaggerTopLevel only.
    /// </summary>
    public bool Models { get; init; }
    /// <summary>
    /// The online documentation for cmdlets whose operations have no <c>externalDocs</c>, e.g.
    /// <c>https://developers.topdesk.com/explorer/?page={Service}</c>. <c>{Service}</c> is the spec file's name.
    /// </summary>
    public string? DocsUrl { get; init; }
    /// <summary>Only resources whose list or item path matches one of these globs (<c>*</c> one segment, <c>**</c> any). Empty: all.</summary>
    public List<string> Include { get; init; } = [];
    /// <summary>Leave out resources whose list or item path matches one of these globs.</summary>
    public List<string> Exclude { get; init; } = [];
    /// <summary>
    /// Paths (globs, as for <see cref="Exclude"/>) whose GET answers with a file - an image, a download - whatever the
    /// spec says: TOPdesk's <c>/**/download</c>, documented as <c>*/*</c>. Each becomes a cmdlet with -OutFile.
    /// </summary>
    public List<string> FileAnswers { get; init; } = [];
    /// <summary>Only these verbs (e.g. <c>["Get"]</c> for a read-only module). Null: whatever the spec supports.</summary>
    public List<string>? Verbs { get; init; }
    /// <summary><c>English</c> (default): <c>branches</c> → <c>Branch</c>, <c>statuses</c> → <c>Status</c>. <c>Naive</c>: the PowerShell generator's rule, for its nouns.</summary>
    public SingularRule Singular { get; init; } = SingularRule.English;
    /// <summary>Names that look plural but aren't, kept as they are: Fortinet's <c>ips</c> and <c>qos</c>.</summary>
    public List<string> NotPlural { get; init; } = [];
    /// <summary>Which candidate a module keeps when several spec files produce the same noun.</summary>
    public DuplicateNounRule DuplicateNouns { get; init; } = DuplicateNounRule.LatestApiVersion;

    /// <summary>The API version cmdlets default to. <see cref="SourceKind.AzureCatalog"/> uses each spec file's version.</summary>
    public string? ApiVersion { get; init; }
    public string Module { get; init; } = "Fos.{Engine}";
    /// <summary>
    /// Splits <see cref="Module"/> by path, after naming (so a noun is still one cmdlet across them all): module name →
    /// globs (as for <see cref="Include"/>) of the list, item or operation paths it takes, the first match in file order.
    /// What none matches stays in <see cref="Module"/>. Every module's help is its own file, so a big API split this way
    /// imports and shows its first Get-Help in seconds, not a minute.
    /// </summary>
    public Dictionary<string, List<string>> Modules { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>
    /// Splits as another source does: that source's <see cref="Modules"/>, each name starting with its module renamed to
    /// start with this one's. <c>"modulesLike": "Fos.Graph"</c> on Fos.Graph.Beta makes Fos.Graph.Mail's globs
    /// Fos.Graph.Beta.Mail's. Its own <see cref="Modules"/> come first.
    /// </summary>
    public string? ModulesLike { get; init; }
    /// <summary>
    /// The module holding Connect, Disconnect and Invoke-Request for this source's engine (<c>Fos.{Engine}</c>), which
    /// every other module of the engine requires - so a family split into many modules has one of each, not one a
    /// module. Generated whenever a module needing it is, with no resources of its own unless some go in it. Null: every
    /// module has its own.
    /// </summary>
    public string? ConnectModule { get; init; }
    public string Noun { get; init; } = "{Engine}{Singular}";
    /// <summary>The noun used when the default noun is produced by more than one service (or still collides afterwards).</summary>
    public string? CollisionNoun { get; init; }
    /// <summary>Derive nouns from operationIds (<c>getOrganizationNetwork</c> → <c>{Engine}OrganizationNetwork</c>) instead of <see cref="Noun"/>.</summary>
    public bool NounFromOperationId { get; init; }
    public string Area { get; init; } = "API/{Singular}";
    /// <summary>Nouns by list (or item) path as the spec writes it, overriding the template: <c>{ "/incidents/statuses": "TOPdeskIncidentStatus" }</c>.</summary>
    public Dictionary<string, string> Nouns { get; init; } = new(StringComparer.Ordinal);
    /// <summary>Body properties (JSON names) mandatory on New.</summary>
    public List<string> RequiredForNew { get; init; } = [];
    /// <summary>
    /// For a JSON-RPC spec (<see cref="Specs.JsonRpcSpec"/>): paths under <see cref="Specs.OptionalPathPrefix.Without"/> folded
    /// into their twins under <see cref="Specs.OptionalPathPrefix.Prefix"/>, whose placeholder becomes optional -
    /// FortiManager's ADOM objects and the global database's in one cmdlet, <c>-Adom</c> naming the ADOM.
    /// </summary>
    public List<Specs.OptionalPathPrefix> OptionalPathPrefixes { get; init; } = [];
    /// <summary>
    /// Fold a singleton and the collection it is one of (Microsoft Graph's <c>/me/calendar</c> and
    /// <c>/me/calendars/{calendar-id}</c>) into one cmdlet whose id is optional: <c>Get-FosGraphMeCalendarEvent</c> is the
    /// default calendar's events, with <c>-CalendarId</c> another's. The singleton itself is the default one:
    /// <c>Get-FosGraphMeDefaultCalendar</c>. See <see cref="Specs.SingletonFold"/>.
    /// </summary>
    public bool FoldSingletons { get; init; }
    /// <summary>
    /// Path prefixes that say where a resource lives rather than what it is, left out of its noun (as an
    /// <see cref="OptionalPathPrefixes"/> prefix is): FortiManager's <c>/cli/global</c>, so <c>/cli/global/system/dns</c> is
    /// SystemDns. Placeholder names don't matter; a <c>*</c> segment is any one, and stays in the noun (FortiAnalyzer's
    /// <c>/*/adom/{adom}</c>: <c>/logview/adom/{adom}/logsearch</c> is LogviewLogsearch).
    /// </summary>
    public List<string> LocationPrefixes { get; init; } = [];
}

public enum SingularRule
{
    English,
    Naive,
    /// <summary>Names as the path has them, for APIs whose paths aren't collections (FortiOS's monitor: /system/os/reboot).</summary>
    None,
}

public enum ServerUrlMode
{
    Full,
    PathOnly,
}

public enum DuplicateNounRule
{
    /// <summary>The newest stable API version, then the newest preview, then document order.</summary>
    LatestApiVersion,
    /// <summary>The first in discovery order - spec files in catalog order, paths in document order.</summary>
    First,
}

public enum SourceKind
{
    /// <summary>Microsoft Graph-style: one-segment collections with an item path (see <see cref="OpenApiTopLevel"/>).</summary>
    OpenApiTopLevel,
    /// <summary>A Swagger 2.0 / OpenAPI 3 document's top-level resources (see <see cref="SwaggerTopLevel"/>).</summary>
    SwaggerTopLevel,
    /// <summary>Every Azure Resource Manager spec in azure-rest-api-specs, one module per service.</summary>
    AzureCatalog,
}

/// <summary>A product's engine: a name to look up, or a definition to register.</summary>
public sealed record EngineReference(string Name, EngineConfig? Definition)
{
    public bool IsBuiltIn => Definition is null && BuiltInEngines.IsBuiltIn(Name);
}

internal sealed class EngineReferenceConverter : JsonConverter<EngineReference>
{
    public override EngineReference Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String) return new EngineReference(reader.GetString()!, null);
        var node = JsonNode.Parse(ref reader) ?? throw new JsonException("Engine is null.");
        var config = EngineConfig.FromJson(node.ToJsonString());
        return new EngineReference(config.Name, config);
    }

    public override void Write(Utf8JsonWriter writer, EngineReference value, JsonSerializerOptions options)
    {
        if (value.Definition is null) writer.WriteStringValue(value.Name);
        else JsonNode.Parse(value.Definition.ToJson())!.WriteTo(writer);
    }
}
