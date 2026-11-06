function Get-FosRestOpenApiSchemaBlock {
    <#
    .SYNOPSIS
        Internal: extracts the raw YAML text for one `components/schemas/<name>` entry.
    .DESCRIPTION
        Same streaming line-extraction approach as Get-FosRestOpenApiPathBlock. Scoped
        specifically to the `schemas:` subsection of `components:` — the same schema name can
        reappear later under `components/examples:` as a sample VALUE (a completely different
        shape, with a `value:` child instead of `type:`/`properties:`), so an unscoped search
        would risk matching the wrong occurrence.
    .PARAMETER SpecPath
        Path to the OpenAPI YAML file.
    .PARAMETER SchemaName
        The schema name, e.g. 'microsoft.graph.administrativeUnit' (no $ref/# prefix).
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)]
        [ValidateScript({ Test-Path $_ })]
        [string]$SpecPath,

        [Parameter(Mandatory)]
        [string]$SchemaName
    )

    $targetKey = "    ${SchemaName}:"
    $inSchemasSection = $false
    $capturing = $false
    $started = $false
    $lines = [System.Collections.Generic.List[string]]::new()

    foreach ($line in [System.IO.File]::ReadLines($SpecPath)) {
        if (-not $inSchemasSection) {
            if ($line -eq '  schemas:') { $inSchemasSection = $true }
            continue
        }
        if (-not $capturing -and $line -match '^  [a-zA-Z]') {
            # Left the schemas: subsection (hit the next sibling of components: e.g. responses:)
            # without finding the target — stop rather than keep scanning the whole rest of the file.
            break
        }
        if (-not $capturing) {
            if ($line -eq $targetKey) { $capturing = $true; $started = $true; $lines.Add($line) }
            continue
        }
        if ($line -match '^    \S' -or $line -match '^  [a-zA-Z]') { break }
        $lines.Add($line)
    }

    if (-not $started) {
        throw "Schema '$SchemaName' not found under components/schemas in spec '$SpecPath'."
    }
    return ($lines -join "`n")
}
