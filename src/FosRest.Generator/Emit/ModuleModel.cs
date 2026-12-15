using System.Security.Cryptography;
using System.Text;
using FosRest.Generator.Model;
using FosRest.Generator.Products;

namespace FosRest.Generator.Emit;

/// <summary>One generated module: its client library and its PowerShell module, and the C# names of everything in them.</summary>
public sealed class ModuleModel
{
    public required string ModuleName { get; init; }
    public required string ClientProject { get; init; }
    public required string ClientNamespace { get; init; }
    public required string ClientClass { get; init; }
    public required string PowerShellNamespace { get; init; }
    /// <summary>The module's assembly, <c>Fos.TOPdesk.PowerShell</c> - never the client's name, which the module may share.</summary>
    public string PowerShellAssembly => PowerShellNamespace;
    public required string Prefix { get; init; }
    public required IReadOnlyList<ResourceModel> Resources { get; init; }
    /// <summary>Operation cmdlets (<see cref="ResourceConfig.Operation"/>): one request each, beside the resources.</summary>
    public IReadOnlyList<OperationModel> Operations { get; init; } = [];
    /// <summary>The client class holding the operations' methods (<c>client.Operations</c>).</summary>
    public string OperationsClass => ClientClass + "Operations";
    /// <summary>Engines the module's resources call, in first-use order.</summary>
    public required IReadOnlyList<string> Engines { get; init; }
    /// <summary>
    /// Engines whose Connect, Disconnect and Invoke-Request this module has: its own, unless another module holds them
    /// (<see cref="ResourceConfig.ConnectModule"/>), and those of every module that names this one.
    /// </summary>
    public IReadOnlyList<string> SessionEngines { get; init; } = [];
    /// <summary>The modules holding the session cmdlets of engines this one calls, which its manifest requires.</summary>
    public IReadOnlyList<string> RequiredModules { get; init; } = [];
    /// <summary>Whether other modules use this one's session cmdlets.</summary>
    public bool IsConnectModule { get; init; }
    /// <summary>Engine definitions the module registers on import (custom engines; built-ins need none).</summary>
    public required IReadOnlyList<FosRest.Engine.EngineConfig> EngineDefinitions { get; init; }
    public required ProductDefinition Product { get; init; }
    /// <summary>What emitting skipped or renamed.</summary>
    public List<string> Warnings { get; } = [];
    /// <summary>Typed models for the client (<see cref="ResourceConfig.Models"/>); none for a JSON-only module.</summary>
    public IReadOnlyList<ModelConfig> Models { get; init; } = [];
    public string ModelsNamespace => ClientNamespace + ".Models";
    /// <summary>The System.Text.Json source-generated context for the models: <c>TOPdeskJsonContext</c>.</summary>
    public string JsonContextClass => ProductDrafter.JsonContextName(ModuleName);
    /// <summary>Models used as a list result (<c>list:model:X</c>), which need a <c>List&lt;X&gt;</c> type info of their own.</summary>
    public IReadOnlySet<string> ListResults { get; private init; } = new HashSet<string>();

    /// <summary>
    /// Whether the module declares its output types as type data (<see cref="ProductDefinition.OutputTypes"/>), which takes
    /// models - and isn't needed when its objects are the models' classes (<see cref="PascalCase"/>).
    /// </summary>
    public bool HasOutputTypes => Product.OutputTypes && Models.Count > 0 && !PascalCase;

    /// <summary>
    /// Whether the cmdlets write their objects with the models' names, as classes of the module
    /// (<see cref="ProductDefinition.PropertyNames"/>): <c>Fos.Cloudflare.Objects.Zone</c>, in <see cref="ObjectsNamespace"/>.
    /// </summary>
    public bool PascalCase => Product.PropertyNames == PropertyNameStyle.PascalCase && Models.Count > 0;

    /// <summary>
    /// The namespace of the module's object classes: never one the cmdlets' code sits in (<c>Fos.Cloudflare</c> holds the
    /// client), where a model named <c>Parameter</c> would stand for <c>[Parameter]</c>.
    /// </summary>
    public string ObjectsNamespace => ModuleName + ".Objects";

