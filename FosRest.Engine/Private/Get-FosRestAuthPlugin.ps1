function Get-FosRestAuthPlugin {
    <#
    .SYNOPSIS
        Internal: looks up a registered auth plugin by name (see Register-FosRestAuthPlugin).
        Used by Connect-FosRestSession (AuthScheme 'Custom'), Get-FosRestSessionToken (silent
        refresh), and Disconnect-FosRestSession (logout).
    .PARAMETER Name
        The plugin's registered name, e.g. 'FortiManager.OnPrem'.
    #>
    [CmdletBinding()]
    [OutputType([hashtable])]
    param(
        [Parameter(Mandatory)]
        [string]$Name
    )

    $registry = Get-FosRestAuthPluginRegistry
    if (-not $registry.ContainsKey($Name)) {
        throw "Auth plugin '$Name' is not registered. Use Register-FosRestAuthPlugin to add it first. Known plugins: $($registry.Keys -join ', ')"
    }
    return $registry[$Name]
}
