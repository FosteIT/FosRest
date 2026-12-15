using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FosRest.Engine;

/// <summary>One call to a registered engine.</summary>
public sealed class FosRestRequest
{
    public required string Engine { get; init; }
    public HttpMethod Method { get; init; } = HttpMethod.Get;
    /// <summary>
    /// Path under the engine's base URL, optionally with a query string (e.g. from <see cref="UriTools.BuildODataUri"/>).
    /// A full <c>http(s)://</c> URL is used as it is, skipping the base URL and API version - auth still applies.
    /// </summary>
    public required string Resource { get; init; }
    /// <summary>A <see cref="JsonNode"/>, a string, a byte array, a stream or a <see cref="FosRestMultipartBody"/>. Ignored for GET.</summary>
    public object? Body { get; init; }
    /// <summary>The body's content type. A <see cref="FosRestMultipartBody"/> sets its own.</summary>
    public string ContentType { get; init; } = "application/json";
    /// <summary>Null or empty: the engine's default.</summary>
    public string? ApiVersion { get; init; }
    /// <summary>Sent instead of the session's credential, bypassing sessions entirely.</summary>
    public string? AccessToken { get; init; }
    /// <summary>Extra request headers; these win over the auth header.</summary>
    public IReadOnlyDictionary<string, string>? Headers { get; init; }
    /// <summary>
    /// The operation's offset query parameter (TOPdesk's <c>pageStart</c> or <c>start</c>): when a list answers 206 Partial Content
    /// with no next link, the next page is requested with this parameter raised by the items received so far.
    /// </summary>
    public string? OffsetParameter { get; init; }
    /// <summary>
    /// For a JSON-RPC engine: the method sent, when it isn't the one <see cref="Method"/> stands for - FortiManager's
    /// <c>exec</c>, <c>clone</c>, <c>move</c>.
    /// </summary>
    public string? RpcMethod { get; init; }
    /// <summary>
    /// The query <see cref="Resource"/> was built with, typed. A JSON-RPC engine sends its parameters as JSON params fields
    /// (an array as an array, a number as a number) rather than reading them back off the URL.
    /// </summary>
    public FosRestQuery? Query { get; init; }
    /// <summary>
    /// Parameters every call of the operation sends, whatever the caller gives (FortiAnalyzer's <c>apiver: 3</c>): a
    /// JSON-RPC engine's params fields, as they are typed; a REST engine's query parameters. Neither is changed.
    /// </summary>
    public JsonObject? FixedParameters { get; init; }
}

/// <summary>
/// Sends requests to registered engines. Everything per-API - base URL, versioning, paging, items envelope, error
/// shape, 404 handling, auth placement - comes from the engine's <see cref="EngineConfig"/>.
/// </summary>
public sealed class FosRestClient
{
    private static readonly JsonDocumentOptions ParseOptions = new() { MaxDepth = 256 };
    private readonly FosRestContext _context;

    public FosRestClient(FosRestContext context) => _context = context ?? throw new ArgumentNullException(nameof(context));

    public FosRestContext Context => _context;