    /// <summary>The object class a cmdlet writes for a client method (<see cref="Result"/>'s keys), or null for none.</summary>
    public string? ObjectClass(ResourceConfig config, string key) =>
        PascalCase && config.Models?.GetValueOrDefault(key) is { } type && ModelTypes.ModelName(type) is { } name && _modelNames.Contains(name)
            ? ObjectClass(name) : null;

    public string ObjectClass(string model) => $"global::{ObjectsNamespace}.{model}";

    /// <summary>The <c>[OutputType]</c> argument for a client method's result: its object class, its type data name, or null.</summary>
    public string? OutputTypeArgument(ResourceConfig config, string key) =>
        ObjectClass(config, key) is { } cls ? $"typeof({cls})" : OutputType(config, key) is { } name ? Naming.Literal(name) : null;

    /// <summary>The object class argument a cmdlet's write takes (<c>, typeof(...)</c>), or nothing.</summary>
    public string ShapeArgument(ResourceConfig config, string key) => ObjectClass(config, key) is { } cls ? $", typeof({cls})" : "";

    /// <summary>
    /// The object class a New or Set hashtable parameter stands for (<c>, typeof(...)</c>), or nothing: the class of the
    /// same-named property of the resource's model (<c>-Plan</c> of a zone is a <c>ZonesZonePlan</c>), so the class's
    /// names in it go under the API's. Request bodies have no models of their own; the resource's names are the same.
    /// </summary>
    public string BodyShapeArgument(ResourceConfig config, string jsonName)
    {
        if (!PascalCase) return "";
        var resource = new[] { "Get", "List", "Set", "New" }.Select(k => config.Models?.GetValueOrDefault(k)).OfType<string>().Select(ModelTypes.ModelName).OfType<string>().FirstOrDefault();
        if (resource is null || !_modelsByName.TryGetValue(resource, out var model)) return "";
        var property = model.Properties.FirstOrDefault(p => p.JsonName == jsonName) ?? model.Properties.FirstOrDefault(p => string.Equals(p.JsonName, jsonName, StringComparison.OrdinalIgnoreCase));
        return property is not null && ModelTypes.ModelName(property.Type) is { } nested && _modelNames.Contains(nested) ? $", typeof({ObjectClass(nested)})" : "";
    }

    private readonly Dictionary<string, ModelConfig> _modelsByName = new(StringComparer.Ordinal);
    /// <summary>The type data file beside the manifest: <c>Fos.TOPdesk.Types.ps1xml</c>.</summary>
    public string TypesFile => ModuleName + ".Types.ps1xml";

    /// <summary>
    /// A model's PowerShell type name: <c>Fos.TOPdesk.Incident</c>. Never a .NET type's full name - PowerShell would complete
    /// that type's members instead - so a model named like a client class gets <c>#Json</c> after it.
    /// </summary>
    public string OutputTypeName(string model) =>
        ModuleName + "." + model + (string.Equals(ModuleName, ClientNamespace, StringComparison.Ordinal) && _clientTypeNames.Contains(model) ? "#Json" : "");

    /// <summary>The PowerShell type a cmdlet writes for a client method (<see cref="Result"/>'s keys), or null for none declared.</summary>
    public string? OutputType(ResourceConfig config, string key) =>
        HasOutputTypes && config.Models?.GetValueOrDefault(key) is { } type && ModelTypes.ModelName(type) is { } name && _modelNames.Contains(name)
            ? OutputTypeName(name) : null;

    private readonly HashSet<string> _clientTypeNames = new(StringComparer.Ordinal);

    /// <summary>
    /// The typed result of a client method (<see cref="ResourceConfig.Models"/> key: List, Get, New, Set, Operation), or null
    /// when it returns JSON alone. A typed method's JSON twin is named <c>...JsonAsync</c>.
    /// </summary>
    public TypedResult? Result(ResourceConfig config, string key)
    {
        if (config.Models?.GetValueOrDefault(key) is not { } type || ModelTypes.ModelName(type) is not { } name || !_modelNames.Contains(name)) return null;
        var model = $"global::{ModelsNamespace}.{name}";
        var context = $"global::{ModelsNamespace}.{JsonContextClass}.Default";
        if (type.StartsWith(ModelTypes.ListPrefix, StringComparison.Ordinal))
            return key == "List" ? null : new TypedResult($"global::System.Collections.Generic.List<{model}>", $"{context}.{ListTypeInfo(name)}", name);
        return new TypedResult(model, $"{context}.{TypeInfo(name)}", name);
    }

