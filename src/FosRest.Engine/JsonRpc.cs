using System.Text;
using System.Text.Json.Nodes;

namespace FosRest.Engine;

/// <summary>
/// A JSON-RPC API (FortiManager, FortiAnalyzer): every call a POST to one endpoint of an envelope
/// <c>{ "method": "get", "params": [ { "url": "/pm/config/adom/root/obj/firewall/address", "data": ... } ], "session": "...", "id": 1 }</c>,
/// answered <c>{ "result": [ { "status": { "code": 0, "message": "OK" }, "url": "...", "data": ... } ], "id": 1 }</c>.
/// Requests stay REST-shaped - a GET of <c>/pm/config/adom/root/obj/firewall/address</c> - and the engine sends them as
/// envelopes: the path is the URL, the HTTP method (or <see cref="FosRestRequest.RpcMethod"/>) the method, the body the
/// data, the query parameters more params fields. A status code other than <see cref="SuccessCode"/> is an error; the
/// answer is the data.
/// </summary>
public sealed record JsonRpcConfig
{
    /// <summary>The endpoint under the base URL every call is POSTed to.</summary>
    public string Endpoint { get; init; } = "jsonrpc";

    /// <summary>The JSON-RPC method each HTTP method stands for.</summary>
    public IReadOnlyDictionary<string, string> Methods { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["GET"] = "get", ["POST"] = "add", ["PUT"] = "set", ["PATCH"] = "update", ["DELETE"] = "delete",
    };

    public string MethodField { get; init; } = "method";
    public string ParamsField { get; init; } = "params";
    public string UrlField { get; init; } = "url";
    public string DataField { get; init; } = "data";
    /// <summary>Where a signed-in session goes. An API key goes in the auth header instead, as usual.</summary>
    public string SessionField { get; init; } = "session";
    public string IdField { get; init; } = "id";
    /// <summary>More envelope fields sent with every call, e.g. FortiManager's <c>{ "verbose": 1 }</c> (names, not numbers, for enumerated values).</summary>
    public JsonObject? Envelope { get; init; }

    /// <summary>The results in an answer: an array, of which the first is this call's.</summary>
    public IReadOnlyList<string> ResultPath { get; init; } = ["result"];
    /// <summary>In a result: the status code.</summary>
    public IReadOnlyList<string> StatusCodePath { get; init; } = ["status", "code"];
    public IReadOnlyList<string> StatusMessagePath { get; init; } = ["status", "message"];
    /// <summary>In a result: the answer.</summary>
    public IReadOnlyList<string> DataPath { get; init; } = ["data"];
    public long SuccessCode { get; init; }
    /// <summary>Status codes that mean the object doesn't exist, treated like a 404 (<see cref="EngineConfig.NotFoundBehavior"/>).</summary>
    public IReadOnlyList<long> NotFoundCodes { get; init; } = [];

    /// <summary>
    /// <see cref="AuthScheme.JsonRpcLogin"/>: the URL an <c>exec</c> of the username and password goes to; the session comes
    /// back in <see cref="SessionPath"/> (or the result's data).
    /// </summary>
    public string LoginUrl { get; init; } = "/sys/login/user";
    public string LoginUserField { get; init; } = "user";
    public string LoginPasswordField { get; init; } = "passwd";
    /// <summary>Disconnecting a signed-in session <c>exec</c>s this URL. Null: no logout.</summary>
    public string? LogoutUrl { get; init; } = "/sys/logout";
    /// <summary>Where the session is in the login's answer; <c>result[0].data.session</c> is tried after it.</summary>
    public IReadOnlyList<string> SessionPath { get; init; } = ["session"];

    /// <summary>
    /// An OAuth2 session's access token is exchanged for a JSON-RPC session by POSTing <c>{ "access_token": ... }</c> here,
    /// answered <c>{ "session": ... }</c> (FortiManager Cloud's <c>/p/forticloud_jsonrpc_login/</c>, after a FortiCloud IAM sign-in).
    /// </summary>
    public string? TokenExchangePath { get; init; }
}

/// <summary>Envelopes out, results back.</summary>
internal static class JsonRpc
{
    /// <summary>The method a request sends.</summary>
    public static string Method(JsonRpcConfig rpc, FosRestRequest request) =>
        request.RpcMethod is { Length: > 0 } method ? method
        : rpc.Methods.TryGetValue(request.Method.Method, out var mapped) ? mapped
        : request.Method.Method.ToLowerInvariant();

    /// <summary>
    /// A resource path as a JSON-RPC URL: each segment unescaped, and a slash within one (a subnet as a name, 10.0.0.0/24)
    /// escaped as <c>\/</c>, the way FortiManager reads it. The query string is left off.
    /// </summary>
    public static string Url(string resource)
    {
        var query = resource.IndexOf('?');
        var path = query < 0 ? resource : resource[..query];
        return string.Join('/', path.Split('/').Select(s => Uri.UnescapeDataString(s).Replace("/", "\\/", StringComparison.Ordinal)));
    }

