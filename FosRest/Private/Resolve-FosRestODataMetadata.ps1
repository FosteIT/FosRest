function Resolve-FosRestODataMetadata {
    <#
    .SYNOPSIS
        Internal: fetches an OData v4 $metadata document (CSDL/XML) from a live, authenticated
        API endpoint — unlike Resolve-FosRestSpecSource's plain download+cache of a static
        OpenAPI file, $metadata is per-tenant/per-environment and requires a credential to read.
    .DESCRIPTION
        Not Microsoft- or Business-Central-specific — any OData v4 service's $metadata endpoint
        works the same way. Builds its auth header from the target -Engine's registered
        AuthHeaderName/AuthHeaderValueTemplate (see Register-FosRestEngine), so the request looks
        exactly like a normal Invoke-FosRestRequest call. If -AccessToken isn't supplied, resolves
        one from the session Connect-FosRestSession established for -Engine.
    .PARAMETER MetadataUrl
        The full $metadata endpoint URL, e.g.
        'https://api.businesscentral.dynamics.com/v2.0/{tenant}/{env}/api/v2.0/$metadata'.
    .PARAMETER Engine
        The registered engine name (see Register-FosRestEngine) — used both to resolve the auth
        header shape and, if -AccessToken is omitted, the connected session's token.
    .PARAMETER AccessToken
        Optional explicit credential, bypassing the session lookup.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)]
        [string]$MetadataUrl,

        [Parameter(Mandatory)]
        [string]$Engine,

        [string]$AccessToken
    )

    if (-not $AccessToken) {
        $AccessToken = Get-FosRestSessionToken -Engine $Engine
    }

    $engineConfig = Get-FosRestEngineConfig -Engine $Engine
    $authHeaderName = if ($engineConfig.AuthHeaderName) { $engineConfig.AuthHeaderName } else { 'Authorization' }
    $authHeaderTemplate = if ($engineConfig.AuthHeaderValueTemplate) { $engineConfig.AuthHeaderValueTemplate } else { 'Bearer {0}' }

    $headers = @{ $authHeaderName = ($authHeaderTemplate -f $AccessToken) }
    $response = Invoke-WebRequest -Uri $MetadataUrl -Headers $headers -ErrorAction Stop
    return $response.Content
}
