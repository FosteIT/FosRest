function Get-FosRestOpenApiServerUrl {
    <#
    .SYNOPSIS
        Internal: extracts the first `servers: - url: ...` entry from an OpenAPI spec.
    .DESCRIPTION
        Note: some specs (Graph's included) bake their API version into the server URL itself
        (e.g. '.../v1.0'). When that's the case, register the resulting engine with
        -ApiVersionMode None so Invoke-FosRestRequest doesn't append a second version segment —
        PathSegment/QueryParam versioning is for APIs whose server URL is version-agnostic.
    .PARAMETER SpecPath
        Path to the OpenAPI YAML file.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)]
        [ValidateScript({ Test-Path $_ })]
        [string]$SpecPath
    )

    $inServers = $false
    foreach ($line in [System.IO.File]::ReadLines($SpecPath)) {
        if (-not $inServers) {
            if ($line -eq 'servers:') { $inServers = $true }
            continue
        }
        if ($line -match "^\s*-\s*url:\s*'?([^'\s]+)'?\s*$") { return $Matches[1] }
        if ($line -match '^\S') { break }
    }

    return $null
}
