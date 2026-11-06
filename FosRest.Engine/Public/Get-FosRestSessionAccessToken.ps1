function Get-FosRestSessionAccessToken {
    <#
    .SYNOPSIS
        Returns the raw access token/session value currently stored for -Engine's active session
        (see Connect-FosRestSession) - a thin public wrapper around the private
        Get-FosRestSessionToken that Invoke-FosRestRequest already uses internally.
    .DESCRIPTION
        Exists for generated cmdlets that need the raw token value in hand themselves, not just
        an auto-injected Authorization header - e.g. FortiManager's JSON-RPC envelope carries its
        session token as a literal "session" field inside the POST body, not an HTTP header (see
        the generated Get/New/Set/Remove-PSFortiManager* cmdlets and Connect-PSFortiManager).
        Get-FosRestSession deliberately redacts the real token for introspection safety; this
        doesn't - only call it from code that actually needs the raw value.
    .PARAMETER Engine
        The engine name to resolve the current session's token for. Throws if no session is
        connected - call Connect-FosRestSession first, or (for a session established by a custom
        login flow like Connect-PSFortiManager's) whatever established it.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)]
        [string]$Engine
    )

    return Get-FosRestSessionToken -Engine $Engine
}