    /// <summary><c>Json</c> when the method's typed twin takes the plain name: the cmdlets call <c>GetJsonAsync</c>.</summary>
    public string JsonInfix(ResourceConfig config, string key) => Result(config, key) is null ? "" : "Json";

    /// <summary>The operation's JSON method: <c>InvokeIncidentArchiveJsonAsync</c> beside a typed one, else its own name.</summary>
    public string JsonMethodName(OperationModel o) =>
        Result(o.Config, "Operation") is null ? o.MethodName : o.MethodName[..^"Async".Length] + "JsonAsync";

    /// <summary>The name of a model's type info on the context: <c>IncidentModel</c>, never one the generator makes for a framework type.</summary>
    public static string TypeInfo(string model) => model + "Model";
    public static string ListTypeInfo(string model) => "ListOf" + model;

    private readonly HashSet<string> _modelNames = new(StringComparer.Ordinal);

    public Guid ModuleGuid => new(MD5.HashData(Encoding.UTF8.GetBytes("FosRest:" + ModuleName)));

    /// <summary>Every cmdlet the module exports.</summary>
    public IEnumerable<string> CmdletNames =>
        Resources.SelectMany(r => r.Verbs.Select(v => $"{v}-{Prefix}{r.Config.Noun}"))
            .Concat(Operations.Select(o => o.CmdletName))
            .Concat(SessionEngines.SelectMany(e => new[] { $"Connect-{Prefix}{e}", $"Disconnect-{Prefix}{e}", $"Invoke-{Prefix}{e}Request" }))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase);

    /// <param name="connectFor">
    /// Engines whose session cmdlets other modules leave to this one (<see cref="ResourceConfig.ConnectModule"/>); with no
    /// configs, the module is only those.
    /// </param>
    public static ModuleModel Create(ProductDefinition product, string moduleName, IReadOnlyList<ResourceConfig> configs, IReadOnlyList<ModelConfig>? models = null,
        IReadOnlyCollection<string>? connectFor = null)
    {
        // Fos.TOPdesk: the client package shares the module's name. PS.X or a bare X: the client is {PackagePrefix}.X.
        var ownPrefix = product.PackagePrefix + ".";
        var tail = moduleName.StartsWith(ownPrefix, StringComparison.OrdinalIgnoreCase) ? moduleName[ownPrefix.Length..]
            : moduleName.StartsWith("PS.", StringComparison.OrdinalIgnoreCase) ? moduleName[3..]
            : moduleName;
        var clientProject = $"{product.PackagePrefix}.{tail}";
        var warnings = new List<string>();

        // The PowerShell generator wrote a later duplicate noun over an earlier one's files; keep the last likewise.
        var byNoun = new Dictionary<string, ResourceConfig>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in configs.Where(c => c.Operation is null))
        {
            if (byNoun.ContainsKey(c.Noun)) warnings.Add($"{moduleName}: noun '{c.Noun}' appears more than once; the last definition is used.");
            byNoun[c.Noun] = c;
        }

        var engines = byNoun.Values.Concat(configs.Where(c => c.Operation is not null)).Select(c => c.Engine).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        connectFor ??= [];
        engines.AddRange(connectFor.Where(e => !engines.Contains(e, StringComparer.OrdinalIgnoreCase)));
        // An engine whose session cmdlets are another module's: that module is required, and this one has none of them.
        var elsewhere = configs.Where(c => c.ConnectModule is { } cm && !string.Equals(cm, moduleName, StringComparison.OrdinalIgnoreCase))
            .GroupBy(c => c.Engine, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().ConnectModule!, StringComparer.OrdinalIgnoreCase);
        var sessionEngines = engines.Where(e => !elsewhere.ContainsKey(e) || connectFor.Contains(e, StringComparer.OrdinalIgnoreCase)).ToList();
        var operationConfigs = configs.Where(c => c.Operation is not null).ToList();
        var memberNames = new HashSet<string>(["Context", "Host", "EngineDefinitions", "RegisterEngines", "EngineConfigFor", "Request"], StringComparer.Ordinal);
        if (operationConfigs.Count > 0) memberNames.Add("Operations");
        var resources = new List<ResourceModel>();
        foreach (var config in byNoun.Values)
        {
            // Without the engine's name (TOPdeskIncident: Incident), else the product's (UniFiNetworkSite of engine UniFiConsole: NetworkSite).
            var prefix = new[] { config.Engine, product.Name }.FirstOrDefault(p => config.Noun.Length > p.Length && config.Noun.StartsWith(p, StringComparison.Ordinal));
            var property = Naming.Identifier(prefix is null ? config.Noun : config.Noun[prefix.Length..]);
            if (!char.IsUpper(property[0]) || !memberNames.Add(property))
            {
                property = Naming.Identifier(config.Noun);
                if (!memberNames.Add(property)) property += "Operations";
                memberNames.Add(property);
            }
            resources.Add(ResourceModel.Create(config, property, warnings));
        }

        // Operations after the resources: a cmdlet name a resource (or an earlier operation) has is left out.
        var cmdlets = resources.SelectMany(r => r.Verbs.Select(v => $"{v}-{product.Prefix}{r.Config.Noun}"))
            .Concat(sessionEngines.Select(e => $"Invoke-{product.Prefix}{e}Request")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var methods = new HashSet<string>(StringComparer.Ordinal);
        var operations = new List<OperationModel>();
        foreach (var config in operationConfigs)
        {
            var name = $"{config.Operation!.Verb}-{product.Prefix}{config.Noun}";
            if (!cmdlets.Add(name))
            {
                warnings.Add($"{moduleName}: {name} ({config.Operation.Method} {config.Operation.PathTemplate}) is already a cmdlet; left out.");
                continue;
            }
            operations.Add(OperationModel.Create(config, product.Prefix, methods, warnings));
        }

        var model = new ModuleModel
        {
            ModuleName = moduleName,
            ClientProject = clientProject,
            ClientNamespace = clientProject,
            ClientClass = Naming.Identifier(string.Concat(tail.Split('.').Select(Naming.PascalCase))) + "Client",
            PowerShellNamespace = clientProject + ".PowerShell",
            Prefix = product.Prefix,
            Resources = resources,
            Operations = operations,
            Engines = engines,
            SessionEngines = sessionEngines,
            RequiredModules = elsewhere.Where(kv => !connectFor.Contains(kv.Key, StringComparer.OrdinalIgnoreCase)).Select(kv => kv.Value)
                .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList(),
            IsConnectModule = connectFor.Count > 0,
            EngineDefinitions = engines.Select(e => product.FindEngine(e)?.Definition).OfType<FosRest.Engine.EngineConfig>().ToList(),
            Product = product,
            Models = models ?? [],
            ListResults = configs.SelectMany(c => (IEnumerable<string>?)c.Models?.Values ?? []).Where(t => t.StartsWith(ModelTypes.ListPrefix + ModelTypes.ModelPrefix, StringComparison.Ordinal))
                .Select(t => ModelTypes.ModelName(t)!).ToHashSet(StringComparer.Ordinal),
        };
        model._modelNames.UnionWith(model.Models.Select(x => x.Name));
        foreach (var x in model.Models) model._modelsByName.TryAdd(x.Name, x);
        // The classes in the client's own namespace (not its Models one), which a model's type name must not be.
        model._clientTypeNames.UnionWith(new[] { model.ClientClass, model.OperationsClass }
            .Concat(resources.SelectMany(r => new[] { r.OperationsClass, r.BodyClass, r.ListQueryClass, r.GetQueryClass }))
            .Concat(operations.SelectMany(o => new[] { o.BodyClass, o.QueryClass }))
            .OfType<string>());
        model.Warnings.AddRange(warnings);
        foreach (var missing in configs.SelectMany(c => (IEnumerable<string>?)c.Models?.Values ?? []).Select(ModelTypes.ModelName).OfType<string>().Distinct().Where(n => !model._modelNames.Contains(n)))
            model.Warnings.Add($"{moduleName}: model '{missing}' isn't in the module's models; its methods return JSON.");
        foreach (var e in engines.Where(e => !FosRest.Engine.BuiltInEngines.IsBuiltIn(e) && !model.EngineDefinitions.Any(d => string.Equals(d.Name, e, StringComparison.OrdinalIgnoreCase))))
            model.Warnings.Add($"{moduleName}: engine '{e}' is neither built in nor defined by the product; register it before using the module.");
        return model;
    }
}

