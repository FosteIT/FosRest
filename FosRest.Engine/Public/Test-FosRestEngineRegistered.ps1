function Test-FosRestEngineRegistered {
    <#
    .SYNOPSIS
        Returns $true if -Name is already a registered engine (see Register-FosRestEngine),
        $false otherwise.
    .DESCRIPTION
        Useful for callers that only want to register a fallback/generic configuration when
        nothing more specific already exists for that engine name — e.g. Invoke-FosRestFromSpec
        skips its own auto-registration if the target engine is already registered, so it doesn't
        clobber a richer, hand-registered config (real pagination/error shape, etc.) with a
        generic one.
    .PARAMETER Name
        The engine name to check.
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param(
        [Parameter(Mandatory)]
        [string]$Name
    )

    return (Get-FosRestEngineRegistry).ContainsKey($Name)
}
