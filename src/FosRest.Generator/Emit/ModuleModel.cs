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
    /// <summary>Engines the module's resources call, in first-use order.</summary>
    public required IReadOnlyList<string> Engines { get; init; }
    /// <summary>Engine definitions the module registers on import (custom engines; built-ins need none).</summary>
    public required IReadOnlyList<FosRest.Engine.EngineConfig> EngineDefinitions { get; init; }
    public required ProductDefinition Product { get; init; }
    /// <summary>What emitting skipped or renamed.</summary>
    public List<string> Warnings { get; } = [];

    public Guid ModuleGuid => new(MD5.HashData(Encoding.UTF8.GetBytes("FosRest:" + ModuleName)));

    /// <summary>Every cmdlet the module exports.</summary>
    public IEnumerable<string> CmdletNames =>
        Resources.SelectMany(r => r.Verbs.Select(v => $"{v}-{Prefix}{r.Config.Noun}"))
            .Concat(Engines.SelectMany(e => new[] { $"Connect-{Prefix}{e}", $"Disconnect-{Prefix}{e}", $"Invoke-{Prefix}{e}Request" }))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase);

    public static ModuleModel Create(ProductDefinition product, string moduleName, IReadOnlyList<ResourceConfig> configs)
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
        foreach (var c in configs)
        {
            if (byNoun.ContainsKey(c.Noun)) warnings.Add($"{moduleName}: noun '{c.Noun}' appears more than once; the last definition is used.");
            byNoun[c.Noun] = c;
        }

        var engines = byNoun.Values.Select(c => c.Engine).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var memberNames = new HashSet<string>(["Context", "Host", "EngineDefinitions", "RegisterEngines", "EngineConfigFor", "Request"], StringComparer.Ordinal);
        var resources = new List<ResourceModel>();
        foreach (var config in byNoun.Values)
        {
            var property = Naming.Identifier(config.Noun.Length > config.Engine.Length && config.Noun.StartsWith(config.Engine, StringComparison.Ordinal)
                ? config.Noun[config.Engine.Length..]
                : config.Noun);
            if (!char.IsUpper(property[0]) || !memberNames.Add(property))
            {
                property = Naming.Identifier(config.Noun);
                if (!memberNames.Add(property)) property += "Operations";
                memberNames.Add(property);
            }
            resources.Add(ResourceModel.Create(config, property, warnings));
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
            Engines = engines,
            EngineDefinitions = product.Engine.Definition is { } d && engines.Contains(d.Name, StringComparer.OrdinalIgnoreCase) ? [d] : [],
            Product = product,
        };
        model.Warnings.AddRange(warnings);
        foreach (var e in engines.Where(e => !FosRest.Engine.BuiltInEngines.IsBuiltIn(e) && !model.EngineDefinitions.Any(d => string.Equals(d.Name, e, StringComparison.OrdinalIgnoreCase))))
            model.Warnings.Add($"{moduleName}: engine '{e}' is neither built in nor defined by the product; register it before using the module.");
        return model;
    }
}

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

    /// <summary>
    /// Query parameters as cmdlet parameters: one taken by a path parameter, a common parameter, -APIVersion or an earlier
    /// query parameter is left out with a warning.
    /// </summary>
    private static List<QueryModel> QueryModels(ResourceConfig config, IEnumerable<QueryParameterConfig> parameters, IReadOnlyList<string> pathParams, string operation, List<string> warnings)
    {
        if (!string.Equals(config.QueryStyle, Model.QueryStyles.Spec, StringComparison.OrdinalIgnoreCase)) return [];
        var taken = new HashSet<string>(pathParams, StringComparer.OrdinalIgnoreCase) { "APIVersion" };
        var csNames = new HashSet<string>(StringComparer.Ordinal) { "AdditionalParameters", "IsSet", "ToPairs", "Apply", "ToString", "GetHashCode", "Equals", "GetType" };
        var result = new List<QueryModel>();
        foreach (var q in parameters)
        {
            if (Naming.CommonParameters.Contains(q.Param) || !taken.Add(q.Param))
            {
                warnings.Add($"Get-{config.Prefix}{config.Noun}: {operation} query parameter '{q.Name}' would be -{q.Param}, which is taken; left out.");
                continue;
            }
            var cs = Naming.Identifier(q.Param);
            while (!csNames.Add(cs)) cs += "Value";
            result.Add(new QueryModel(q, cs));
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
        var bodyNames = new HashSet<string>(StringComparer.Ordinal) { bodyClass };
        var all = new List<PropertyModel>();
        foreach (var p in config.Properties)
        {
            var csName = Naming.Identifier(p.Param);
            if (BodyReserved.Contains(csName) || !bodyNames.Add(csName))
            {
                csName += "Value";
                while (!bodyNames.Add(csName)) csName += "_";
            }
            all.Add(new PropertyModel(p, csName));
        }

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

/// <summary>A body property and its C# and PowerShell types.</summary>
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
        _ => "string?",
    };

    /// <summary>The cmdlet property's value as the query class takes it.</summary>
    public string ValueFrom(string property) => Config.Type == PropertyTypes.Bool ? $"{property}.IsPresent" : property;
}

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
