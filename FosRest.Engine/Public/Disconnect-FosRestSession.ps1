function Disconnect-FosRestSession {
    <#
    .SYNOPSIS
        Ends the session established by Connect-FosRestSession for -Engine.
    .DESCRIPTION
        For an AuthScheme 'Custom' session whose plugin registered a -Logout scriptblock (see
        Register-FosRestAuthPlugin), that's called first with the session's PluginState — for
        APIs with a real server-side logout call. A logout failure is warned, not thrown; the
        local session is dropped either way.
    .PARAMETER Engine
        The engine name to disconnect. No-op if it isn't currently connected.
    .NOTES
        Author: Birk Foste - FosteIT
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]
        [string]$Engine
    )

    $sessions = Get-FosRestSessionRegistry
    $session = $sessions[$Engine]
    if ($session -and $session.AuthScheme -eq 'Custom' -and $session.AuthPluginName) {
        try {
            $plugin = Get-FosRestAuthPlugin -Name $session.AuthPluginName
            if ($plugin.Logout) { & $plugin.Logout $session.PluginState }
        }
        catch {
            Write-Warning "Auth plugin '$($session.AuthPluginName)' -Logout failed for engine '$Engine': $($_.Exception.Message)"
        }
    }

    $sessions.Remove($Engine)
}
