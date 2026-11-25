using FosRest.Generator.Model;

namespace FosRest.Generator.Emit;

/// <summary>
/// The .NET client library: a client class with one operations property per resource
/// (<c>client.User.ListAsync()</c>), and a typed body class per resource that sends only what was set.
/// Results are JSON (<see cref="System.Text.Json.Nodes.JsonNode"/>).
/// </summary>
internal static class ClientEmitter
{
    public static string Client(ModuleModel m)
    {
        var w = new CodeWriter();
        w.Line(CodeWriter.Header).Line("using FosRest.Engine;").Line().Line($"namespace {m.ClientNamespace};").Line();
        w.Doc($"Client for {Naming.XmlDoc(m.ModuleName)}: {m.Resources.Count} resource(s) on engine(s) {Naming.XmlDoc(string.Join(", ", m.Engines))}.");
        w.Open($"public sealed partial class {m.ClientClass}");

        w.Doc("Creates a client. Without a context it uses the process-wide one, where sessions from Connect cmdlets and other clients live.");
        w.Open($"public {m.ClientClass}(FosRestContext? context = null, IFosRestHost? host = null)");
        w.Line("Context = context ?? FosRestContext.Default;").Line("Host = host;").Line("RegisterEngines(Context, replace: false);");
        foreach (var r in m.Resources) w.Line($"{r.OperationsProperty} = new {r.OperationsClass}(this);");
        w.Close().Line();

        w.Line("public FosRestContext Context { get; }")
         .Doc("Where verbose, warning and sign-in messages go; null for the context's default.")
         .Line("public IFosRestHost? Host { get; }").Line();

        w.Doc("The engines this client registers: custom engine definitions only, built-in engines need none.");
        w.Line("public static IReadOnlyList<EngineConfig> EngineDefinitions { get; } =");
        w.Line("[");
        foreach (var e in m.EngineDefinitions) w.Line("    " + EngineInitializer(e) + ",");
        w.Line("];").Line();

        w.Doc("Registers this client's engines in a context - replacing a same-named registration, or leaving it.");
        w.Open("public static void RegisterEngines(FosRestContext context, bool replace)");
        w.Open("foreach (var engine in EngineDefinitions)");
        w.Line("if (replace) context.Engines.Register(engine);").Line("else context.Engines.TryRegister(engine);");
        w.Close().Close().Line();

        w.Line("internal EngineConfig EngineConfigFor(string engine) => Context.Engines.Get(engine);").Line();
        w.Line("internal FosRestRequest Request(string engine, HttpMethod method, string resource, string? apiVersion, object? body = null, string? offsetParameter = null) =>");
        w.Line("    new() { Engine = engine, Method = method, Resource = resource, ApiVersion = apiVersion, Body = body, OffsetParameter = offsetParameter };");

        foreach (var r in m.Resources)
        {
            w.Line().Doc($"{Naming.XmlDoc(r.Config.Noun)}: <c>{Naming.XmlDoc(r.ItemPath ?? r.ListPath)}</c>.");
            w.Line($"public {r.OperationsClass} {r.OperationsProperty} {{ get; }}");
        }
        w.Close();
        return w.ToString();
    }