/// <summary>A client method's typed result: the C# type, the expression for its JSON type info, and the model.</summary>
public sealed record TypedResult(string Type, string TypeInfo, string Model);

/// <summary>One resource's generated members: operations class, body class, and the parameters of each call.</summary>
public sealed class ResourceModel
{
    public required ResourceConfig Config { get; init; }
    public required string OperationsClass { get; init; }
    public required string OperationsProperty { get; init; }
    public required string BodyClass { get; init; }
    /// <summary>The verbs to generate, normalized and in the canonical order.</summary>
    public required IReadOnlyList<string> Verbs { get; init; }
    public required string ListPath { get; init; }
    public string? ItemPath => Config.ResourcePathTemplate;
    public required IReadOnlyList<string> ListParams { get; init; }
    /// <summary>The item path's parameters, the id last.</summary>
    public required IReadOnlyList<string> ItemParams { get; init; }
    public required IReadOnlyList<PropertyModel> NewProperties { get; init; }
    public required IReadOnlyList<PropertyModel> SetProperties { get; init; }
    /// <summary>Every body property, for the body class.</summary>
    public required IReadOnlyList<PropertyModel> BodyProperties { get; init; }
    /// <summary>Whether Get takes the spec's declared query parameters rather than OData's.</summary>
    public bool SpecQuery => string.Equals(Config.QueryStyle, Model.QueryStyles.Spec, StringComparison.OrdinalIgnoreCase);
    /// <summary>The list operation's query parameters, and the class holding them (null when there are none).</summary>
    public required IReadOnlyList<QueryModel> ListQuery { get; init; }
    public string? ListQueryClass => SpecQuery && ListQuery.Count > 0 ? Naming.Identifier(Config.Noun) + "ListQuery" : null;
    /// <summary>The get-by-id operation's query parameters, and their class.</summary>
    public required IReadOnlyList<QueryModel> GetQuery { get; init; }
    public string? GetQueryClass => SpecQuery && GetQuery.Count > 0 ? Naming.Identifier(Config.Noun) + "GetQuery" : null;

