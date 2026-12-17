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
        w.Open($"public sealed partial class {m.ClientClass} : IFosRestClient<{m.ClientClass}>");

        w.Doc("Creates a client. Without a context it uses the process-wide one, where sessions from Connect cmdlets and other clients live.");
        w.Open($"public {m.ClientClass}(FosRestContext? context = null, IFosRestHost? host = null)");
        w.Line("Context = context ?? FosRestContext.Default;").Line("Host = host;").Line("RegisterEngines(Context, replace: false);");
        foreach (var r in m.Resources) w.Line($"{r.OperationsProperty} = new {r.OperationsClass}(this);");
        if (m.Operations.Count > 0) w.Line($"Operations = new {m.OperationsClass}(this);");
        w.Close().Line();

        w.Doc("A client calling through <paramref name=\"context\"/>: what dependency injection makes one per connection with.");
        w.Line($"public static {m.ClientClass} Create(FosRestContext context, IFosRestHost? host = null) => new(context ?? throw new ArgumentNullException(nameof(context)), host);").Line();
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
        w.Line("internal FosRestRequest Request(string engine, HttpMethod method, string resource, string? apiVersion, object? body = null, string? offsetParameter = null, string? contentType = null,");
        w.Line("    FosRestQuery? query = null, string? rpcMethod = null, System.Text.Json.Nodes.JsonObject? fixedParameters = null) =>");
        w.Line("    new() { Engine = engine, Method = method, Resource = resource, ApiVersion = apiVersion, Body = body, OffsetParameter = offsetParameter, ContentType = contentType ?? \"application/json\",");
        w.Line("        Query = query, RpcMethod = rpcMethod, FixedParameters = fixedParameters };");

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

    // A path parameter's C# name. The methods' own names (the request's resource, its query and body, the API version,
    // the token) win: a path parameter called resource or query gets a suffix (Graph beta's scopedForResource(resource=)).
    private static readonly HashSet<string> MethodNames = ["resource", "request", "query", "body", "apiVersion", "cancellationToken"];
    internal static string Param(string name) => Naming.CamelIdentifier(name) is var id && MethodNames.Contains(id) ? id + "Value" : id;

    /// <summary>One operation's method on the operations class, with its body and query classes.</summary>
    public static string Operation(ModuleModel m, OperationModel o)
    {
        var c = o.Config;
        var op = o.Operation;
        var w = new CodeWriter();
        w.Line(CodeWriter.Header).Line("using System.Text.Json.Nodes;").Line("using FosRest.Engine;").Line().Line($"namespace {m.ClientNamespace};").Line();

        w.Open($"public sealed partial class {m.OperationsClass}");
        var summary = c.Docs?.GetValueOrDefault("Operation") is { } text ? Markdown.FirstSentence(text) : null;
        var doc = $"{(summary is null ? "" : Naming.XmlDoc(summary) + " ")}<c>{op.Method} {Naming.XmlDoc(op.PathTemplate)}</c> ({Naming.XmlDoc(o.CmdletName)}).";
        void Remarks()
        {
            if (c.Docs?.GetValueOrDefault("Operation") is not { } docs || Markdown.Paragraphs(docs).ToList() is not { Count: > 0 } paragraphs) return;
            w.Line("/// <remarks>");
            foreach (var paragraph in paragraphs) w.Line($"/// <para>{Naming.XmlDoc(paragraph)}</para>");
            w.Line("/// </remarks>");
        }
        var optional = c.OptionalPrefix;
        var args = string.Concat(o.PathParams.Select(p => $"string{(p == optional?.Param ? "?" : "")} {Param(p)}, "));
        var bodyType = op.Body switch
        {
            OperationBodies.Properties => o.BodyClass,
            OperationBodies.Json => "JsonNode",
            OperationBodies.Multipart => "FosRestMultipartBody",
            OperationBodies.Text => "string",
            OperationBodies.Binary => "Stream",
            _ => null,
        };
        var bodyArg = bodyType is null ? "" : op.BodyRequired ? $"{bodyType} body, " : $"{bodyType}? body = null, ";
        var queryArg = o.QueryClass is null ? "" : $"{o.QueryClass}? query = null, ";
        var version = Naming.Literal(string.IsNullOrEmpty(c.ApiVersion) ? null : c.ApiVersion);
        var parameters = $"{args}{bodyArg}{queryArg}string? apiVersion = {version}, CancellationToken cancellationToken = default";
        var method = o.MethodName;
        if (m.Result(c, "Operation") is { } typed)
        {
            method = m.JsonMethodName(o);
            var arguments = string.Concat(o.PathParams.Select(p => Param(p) + ", ")) + (bodyType is null ? "" : "body, ") + (o.QueryClass is null ? "" : "query, ") + "apiVersion, cancellationToken";
            w.Doc($"{doc} As <see cref=\"{m.ModelsNamespace}.{typed.Model}\"/>{(typed.Type.Contains("List<") ? "s" : "")}; <c>{method}</c> has the answer as JSON."); Remarks();
            w.Line($"public Task<{typed.Type}?> {o.MethodName}({parameters}) => FosRestModels.ToModelAsync({method}({arguments}), {typed.TypeInfo});").Line();
            doc += " The answer as JSON, whatever its shape.";
        }
        if (op.AnswersFile) doc += " The answer is a file: its bytes, content type and suggested name; null for a tolerated 404.";
        w.Doc(doc); Remarks();
        w.Open($"public Task<{(op.AnswersFile ? "FosRestDownload" : "JsonNode")}?> {method}({parameters})");
        foreach (var p in o.PathParams.Where(p => p != optional?.Param)) w.Line($"ArgumentException.ThrowIfNullOrEmpty({Param(p)});");
        if (bodyType is not null && op.BodyRequired) w.Line("ArgumentNullException.ThrowIfNull(body);");
        var path = PathOf(op.PathTemplate, optional);
        w.Line($"var resource = {(o.QueryClass is null ? path : $"FosRestQuery.Apply(query, {path})")};");
        var body = op.Body switch
        {
            OperationBodies.Properties => op.BodyRequired ? "body.ToJson()" : "body?.ToJson()",
            OperationBodies.None => "null",
            _ => "body",
        };
        var contentType = op.ContentType is { } ct ? $", contentType: {Naming.Literal(ct)}" : "";
        var carried = (o.QueryClass is null ? "" : ", query: query") + (op.RpcMethod is { } rpc ? $", rpcMethod: {Naming.Literal(rpc)}" : "") + Fixed(c);
        w.Line($"var request = _client.Request({Naming.Literal(c.Engine)}, HttpMethod.{o.HttpMethod}, resource, apiVersion, {body}{contentType}{carried});");
        w.Line($"return _client.Context.Client.{(op.AnswersFile ? "DownloadAsync" : "SendAsync")}(request, _client.Host, cancellationToken);");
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

        // A parameter an optional prefix makes optional may be null: the path is then the one without it.
        var optional = c.OptionalPrefix;
        string Args(IEnumerable<string> pathParams) => string.Concat(pathParams.Select(p => $"string{(p == optional?.Param ? "?" : "")} {Param(p)}, "));
        string Path(string template) => PathOf(template, optional);
        void Checks(IEnumerable<string> pathParams)
        {
            foreach (var p in pathParams.Where(p => p != optional?.Param)) w.Line($"ArgumentException.ThrowIfNullOrEmpty({Param(p)});");
        }
        // A JSON-RPC engine sends the query as params fields, typed: the request carries it.
        string QueryOf(string? queryClass) => r.SpecQuery && queryClass is not null ? ", query: query" : "";
        // The spec's own words for an operation, cleaned up as in the cmdlet help.
        static void SpecRemarks(CodeWriter w, ResourceConfig c, string key)
        {
            if (c.Docs?.GetValueOrDefault(key) is not { } text || Markdown.Paragraphs(text).ToList() is not { Count: > 0 } paragraphs) return;
            w.Line("/// <remarks>");
            foreach (var paragraph in paragraphs) w.Line($"/// <para>{Naming.XmlDoc(paragraph)}</para>");
            w.Line("/// </remarks>");
        }
        const string Tail = "string? apiVersion = DefaultApiVersion, CancellationToken cancellationToken = default";
        string Names(IEnumerable<string> pathParams, bool query, bool body) =>
            string.Concat(pathParams.Select(p => Param(p) + ", ")) + (query ? "query, " : "") + (body ? "body, " : "") + "apiVersion, cancellationToken";
        // The typed method under the plain name, when the answer has a model: its JSON twin is then ...JsonAsync.
        string Name(string key, string name, string summary, string parameters, string arguments, bool list = false)
        {
            if (m.Result(c, key) is not { } typed) return name + "Async";
            w.Line().Doc($"{summary} As <see cref=\"{m.ModelsNamespace}.{typed.Model}\"/>{(typed.Type.Contains("List<") ? "s" : "")}; <c>{name}JsonAsync</c> has the answer as JSON."); SpecRemarks(w, c, key == "New" ? "New" : key == "Set" ? "Set" : key);
            w.Line(list
                ? $"public IAsyncEnumerable<{typed.Type}> {name}Async({parameters}) => FosRestModels.ToModels({name}JsonAsync({arguments}), {typed.TypeInfo}, cancellationToken);"
                : $"public Task<{typed.Type}?> {name}Async({parameters}) => FosRestModels.ToModelAsync({name}JsonAsync({arguments}), {typed.TypeInfo});");
            return name + "JsonAsync";
        }
        static string AsJson(string method, string summary) => method.EndsWith("JsonAsync", StringComparison.Ordinal) ? summary + " The answer as JSON, whatever its shape." : summary;

        if (r.Verbs.Contains("Get"))
        {
            var listParameters = $"{Args(r.ListParams)}{QueryArg(r, r.ListQueryClass)}{Tail}";
            var listMethod = Name("List", "List", $"Lists {Naming.XmlDoc(c.Noun)} resources, following every page.", listParameters, Names(r.ListParams, QueryArg(r, r.ListQueryClass).Length > 0, false), list: true);
            w.Line().Doc(AsJson(listMethod, $"Lists {Naming.XmlDoc(c.Noun)} resources, following every page.")); SpecRemarks(w, c, "List");
            w.Open($"public IAsyncEnumerable<JsonNode?> {listMethod}({listParameters})");
            Checks(r.ListParams);
            w.Line($"var resource = {ApplyQuery(r, r.ListQueryClass, Path(r.ListPath))};");
            var offset = c.OffsetParameter is { } o ? $", offsetParameter: {Naming.Literal(o)}" : "";
            w.Line($"return _client.Context.Client.StreamAsync(_client.Request(Engine, HttpMethod.Get, resource, apiVersion{offset}{QueryOf(r.ListQueryClass)}{Fixed(c)}), _client.Host, cancellationToken);");
            w.Close();

            if (!r.IsListOnly)
            {
                var getParameters = $"{Args(r.ItemParams)}{QueryArg(r, r.GetQueryClass)}{Tail}";
                var getMethod = Name("Get", "Get", $"Gets one {Naming.XmlDoc(c.Noun)}.", getParameters, Names(r.ItemParams, QueryArg(r, r.GetQueryClass).Length > 0, false));
                w.Line().Doc(AsJson(getMethod, $"Gets one {Naming.XmlDoc(c.Noun)}.")); SpecRemarks(w, c, "Get");
                w.Open($"public Task<JsonNode?> {getMethod}({getParameters})");
                Checks(r.ItemParams);
                w.Line($"var resource = {ApplyQuery(r, r.GetQueryClass, Path(r.ItemPath!))};");
                w.Line($"return _client.Context.Client.SendAsync(_client.Request(Engine, HttpMethod.Get, resource, apiVersion{QueryOf(r.GetQueryClass)}{Fixed(c)}), _client.Host, cancellationToken);");
                w.Close();
            }
        }

        if (r.Verbs.Contains("New"))
        {
            var required = c.Properties.Where(p => p.RequiredForNew).Select(p => Naming.Literal(p.JsonName)).ToList();
            var createSummary = $"Creates a {Naming.XmlDoc(c.Noun)} ({(r.CreatesWithPut ? "PUT to its item path" : "POST to the collection")}).";
            var createParameters = $"{Args(r.CreateParams)}{r.BodyClass} body, {Tail}";
            var createMethod = Name("New", "Create", createSummary, createParameters, Names(r.CreateParams, false, true));
            w.Line().Doc(AsJson(createMethod, createSummary)); SpecRemarks(w, c, "New");
            w.Open($"public Task<JsonNode?> {createMethod}({createParameters})");
            Checks(r.CreateParams);
            w.Line("ArgumentNullException.ThrowIfNull(body);");
            if (required.Count > 0) w.Line($"body.EnsureSet({string.Join(", ", required)});");
            w.Line($"var request = _client.Request(Engine, HttpMethod.{(r.CreatesWithPut ? "Put" : "Post")}, {Path(r.CreatePath)}, apiVersion, body.ToJson(){Fixed(c)});");
            w.Line("return _client.Context.Client.SendAsync(request, _client.Host, cancellationToken);");
            w.Close();
        }

        if (r.Verbs.Contains("Set"))
        {
            var updateSummary = $"Updates a {Naming.XmlDoc(c.Noun)} ({r.UpdateMethod.ToUpperInvariant()}); only the body's set fields are sent.";
            var updateParameters = $"{Args(r.ItemParams)}{r.BodyClass} body, {Tail}";
            var updateMethod = Name("Set", "Update", updateSummary, updateParameters, Names(r.ItemParams, false, true));
            w.Line().Doc(AsJson(updateMethod, updateSummary)); SpecRemarks(w, c, "Set");
            w.Open($"public Task<JsonNode?> {updateMethod}({updateParameters})");
            Checks(r.ItemParams);
            w.Line("ArgumentNullException.ThrowIfNull(body);");
            w.Line($"var request = _client.Request(Engine, HttpMethod.{r.UpdateMethod}, {Path(r.ItemPath!)}, apiVersion, body.ToJson(){Fixed(c)});");
            w.Line("return _client.Context.Client.SendAsync(request, _client.Host, cancellationToken);");
            w.Close();
        }

        if (r.Verbs.Contains("Remove"))
        {
            w.Line().Doc($"Deletes a {Naming.XmlDoc(c.Noun)}."); SpecRemarks(w, c, "Remove");
            w.Open($"public Task DeleteAsync({Args(r.ItemParams)}{Tail})");
            Checks(r.ItemParams);
            w.Line($"return _client.Context.Client.SendAsync(_client.Request(Engine, HttpMethod.Delete, {Path(r.ItemPath!)}, apiVersion{Fixed(c)}), _client.Host, cancellationToken);");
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
    internal static string EngineInitializer(FosRest.Engine.EngineConfig engine) =>
        Initializer(engine, new FosRest.Engine.EngineConfig { Name = "", BaseUrl = "" }, ["Name", "BaseUrl"]);

    private static string Initializer<T>(T value, T defaults, string[] always) where T : notnull
    {
        var parts = new List<string>();
        foreach (var p in typeof(T).GetProperties().Where(p => p.CanWrite && p.GetIndexParameters().Length == 0).OrderBy(p => p.MetadataToken))
        {
            var (current, standard) = (p.GetValue(value), p.GetValue(defaults));
            var same = (current, standard) switch
            {
                (IEnumerable<string> a, IEnumerable<string> b) => a.SequenceEqual(b),
                (IEnumerable<long> a, IEnumerable<long> b) => a.SequenceEqual(b),
                (IEnumerable<FosRest.Engine.AuthScheme> a, IEnumerable<FosRest.Engine.AuthScheme> b) => a.SequenceEqual(b),
                (IReadOnlyDictionary<string, string> a, IReadOnlyDictionary<string, string> b) => a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var v) && v == kv.Value),
                (System.Text.Json.Nodes.JsonNode a, System.Text.Json.Nodes.JsonNode b) => System.Text.Json.Nodes.JsonNode.DeepEquals(a, b),
                _ => Equals(current, standard),
            };
            if (current is null || (same && !always.Contains(p.Name))) continue;
            parts.Add($"{p.Name} = {Literal(current, p.Name)}");
        }
        return $"new global::{typeof(T).FullName} {{ " + string.Join(", ", parts) + " }";
    }

    private static string Literal(object value, string name) => value switch
    {
        string s => Naming.Literal(s),
        bool b => b ? "true" : "false",
        int i => i.ToString(System.Globalization.CultureInfo.InvariantCulture),
        long l => l.ToString(System.Globalization.CultureInfo.InvariantCulture) + "L",
        Enum en => $"global::{en.GetType().FullName}.{en}",
        IEnumerable<string> list => "[" + string.Join(", ", list.Select(Naming.Literal)) + "]",
        IEnumerable<long> list => "[" + string.Join(", ", list.Select(l => l.ToString(System.Globalization.CultureInfo.InvariantCulture) + "L")) + "]",
        IEnumerable<FosRest.Engine.AuthScheme> list => "[" + string.Join(", ", list.Select(s => $"global::{typeof(FosRest.Engine.AuthScheme).FullName}.{s}")) + "]",
        IReadOnlyDictionary<string, string> map => "new global::System.Collections.Generic.Dictionary<string, string>(global::System.StringComparer.OrdinalIgnoreCase) { "
            + string.Join(", ", map.Select(kv => $"[{Naming.Literal(kv.Key)}] = {Naming.Literal(kv.Value)}")) + " }",
        // JsonNode.Parse reads JSON without reflection: still fine trimmed or AOT-compiled.
        System.Text.Json.Nodes.JsonObject json => $"(global::System.Text.Json.Nodes.JsonObject)global::System.Text.Json.Nodes.JsonNode.Parse({Naming.Literal(json.ToJsonString())})!",
        FosRest.Engine.JsonRpcConfig rpc => Initializer(rpc, new FosRest.Engine.JsonRpcConfig(), []),
        FosRest.Engine.AppRegistrationConfig app => Initializer(app, new FosRest.Engine.AppRegistrationConfig { DisplayName = "", ResourceAppId = "" }, ["DisplayName", "ResourceAppId"]),
        _ => throw new NotSupportedException($"{name} of type {value.GetType().Name} can't be emitted."),
    };

    /// <summary>
    /// The request argument for the parameters every call sends (<see cref="ResourceConfig.FixedParameters"/>), or nothing:
    /// a fresh object each call, so no caller can change another's.
    /// </summary>
    private static string Fixed(ResourceConfig c) => c.FixedParameters is { } values
        ? $", fixedParameters: (JsonObject)JsonNode.Parse({Naming.Literal(values.ToJsonString())})!"
        : "";

    /// <summary>A path as a C# expression; with an optional prefix, the path without it when its parameter is null or empty.</summary>
    private static string PathOf(string template, Model.OptionalPrefixConfig? optional)
    {
        var full = CodeWriter.PathExpression(template, Param);
        return optional?.PathWithout(template) is { } without
            ? $"(string.IsNullOrEmpty({Param(optional.Param)}) ? {CodeWriter.PathExpression(without, Param)} : {full})"
            : full;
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
                PropertyTypes.Json => $"GetValue<JsonNode>({name})",
                _ => $"GetValue<string>({name})",
            };
            var explode = q.Config.Type == PropertyTypes.Array && q.Config.Explode ? ", explode: true" : "";
            w.Doc($"<c>{Naming.XmlDoc(q.Config.Name)}</c>{(q.Config.Description is { } d ? ": " + Naming.XmlDoc(Markdown.OneLine(d)) : "")}");
            w.Line($"public {q.ClientType} {q.CSharpName} {{ get => {getter}; set => SetValue({name}, value{explode}); }}");
        }
        w.Close();
    }
}
