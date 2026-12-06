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
        if (m.Operations.Count > 0) w.Line($"Operations = new {m.OperationsClass}(this);");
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
        w.Line("internal FosRestRequest Request(string engine, HttpMethod method, string resource, string? apiVersion, object? body = null, string? offsetParameter = null, string? contentType = null) =>");
        w.Line("    new() { Engine = engine, Method = method, Resource = resource, ApiVersion = apiVersion, Body = body, OffsetParameter = offsetParameter, ContentType = contentType ?? \"application/json\" };");

        foreach (var r in m.Resources)
        {
            w.Line().Doc($"{Naming.XmlDoc(r.Config.Noun)}: <c>{Naming.XmlDoc(r.ItemPath ?? r.ListPath)}</c>.");
            w.Line($"public {r.OperationsClass} {r.OperationsProperty} {{ get; }}");
        }
        if (m.Operations.Count > 0)
        {
            w.Line().Doc($"Everything else the API does, one request a method: {m.Operations.Count} operation(s) - actions, uploads, links.");
            w.Line($"public {m.OperationsClass} Operations {{ get; }}");
        }
        w.Close();
        return w.ToString();
    }

    /// <summary>The operations class itself; each operation adds its method to it from a file of its own.</summary>
    public static string OperationsRoot(ModuleModel m)
    {
        var w = new CodeWriter();
        w.Line(CodeWriter.Header).Line("using FosRest.Engine;").Line().Line($"namespace {m.ClientNamespace};").Line();
        w.Doc($"The {Naming.XmlDoc(m.ModuleName)} operations that aren't a resource's list, get, create, update or delete: <c>client.Operations</c>. Each sends one request and returns its answer.");
        w.Open($"public sealed partial class {m.OperationsClass}");
        w.Line($"private readonly {m.ClientClass} _client;").Line();
        w.Line($"internal {m.OperationsClass}({m.ClientClass} client) => _client = client;");
        w.Close();
        return w.ToString();
    }

    /// <summary>One operation's method on the operations class, with its body and query classes.</summary>
    public static string Operation(ModuleModel m, OperationModel o)
    {
        var c = o.Config;
        var op = o.Operation;
        var w = new CodeWriter();
        w.Line(CodeWriter.Header).Line("using System.Text.Json.Nodes;").Line("using FosRest.Engine;").Line().Line($"namespace {m.ClientNamespace};").Line();

        w.Open($"public sealed partial class {m.OperationsClass}");
        var summary = c.Docs?.GetValueOrDefault("Operation") is { } text ? Markdown.FirstSentence(text) : null;
        w.Doc($"{(summary is null ? "" : Naming.XmlDoc(summary) + " ")}<c>{op.Method} {Naming.XmlDoc(op.PathTemplate)}</c> ({Naming.XmlDoc(o.CmdletName)}).");
        if (c.Docs?.GetValueOrDefault("Operation") is { } docs && Markdown.Paragraphs(docs).ToList() is { Count: > 0 } paragraphs)
        {
            w.Line("/// <remarks>");
            foreach (var paragraph in paragraphs) w.Line($"/// <para>{Naming.XmlDoc(paragraph)}</para>");
            w.Line("/// </remarks>");
        }
        var args = string.Concat(o.PathParams.Select(p => $"string {Naming.CamelIdentifier(p)}, "));
        var bodyType = op.Body switch
        {
            OperationBodies.Properties => o.BodyClass,
            OperationBodies.Json => "JsonNode",
            OperationBodies.Multipart => "FosRestMultipartBody",
            _ => null,
        };
        var bodyArg = bodyType is null ? "" : op.BodyRequired ? $"{bodyType} body, " : $"{bodyType}? body = null, ";
        var queryArg = o.QueryClass is null ? "" : $"{o.QueryClass}? query = null, ";
        var version = Naming.Literal(string.IsNullOrEmpty(c.ApiVersion) ? null : c.ApiVersion);
        w.Open($"public Task<JsonNode?> {o.MethodName}({args}{bodyArg}{queryArg}string? apiVersion = {version}, CancellationToken cancellationToken = default)");
        foreach (var p in o.PathParams) w.Line($"ArgumentException.ThrowIfNullOrEmpty({Naming.CamelIdentifier(p)});");
        if (bodyType is not null && op.BodyRequired) w.Line("ArgumentNullException.ThrowIfNull(body);");
        var path = CodeWriter.PathExpression(op.PathTemplate, Naming.CamelIdentifier);
        w.Line($"var resource = {(o.QueryClass is null ? path : $"FosRestQuery.Apply(query, {path})")};");
        var body = op.Body switch
        {
            OperationBodies.Properties => op.BodyRequired ? "body.ToJson()" : "body?.ToJson()",
            OperationBodies.None => "null",
            _ => "body",
        };
        var contentType = op.ContentType is { } ct ? $", contentType: {Naming.Literal(ct)}" : "";
        w.Line($"var request = _client.Request({Naming.Literal(c.Engine)}, HttpMethod.{o.HttpMethod}, resource, apiVersion, {body}{contentType});");
        w.Line("return _client.Context.Client.SendAsync(request, _client.Host, cancellationToken);");
        w.Close();
        w.Close();

        if (o.BodyClass is not null) BodyClass(w, o.BodyClass, o.Properties, $"The request body of {Naming.XmlDoc(o.CmdletName)}. Only the properties set are sent.");
        QueryClass(w, o.QueryClass, o.Query, $"The query parameters of {Naming.XmlDoc(o.CmdletName)}.");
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
            BodyClass(w, r.BodyClass, r.BodyProperties, $"The request body for creating or updating a {Naming.XmlDoc(c.Noun)}. Only the properties set are sent.");
        QueryClass(w, r.ListQueryClass, r.ListQuery, $"The query parameters of listing {Naming.XmlDoc(c.Noun)} resources.");
        QueryClass(w, r.GetQueryClass, r.GetQuery, $"The query parameters of getting one {Naming.XmlDoc(c.Noun)}.");
        return w.ToString();
    }

    /// <summary>A body class: one property per body field, sending only the ones set.</summary>
    private static void BodyClass(CodeWriter w, string bodyClass, IReadOnlyList<PropertyModel> properties, string summary)
    {
        w.Line().Doc(summary);
        w.Open($"public sealed partial class {bodyClass} : FosRestBody");
        foreach (var p in properties)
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

    private static void QueryClass(CodeWriter w, string? queryClass, IReadOnlyList<QueryModel> parameters, string summary)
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