    public bool IsListOnly => Config.IsListOnly;
    public bool CreatesWithPut => string.Equals(Config.CreateVerb, "Put", StringComparison.OrdinalIgnoreCase);
    /// <summary>The path New sends to, and its parameters.</summary>
    public string CreatePath => CreatesWithPut ? ItemPath! : ListPath;
    public IReadOnlyList<string> CreateParams => CreatesWithPut ? ItemParams : ListParams;
    public string UpdateMethod => string.Equals(Config.UpdateVerb, "Put", StringComparison.OrdinalIgnoreCase) ? "Put" : "Patch";

    private static readonly string[] VerbOrder = ["Get", "New", "Set", "Remove"];
    private static readonly HashSet<string> BodyReserved = ["AdditionalProperties", "IsSet", "ToJson", "EnsureSet", "ToString", "GetHashCode", "Equals", "GetType"];

    /// <summary>A body class's properties: C# names unique within it and clear of its members.</summary>
    internal static List<PropertyModel> BodyModels(IEnumerable<PropertyConfig> properties, string bodyClass)
    {
        var bodyNames = new HashSet<string>(StringComparer.Ordinal) { bodyClass };
        var all = new List<PropertyModel>();
        foreach (var p in properties)
        {
            var csName = Naming.Identifier(p.Param);
            if (BodyReserved.Contains(csName) || !bodyNames.Add(csName))
            {
                csName += "Value";
                while (!bodyNames.Add(csName)) csName += "_";
            }
            all.Add(new PropertyModel(p, csName));
        }
        return all;
    }

