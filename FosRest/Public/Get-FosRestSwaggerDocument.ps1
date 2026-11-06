function Get-FosRestSwaggerDocument {
    <#
    .SYNOPSIS
        Internal: loads a Swagger 2.0 or OpenAPI 3.x JSON spec from a local file into a parsed
        object. Despite the name (kept for backward compatibility - this function and everything
        downstream of it predates OpenAPI 3.x support), this is not Swagger-2.0-only.
    .DESCRIPTION
        Unlike the separate OpenAPI 3.x YAML path (Get-FosRestOpenApi*, which needs a hand-rolled
        line-scanner since no YAML parser is available, built for Microsoft Graph's YAML spec),
        both Swagger 2.0 and OpenAPI 3.x specs are commonly plain JSON — ConvertFrom-Json handles
        either natively, no custom parsing needed. Confirmed real OpenAPI 3.x JSON docs: Fortinet's
        reconstructed FortiZTP docs (FortiAPIDocs/FortiZTP/*.json, declare "openapi": "3.0.1").
    .PARAMETER SwaggerPath
        Local path to a Swagger 2.0 JSON file (see Resolve-FosRestSpecSource to download/cache a
        remote one first — that function is format-agnostic).
    #>
    [CmdletBinding()]
    [OutputType([PSCustomObject])]
    param(
        [Parameter(Mandatory)]
        [ValidateScript({ Test-Path $_ })]
        [string]$SwaggerPath
    )

    $raw = Get-Content -Path $SwaggerPath -Raw
    try {
        $doc = $raw | ConvertFrom-Json -ErrorAction Stop
    }
    catch {
        if ($_.Exception.Message -notmatch 'different casing') { throw }
        # Real, live-confirmed case: a UniFi Network API spec has two sibling schema names
        # differing only by capitalization ('IP Address selector' / 'IP address selector') —
        # ConvertFrom-Json's strict PSCustomObject enforces case-insensitive uniqueness and
        # refuses the whole document. -AsHashtable tolerates it (confirmed both keys survive
        # intact); ConvertTo-FosRestJsonObjectGraph rebuilds PSCustomObjects everywhere except
        # the specific colliding level, so downstream dot-notation is unaffected everywhere else.
        Write-Verbose "'$SwaggerPath' has case-colliding sibling keys ConvertFrom-Json can't represent directly — falling back to -AsHashtable."
        $ht = $raw | ConvertFrom-Json -AsHashtable
        $doc = ConvertTo-FosRestJsonObjectGraph -InputObject $ht
    }
    $isSwagger2 = $doc.swagger -match '^2\.'
    $isOpenApi3 = $doc.openapi -match '^3\.'
    if (-not $isSwagger2 -and -not $isOpenApi3) {
        Write-Warning "'$SwaggerPath' doesn't declare 'swagger: 2.x' or 'openapi: 3.x' (found swagger='$($doc.swagger)', openapi='$($doc.openapi)') — this parser targets those two spec versions."
    }
    return $doc
}
