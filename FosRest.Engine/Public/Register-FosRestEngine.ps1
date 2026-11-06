function Register-FosRestEngine {
    <#
    .SYNOPSIS
        Registers (or updates) a REST API "engine" definition — the base URL, paging/error
        shape, and auth scheme Invoke-FosRestRequest/Get-FosRestAccessToken need to talk to it.
    .DESCRIPTION
        This is what makes FosRest.Engine generic rather than Microsoft-specific: any REST API
        can be registered this way, not just the five built-in Microsoft engines (Graph, Azure,
        PartnerCenter, Defender, PowerBI — themselves registered through this exact same
        function, see Get-FosRestEngineRegistry, not special-cased).

        Re-registering an existing engine name overwrites its definition.
    .PARAMETER Name
        The engine's identifier, used as -Engine on Invoke-FosRestRequest/New-FosRestUri.
    .PARAMETER BaseUrl
        The API's base URL, e.g. 'https://api.example.com'.
    .PARAMETER ApiVersionMode
        How the API version is applied: 'PathSegment' (.../v1/resource), 'QueryParam'
        (...?api-version=X), or 'None' (no versioning). Defaults to 'None'.
    .PARAMETER ApiVersionRequired
        If set, callers must supply -APIVersion on every request (no default).
    .PARAMETER ApiVersionDefault
        Default API version used when the caller doesn't specify one.
    .PARAMETER ApiVersionValidateSet
        Optional allow-list of valid API version values.
    .PARAMETER EncodeFilter
        URL-encode $filter values (needed by some APIs, not others).
    .PARAMETER AddConsistencyLevel
        Add a ConsistencyLevel: eventual header whenever the resource contains $count=true
        (a Microsoft Graph-specific quirk, but harmless to leave off for other APIs).
    .PARAMETER NextLinkPath
        Property-path segments (see Get-FosRestPropertyByPath) to the paging next-link field in a
        list response, e.g. @('@odata.nextLink') or @('links','next','uri').
    .PARAMETER NextLinkIsRelative
        Whether the next-link value is host-relative (needs BaseUrl prepended) rather than a
        full absolute URL.
    .PARAMETER NextLinkHeaderName
        Name of an HTTP RESPONSE HEADER (not a body field) that carries the next-page URL as an
        RFC 5988 Link header — e.g. Cisco Meraki's Dashboard API: '<https://...>; rel="next"',
        possibly alongside other relations ('rel="prev"', etc.) in the same header value. Checked
        whenever -NextLinkPath (a body field) doesn't produce a value — either source works the
        same way from there (follow the extracted URL as the next request verbatim). Requires
        PowerShell 6+ (uses Invoke-RestMethod's -ResponseHeadersVariable); on Windows PowerShell
        5.1 this silently has no effect and pagination for that engine stops after the first page,
        same as leaving it unset.
    .PARAMETER ItemsPaths
        Candidate property-path segments (tried in order) to the array of items in a list
        response, e.g. @('value') or @('items', 'value').
    .PARAMETER PageParamName
        Enables "computed" pagination for APIs that never hand back a ready-to-use next-page URL
        at all (body or header) — instead the caller has to know a query-string parameter name to
        set on each subsequent request itself, e.g. Cloudflare's 'page' (?page=2, ?page=3, ...).
        Presence of this parameter is what turns computed pagination on; omit it entirely for
        engines with no pagination, or that use -NextLinkPath/-NextLinkHeaderName instead.
    .PARAMETER PageStartValue
        The value used for -PageParamName on the very first request (always set explicitly, never
        left to the API's own default) and the starting point for auto-increment between requests
        thereafter. Defaults to 1 (the overwhelmingly common convention); set to 0 for a
        zero-indexed API.
    .PARAMETER PageValuePath
        Optional. When given, the NEXT request's -PageParamName value is read from this body path
        in the PREVIOUS response (cursor-style pagination, e.g. a returned 'nextCursor' field) —
        the response arriving from -PageParamName's own current value dictates what to send next,
        rather than a simple arithmetic increment. Stops when this path resolves to null/empty.
        When omitted (the common case, e.g. Cloudflare's plain page numbers), the next value is
        just the previous one plus 1.
    .PARAMETER TotalCountPath
        Optional. Body path to a grand-total item count (e.g. Cloudflare's
        result_info.total_count) — computed pagination keeps requesting further pages while the
        running total of accumulated items is still less than this value. When omitted, computed
        pagination instead stops as soon as a page comes back with zero items — safe and general,
        just potentially one extra (empty) request at the very end compared to knowing the exact
        total up front.
    .PARAMETER EmptyCountPath
        Property-path segments to a count field used to distinguish "empty result" from
        "single non-list resource returned".
    .PARAMETER ErrorMessagePath
        Property-path segments to the human-readable error message in an error response body.
    .PARAMETER ErrorCodePath
        Property-path segments to the machine error code in an error response body.
    .PARAMETER NotFoundBehavior
        How to treat a 404: 'Default' (normal warn/throw handling), 'EmptyResult' (silently
        treat as an empty list), or 'EmptyResultWithWarning' (treat as empty but warn with
        -NotFoundMessage).
    .PARAMETER NotFoundMessage
        Warning message used when -NotFoundBehavior is 'EmptyResultWithWarning'.
    .PARAMETER AuthHeaderName
        The HTTP header the credential is sent in. Defaults to 'Authorization'. Ignored when
        -AuthLocation is 'Query'.
    .PARAMETER AuthHeaderValueTemplate
        A -f format string applied to the resolved credential to build the header value.
        Defaults to 'Bearer {0}' (OAuth2 bearer tokens). Use '{0}' for a raw API key header, or
        'Basic {0}' for a pre-encoded Basic auth value. Ignored when -AuthLocation is 'Query'.
    .PARAMETER AuthLocation
        Where the resolved credential goes on each request: 'Header' (default - see
        -AuthHeaderName/-AuthHeaderValueTemplate) or 'Query' (appended to the URL as
        -AuthQueryParamName=<credential>, URL-encoded - e.g. FortiOS's REST API, whose own spec
        declares an apiKey security scheme with `"in": "query", "name": "access_token"`, not a
        header). Mutually exclusive with the header path - when 'Query', no auth header is added
        at all (equivalent in effect to -SuppressAuthHeader, just for a different reason).
    .PARAMETER AuthQueryParamName
        The query-string parameter name the credential is sent as, when -AuthLocation is 'Query'.
        Defaults to 'access_token'.
    .PARAMETER SkipCertificateCheck
        Skip TLS certificate validation for every request to this engine - for APIs reached over
        a self-signed certificate (FortiGate devices ship with one by default). On PowerShell 6+
        this uses Invoke-RestMethod's own -SkipCertificateCheck (per-call, no side effects
        elsewhere). On Windows PowerShell 5.1, which has no such per-call option, this falls back
        to a process-wide System.Net.ServicePointManager.CertificatePolicy override for the
        duration of each request - a known, unavoidable limitation of that platform's HTTP stack,
        not scoped to just this engine's calls while it's active.
    .PARAMETER AuthScheme
        How Get-FosRestAccessToken should obtain a credential for this engine: 'None' (caller
        supplies a pre-obtained credential directly), 'ApiKey', 'Basic', 'OAuth2ClientCredentials',
        'OAuth2RefreshToken' (caller already has a refresh token from somewhere),
        'OAuth2DeviceCode' (Connect-FosRestSession only — interactively bootstraps the first
        refresh token via RFC 8628, then behaves like 'OAuth2RefreshToken' from then on), or
        'Custom' (Connect-FosRestSession only — delegates login/refresh/logout entirely to a
        plugin registered via Register-FosRestAuthPlugin; see -AuthPluginName). Defaults to
        'None'.
    .PARAMETER TokenUrl
        OAuth2 token endpoint for this engine (only relevant for the OAuth2* auth schemes). May
        contain a '{TenantId}' placeholder, resolved by Get-FosRestAccessToken -TenantId for
        multi-tenant identity platforms (e.g. Microsoft's).
    .PARAMETER DefaultScope
        Default OAuth2 scope requested for this engine (only relevant for the OAuth2* auth
        schemes) — overridable per-call via Get-FosRestAccessToken -Scope.
    .PARAMETER AuthPluginName
        Default plugin name for AuthScheme 'Custom' (see Register-FosRestAuthPlugin), used when
        Connect-FosRestSession isn't given -AuthPluginName explicitly. Not required at
        registration time — the plugin only needs to exist by the time Connect-FosRestSession
        actually runs.
    .PARAMETER SuppressAuthHeader
        Skip adding the Authorization (or AuthHeaderName) header entirely on every
        Invoke-FosRestRequest call. For APIs whose credential belongs somewhere other than an
        HTTP header — e.g. a JSON-RPC session token embedded in the request body — where an
        auto-injected header would otherwise just be ignored noise the server never asked for.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]
        [string]$Name,

        [Parameter(Mandatory)]
        [string]$BaseUrl,

        [ValidateSet('PathSegment', 'QueryParam', 'None')]
        [string]$ApiVersionMode = 'None',

        [switch]$ApiVersionRequired,
        [string]$ApiVersionDefault,
        [string[]]$ApiVersionValidateSet,

        [switch]$EncodeFilter,
        [switch]$AddConsistencyLevel,

        [string[]]$NextLinkPath = @(),
        [switch]$NextLinkIsRelative,
        [string]$NextLinkHeaderName,
        [string[]]$ItemsPaths = @('value'),
        [string]$PageParamName,
        [int]$PageStartValue = 1,
        [string[]]$PageValuePath = @(),
        [string[]]$TotalCountPath = @(),
        [string[]]$EmptyCountPath = @(),
        [string[]]$ErrorMessagePath = @(),
        [string[]]$ErrorCodePath = @(),

        [ValidateSet('Default', 'EmptyResult', 'EmptyResultWithWarning')]
        [string]$NotFoundBehavior = 'Default',
        [string]$NotFoundMessage,

        [string]$AuthHeaderName = 'Authorization',
        [string]$AuthHeaderValueTemplate = 'Bearer {0}',

        [ValidateSet('Header', 'Query')]
        [string]$AuthLocation = 'Header',
        [string]$AuthQueryParamName = 'access_token',

        [switch]$SkipCertificateCheck,

        [ValidateSet('None', 'ApiKey', 'Basic', 'OAuth2ClientCredentials', 'OAuth2RefreshToken', 'OAuth2DeviceCode', 'Custom')]
        [string]$AuthScheme = 'None',
        [string]$TokenUrl,
        [string]$DefaultScope,
        [string]$AuthPluginName,
        [switch]$SuppressAuthHeader
    )

    $registry = Get-FosRestEngineRegistry
    $registry[$Name] = @{
        BaseUrl                 = $BaseUrl
        ApiVersionMode          = $ApiVersionMode
        ApiVersionRequired      = [bool]$ApiVersionRequired
        ApiVersionDefault       = $ApiVersionDefault
        ApiVersionValidateSet   = $ApiVersionValidateSet
        EncodeFilter            = [bool]$EncodeFilter
        AddConsistencyLevel     = [bool]$AddConsistencyLevel
        NextLinkPath            = $NextLinkPath
        NextLinkIsRelative      = [bool]$NextLinkIsRelative
        NextLinkHeaderName      = $NextLinkHeaderName
        ItemsPaths              = $ItemsPaths
        PageParamName           = $PageParamName
        PageStartValue          = $PageStartValue
        PageValuePath           = $PageValuePath
        TotalCountPath          = $TotalCountPath
        EmptyCountPath          = $EmptyCountPath
        ErrorMessagePath        = $ErrorMessagePath
        ErrorCodePath           = $ErrorCodePath
        NotFoundBehavior        = $NotFoundBehavior
        NotFoundMessage         = $NotFoundMessage
        AuthHeaderName          = $AuthHeaderName
        AuthHeaderValueTemplate = $AuthHeaderValueTemplate
        AuthLocation            = $AuthLocation
        AuthQueryParamName      = $AuthQueryParamName
        SkipCertificateCheck    = [bool]$SkipCertificateCheck
        AuthScheme              = $AuthScheme
        TokenUrl                = $TokenUrl
        DefaultScope            = $DefaultScope
        AuthPluginName          = $AuthPluginName
        SuppressAuthHeader      = [bool]$SuppressAuthHeader
    }
}
