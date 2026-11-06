function ConvertTo-FosRestOAuth2Body {
    <#
    .SYNOPSIS
        Internal: builds the URL-encoded OAuth2 token-endpoint request body for the
        client-credentials or refresh-token grant types. Shared by Get-FosRestAccessToken's
        one-shot exchange and Get-FosRestSessionToken's silent-refresh path, so both stay in
        sync.
    .PARAMETER AuthScheme
        'OAuth2ClientCredentials' or 'OAuth2RefreshToken'.
    .PARAMETER ClientId
        OAuth2 client (application) ID.
    .PARAMETER ClientSecret
        OAuth2 client secret, as a SecureString — decrypted to plaintext only for the moment it's
        embedded in the request body (see ConvertFrom-FosRestSecureStringToPlainText), never
        stored as plaintext. Optional for 'OAuth2RefreshToken' — device-code/public-client app
        registrations (the common case for a flow that hands you a refresh token interactively)
        never have one; only confidential clients do. Effectively required for
        'OAuth2ClientCredentials' (that grant IS the confidential-client flow — the caller enforces
        this, not this shared body-builder).
    .PARAMETER Scope
        OAuth2 scope to request. Optional.
    .PARAMETER RefreshToken
        The refresh token. Required (and only used) for AuthScheme 'OAuth2RefreshToken'.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)]
        [ValidateSet('OAuth2ClientCredentials', 'OAuth2RefreshToken')]
        [string]$AuthScheme,

        [Parameter(Mandatory)]
        [string]$ClientId,

        [SecureString]$ClientSecret,

        [string]$Scope,
        [string]$RefreshToken
    )

    if ($AuthScheme -eq 'OAuth2RefreshToken' -and -not $RefreshToken) {
        throw "-RefreshToken is required for AuthScheme 'OAuth2RefreshToken'."
    }

    $bodyParts = [System.Collections.Generic.List[string]]::new()
    if ($AuthScheme -eq 'OAuth2ClientCredentials') { $bodyParts.Add('grant_type=client_credentials') } else { $bodyParts.Add('grant_type=refresh_token') }
    $bodyParts.Add("client_id=$([System.Web.HttpUtility]::UrlEncode($ClientId))")
    if ($ClientSecret) {
        $plainClientSecret = ConvertFrom-FosRestSecureStringToPlainText -SecureString $ClientSecret
        $bodyParts.Add("client_secret=$([System.Web.HttpUtility]::UrlEncode($plainClientSecret))")
    }
    if ($AuthScheme -eq 'OAuth2RefreshToken') {
        $bodyParts.Add("refresh_token=$([System.Web.HttpUtility]::UrlEncode($RefreshToken))")
    }
    if ($Scope) { $bodyParts.Add("scope=$([System.Web.HttpUtility]::UrlEncode($Scope))") }

    return ($bodyParts -join '&')
}
