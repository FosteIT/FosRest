using System.Text.Json;
using System.Text.Json.Serialization;

namespace FosRest.Engine;

/// <summary>How an engine applies the API version to a request URL.</summary>
public enum ApiVersionMode
{
    /// <summary>No versioning.</summary>
    None,
    /// <summary><c>{BaseUrl}/{version}/{resource}</c>, e.g. Graph's <c>v1.0</c>.</summary>
    PathSegment,
    /// <summary><c>{BaseUrl}/{resource}?api-version={version}</c>, e.g. Azure Resource Manager.</summary>
    QueryParam,
}

/// <summary>Where the resolved credential goes on each request.</summary>
public enum AuthLocation
{
    /// <summary>In <see cref="EngineConfig.AuthHeaderName"/>, formatted by <see cref="EngineConfig.AuthHeaderValueTemplate"/>.</summary>
    Header,
    /// <summary>On the URL as <see cref="EngineConfig.AuthQueryParamName"/>=credential (e.g. FortiOS).</summary>
    Query,
}

/// <summary>How a credential is obtained for an engine.</summary>
public enum AuthScheme
{
    /// <summary>No credential, or the caller passes one per request.</summary>
    None,
    ApiKey,
    Basic,
    OAuth2ClientCredentials,
    /// <summary>The caller already holds a refresh token.</summary>
    OAuth2RefreshToken,
    /// <summary>RFC 8628 interactive sign-in. The session then behaves like <see cref="OAuth2RefreshToken"/>.</summary>
    OAuth2DeviceCode,
    /// <summary>Login, refresh and logout are delegated to a registered <see cref="AuthPlugin"/>.</summary>
    Custom,
    /// <summary>
    /// The resource owner password grant: a username and password (and client ID) for a token, e.g. FortiCloud's IAM API
    /// users. With a refresh token in the answer the session then behaves like <see cref="OAuth2RefreshToken"/>; without
    /// one it signs in again before the token expires.
    /// </summary>
    OAuth2Password,
    /// <summary>
    /// A JSON-RPC engine's own sign-in (<see cref="JsonRpcConfig.LoginUrl"/>, FortiManager's <c>/sys/login/user</c>): a username
    /// and password <c>exec</c>'d for a session, which then goes in every envelope rather than a header. Disconnecting logs out.
    /// </summary>
    JsonRpcLogin,
    /// <summary>
    /// A person signs in in the browser (authorization code with PKCE, redirected to a listener on localhost) - or with a
    /// device code where no browser can open. The session then behaves like <see cref="OAuth2RefreshToken"/>.
    /// </summary>
    OAuth2Interactive,
}

/// <summary>How a 404 response is treated.</summary>
public enum NotFoundBehavior
{
    /// <summary>Like any other error status.</summary>
    Default,
    /// <summary>An empty result.</summary>
    EmptyResult,
    /// <summary>An empty result, with <see cref="EngineConfig.NotFoundMessage"/> as a warning.</summary>
    EmptyResultWithWarning,
}

/// <summary>
/// A registered REST API: its base URL, versioning, paging and error shape, and auth scheme.
/// Everything <see cref="FosRestClient"/> knows about an API comes from here - it has no per-API code.
/// </summary>
/// <remarks>
/// Property paths (<see cref="NextLinkPath"/>, <see cref="TotalCountPath"/>, ...) are sequences of property names
/// walked in order, so <c>["links", "next", "uri"]</c> reads <c>body.links.next.uri</c>, while
/// <c>["@odata.nextLink"]</c> is one literal property name. An empty path means the API has no such field.
/// </remarks>
public sealed record EngineConfig
{
    /// <summary>The engine's name: what requests, sessions and generated cmdlets refer to it by.</summary>
    public required string Name { get; init; }
    /// <summary>The API's base URL, e.g. <c>https://api.example.com</c>; resource paths go below it. A placeholder such as <c>https://{host}</c> means every session names its own.</summary>
    public required string BaseUrl { get; init; }