    public static string Resource(ModuleModel m, ResourceModel r)
    {
        var c = r.Config;
        var w = new CodeWriter();
        w.Line(CodeWriter.Header).Line("using System.Text.Json.Nodes;").Line("using FosRest.Engine;").Line().Line($"namespace {m.ClientNamespace};").Line();

        w.Doc($"The {Naming.XmlDoc(c.Noun)} resource: <c>{Naming.XmlDoc(r.ListPath)}</c>{(r.ItemPath is null ? " (list only)" : $", <c>{Naming.XmlDoc(r.ItemPath)}</c>")}.");
        w.Open($"public sealed partial class {r.OperationsClass}");
        w.Line($"public const string Engine = {Naming.Literal(c.Engine)};");
        w.Doc("The API version calls use when given none.");
        w.Line($"public const string? DefaultApiVersion = {Naming.Literal(string.IsNullOrEmpty(c.ApiVersion) ? null : c.ApiVersion)};").Line();
        w.Line($"private readonly {m.ClientClass} _client;").Line();
        w.Line($"internal {r.OperationsClass}({m.ClientClass} client) => _client = client;");

        string Args(IEnumerable<string> pathParams) => string.Concat(pathParams.Select(p => $"string {Naming.CamelIdentifier(p)}, "));
        string Path(string template) => CodeWriter.PathExpression(template, Naming.CamelIdentifier);
        void Checks(IEnumerable<string> pathParams)
        {
            foreach (var p in pathParams) w.Line($"ArgumentException.ThrowIfNullOrEmpty({Naming.CamelIdentifier(p)});");
        }
        // The spec's own words for an operation, cleaned up as in the cmdlet help.
        static void SpecRemarks(CodeWriter w, ResourceConfig c, string key)
        {
            if (c.Docs?.GetValueOrDefault(key) is not { } text || Markdown.Paragraphs(text).ToList() is not { Count: > 0 } paragraphs) return;
            w.Line("/// <remarks>");
            foreach (var paragraph in paragraphs) w.Line($"/// <para>{Naming.XmlDoc(paragraph)}</para>");
            w.Line("/// </remarks>");
        }
        const string Tail = "string? apiVersion = DefaultApiVersion, CancellationToken cancellationToken = default";

        if (r.Verbs.Contains("Get"))
        {
            w.Line().Doc($"Lists {Naming.XmlDoc(c.Noun)} resources, following every page."); SpecRemarks(w, c, "List");
            w.Open($"public IAsyncEnumerable<JsonNode?> ListAsync({Args(r.ListParams)}{QueryArg(r, r.ListQueryClass)}{Tail})");
            Checks(r.ListParams);
            w.Line($"var resource = {ApplyQuery(r, r.ListQueryClass, Path(r.ListPath))};");
            var offset = c.OffsetParameter is { } o ? $", offsetParameter: {Naming.Literal(o)}" : "";
            w.Line($"return _client.Context.Client.StreamAsync(_client.Request(Engine, HttpMethod.Get, resource, apiVersion{offset}), _client.Host, cancellationToken);");
            w.Close();

            if (!r.IsListOnly)
            {
                w.Line().Doc($"Gets one {Naming.XmlDoc(c.Noun)}."); SpecRemarks(w, c, "Get");
                w.Open($"public Task<JsonNode?> GetAsync({Args(r.ItemParams)}{QueryArg(r, r.GetQueryClass)}{Tail})");
                Checks(r.ItemParams);
                w.Line($"var resource = {ApplyQuery(r, r.GetQueryClass, Path(r.ItemPath!))};");
                w.Line("return _client.Context.Client.SendAsync(_client.Request(Engine, HttpMethod.Get, resource, apiVersion), _client.Host, cancellationToken);");
                w.Close();
            }
        }

        if (r.Verbs.Contains("New"))
        {
            var required = c.Properties.Where(p => p.RequiredForNew).Select(p => Naming.Literal(p.JsonName)).ToList();
            w.Line().Doc($"Creates a {Naming.XmlDoc(c.Noun)} ({(r.CreatesWithPut ? "PUT to its item path" : "POST to the collection")})."); SpecRemarks(w, c, "New");
            w.Open($"public Task<JsonNode?> CreateAsync({Args(r.CreateParams)}{r.BodyClass} body, {Tail})");
            Checks(r.CreateParams);
            w.Line("ArgumentNullException.ThrowIfNull(body);");
            if (required.Count > 0) w.Line($"body.EnsureSet({string.Join(", ", required)});");
            w.Line($"var request = _client.Request(Engine, HttpMethod.{(r.CreatesWithPut ? "Put" : "Post")}, {Path(r.CreatePath)}, apiVersion, body.ToJson());");
            w.Line("return _client.Context.Client.SendAsync(request, _client.Host, cancellationToken);");
            w.Close();
        }

        if (r.Verbs.Contains("Set"))
        {
            w.Line().Doc($"Updates a {Naming.XmlDoc(c.Noun)} ({r.UpdateMethod.ToUpperInvariant()}); only the body's set fields are sent."); SpecRemarks(w, c, "Set");
            w.Open($"public Task<JsonNode?> UpdateAsync({Args(r.ItemParams)}{r.BodyClass} body, {Tail})");
            Checks(r.ItemParams);
            w.Line("ArgumentNullException.ThrowIfNull(body);");
            w.Line($"var request = _client.Request(Engine, HttpMethod.{r.UpdateMethod}, {Path(r.ItemPath!)}, apiVersion, body.ToJson());");
            w.Line("return _client.Context.Client.SendAsync(request, _client.Host, cancellationToken);");
            w.Close();
        }

        if (r.Verbs.Contains("Remove"))
        {
            w.Line().Doc($"Deletes a {Naming.XmlDoc(c.Noun)}."); SpecRemarks(w, c, "Remove");
            w.Open($"public Task DeleteAsync({Args(r.ItemParams)}{Tail})");
            Checks(r.ItemParams);
            w.Line($"return _client.Context.Client.SendAsync(_client.Request(Engine, HttpMethod.Delete, {Path(r.ItemPath!)}, apiVersion), _client.Host, cancellationToken);");
            w.Close();
        }
        w.Close();

        if (r.Verbs.Contains("New") || r.Verbs.Contains("Set"))
        {
            w.Line().Doc($"The request body for creating or updating a {Naming.XmlDoc(c.Noun)}. Only the properties set are sent.");
            w.Open($"public sealed partial class {r.BodyClass} : FosRestBody");
            foreach (var p in r.BodyProperties)
            {
                var name = Naming.Literal(p.Config.JsonName);
                var getter = p.Config.Type switch
                {
                    PropertyTypes.Hashtable or PropertyTypes.Array => $"GetNode({name})",
                    PropertyTypes.Bool => $"GetStruct<bool>({name})",
                    PropertyTypes.Int => $"GetStruct<int>({name})",
                    PropertyTypes.Long => $"GetStruct<long>({name})",
                    PropertyTypes.Decimal => $"GetStruct<decimal>({name})",
                    _ => $"GetString({name})",
                };
                var setter = p.IsJson ? $"SetNode({name}, value)" : $"SetValue({name}, value)";
                w.Doc($"<c>{Naming.XmlDoc(p.Config.JsonName)}</c>{(p.Config.Description is { } d ? ": " + Naming.XmlDoc(Markdown.OneLine(d)) : "")}");
                w.Line($"public {p.BodyType} {p.CSharpName} {{ get => {getter}; set => {setter}; }}");
            }
            w.Close();
        }
        QueryClass(w, r, r.ListQueryClass, r.ListQuery, $"The query parameters of listing {Naming.XmlDoc(c.Noun)} resources.");
        QueryClass(w, r, r.GetQueryClass, r.GetQuery, $"The query parameters of getting one {Naming.XmlDoc(c.Noun)}.");
        return w.ToString();
    }

