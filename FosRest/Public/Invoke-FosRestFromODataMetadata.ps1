function Invoke-FosRestFromODataMetadata {
    <#
    .SYNOPSIS
        End-to-end, for APIs that expose OData v4 $metadata instead of an OpenAPI spec (e.g.
        Business Central, which has no downloadable openapi.json/.yaml): point this at a live
        $metadata endpoint plus a target module name/auth scheme, and get back a fully working,
        importable PowerShell module — same output shape as Invoke-FosRestFromSpec.

    .DESCRIPTION
        The OData counterpart of Invoke-FosRestFromSpec. Ties together
        Resolve-FosRestODataMetadata (fetches the live, authenticated $metadata document —
        unlike a static OpenAPI file, this requires a credential, resolved from a
        Connect-FosRestSession session for -Engine unless -AccessToken is given directly),
        ConvertFrom-FosRestODataMetadata (parses the CSDL into entity types/sets),
        Register-FosRestEngine, and Invoke-FosRestODataBulkGenerate (drafts + generates
        Get/New/Set/Remove cmdlets for every entity set).

        Not Business-Central-specific — any OData v4 service's $metadata works the same way.

    .PARAMETER MetadataUrl
        The full $metadata endpoint URL, e.g.
        'https://api.businesscentral.dynamics.com/v2.0/{tenant}/{env}/api/v2.0/$metadata'.
    .PARAMETER ModulesRoot
        Root folder the target module is created under (or already lives under).
    .PARAMETER Module
        Target module name, e.g. 'PS.BusinessCentral'.
    .PARAMETER Engine
        Name to register this API as in FosRest.Engine. Defaults to -Module with the leading
        'PS.' stripped. Also used to resolve an access token from Connect-FosRestSession if
        -AccessToken isn't supplied — connect a session for this engine name before calling.
    .PARAMETER Prefix
        Cmdlet noun prefix. Defaults to 'PS'.
    .PARAMETER BaseUrl
        The API's base URL that generated requests are sent to. Defaults to -MetadataUrl with
        its trailing '/$metadata' segment stripped.
    .PARAMETER AuthScheme
        'None', 'ApiKey', 'Basic', 'OAuth2ClientCredentials', or 'OAuth2RefreshToken'. Defaults
        to 'None'.
    .PARAMETER AuthHeaderName
        HTTP header the credential is sent in. Defaults to 'Authorization'.
    .PARAMETER AuthHeaderValueTemplate
        -f format string applied to the credential. Defaults to 'Bearer {0}'.
    .PARAMETER TokenUrl
        OAuth2 token endpoint (only for the OAuth2* auth schemes). May contain '{TenantId}'.
    .PARAMETER DefaultScope
        Default OAuth2 scope requested (only for the OAuth2* auth schemes).
    .PARAMETER AccessToken
        Explicit credential for fetching $metadata, bypassing session lookup. Only affects the
        one-time $metadata fetch — generated cmdlets still resolve their own token per call from
        the connected session, same as always.
    .PARAMETER RequireInsertable
        Only generate for entity sets that support POST (skip read-only ones).

    .EXAMPLE
        Connect-FosRestSession -Engine BusinessCentral -TenantId $TenantId -ClientId $ClientId -ClientSecret (ConvertTo-SecureString $env:CLIENT_SECRET -AsPlainText -Force) -RefreshToken $RefreshToken
        Invoke-FosRestFromODataMetadata -MetadataUrl 'https://api.businesscentral.dynamics.com/v2.0/$TenantId/Production/api/v2.0/$metadata' `
            -ModulesRoot .\PS.Microsoft -Module PS.BusinessCentral -Engine BusinessCentral `
            -AuthScheme OAuth2RefreshToken -TokenUrl 'https://login.microsoftonline.com/{TenantId}/oauth2/v2.0/token' -DefaultScope 'https://api.businesscentral.dynamics.com/.default'
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]
        [string]$MetadataUrl,

        [Parameter(Mandatory)]
        [string]$ModulesRoot,

        [Parameter(Mandatory)]
        [string]$Module,

        [string]$Engine = ($Module -replace '^PS\.', ''),

        [string]$Prefix = 'PS',

        [string]$BaseUrl = ($MetadataUrl -replace '/\$metadata.*$', ''),

        [ValidateSet('None', 'ApiKey', 'Basic', 'OAuth2ClientCredentials', 'OAuth2RefreshToken')]
        [string]$AuthScheme = 'None',

        [string]$AuthHeaderName = 'Authorization',
        [string]$AuthHeaderValueTemplate = 'Bearer {0}',
        [string]$TokenUrl,
        [string]$DefaultScope,

        [string]$AccessToken,

        [switch]$RequireInsertable
    )

    Register-FosRestEngine -Name $Engine -BaseUrl $BaseUrl `
        -ApiVersionMode None -ItemsPaths @('value') `
        -NextLinkPath @('@odata.nextLink') -EmptyCountPath @('@odata.count') `
        -ErrorMessagePath @('error', 'message') -ErrorCodePath @('error', 'code') `
        -AuthHeaderName $AuthHeaderName -AuthHeaderValueTemplate $AuthHeaderValueTemplate `
        -AuthScheme $AuthScheme -TokenUrl $TokenUrl -DefaultScope $DefaultScope

    $metadataXml = Resolve-FosRestODataMetadata -MetadataUrl $MetadataUrl -Engine $Engine -AccessToken $AccessToken
    $metadata = ConvertFrom-FosRestODataMetadata -MetadataXml $metadataXml
    Write-Host "Parsed $($metadata.EntitySets.Count) entity sets from `$metadata." -ForegroundColor Cyan

    $configDir = Join-Path (Split-Path -Parent $PSScriptRoot) 'ResourceConfig'
    New-Item -ItemType Directory -Force -Path $configDir | Out-Null
    $configOutputPath = Join-Path $configDir "$($Module -replace '\.', '-')-odata-bulk.json"

    return Invoke-FosRestODataBulkGenerate `
        -Metadata $metadata `
        -ModulesRoot $ModulesRoot `
        -Module $Module `
        -Engine $Engine `
        -Prefix $Prefix `
        -RequestFunction 'Invoke-FosRestRequest' `
        -UriFunction 'New-FosRestUri' `
        -ConfigOutputPath $configOutputPath `
        -RequireInsertable:$RequireInsertable
}