    /// <summary>
    /// The query parameters as params fields: typed from the request's query, else read from the query string; then the
    /// request's fixed parameters, as they are.
    /// </summary>
    public static JsonObject Fields(FosRestRequest request)
    {
        var fields = QueryFields(request);
        foreach (var (name, value) in request.FixedParameters ?? [])
            fields[name] = value?.DeepClone();
        return fields;
    }

    private static JsonObject QueryFields(FosRestRequest request)
    {
        if (request.Query is { } typed) return typed.ToJson();
        var fields = new JsonObject();
        var query = request.Resource.IndexOf('?');
        if (query < 0) return fields;
        foreach (var pair in request.Resource[(query + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            var name = Uri.UnescapeDataString(parts[0]);
            var value = JsonValue.Create(parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : "");
            // A name given twice is a list.
            fields[name] = fields[name] switch
            {
                null => value,
                JsonArray list => Append(list, value),
                var first => new JsonArray(first.DeepClone(), value),
            };
        }
        return fields;

        static JsonArray Append(JsonArray list, JsonNode node)
        {
            var copy = (JsonArray)list.DeepClone();
            copy.Add(node);
            return copy;
        }
    }

    public static byte[] Envelope(JsonRpcConfig rpc, string method, string url, JsonObject fields, byte[]? data, string? session)
    {
        var parameters = new JsonObject { [rpc.UrlField] = url };
        if (data is not null) parameters[rpc.DataField] = Parse(data);
        foreach (var (name, value) in fields)
        {
            if (!parameters.ContainsKey(name)) parameters[name] = value?.DeepClone();
        }
        var envelope = new JsonObject { [rpc.MethodField] = method, [rpc.ParamsField] = new JsonArray(parameters) };
        if (session is not null) envelope[rpc.SessionField] = session;
        envelope[rpc.IdField] = 1;
        foreach (var (name, value) in rpc.Envelope ?? [])
        {
            if (!envelope.ContainsKey(name)) envelope[name] = value?.DeepClone();
        }
        return Encoding.UTF8.GetBytes(envelope.ToJsonString());
    }

    /// <summary>This call's result in an answer, and its status.</summary>
    public static (JsonNode? Result, long? Code, string? Message) Read(JsonRpcConfig rpc, JsonNode? body)
    {
        var results = JsonPaths.Get(body, rpc.ResultPath);
        var result = results is JsonArray array ? (array.Count > 0 ? array[0] : null) : results;
        long? code = JsonPaths.TryGetInt64(JsonPaths.Get(result, rpc.StatusCodePath), out var c) ? c : null;
        return (result, code, JsonPaths.ToScalarString(JsonPaths.Get(result, rpc.StatusMessagePath)));
    }

    /// <summary>The session in a login's answer: at <see cref="JsonRpcConfig.SessionPath"/>, else in the result's data.</summary>
    public static string? Session(JsonRpcConfig rpc, JsonNode? body) =>
        JsonPaths.ToScalarString(JsonPaths.Get(body, rpc.SessionPath))
        ?? JsonPaths.ToScalarString(JsonPaths.Get(Read(rpc, body).Result, [.. rpc.DataPath, "session"]));

    /// <summary>
    /// One call outside the client - a sign-in or logout, with no session to resolve yet: its answer, after the status is
    /// checked. Failures are <see cref="FosRestAuthException"/>s, starting with <paramref name="what"/>.
    /// </summary>
    public static async Task<JsonNode?> PostAsync(HttpClient http, string endpoint, JsonRpcConfig rpc, string method, string url, JsonObject? data, string? session,
        string what, CancellationToken ct)
    {
        var envelope = Envelope(rpc, method, url, [], data is null ? null : Encoding.UTF8.GetBytes(data.ToJsonString()), session);
        using var content = new ByteArrayContent(envelope);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        HttpResponseMessage response;
        try { response = await http.PostAsync(endpoint, content, ct).ConfigureAwait(false); }
        catch (HttpRequestException ex) { throw new FosRestAuthException($"{what} failed: {ex.Message}", inner: ex); }
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            JsonNode? answer = null;
            try { answer = JsonNode.Parse(text); } catch (System.Text.Json.JsonException) { }
            if (!response.IsSuccessStatusCode)
                throw new FosRestAuthException($"{what} failed with status code {(int)response.StatusCode} ({response.StatusCode}): {(text.Length > 500 ? text[..500] : text)}");
            var (_, code, message) = Read(rpc, answer);
            if (code is { } c && c != rpc.SuccessCode)
                throw new FosRestAuthException($"{what} failed: {message ?? "(no message)"} (code {c})", c.ToString(System.Globalization.CultureInfo.InvariantCulture));
            return answer;
        }
    }

    private static JsonNode? Parse(byte[] data)
    {
        var text = Encoding.UTF8.GetString(data);
        try { return JsonNode.Parse(text); }
        catch (System.Text.Json.JsonException) { return JsonValue.Create(text); }
    }
}
