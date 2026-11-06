function Get-FosRestPathParams {
    <#
    .SYNOPSIS
        Internal: extracts the distinct "{Param}" tokens from a path template, in order of
        first appearance.
    .EXAMPLE
        Get-FosRestPathParams 'subscriptions/{SubscriptionId}/resourcegroups/{Name}'
        # Returns: @('SubscriptionId', 'Name')
    #>
    [CmdletBinding()]
    [OutputType([string[]])]
    param(
        [Parameter(Mandatory)]
        [string]$Template
    )
    $matches = [regex]::Matches($Template, '\{(\w+)\}')
    return @($matches | ForEach-Object { $_.Groups[1].Value } | Select-Object -Unique)
}
