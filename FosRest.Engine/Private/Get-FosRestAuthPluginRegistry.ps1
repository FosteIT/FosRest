function Get-FosRestAuthPluginRegistry {
    <#
    .SYNOPSIS
        Internal: returns the module-scoped auth plugin registry hashtable (see
        Register-FosRestAuthPlugin), empty until something registers into it — unlike
        Get-FosRestEngineRegistry, nothing is seeded here.
    #>
    [CmdletBinding()]
    [OutputType([hashtable])]
    param()

    if (-not $Script:FosRestAuthPlugins) {
        $Script:FosRestAuthPlugins = @{}
    }

    return $Script:FosRestAuthPlugins
}
