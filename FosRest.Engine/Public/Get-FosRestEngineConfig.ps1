function Get-FosRestEngineConfig {
    <#
    .SYNOPSIS
        Looks up a registered engine's REST configuration. Used internally by
        Invoke-FosRestRequest and Get-FosRestAccessToken, and by FosRest's codegen (see
        New-FosRestEngineConfigText) to snapshot an engine's config into a generated module's
        Private/EngineConfig.ps1 at generation time.
    .DESCRIPTION
        Pure registry lookup — no hardcoded per-engine logic lives here anymore. Engines are
        added via Register-FosRestEngine (see Get-FosRestEngineRegistry for how the built-in
        Microsoft engines are seeded, through that exact same function, not specially).
    .PARAMETER Engine
        The registered engine name.
    #>
    [CmdletBinding()]
    [OutputType([hashtable])]
    param(
        [Parameter(Mandatory)]
        [string]$Engine
    )

    $registry = Get-FosRestEngineRegistry
    if (-not $registry.ContainsKey($Engine)) {
        throw "Engine '$Engine' is not registered. Use Register-FosRestEngine to add it first. Known engines: $($registry.Keys -join ', ')"
    }
    return $registry[$Engine]
}
