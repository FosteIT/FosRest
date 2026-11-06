function Get-FosRestOpenApiPathBlock {
    <#
    .SYNOPSIS
        Internal: extracts the raw YAML text for one `paths:` entry from a (potentially huge)
        OpenAPI spec file, without parsing the file as YAML.
    .DESCRIPTION
        Microsoft's published Graph OpenAPI spec is tens of MB / ~1M lines — too large to load
        into a general-purpose YAML parser cheaply, and no YAML module is installed in this
        environment. This streams the file line-by-line ([System.IO.File]::ReadLines, lazy —
        does not materialize the whole file in memory) looking for the exact path key (handling
        both the bare `  /path:` form and the single-quoted `  '/path/{param}':` form OpenAPI
        YAML uses whenever a path contains characters like {, }, $, or ( that would otherwise
        need escaping), then captures every line until the next top-level (2-space-indent) key
        or `components:`.

        This is a heuristic text extractor, not a spec-compliant YAML parser — it relies on the
        spec's consistent 2-space indentation per nesting level. Treat its output as a draft to
        review, not a guaranteed-correct parse.
    .PARAMETER SpecPath
        Path to the OpenAPI YAML file.
    .PARAMETER Path
        The exact path key to extract, e.g. '/users/{user-id}' or '/directory/administrativeUnits'.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)]
        [ValidateScript({ Test-Path $_ })]
        [string]$SpecPath,

        [Parameter(Mandatory)]
        [string]$Path
    )

    $bareKey   = "  ${Path}:"
    $quotedKey = "  '${Path}':"
    $lines = [System.Collections.Generic.List[string]]::new()
    $capturing = $false
    $started = $false

    foreach ($line in [System.IO.File]::ReadLines($SpecPath)) {
        if (-not $capturing) {
            if ($line -eq $bareKey -or $line -eq $quotedKey) {
                $capturing = $true
                $started = $true
                $lines.Add($line)
            }
            continue
        }
        if ($line -match '^  \S' -or $line -eq 'components:') { break }
        $lines.Add($line)
    }

    if (-not $started) {
        throw "Path '$Path' not found in spec '$SpecPath' (checked both bare and single-quoted key forms)."
    }
    return ($lines -join "`n")
}
