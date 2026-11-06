function ConvertTo-FosRestInterpolatedPath {
    <#
    .SYNOPSIS
        Internal: converts a "{Param}"-style path template into a PowerShell double-quoted,
        variable-interpolated string literal, for embedding directly in generated cmdlet source.
    .EXAMPLE
        ConvertTo-FosRestInterpolatedPath 'subscriptions/{SubscriptionId}/resourcegroups/{Name}'
        # Returns: "subscriptions/$SubscriptionId/resourcegroups/$Name"
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)]
        [string]$Template
    )
    $interpolated = $Template -replace '\{(\w+)\}', '$$$1'
    return '"' + $interpolated + '"'
}