    /// <summary>A query class's properties: C# names unique within it and clear of its members.</summary>
    internal static QueryModel QueryModelFor(QueryParameterConfig q, HashSet<string> csNames)
    {
        var cs = Naming.Identifier(q.Param);
        while (!csNames.Add(cs)) cs += "Value";
        return new QueryModel(q, cs);
    }

    internal static HashSet<string> QueryReserved() => new(StringComparer.Ordinal) { "AdditionalParameters", "IsSet", "ToPairs", "Apply", "ToString", "GetHashCode", "Equals", "GetType" };

    /// <summary>
    /// Query parameters as cmdlet parameters: one taken by a path parameter, a common parameter, -APIVersion or an earlier
    /// query parameter is left out with a warning.
    /// </summary>
    private static List<QueryModel> QueryModels(ResourceConfig config, IEnumerable<QueryParameterConfig> parameters, IReadOnlyList<string> pathParams, string operation, List<string> warnings)
    {
        if (!string.Equals(config.QueryStyle, Model.QueryStyles.Spec, StringComparison.OrdinalIgnoreCase)) return [];
        var taken = new HashSet<string>(pathParams, StringComparer.OrdinalIgnoreCase) { "APIVersion" };
        var csNames = QueryReserved();
        var result = new List<QueryModel>();
        foreach (var q in parameters)
        {
            if (Naming.CommonParameters.Contains(q.Param) || !taken.Add(q.Param))
            {
                warnings.Add($"Get-{config.Prefix}{config.Noun}: {operation} query parameter '{q.Name}' would be -{q.Param}, which is taken; left out.");
                continue;
            }
            result.Add(QueryModelFor(q, csNames));
        }
        return result;
    }

    public static ResourceModel Create(ResourceConfig config, string operationsProperty, List<string> warnings)
    {
        var verbs = VerbOrder.Where(v => config.Verbs.Contains(v, StringComparer.OrdinalIgnoreCase)).ToList();
        foreach (var unknown in config.Verbs.Where(v => !VerbOrder.Contains(v, StringComparer.OrdinalIgnoreCase)))
            warnings.Add($"{config.Noun}: unknown verb '{unknown}' skipped.");
        if (config.IsListOnly) verbs = verbs.Where(v => v == "Get").ToList();

        var listPath = config.IsListOnly ? config.ListPathTemplate! : config.EffectiveListPath;
        var listParams = Naming.PathParams(listPath);
        var itemParams = config.IsListOnly
            ? []
            : Naming.PathParams(config.ResourcePathTemplate!).Where(p => p != config.IdParam).Append(config.IdParam!).ToList();

        var bodyClass = Naming.Identifier(config.Noun) + "Body";
        var all = BodyModels(config.Properties, bodyClass);

        IReadOnlyList<PropertyModel> ForCmdlet(IEnumerable<PropertyModel> props, IReadOnlyList<string> pathParams, string verb)
        {
            var taken = new HashSet<string>(pathParams, StringComparer.OrdinalIgnoreCase) { "APIVersion" };
            var result = new List<PropertyModel>();
            foreach (var p in props)
            {
                if (Naming.CommonParameters.Contains(p.Config.Param) || !taken.Add(p.Config.Param))
                {
                    warnings.Add($"{verb}-{config.Prefix}{config.Noun}: property '{p.Config.JsonName}' would be parameter -{p.Config.Param}, which is taken; left out.");
                    continue;
                }
                result.Add(p);
            }
            return result;
        }

        return new ResourceModel
        {
            Config = config,
            OperationsClass = Naming.Identifier(config.Noun) + "Operations",
            OperationsProperty = operationsProperty,
            BodyClass = bodyClass,
            Verbs = verbs,
            ListPath = listPath,
            ListParams = listParams,
            ItemParams = itemParams,
            BodyProperties = all,
            ListQuery = QueryModels(config, config.ListQueryParameters, itemParams.Concat(listParams).ToList(), "list", warnings),
            GetQuery = config.IsListOnly ? [] : QueryModels(config, config.GetQueryParameters, itemParams, "get", warnings),
            NewProperties = verbs.Contains("New") ? ForCmdlet(all, string.Equals(config.CreateVerb, "Put", StringComparison.OrdinalIgnoreCase) ? itemParams : listParams, "New") : [],
            SetProperties = verbs.Contains("Set") ? ForCmdlet(all.Where(p => !p.Config.ExcludeFromSet), itemParams, "Set") : [],
        };
    }
}