    /// <summary>How the API version goes on a request: not at all (default), as a path segment, or as an api-version query parameter.</summary>
    public ApiVersionMode ApiVersionMode { get; init; } = ApiVersionMode.None;
    /// <summary>Every request must carry an API version; there is no default.</summary>
    public bool ApiVersionRequired { get; init; }
    /// <summary>The API version requests use when they name none.</summary>
    public string? ApiVersionDefault { get; init; }
    /// <summary>When not empty, the only API versions accepted.</summary>
    public IReadOnlyList<string> ApiVersionValidateSet { get; init; } = [];

    /// <summary>URL-encode <c>$filter</c> values (PartnerCenter, Defender, Power BI need it; Graph and Azure do not).</summary>
    public bool EncodeFilter { get; init; }
    /// <summary>Send <c>ConsistencyLevel: eventual</c> whenever the resource asks for <c>$count=true</c> (Graph).</summary>
    public bool AddConsistencyLevel { get; init; }
    /// <summary>
    /// Sent as <c>If-Match</c> on every PATCH, PUT and DELETE that doesn't send its own: Business Central's <c>*</c>, which it
    /// wants on updates and deletes (change whatever version is current). A caller's <c>If-Match</c> (an ETag) replaces it.
    /// </summary>
    public string? IfMatch { get; init; }

    // --- Paging. Three models: a next-page URL in the body or a Link header, or a computed page/cursor parameter.

    /// <summary>Path to a ready-to-follow next-page URL in a list response body, e.g. <c>["@odata.nextLink"]</c>.</summary>
    public IReadOnlyList<string> NextLinkPath { get; init; } = [];
    /// <summary>The next-page URL is host-relative and needs <see cref="BaseUrl"/> in front of it.</summary>
    public bool NextLinkIsRelative { get; init; }
    /// <summary>
    /// A response header with the next page: an RFC 5988 <c>Link</c> value with <c>rel="next"</c> (Meraki), or just the URL
    /// (TOPdesk's <c>X-Next-Page-Url</c>). Used when the body has no next link.
    /// </summary>
    public string? NextLinkHeaderName { get; init; }
    /// <summary>Candidate property names, tried in order, holding a list response's items. Empty: list responses are bare arrays.</summary>
    public IReadOnlyList<string> ItemsPaths { get; init; } = ["value"];
    /// <summary>
    /// Path to the resource in a single response's envelope - Cloudflare's <c>result</c> of <c>{ success, errors, result }</c>.
    /// A get, create, update or action returns what is there (the whole body when it isn't). Empty: responses are the resource.
    /// </summary>
    public IReadOnlyList<string> ResultPath { get; init; } = [];
    /// <summary>
    /// A get by id answers with an array holding the one item (FortiOS's <c>results: [ {...} ]</c>): the first item is
    /// the resource. Writes and actions are returned as they come.
    /// </summary>
    public bool SingleResultInArray { get; init; }
    /// <summary>Turns on computed paging: the query parameter set on every request (Cloudflare's <c>page</c>).</summary>
    public string? PageParamName { get; init; }
    /// <summary>The page parameter's value on the first request; later pages increment it.</summary>
    public int PageStartValue { get; init; } = 1;
    /// <summary>
    /// Cursor paging: the next page parameter value is read from this path in the previous response (UniFi's <c>nextToken</c>).
    /// The first request has no page parameter; paging stops when the response has no next value.
    /// </summary>
    public IReadOnlyList<string> PageValuePath { get; init; } = [];
    /// <summary>
    /// Path to a grand total; computed paging stops once that many items have arrived. Without it, paging stops at the first
    /// empty page. With it, a list whose operation has an offset parameter pages by raising it (UniFi Network's <c>offset</c>).
    /// </summary>
    public IReadOnlyList<string> TotalCountPath { get; init; } = [];
    /// <summary>Path to a count telling an empty list apart from a single resource.</summary>
    public IReadOnlyList<string> EmptyCountPath { get; init; } = [];

    /// <summary>
    /// Set for a JSON-RPC API (FortiManager): requests are sent as envelopes to one endpoint and answers unwrapped - see
    /// <see cref="JsonRpcConfig"/>. Paging, items and result paths then apply to the answer's data.
    /// </summary>
    public JsonRpcConfig? JsonRpc { get; init; }

    // --- Errors.

