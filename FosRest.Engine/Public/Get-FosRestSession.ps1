function Get-FosRestSession {
    <#
    .SYNOPSIS
        Returns the connected session context for -Engine (see Connect-FosRestSession), with
        secrets redacted. Returns $null if no session is connected for that engine.
    .PARAMETER Engine
        The engine name to inspect.
    .NOTES
        Author: Birk Foste - FosteIT
    #>
    [CmdletBinding()]
    [OutputType([PSCustomObject])]
    param(
        [Parameter(Mandatory)]
        [string]$Engine
    )

    $sessions = Get-FosRestSessionRegistry
    if (-not $sessions.ContainsKey($Engine)) { return $null }

    $session = $sessions[$Engine]
    [PSCustomObject]@{
        Engine          = $Engine
        AuthScheme      = $session.AuthScheme
        ExpiresOn       = $session.ExpiresOn
        HasRefreshToken = [bool]$session.RefreshToken
    }
}