/// <summary>
/// One operation cmdlet's generated members: its client method, body and query classes, and its parameters - path
/// parameters first, then query parameters, then the body's. A parameter whose name is taken is left out with a warning.
/// </summary>
public sealed class OperationModel
{
    public required ResourceConfig Config { get; init; }
    public OperationConfig Operation => Config.Operation!;
    /// <summary><c>Invoke-FosTOPdeskIncidentArchive</c>.</summary>
    public required string CmdletName { get; init; }
    /// <summary><c>FosTOPdeskIncidentArchive</c>.</summary>
    public required string Noun { get; init; }
    public required string CommandClass { get; init; }
    /// <summary>The client method: <c>InvokeIncidentArchiveAsync</c>.</summary>
    public required string MethodName { get; init; }
    /// <summary>The body class, for a <see cref="OperationBodies.Properties"/> body.</summary>
    public string? BodyClass { get; init; }
    public string? QueryClass { get; init; }
    public required IReadOnlyList<string> PathParams { get; init; }
    public required IReadOnlyList<QueryModel> Query { get; init; }
    public required IReadOnlyList<PropertyModel> Properties { get; init; }
    public required IReadOnlyList<FormFieldModel> FormFields { get; init; }
    /// <summary>Get, Post, Put, Patch or Delete - <c>HttpMethod.Put</c>.</summary>
    public string HttpMethod => Naming.PascalCase(Operation.Method.ToLowerInvariant());
    public bool HasBody => Operation.Body != OperationBodies.None;

    public static OperationModel Create(ResourceConfig config, string prefix, HashSet<string> methodNames, List<string> warnings)
    {
        var op = config.Operation!;
        var noun = prefix + config.Noun;
        var cmdlet = $"{op.Verb}-{noun}";
        var pathParams = Naming.PathParams(op.PathTemplate);
        var taken = new HashSet<string>(pathParams, StringComparer.OrdinalIgnoreCase) { "APIVersion" };
        if (op.Body is OperationBodies.Json or OperationBodies.Text) taken.Add("Body");
        if (op.Body == OperationBodies.Binary) taken.Add("InFile");
        if (op.AnswersFile) taken.Add("OutFile");
        bool Take(string param, string what)
        {
            if (!Naming.CommonParameters.Contains(param) && taken.Add(param)) return true;
            warnings.Add($"{cmdlet}: {what} would be parameter -{param}, which is taken; left out.");
            return false;
        }

        var spec = string.Equals(config.QueryStyle, Model.QueryStyles.Spec, StringComparison.OrdinalIgnoreCase);
        var queryNames = ResourceModel.QueryReserved();
        var query = spec ? op.QueryParameters.Where(q => Take(q.Param, $"query parameter '{q.Name}'")).Select(q => ResourceModel.QueryModelFor(q, queryNames)).ToList() : [];
        var bodyClass = op.Body == OperationBodies.Properties ? Naming.Identifier(op.Verb + config.Noun) + "Body" : null;
        var properties = bodyClass is null ? [] : ResourceModel.BodyModels(config.Properties.Where(p => Take(p.Param, $"property '{p.JsonName}'")), bodyClass);
        var fields = op.Body == OperationBodies.Multipart
            ? op.FormFields.Where(f => Take(f.Param, $"form field '{f.Name}'")).Select(f => new FormFieldModel(f, Naming.Identifier(f.Param))).ToList()
            : [];

        // The client method: the verb and the noun without its engine, InvokeIncidentArchiveAsync.
        var bare = config.Noun.Length > config.Engine.Length && config.Noun.StartsWith(config.Engine, StringComparison.Ordinal) && char.IsUpper(config.Noun[config.Engine.Length])
            ? config.Noun[config.Engine.Length..] : config.Noun;
        var method = Naming.Identifier(op.Verb + bare) + "Async";
        while (!methodNames.Add(method)) method = method[..^"Async".Length] + "_Async";

        return new OperationModel
        {
            Config = config,
            CmdletName = cmdlet,
            Noun = noun,
            CommandClass = Naming.Identifier(op.Verb + noun) + "Command",
            MethodName = method,
            BodyClass = bodyClass,
            QueryClass = query.Count > 0 ? Naming.Identifier(op.Verb + config.Noun) + "Query" : null,
            PathParams = pathParams,
            Query = query,
            Properties = properties,
            FormFields = fields,
        };
    }
}

