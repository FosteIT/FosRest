function New-FosRestUri {
    <#
    .SYNOPSIS
        Builds an OData-style resource URI from named query parameters.
    .DESCRIPTION
        Generic OData URI builder, one for every engine — appends
        $select/$expand/$filter/$top/$orderby/$count as provided. Callers only ever pass the
        subset their engine's cmdlets expose (e.g. Azure cmdlets never pass -OrderBy), so one
        generic builder covers every engine without per-engine duplication.

        Exported (not private) because resource cmdlets live in separate sibling modules
        (PS.Graph, PS.Azure, etc.) and must call this across module boundaries.
    .PARAMETER Resource
        The bare resource path, e.g. 'users' or 'subscriptions/{id}/resourceGroups'.
    .PARAMETER EncodeFilter
        URL-encode the -Filter value. Required for PartnerCenter/Defender/PowerBI; Graph/Azure
        pass filters through raw (matches each engine's EncodeFilter flag in Get-FosRestEngineConfig).
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param (
        [Parameter(Mandatory = $true)]
        [ValidateNotNullOrEmpty()]
        [string]$Resource,

        [Parameter(Mandatory = $false)]
        [string[]]$Select,

        [Parameter(Mandatory = $false)]
        [string[]]$Expand,

        [Parameter(Mandatory = $false)]
        [string]$Filter,

        [Parameter(Mandatory = $false)]
        [ValidateRange(1, 1000)]
        [int]$PageSize,

        [Parameter(Mandatory = $false)]
        [string]$OrderBy,

        [Parameter(Mandatory = $false)]
        [switch]$Count,

        [Parameter(Mandatory = $false)]
        [switch]$EncodeFilter
    )

    $queryParams = [System.Collections.Generic.List[string]]::new()

    if ($Select)   { $queryParams.Add('$select=' + ($Select -join ',')) }
    if ($Expand)   { $queryParams.Add('$expand=' + ($Expand -join ',')) }
    if ($Filter) {
        $filterValue = if ($EncodeFilter) { [System.Web.HttpUtility]::UrlEncode($Filter) } else { $Filter }
        $queryParams.Add('$filter=' + $filterValue)
    }
    if ($PageSize) { $queryParams.Add('$top=' + $PageSize) }
    if ($OrderBy)  { $queryParams.Add('$orderby=' + $OrderBy) }
    if ($Count)    { $queryParams.Add('$count=true') }

    if ($queryParams.Count -gt 0) {
        return ('{0}?{1}' -f $Resource, ($queryParams -join '&'))
    }

    return $Resource
}
