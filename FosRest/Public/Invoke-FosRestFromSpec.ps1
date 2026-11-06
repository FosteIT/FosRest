function Invoke-FosRestFromSpec {
    <#
    .SYNOPSIS
        End-to-end: point this at an OpenAPI spec (a local file or an http(s) URL) plus a
        target module name/auth scheme, and get back a fully working, importable PowerShell
        module — folder structure, manifest, loader, cmdlets, and a registered FosRest.Engine
        entry, all in one call.

    .DESCRIPTION
        Ties together every piece built this session: Resolve-FosRestSpecSource (downloads and
        caches remote specs), Get-FosRestOpenApiServerUrl (auto-detects the API's base URL from
        the spec's `servers:` section if -BaseUrl isn't given), Register-FosRestEngine (registers
        the target API against FosRest.Engine with whatever auth scheme it needs), and
        Invoke-FosRestBulkGenerate (enumerates top-level CRUD-capable resources and generates
        Get/New/Set/Remove cmdlets for them — which itself auto-scaffolds the target module via
        New-FosRestModule and refreshes its manifest via Update-FosRestModuleManifest).

        This is not limited to Microsoft APIs — -AuthScheme covers API keys, Basic auth, and both
        common OAuth2 grants against any token endpoint. Point it at any OpenAPI 3.x YAML spec.

    .PARAMETER Spec
        A local file path or http(s) URL to an OpenAPI YAML document.
    .PARAMETER ModulesRoot
        Root folder the target module is created under (or already lives under).
    .PARAMETER Module
        Target module name, e.g. 'PS.GitHub'.
    .PARAMETER Engine
        Name to register this API as in FosRest.Engine (used as -Engine on every generated
        cmdlet's Invoke-FosRestRequest call). Defaults to -Module with the leading 'PS.' stripped.
    .PARAMETER Prefix
        Cmdlet noun prefix. Defaults to 'PS' — NOT -Engine, since Invoke-FosRestBulkGenerate
        already embeds -Engine into each generated noun (e.g. Engine 'Graph' + resource 'users'
        -> noun 'GraphUser'), so a bare 'PS' prefix combines to 'PSGraphUser'; defaulting Prefix
        to the engine name too would double it into 'GraphGraphUser'.
    .PARAMETER BaseUrl
        The API's base URL. Auto-detected from the spec's `servers:` section if omitted.
    .PARAMETER ModuleDescription
        Manifest Description for a newly-scaffolded module.
    .PARAMETER AuthScheme
        'None' (caller always supplies a pre-obtained credential directly), 'ApiKey', 'Basic',
        'OAuth2ClientCredentials', or 'OAuth2RefreshToken'. Defaults to 'None'.
    .PARAMETER AuthHeaderName
        HTTP header the credential is sent in. Defaults to 'Authorization'.
    .PARAMETER AuthHeaderValueTemplate
        -f format string applied to the credential. Defaults to 'Bearer {0}'.
    .PARAMETER TokenUrl
        OAuth2 token endpoint (only for the OAuth2* auth schemes). May contain '{TenantId}'.
    .PARAMETER DefaultScope
        Default OAuth2 scope requested (only for the OAuth2* auth schemes).
    .PARAMETER RequirePost
        Only generate for resources whose collection path supports POST (skip read-only ones).
    .PARAMETER ForceDownload
        Re-download the spec even if a cached copy exists.
    .PARAMETER ForceEngineRegistration
        Re-register -Engine even if it's already registered (overwriting whatever config it has
        with this call's -BaseUrl/-AuthScheme/etc.). By default, if -Engine is already registered
        (e.g. one of FosRest.Engine's pre-seeded Microsoft engines, or something a caller
        registered by hand with a richer pagination/error shape than this generic call would),
        that existing registration is left alone — see Test-FosRestEngineRegistered.

    .EXAMPLE
        Invoke-FosRestFromSpec -Spec .idea\microsoftgraph.v1.0.openapi.yaml `
            -ModulesRoot .\PS.Microsoft -Module PS.Graph -Engine Graph `
            -AuthScheme OAuth2RefreshToken -TokenUrl 'https://login.microsoftonline.com/{TenantId}/oauth2/v2.0/token' -DefaultScope 'https://graph.microsoft.com/.default'

    .EXAMPLE
        Invoke-FosRestFromSpec -Spec 'https://example.com/openapi.yaml' `
            -ModulesRoot .\PS.Microsoft -Module PS.Example -Engine Example `
            -AuthScheme ApiKey -AuthHeaderName 'X-Api-Key' -AuthHeaderValueTemplate '{0}'
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]
        [string]$Spec,

        [Parameter(Mandatory)]
        [string]$ModulesRoot,

        [Parameter(Mandatory)]
        [string]$Module,

        [string]$Engine = ($Module -replace '^PS\.', ''),

        [string]$Prefix = 'PS',

        [string]$BaseUrl,

        [string]$ModuleDescription,

        [ValidateSet('None', 'ApiKey', 'Basic', 'OAuth2ClientCredentials', 'OAuth2RefreshToken')]
        [string]$AuthScheme = 'None',

        [string]$AuthHeaderName = 'Authorization',
        [string]$AuthHeaderValueTemplate = 'Bearer {0}',
        [string]$TokenUrl,
        [string]$DefaultScope,

        [switch]$RequirePost,
        [switch]$ForceDownload,
        [switch]$ForceEngineRegistration
    )

    $resolvedSpec = Resolve-FosRestSpecSource -Spec $Spec -Force:$ForceDownload

    if ($ForceEngineRegistration -or -not (Test-FosRestEngineRegistered -Name $Engine)) {
        if (-not $BaseUrl) {
            $BaseUrl = Get-FosRestOpenApiServerUrl -SpecPath $resolvedSpec
            if (-not $BaseUrl) {
                throw "Could not auto-detect a base URL from the spec's servers: section. Pass -BaseUrl explicitly."
            }
            Write-Host "Auto-detected base URL: $BaseUrl" -ForegroundColor Cyan
        }

        Register-FosRestEngine -Name $Engine -BaseUrl $BaseUrl `
            -ApiVersionMode None -ItemsPaths @('value') `
            -AuthHeaderName $AuthHeaderName -AuthHeaderValueTemplate $AuthHeaderValueTemplate `
            -AuthScheme $AuthScheme -TokenUrl $TokenUrl -DefaultScope $DefaultScope
    }
    else {
        Write-Verbose "Engine '$Engine' is already registered — leaving its existing configuration in place. Pass -ForceEngineRegistration to override."
    }

    $configDir = Join-Path (Split-Path -Parent $PSScriptRoot) 'ResourceConfig'
    New-Item -ItemType Directory -Force -Path $configDir | Out-Null
    $configOutputPath = Join-Path $configDir "$($Module -replace '\.', '-')-bulk.json"

    return Invoke-FosRestBulkGenerate `
        -SpecPath $resolvedSpec `
        -ModulesRoot $ModulesRoot `
        -Module $Module `
        -Engine $Engine `
        -Prefix $Prefix `
        -RequestFunction 'Invoke-FosRestRequest' `
        -UriFunction 'New-FosRestUri' `
        -ConfigOutputPath $configOutputPath `
        -RequirePost:$RequirePost
}