    /// <summary>Path to the error message. An array anywhere on the path is walked element by element and the results joined.</summary>
    public IReadOnlyList<string> ErrorMessagePath { get; init; } = [];
    /// <summary>Path to the machine-readable error code, resolved like <see cref="ErrorMessagePath"/>.</summary>
    public IReadOnlyList<string> ErrorCodePath { get; init; } = [];
    /// <summary>How a 404 is treated: like any error (default), as an empty result, or as an empty result with a warning.</summary>
    public NotFoundBehavior NotFoundBehavior { get; init; } = NotFoundBehavior.Default;
    /// <summary>The warning written for a 404 when <see cref="NotFoundBehavior"/> is EmptyResultWithWarning.</summary>
    public string? NotFoundMessage { get; init; }

    // --- Auth.

    /// <summary>The header the credential goes in. Default <c>Authorization</c>.</summary>
    public string AuthHeaderName { get; init; } = "Authorization";
    /// <summary>A <see cref="string.Format(string, object)"/> template for the header value: <c>Bearer {0}</c>, <c>{0}</c> for a raw key, <c>Basic {0}</c>.</summary>
    public string AuthHeaderValueTemplate { get; init; } = "Bearer {0}";
    /// <summary>Where the credential goes on each request: a header (default) or the query string.</summary>
    public AuthLocation AuthLocation { get; init; } = AuthLocation.Header;
    /// <summary>The query parameter the credential goes in when <see cref="AuthLocation"/> is Query. Default <c>access_token</c>.</summary>
    public string AuthQueryParamName { get; init; } = "access_token";
    /// <summary>Send no auth header at all, for APIs whose credential lives in the request body (JSON-RPC sessions).</summary>
    public bool SuppressAuthHeader { get; init; }
    /// <summary>Skip TLS certificate validation, for devices on a self-signed certificate (FortiGate).</summary>
    public bool SkipCertificateCheck { get; init; }
    /// <summary>How a credential is obtained when a connect call names no scheme.</summary>
    public AuthScheme AuthScheme { get; init; } = AuthScheme.None;
    /// <summary>
    /// The schemes a connect may name besides <see cref="AuthScheme"/>: FortiManager's API key and FortiCloud sign-in next to
    /// its own login. A generated Connect cmdlet gets a parameter set for each.
    /// </summary>
    public IReadOnlyList<AuthScheme> OtherAuthSchemes { get; init; } = [];
    /// <summary>OAuth2 token endpoint. May contain <c>{TenantId}</c>.</summary>
    public string? TokenUrl { get; init; }
    /// <summary>Token requests send their fields as a JSON object rather than a form (FortiCloud's IAM).</summary>
    public bool TokenRequestJson { get; init; }
    /// <summary>The OAuth2 scope requested when a connect call names none, e.g. <c>https://graph.microsoft.com/.default</c>.</summary>
    public string? DefaultScope { get; init; }
    /// <summary>The <see cref="AuthPlugin"/> used by <see cref="AuthScheme.Custom"/> when a connect call names none.</summary>
    public string? AuthPluginName { get; init; }
    /// <summary>
    /// For a Microsoft API: the app registration a device code connect without a client ID finds or makes in the tenant
    /// (through Microsoft Graph, once per tenant) and signs in as - so the engine works in any tenant without an app of
    /// its own. Null: a device code connect needs a client ID.
    /// </summary>
    public AppRegistrationConfig? AppRegistration { get; init; }
    /// <summary>
    /// The public client a person signs in as when a connect names no client ID and the engine has no
    /// <see cref="AppRegistration"/>: Microsoft's own apps every tenant has, e.g. Microsoft Graph Command Line Tools
    /// (<c>14d82eec-204b-4c2f-b7e8-296a70dab67e</c>) for Graph. For <see cref="AuthScheme.OAuth2Password"/>, the client an
    /// API user signs in to when a connect names none: FortiCloud's <c>fortiztp</c>.
    /// </summary>
    public string? DefaultClientId { get; init; }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Reads an engine from JSON (camelCase property names, enums as strings).</summary>
    public static EngineConfig FromJson(string json) =>
        JsonSerializer.Deserialize<EngineConfig>(json, JsonOptions)
        ?? throw new JsonException("Engine config JSON was null.");

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);
}
