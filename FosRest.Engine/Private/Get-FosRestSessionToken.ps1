function Get-FosRestSessionToken {
    <#
    .SYNOPSIS
        Internal: resolves a valid access token for -Engine from the session established by
        Connect-FosRestSession, consumed by Invoke-FosRestRequest whenever a caller omits
        -AccessToken.
    .DESCRIPTION
        For OAuth2* sessions, silently re-authenticates (client credentials, or the stored
        refresh token) and updates the stored session in place when the current token is
        within 60 seconds of expiry. ApiKey/Basic sessions never expire from FosRest's
        perspective and are returned as-is. AuthScheme 'Custom' sessions behave the same way as
        ApiKey/Basic (returned as-is) unless the plugin's -Login supplied an ExpiresOn, in which
        case the plugin's -Refresh scriptblock (see Register-FosRestAuthPlugin) is called the
        same way an OAuth2 refresh would be.

        Throws if no session is connected for -Engine — callers should either run
        Connect-FosRestSession first, or pass -AccessToken explicitly to bypass sessions
        entirely.
    .PARAMETER Engine
        The engine name to resolve a token for.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)]
        [string]$Engine
    )

    $sessions = Get-FosRestSessionRegistry
    if (-not $sessions.ContainsKey($Engine)) {
        throw "No active session for engine '$Engine'. Call Connect-FosRestSession -Engine $Engine first, or pass -AccessToken explicitly."
    }

    $session = $sessions[$Engine]

    $isOAuth2 = $session.AuthScheme -in @('OAuth2ClientCredentials', 'OAuth2RefreshToken')
    $isExpiringCustom = $session.AuthScheme -eq 'Custom' -and $session.ExpiresOn
    $needsRefresh = ($isOAuth2 -or $isExpiringCustom) -and $session.ExpiresOn -and $session.ExpiresOn -le (Get-Date).ToUniversalTime().AddSeconds(60)

    if ($needsRefresh -and $isOAuth2) {
        $body = ConvertTo-FosRestOAuth2Body -AuthScheme $session.AuthScheme -ClientId $session.ClientId -ClientSecret $session.ClientSecret -Scope $session.Scope -RefreshToken $session.RefreshToken
        $tokenResult = Invoke-FosRestTokenExchange -TokenUrl $session.TokenUrl -Body $body
        if (-not $tokenResult) {
            throw "Failed to silently refresh the access token for engine '$Engine'. See the preceding warning for details. Call Connect-FosRestSession again to re-authenticate."
        }
        $session.AccessToken = $tokenResult.AccessToken
        $session.ExpiresOn = $tokenResult.ExpiresOn
        if ($tokenResult.RefreshToken) { $session.RefreshToken = $tokenResult.RefreshToken }
    }
    elseif ($needsRefresh) {
        $plugin = Get-FosRestAuthPlugin -Name $session.AuthPluginName
        if (-not $plugin.Refresh) {
            throw "Access token for engine '$Engine' expired and auth plugin '$($session.AuthPluginName)' has no -Refresh handler registered (see Register-FosRestAuthPlugin). Call Connect-FosRestSession again to re-authenticate."
        }
        $result = & $plugin.Refresh $session.PluginState
        if (-not $result -or -not $result.AccessToken) {
            throw "Auth plugin '$($session.AuthPluginName)' -Refresh did not return an AccessToken for engine '$Engine'."
        }
        $session.AccessToken = $result.AccessToken
        $session.ExpiresOn = $result.ExpiresOn
        $session.PluginState = $result.State
    }

    return $session.AccessToken
}