/// <summary>A multipart form field and its cmdlet parameter: a file's path (or paths), or a value.</summary>
public sealed record FormFieldModel(FormFieldConfig Config, string ParameterName)
{
    public string ParameterType => Config.File ? (Config.Multiple ? "string[]?" : "string?") : Config.Type switch
    {
        PropertyTypes.Bool => "SwitchParameter",
        PropertyTypes.Int => "int",
        PropertyTypes.Long => "long",
        PropertyTypes.Decimal => "decimal",
        _ => "string?",
    };

    /// <summary>The bound parameter's value as the form sends it.</summary>
    public string ValueFrom(string property) => Config.Type switch
    {
        PropertyTypes.Bool => $"({property}.IsPresent ? \"true\" : \"false\")",
        PropertyTypes.String => $"{property} ?? \"\"",
        _ => $"FormValue({property})",
    };
}

/// <summary>A declared query parameter and its C# and PowerShell types.</summary>
public sealed record QueryModel(QueryParameterConfig Config, string CSharpName)
{
    /// <summary>The query class property's type.</summary>
    public string ClientType => Config.Type switch
    {
        PropertyTypes.Bool => "bool?",
        PropertyTypes.Int => "int?",
        PropertyTypes.Long => "long?",
        PropertyTypes.Decimal => "decimal?",
        PropertyTypes.Array => "IReadOnlyList<string>?",
        PropertyTypes.Json => "JsonNode?",
        _ => "string?",
    };

    /// <summary>The cmdlet parameter's type: a boolean is a switch.</summary>
    public string ParameterType => Config.Type switch
    {
        PropertyTypes.Bool => "SwitchParameter",
        PropertyTypes.Int => "int",
        PropertyTypes.Long => "long",
        PropertyTypes.Decimal => "decimal",
        PropertyTypes.Array => "string[]?",
        PropertyTypes.Json => "object?",
        _ => "string?",
    };

    /// <summary>The cmdlet property's value as the query class takes it.</summary>
    public string ValueFrom(string property) => Config.Type switch
    {
        PropertyTypes.Bool => $"{property}.IsPresent",
        PropertyTypes.Json => $"base.ToJson({property})",
        _ => property,
    };
}

/// <summary>A body property and its C# and PowerShell types.</summary>
public sealed record PropertyModel(PropertyConfig Config, string CSharpName)
{
    public bool IsJson => Config.Type is PropertyTypes.Hashtable or PropertyTypes.Array;

    /// <summary>The body class property's type.</summary>
    public string BodyType => Config.Type switch
    {
        PropertyTypes.Bool => "bool?",
        PropertyTypes.Int => "int?",
        PropertyTypes.Long => "long?",
        PropertyTypes.Decimal => "decimal?",
        PropertyTypes.Hashtable or PropertyTypes.Array => "JsonNode?",
        _ => "string?",
    };

    /// <summary>The cmdlet parameter's type.</summary>
    public string ParameterType => Config.Type switch
    {
        PropertyTypes.Bool => "bool",
        PropertyTypes.Int => "int",
        PropertyTypes.Long => "long",
        PropertyTypes.Decimal => "decimal",
        PropertyTypes.Hashtable => "System.Collections.Hashtable?",
        PropertyTypes.Array => "object[]?",
        _ => "string?",
    };
}
