function Get-FosRestSessionRegistry {
    <#
    .SYNOPSIS
        Internal: returns the module-scoped session registry hashtable, keyed by engine name.
        Populated by Connect-FosRestSession, consumed by Get-FosRestSessionToken.
    #>
    [CmdletBinding()]
    [OutputType([hashtable])]
    param()

    if (-not $Script:FosRestSessions) {
        $Script:FosRestSessions = @{}
    }

    return $Script:FosRestSessions
}