    /// <summary>
    /// An engine definition as a C# object initializer with only its non-default settings - no JSON parsing at run
    /// time, so a trimmed or AOT-compiled app keeps working.
    /// </summary>
    internal static string EngineInitializer(FosRest.Engine.EngineConfig engine)
    {
        var defaults = new FosRest.Engine.EngineConfig { Name = "", BaseUrl = "" };
        var parts = new List<string>();
        foreach (var p in typeof(FosRest.Engine.EngineConfig).GetProperties().Where(p => p.CanWrite && p.GetIndexParameters().Length == 0).OrderBy(p => p.MetadataToken))
        {
            var value = p.GetValue(engine);
            var standard = p.GetValue(defaults);
            var literal = value switch
            {
                null => null,
                string s => Naming.Literal(s),
                bool b => b ? "true" : "false",
                int i => i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Enum en => $"global::{en.GetType().FullName}.{en}",
                IEnumerable<string> list => "[" + string.Join(", ", list.Select(Naming.Literal)) + "]",
                _ => throw new NotSupportedException($"EngineConfig.{p.Name} of type {p.PropertyType.Name} can't be emitted."),
            };
            var same = value is IEnumerable<string> a && standard is IEnumerable<string> b2 ? a.SequenceEqual(b2) : Equals(value, standard);
            if (literal is not null && (p.Name is "Name" or "BaseUrl" || !same)) parts.Add($"{p.Name} = {literal}");
        }
        return "new global::FosRest.Engine.EngineConfig { " + string.Join(", ", parts) + " }";
    }

    /// <summary>The query argument of a list or get method: the generated query class, OData's, or none.</summary>
    private static string QueryArg(ResourceModel r, string? queryClass) =>
        !r.SpecQuery ? "ODataQuery? query = null, " : queryClass is null ? "" : $"{queryClass}? query = null, ";

    private static string ApplyQuery(ResourceModel r, string? queryClass, string path) =>
        !r.SpecQuery ? $"ODataQuery.Apply(query, {path}, _client.EngineConfigFor(Engine))"
        : queryClass is null ? path
        : $"FosRestQuery.Apply(query, {path})";

    private static void QueryClass(CodeWriter w, ResourceModel r, string? queryClass, IReadOnlyList<QueryModel> parameters, string summary)
    {
        if (queryClass is null) return;
        w.Line().Doc(summary + " Only the properties set are sent.");
        w.Open($"public sealed partial class {queryClass} : FosRestQuery");
        foreach (var q in parameters)
        {
            var name = Naming.Literal(q.Config.Name);
            var getter = q.Config.Type switch
            {
                PropertyTypes.Bool => $"GetValue<bool?>({name})",
                PropertyTypes.Int => $"GetValue<int?>({name})",
                PropertyTypes.Long => $"GetValue<long?>({name})",
                PropertyTypes.Decimal => $"GetValue<decimal?>({name})",
                PropertyTypes.Array => $"GetValue<IReadOnlyList<string>>({name})",
                _ => $"GetValue<string>({name})",
            };
            var explode = q.Config.Type == PropertyTypes.Array && q.Config.Explode ? ", explode: true" : "";
            w.Doc($"<c>{Naming.XmlDoc(q.Config.Name)}</c>{(q.Config.Description is { } d ? ": " + Naming.XmlDoc(Markdown.OneLine(d)) : "")}");
            w.Line($"public {q.ClientType} {q.CSharpName} {{ get => {getter}; set => SetValue({name}, value{explode}); }}");
        }
        w.Close();
    }
}