    /// <summary>
    /// Sends the request and yields the result's items, following every page. A list response yields its items
    /// (from <see cref="EngineConfig.ItemsPaths"/>, or the array itself); anything else yields the body once.
    /// An empty body yields nothing.
    /// </summary>
    /// <exception cref="FosRestApiException">An error status, or no response at all.</exception>
    public async IAsyncEnumerable<JsonNode?> StreamAsync(FosRestRequest request, IFosRestHost? host = null, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var call = await PrepareAsync(request, host, ct).ConfigureAwait(false);
        var config = call.Config;
        var uri = call.Uri;

        string? pageValue = null;
        var paging = config.PageParamName is { Length: > 0 };
        var cursor = paging && config.PageValuePath.Count > 0;
        if (paging && !cursor)
        {
            // Always set explicitly, never left to the API's own default. A cursor has nothing to start from.
            pageValue = config.PageStartValue.ToString(System.Globalization.CultureInfo.InvariantCulture);
            uri = UriTools.SetQueryParam(uri, config.PageParamName!, pageValue);
        }

        long itemCount = 0;
        long? offset = null;
        while (true)
        {
            var response = await SendOnceAsync(call, uri, ct).ConfigureAwait(false);
            if (response.NotFound) yield break;
            var body = response.Body;

            var nextLink = JsonPaths.ToScalarString(JsonPaths.Get(body, config.NextLinkPath));
            if (string.IsNullOrEmpty(nextLink) && config.NextLinkHeaderName is not null)
                nextLink = UriTools.GetLinkHeaderNext(response.NextLinkHeader) ?? BareUrl(response.NextLinkHeader);

            if (!string.IsNullOrEmpty(nextLink))
            {
                foreach (var item in Items(body, config, allowSingle: false)) yield return item;
                uri = IsAbsolute(nextLink) ? nextLink
                    : config.NextLinkIsRelative ? config.BaseUrl.TrimEnd('/') + "/" + nextLink.TrimStart('/')
                    // Anything else relative is relative to the page it came from, as a browser would read it.
                    : new Uri(new Uri(uri), nextLink).ToString();
                call.Host.WriteVerbose($"NextLink: {uri}");
                continue;
            }

            if (paging)
            {
                var pageItems = Items(body, config, allowSingle: false);
                foreach (var item in pageItems) yield return item;
                itemCount += pageItems.Count;

                var more = cursor ? true
                    : config.TotalCountPath.Count > 0
                    ? JsonPaths.TryGetInt64(JsonPaths.Get(body, config.TotalCountPath), out var total) && itemCount < total
                    : pageItems.Count > 0;
                if (!more) yield break;

                var next = cursor
                    ? JsonPaths.ToScalarString(JsonPaths.Get(body, config.PageValuePath))
                    : (long.Parse(pageValue!, System.Globalization.CultureInfo.InvariantCulture) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (string.IsNullOrEmpty(next) || next == pageValue) yield break;

                pageValue = next;
                uri = UriTools.SetQueryParam(uri, config.PageParamName!, pageValue);
                call.Host.WriteVerbose($"Next page ({config.PageParamName}={pageValue}): {uri}");
                continue;
            }

            // An offset and a grand total: raise the offset by what arrived until the total has (UniFi Network).
            if (request.OffsetParameter is { Length: > 0 } offsetName && config.TotalCountPath.Count > 0
                && JsonPaths.TryGetInt64(JsonPaths.Get(body, config.TotalCountPath), out var grandTotal))
            {
                var pageItems = Items(body, config, allowSingle: false);
                foreach (var item in pageItems) yield return item;
                itemCount += pageItems.Count;
                if (pageItems.Count == 0 || itemCount >= grandTotal) yield break;
                offset = (offset ?? QueryValue(uri, offsetName) ?? 0) + pageItems.Count;
                uri = UriTools.SetQueryParam(uri, offsetName, offset.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
                call.Host.WriteVerbose($"Next page ({offsetName}={offset}): {uri}");
                continue;
            }

            if (response.Status == HttpStatusCode.PartialContent)
            {
                // More to come, but no link to it: raise the operation's offset parameter by what arrived (TOPdesk).
                var pageItems = Items(body, config, allowSingle: false);
                foreach (var item in pageItems) yield return item;
                if (pageItems.Count == 0) yield break;
                if (request.OffsetParameter is not { Length: > 0 } offsetParameter)
                {
                    call.Host.WriteWarning($"{config.Name} API returned 206 Partial Content for '{request.Resource}' with no way to request the rest; only the first {pageItems.Count} item(s) were read.");
                    yield break;
                }
                offset = (offset ?? QueryValue(uri, offsetParameter) ?? 0) + pageItems.Count;
                uri = UriTools.SetQueryParam(uri, offsetParameter, offset.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
                call.Host.WriteVerbose($"Next page ({offsetParameter}={offset}): {uri}");
                continue;
            }

            foreach (var item in Items(body, config, allowSingle: true)) yield return item;
            yield break;
        }
    }

    /// <summary><see cref="StreamAsync"/>, collected.</summary>
    public async Task<IReadOnlyList<JsonNode?>> ListAsync(FosRestRequest request, IFosRestHost? host = null, CancellationToken ct = default)
    {
        var items = new List<JsonNode?>();
        await foreach (var item in StreamAsync(request, host, ct).ConfigureAwait(false)) items.Add(item);
        return items;
    }

    /// <summary>
    /// Sends one request and returns its body as it came, with no paging or items unwrapping - for a create,
    /// update or action whose response is the resource itself. Null for an empty body or a tolerated 404.
    /// </summary>
    /// <exception cref="FosRestApiException">An error status, or no response at all.</exception>
    public async Task<JsonNode?> SendAsync(FosRestRequest request, IFosRestHost? host = null, CancellationToken ct = default)
    {
        var call = await PrepareAsync(request, host, ct).ConfigureAwait(false);
        var response = await SendOnceAsync(call, call.Uri, ct).ConfigureAwait(false);
        var result = Result(response.Body, call.Config);
        // A get by id answered with a list of the one item (FortiOS's results: [ {...} ]).
        return call.Config.SingleResultInArray && request.Method == HttpMethod.Get && result is JsonArray array
            ? (array.Count > 0 ? array[0] : null)
            : result;
    }

    /// <summary>
    /// Sends one request whose answer isn't JSON - an image, a PDF, a file's contents - and returns it as it came. Errors
    /// are read as for any request. Null for a tolerated 404 (<see cref="EngineConfig.NotFoundBehavior"/>). Not for
    /// JSON-RPC engines, whose answers are always JSON.
    /// </summary>
    /// <exception cref="FosRestApiException">An error status, or no response at all.</exception>
    public async Task<FosRestDownload?> DownloadAsync(FosRestRequest request, IFosRestHost? host = null, CancellationToken ct = default)
    {
        var call = await PrepareAsync(request, host, ct).ConfigureAwait(false);
        if (call.Rpc is not null) throw new FosRestException($"Engine '{call.Config.Name}' is JSON-RPC: its answers are JSON, not files.");
        var response = await SendOnceAsync(call, call.Uri, ct, download: true).ConfigureAwait(false);
        return response.Download;
    }

    /// <summary>The resource in a single response: what's at <see cref="EngineConfig.ResultPath"/>, else the body.</summary>
    private static JsonNode? Result(JsonNode? body, EngineConfig config) =>
        config.ResultPath.Count > 0 && body is JsonObject && JsonPaths.Get(body, config.ResultPath) is { } result ? result : body;

    /// <summary>The URL a request goes to, before paging parameters and any query-string credential.</summary>
    public static string BuildRequestUri(EngineConfig config, string resource, string? apiVersion)
    {
        if (IsAbsolute(resource)) return resource;
        var baseUrl = config.BaseUrl.TrimEnd('/');
        var path = resource.TrimStart('/');
        return config.ApiVersionMode switch
        {
            ApiVersionMode.PathSegment when !string.IsNullOrEmpty(apiVersion) => $"{baseUrl}/{apiVersion}/{path}",
            ApiVersionMode.QueryParam when !string.IsNullOrEmpty(apiVersion) => UriTools.AppendQuery($"{baseUrl}/{path}", "api-version", apiVersion),
            _ => $"{baseUrl}/{path}",
        };
    }

    /// <param name="Send">The HTTP method sent: the request's, or POST for a JSON-RPC envelope.</param>
    /// <param name="Rpc">A JSON-RPC call: its method and URL; the answer is unwrapped.</param>
    private sealed record Call(FosRestRequest Request, EngineConfig Config, string Uri, string? Token, byte[]? Body, string? BodyContentType, IFosRestHost Host, HttpClient Http,
        HttpMethod Send, RpcCall? Rpc = null);

    private sealed record RpcCall(JsonRpcConfig Config, string Method, string Url);

    private sealed record Response(JsonNode? Body, string? NextLinkHeader, bool NotFound, HttpStatusCode Status = HttpStatusCode.OK, FosRestDownload? Download = null);

    private async Task<Call> PrepareAsync(FosRestRequest request, IFosRestHost? host, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        host ??= _context.Host;
        var config = _context.Engines.Get(request.Engine);

        var apiVersion = string.IsNullOrEmpty(request.ApiVersion) ? config.ApiVersionDefault : request.ApiVersion;
        if (config.ApiVersionRequired && string.IsNullOrWhiteSpace(apiVersion))
            throw new ArgumentException($"The '{config.Name}' engine requires an API version; it has no default.");
        if (config.ApiVersionValidateSet.Count > 0 && !string.IsNullOrEmpty(apiVersion)
            && !config.ApiVersionValidateSet.Contains(apiVersion, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException($"Invalid API version '{apiVersion}' for engine '{config.Name}'. Valid values: {string.Join(", ", config.ApiVersionValidateSet)}");

        var token = request.AccessToken ?? await _context.Sessions.GetAccessTokenAsync(config.Name, host, ct).ConfigureAwait(false);
        if (_context.Sessions.GetBaseUrl(config.Name) is { } sessionBaseUrl) config = config with { BaseUrl = sessionBaseUrl };
        if (_context.Sessions.SkipsCertificateCheck(config.Name)) config = config with { SkipCertificateCheck = true };
        if (config.BaseUrl.Contains('{') && !IsAbsolute(request.Resource))
            throw new FosRestException(
                $"Engine '{config.Name}' has no host of its own ('{config.BaseUrl}'): connect with a base URL, e.g. https://yourcompany.example.com, " +
                "or with what its placeholders take (-TenantId, -Environment).");
        var (body, contentType) = request.Method == HttpMethod.Get ? (null, null) : await ReadBodyAsync(request.Body, ct).ConfigureAwait(false);
        var http = _context.GetHttpClient(config.SkipCertificateCheck);

        if (config.JsonRpc is { } rpc && !IsAbsolute(request.Resource))
        {
            // One endpoint for everything: the path is the URL, the body the data. A signed-in session goes in the
            // envelope; an API key in the header as usual.
            var method = JsonRpc.Method(rpc, request);
            var url = JsonRpc.Url(request.Resource);
            var inBody = request.AccessToken is null && _context.Sessions.SendsSessionInBody(config.Name);
            var envelope = JsonRpc.Envelope(rpc, method, url, JsonRpc.Fields(request), body, inBody ? token : null);
            var endpoint = BuildRequestUri(config with { ApiVersionMode = ApiVersionMode.None }, rpc.Endpoint, null);
            host.WriteVerbose($"[{config.Name}] {method} {url}");
            return new Call(request, config, endpoint, inBody ? null : token, envelope, "application/json", host, http, HttpMethod.Post, new RpcCall(rpc, method, url));
        }

        var resource = request.Resource;
        foreach (var (name, value) in request.FixedParameters ?? [])
        {
            if (value is not null) resource = UriTools.SetQueryParam(resource, name, value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : value.ToJsonString());
        }
        var uri = BuildRequestUri(config, resource, apiVersion);
        host.WriteVerbose($"[{config.Name}] {request.Method.Method} {uri}");
        return new Call(request, config, uri, token, body, contentType, host, http, request.Method);
    }

    private async Task<Response> SendOnceAsync(Call call, string uri, CancellationToken ct, bool download = false)
    {
        var (request, config) = (call.Request, call.Config);
        var options = _context.Options;

        for (var attempt = 0; ; attempt++)
        {
            using var message = BuildMessage(call, uri);
            HttpResponseMessage httpResponse;
            try
            {
                httpResponse = await call.Http.SendAsync(message, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
            {
                throw new FosRestApiException(config.Name, request.Method, uri, null, null, null, null, ex);
            }
            catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
            {
                throw new FosRestApiException(config.Name, request.Method, uri, null, null, null, null,
                    new TimeoutException($"No response within {call.Http.Timeout.TotalSeconds:0} seconds.", ex));
            }

            using (httpResponse)
            {
                var status = httpResponse.StatusCode;
                if (download && httpResponse.IsSuccessStatusCode)
                {
                    var bytes = await httpResponse.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                    var headers = httpResponse.Content.Headers;
                    var fileName = headers.ContentDisposition is { } disposition ? (disposition.FileNameStar ?? disposition.FileName)?.Trim('"') : null;
                    if (fileName is not null) fileName = Path.GetFileName(fileName);
                    return new Response(null, null, NotFound: false, status, new FosRestDownload(bytes, headers.ContentType?.MediaType, string.IsNullOrEmpty(fileName) ? null : fileName));
                }
                var text = await httpResponse.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

                if (httpResponse.IsSuccessStatusCode)
                {
                    var linkHeader = config.NextLinkHeaderName is { } name && httpResponse.Headers.TryGetValues(name, out var values)
                        ? string.Join(", ", values)
                        : null;
                    return call.Rpc is { } rpc
                        ? RpcResponse(call, rpc, uri, Parse(text), text, status)
                        : new Response(Parse(text), linkHeader, NotFound: false, status);
                }

                if (status == HttpStatusCode.NotFound && config.NotFoundBehavior != NotFoundBehavior.Default) return NotFound(call, uri, "404 (NotFound)");

                if (status is HttpStatusCode.TooManyRequests or HttpStatusCode.GatewayTimeout && attempt < options.MaxRetries)
                {
                    var delay = status == HttpStatusCode.TooManyRequests
                        ? RetryAfter(httpResponse) ?? options.DefaultThrottleDelay
                        : options.GatewayTimeoutDelay;
                    call.Host.WriteWarning(status == HttpStatusCode.TooManyRequests
                        ? $"{config.Name} API is throttling the request, will retry in {delay.TotalSeconds:0} seconds."
                        : $"{config.Name} API returned Gateway Timeout for the request, will retry in {delay.TotalSeconds:0} seconds.");
                    await Task.Delay(delay, _context.Time, ct).ConfigureAwait(false);
                    continue;
                }

                var errorBody = Parse(text);
                var errorCode = JsonPaths.GetErrorDetail(errorBody, config.ErrorCodePath);
                var errorMessage = JsonPaths.GetErrorDetail(errorBody, config.ErrorMessagePath);
                if (errorMessage is null && errorCode is null && !string.IsNullOrWhiteSpace(text))
                    errorMessage = text.Length > 2000 ? text[..2000] + "..." : text;
                throw new FosRestApiException(config.Name, request.Method, uri, status, errorCode, errorMessage, text);
            }
        }
    }

    /// <summary>A tolerated "doesn't exist": an empty result, with a warning if the engine asks for one.</summary>
    private static Response NotFound(Call call, string uri, string what)
    {
        var config = call.Config;
        if (config.NotFoundBehavior == NotFoundBehavior.EmptyResultWithWarning)
            call.Host.WriteWarning($"{config.Name} API returned {what} for '{call.Request.Resource}'. {config.NotFoundMessage}");
        else
            call.Host.WriteVerbose($"{config.Name} API returned {what} for '{uri}'. Returning an empty result.");
        return new Response(null, null, NotFound: true);
    }

    /// <summary>A JSON-RPC answer: its data, or the error its status code says.</summary>
    private static Response RpcResponse(Call call, RpcCall rpc, string uri, JsonNode? body, string text, HttpStatusCode status)
    {
        var (result, code, message) = JsonRpc.Read(rpc.Config, body);
        if (code is { } c && c != rpc.Config.SuccessCode)
        {
            if (rpc.Config.NotFoundCodes.Contains(c) && call.Config.NotFoundBehavior != NotFoundBehavior.Default)
                return NotFound(call, uri, $"code {c} ({message})");
            throw new FosRestJsonRpcException(call.Config.Name, call.Request.Method, uri, status, rpc.Method, rpc.Url, c, message, text);
        }
        return new Response(JsonPaths.Get(result, rpc.Config.DataPath), null, NotFound: false, status);
    }

    private static HttpRequestMessage BuildMessage(Call call, string uri)
    {
        var (request, config, token) = (call.Request, call.Config, call.Token);

        // The query-string credential is added per send - never stored in the URI that's logged, compared or reported.
        var sendUri = token is not null && config.AuthLocation == AuthLocation.Query
            ? UriTools.AppendQuery(uri, config.AuthQueryParamName, token)
            : uri;
        var message = new HttpRequestMessage(call.Send, sendUri);

        if (token is not null && config.AuthLocation == AuthLocation.Header && !config.SuppressAuthHeader)
            message.Headers.TryAddWithoutValidation(config.AuthHeaderName, string.Format(System.Globalization.CultureInfo.InvariantCulture, config.AuthHeaderValueTemplate, token));
        if (config.AddConsistencyLevel && request.Resource.Contains("$count=true", StringComparison.OrdinalIgnoreCase))
            message.Headers.TryAddWithoutValidation("ConsistencyLevel", "eventual");
        if (!string.IsNullOrEmpty(config.IfMatch) && (call.Send == HttpMethod.Patch || call.Send == HttpMethod.Put || call.Send == HttpMethod.Delete))
            message.Headers.TryAddWithoutValidation("If-Match", config.IfMatch);

        var contentType = call.BodyContentType ?? request.ContentType;
        if (request.Headers is not null)
        {
            foreach (var (name, value) in request.Headers)
            {
                if (string.Equals(name, "Content-Type", StringComparison.OrdinalIgnoreCase)) { contentType = value; continue; }
                message.Headers.Remove(name);
                message.Headers.TryAddWithoutValidation(name, value);
            }
        }

        if (call.Body is not null)
        {
            message.Content = new ByteArrayContent(call.Body);
            message.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        }
        return message;
    }

    /// <summary>The items of one page: the first <see cref="EngineConfig.ItemsPaths"/> array, a bare array, or - for a
    /// response that is not a list - the body itself.</summary>
    private static List<JsonNode?> Items(JsonNode? body, EngineConfig config, bool allowSingle)
    {
        if (body is null) return [];
        if (body is JsonObject obj)
        {
            foreach (var name in config.ItemsPaths)
            {
                if (JsonPaths.Get(obj, [name]) is JsonArray array) return [.. array];
            }
        }
        if (body is JsonArray bare) return [.. bare];
        if (!allowSingle) return [];
        if (config.EmptyCountPath.Count > 0 && JsonPaths.TryGetInt64(JsonPaths.Get(body, config.EmptyCountPath), out var count) && count == 0) return [];
        return Result(body, config) is JsonArray inner ? [.. inner] : [Result(body, config)];
    }

    private static JsonNode? Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var trimmed = text.AsSpan().TrimStart();
        if (trimmed.Length > 0 && (trimmed[0] == '{' || trimmed[0] == '[' || trimmed[0] == '"'))
        {
            try
            {
                var node = JsonNode.Parse(text, documentOptions: ParseOptions);
                // Force materialization so a malformed object (e.g. duplicate keys) fails here, not later.
                _ = node?.ToJsonString();
                return node;
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException) { }
        }
        return JsonValue.Create(text);
    }

    /// <summary>The body's bytes - read once, so a retry sends the same - and, for a multipart body, its content type.</summary>
    private static async Task<(byte[]? Body, string? ContentType)> ReadBodyAsync(object? body, CancellationToken ct)
    {
        switch (body)
        {
            case null: return (null, null);
            case byte[] bytes: return (bytes, null);
            case ReadOnlyMemory<byte> memory: return (memory.ToArray(), null);
            case string s: return (Encoding.UTF8.GetBytes(s), null);
            case JsonNode node: return (Encoding.UTF8.GetBytes(node.ToJsonString()), null);
            case FosRestMultipartBody multipart:
                var (encoded, contentType) = await multipart.EncodeAsync(ct).ConfigureAwait(false);
                return (encoded, contentType);
            case Stream stream:
                using (var buffer = new MemoryStream())
                {
                    await stream.CopyToAsync(buffer, ct).ConfigureAwait(false);
                    return (buffer.ToArray(), null);
                }
            default:
                return (JsonSerializer.SerializeToUtf8Bytes(body, body.GetType()), null);
        }
    }

    private TimeSpan? RetryAfter(HttpResponseMessage response) => response.Headers.RetryAfter switch
    {
        { Delta: { } delta } => delta,
        { Date: { } date } => date - _context.Time.GetUtcNow() is var wait && wait > TimeSpan.Zero ? wait : TimeSpan.Zero,
        _ => null,
    };

    /// <summary>A whole-number query parameter's value in a URL, or null.</summary>
    private static long? QueryValue(string uri, string name)
    {
        var q = uri.IndexOf('?');
        if (q < 0) return null;
        foreach (var pair in uri[(q + 1)..].Split('&'))
        {
            var parts = pair.Split('=', 2);
            if (parts.Length == 2 && Uri.UnescapeDataString(parts[0]) == name && long.TryParse(Uri.UnescapeDataString(parts[1]), out var value)) return value;
        }
        return null;
    }

    /// <summary>A next-page header that is just a URL (TOPdesk's <c>X-Next-Page-Url</c>), not an RFC 5988 Link value.</summary>
    private static string? BareUrl(string? header)
    {
        var value = header?.Trim();
        if (string.IsNullOrEmpty(value) || value.StartsWith('<')) return null;
        return IsAbsolute(value) || value.StartsWith('/') || value.StartsWith('?') ? value : null;
    }

    private static bool IsAbsolute(string url) =>
        url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
}
