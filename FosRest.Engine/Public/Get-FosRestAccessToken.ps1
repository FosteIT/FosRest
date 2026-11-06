function Get-FosRestAccessToken {
    <#
    .SYNOPSIS
        Obtains a credential (bearer token, API key, or Basic auth value) for use with
        Invoke-FosRestRequest, using whichever auth scheme the target API requires.

    .DESCRIPTION
        Not Microsoft-specific — supports four auth schemes:
          - ApiKey: returns -ApiKey as-is (no exchange).
          - Basic: returns a base64 "username:password" value.
          - OAuth2ClientCredentials: server-to-server grant against an arbitrary -TokenUrl.
          - OAuth2RefreshToken: refresh_token grant against an arbitrary -TokenUrl.

        Pass -Engine to pull -AuthScheme/-TokenUrl/-Scope defaults from a previously registered
        engine (see Register-FosRestEngine) instead of specifying them by hand every call —
        explicit parameters still override whatever the engine registered. -TokenUrl may contain
        a '{TenantId}' placeholder (as Microsoft's identity platform engines do, since the token
        endpoint is per-tenant), resolved via -TenantId.

    .PARAMETER AuthScheme
        'ApiKey', 'Basic', 'OAuth2ClientCredentials', or 'OAuth2RefreshToken'. Required unless
        resolvable from -Engine's registered AuthScheme.
    .PARAMETER Engine
        A previously registered engine name (Register-FosRestEngine) to pull AuthScheme/TokenUrl/
        Scope defaults from.
    .PARAMETER ApiKey
        The raw API key value (AuthScheme 'ApiKey').
    .PARAMETER Username
        Basic auth username (AuthScheme 'Basic').
    .PARAMETER Password
        Basic auth password (AuthScheme 'Basic').
    .PARAMETER TokenUrl
        OAuth2 token endpoint (AuthScheme 'OAuth2ClientCredentials'/'OAuth2RefreshToken'). May
        contain a '{TenantId}' placeholder.
    .PARAMETER TenantId
        Substituted into -TokenUrl's '{TenantId}' placeholder, if present.
    .PARAMETER ClientId
        OAuth2 client (application) ID.
    .PARAMETER ClientSecret
        OAuth2 client secret, as a SecureString (see ConvertTo-SecureString) — decrypted to
        plaintext only for the moment it's embedded in the token request, never stored as
        plaintext.
    .PARAMETER Scope
        OAuth2 scope to request. Falls back to the engine's DefaultScope if -Engine is given.
    .PARAMETER RefreshToken
        The refresh token (AuthScheme 'OAuth2RefreshToken' only).

    .EXAMPLE
        Get-FosRestAccessToken -Engine Graph -TenantId $TenantId -ClientId $ClientId -ClientSecret $ClientSecret -RefreshToken $RefreshToken

    .EXAMPLE
        Get-FosRestAccessToken -AuthScheme OAuth2ClientCredentials -TokenUrl 'https://example.com/oauth/token' -ClientId $Id -ClientSecret (ConvertTo-SecureString $env:CLIENT_SECRET -AsPlainText -Force) -Scope 'read:things'

    .EXAMPLE
        Get-FosRestAccessToken -AuthScheme ApiKey -ApiKey $env:SOME_API_KEY

    .NOTES
        Author: Birk Foste - FosteIT
    #>
    [CmdletBinding(DefaultParameterSetName = 'Manual')]
    param(
        [Parameter(ParameterSetName = 'Manual')]
        [Parameter(ParameterSetName = 'ByEngine')]
        [ValidateSet('ApiKey', 'Basic', 'OAuth2ClientCredentials', 'OAuth2RefreshToken')]
        [string]$AuthScheme,

        [Parameter(Mandatory, ParameterSetName = 'ByEngine')]
        [string]$Engine,

        [string]$ApiKey,
        [string]$Username,
        [string]$Password,
        [string]$TokenUrl,
        [string]$TenantId,
        [string]$ClientId,
        [SecureString]$ClientSecret,
        [string]$Scope,
        [string]$RefreshToken
    )

    if ($PSCmdlet.ParameterSetName -eq 'ByEngine') {
        $engineConfig = Get-FosRestEngineConfig -Engine $Engine
        if (-not $AuthScheme) { $AuthScheme = $engineConfig.AuthScheme }
        if (-not $TokenUrl)   { $TokenUrl = $engineConfig.TokenUrl }
        if (-not $Scope)      { $Scope = $engineConfig.DefaultScope }
    }

    if (-not $AuthScheme) {
        throw "Could not determine -AuthScheme. Specify it explicitly, or pass -Engine <name> for a registered engine that declares one."
    }
    if ($TokenUrl -and $TenantId) {
        $TokenUrl = $TokenUrl -replace '\{TenantId\}', $TenantId
    }

    switch ($AuthScheme) {
        'ApiKey' {
            if (-not $ApiKey) { throw "-ApiKey is required for AuthScheme 'ApiKey'." }
            return $ApiKey
        }
        'Basic' {
            if (-not $Username -or -not $Password) { throw "-Username and -Password are required for AuthScheme 'Basic'." }
            return [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes("${Username}:${Password}"))
        }
        'OAuth2ClientCredentials' {
            if (-not $TokenUrl -or -not $ClientId -or -not $ClientSecret) {
                throw "-TokenUrl, -ClientId, and -ClientSecret are required for AuthScheme 'OAuth2ClientCredentials'."
            }
            $body = ConvertTo-FosRestOAuth2Body -AuthScheme $AuthScheme -ClientId $ClientId -ClientSecret $ClientSecret -Scope $Scope
            return (Invoke-FosRestTokenExchange -TokenUrl $TokenUrl -Body $body).AccessToken
        }
        'OAuth2RefreshToken' {
            if (-not $TokenUrl -or -not $ClientId -or -not $RefreshToken) {
                throw "-TokenUrl, -ClientId, and -RefreshToken are required for AuthScheme 'OAuth2RefreshToken' (-ClientSecret only if your app registration is confidential, not public)."
            }
            $body = ConvertTo-FosRestOAuth2Body -AuthScheme $AuthScheme -ClientId $ClientId -ClientSecret $ClientSecret -Scope $Scope -RefreshToken $RefreshToken
            return (Invoke-FosRestTokenExchange -TokenUrl $TokenUrl -Body $body).AccessToken
        }
    }
}
