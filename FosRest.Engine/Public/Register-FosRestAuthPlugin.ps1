function Register-FosRestAuthPlugin {
    <#
    .SYNOPSIS
        Registers a custom login/refresh/logout flow as a named plugin, for APIs whose auth
        doesn't fit any built-in AuthScheme (ApiKey/Basic/OAuth2*) — e.g. a token that lives
        inside a request body instead of a header, a multi-step exchange, cookies, MFA, or
        anything else genuinely bespoke to one vendor.
    .DESCRIPTION
        A plugin is just PowerShell — three scriptblocks with a small, fixed contract, invoked
        by Connect-FosRestSession/Get-FosRestSessionToken/Disconnect-FosRestSession so the rest
        of FosRest.Engine never needs to know what's actually inside them. This is deliberately
        NOT a JSON/config-driven flow — login flows are exactly the kind of thing that outgrows a
        rigid schema the moment a vendor does something unusual, so plugins get full, ordinary
        PowerShell instead.

        -Login (required): param($Params) — $Params is whatever hashtable/object the caller
        passed as Connect-FosRestSession's -PluginParams, untouched. Must return an object with
        at least an AccessToken property:
            @{ AccessToken = '<token>'; ExpiresOn = [datetime]<optional, UTC>; State = <optional> }
        ExpiresOn omitted/$null means the token is treated as never expiring (like ApiKey/Basic).
        State is opaque — passed back to -Refresh/-Logout untouched; put whatever they'll need
        there (a refresh token, the resolved base URL, a cookie container, ...).

        -Refresh (optional): param($State) — called automatically by Get-FosRestSessionToken when
        the stored ExpiresOn is within 60 seconds, mirroring the built-in OAuth2RefreshToken
        scheme. Same return shape as -Login. If omitted and the token expires, callers get a clear
        error telling them to reconnect rather than a silent stale-token reuse.

        -Logout (optional): param($State) — called by Disconnect-FosRestSession before the
        session is dropped, for APIs with a real server-side logout call. Failures are warned,
        not thrown — logout best-effort shouldn't block clearing the local session.
    .PARAMETER Name
        The plugin's identifier, used as Connect-FosRestSession -AuthPluginName. Must be
        namespaced as '<Engine>.<PluginName>' (e.g. 'FortiManager.OnPrem',
        'FortiManager.Cloud') — plugins register into one process-wide registry, and a flat name
        risks colliding across unrelated generated modules that both happen to pick e.g. 'OnPrem'.
    .PARAMETER Login
        Scriptblock implementing the login flow. See .DESCRIPTION for the contract.
    .PARAMETER Refresh
        Scriptblock implementing silent token refresh. Optional — see .DESCRIPTION.
    .PARAMETER Logout
        Scriptblock implementing server-side logout. Optional — see .DESCRIPTION.
    .EXAMPLE
        Register-FosRestAuthPlugin -Name 'FortiManager.OnPrem' -Login {
            param($Params)
            $envelope = @{ method = 'exec'; params = @(@{ url = 'sys/login/user'; data = @{ user = $Params.Username; passwd = $Params.Password } }); id = 1 }
            $response = Invoke-RestMethod -Method Post -Uri "$($Params.BaseUrl)/jsonrpc" -ContentType 'application/json' -Body ($envelope | ConvertTo-Json -Depth 10)
            @{ AccessToken = $response.session }
        }
    .NOTES
        Author: Birk Foste - FosteIT
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]
        [string]$Name,

        [Parameter(Mandatory)]
        [scriptblock]$Login,

        [scriptblock]$Refresh,

        [scriptblock]$Logout
    )

    if ($Name -notmatch '^\S+\.\S+$') {
        throw "Auth plugin name '$Name' must be namespaced as '<Engine>.<PluginName>' (e.g. 'FortiManager.OnPrem') to avoid colliding with plugins registered by other modules."
    }

    $registry = Get-FosRestAuthPluginRegistry
    $registry[$Name] = @{
        Login   = $Login
        Refresh = $Refresh
        Logout  = $Logout
    }
}
