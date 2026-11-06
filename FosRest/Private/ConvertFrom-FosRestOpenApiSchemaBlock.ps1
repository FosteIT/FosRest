function ConvertFrom-FosRestOpenApiSchemaBlock {
    <#
    .SYNOPSIS
        Internal: parses a schema block (as returned by Get-FosRestOpenApiSchemaBlock) into a
        flat list of direct properties (name/type/nullable/description).
    .DESCRIPTION
        Indentation-relative, not indentation-absolute — Graph schemas vary in how deeply
        `properties:` is nested (plain schemas nest it directly; most entity types wrap it in an
        `allOf:` list with the real definition as the second list item, one level deeper). This
        finds the `properties:` line, records its indentation, and reads every subsequent line at
        exactly +2 spaces as a property name, collecting `type`/`nullable`/`description` from
        each property's own child lines (+4 spaces) until indentation returns to +2 or less.

        Only lists properties declared directly on this schema — properties inherited via
        `allOf: - $ref: '#/components/schemas/<base>'` (e.g. `id` from directoryObject) are NOT
        included; look up the base schema separately if needed.

        Deliberately does NOT infer which properties are required for creation. Graph's spec
        `required:` list is usually just internal discriminator fields (e.g. '@odata.type'), not
        a reliable source for real API required-ness — that's a judgment call the ResourceConfig
        author still needs to make by reading the operation's externalDocs link.
    .PARAMETER SchemaBlock
        Raw YAML text from Get-FosRestOpenApiSchemaBlock.
    #>
    [CmdletBinding()]
    [OutputType([PSCustomObject[]])]
    param(
        [Parameter(Mandatory)]
        [string]$SchemaBlock
    )

    $lines = $SchemaBlock -split "`n"
    $propsLineIndex = -1
    $propsIndent = -1
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match '^(\s*)properties:\s*$') {
            $propsLineIndex = $i
            $propsIndent = $Matches[1].Length
            break
        }
    }
    if ($propsLineIndex -lt 0) { return @() }

    $propIndent = $propsIndent + 2
    $childIndent = $propsIndent + 4
    $results = [System.Collections.Generic.List[PSCustomObject]]::new()
    $current = $null

    for ($i = $propsLineIndex + 1; $i -lt $lines.Count; $i++) {
        $line = $lines[$i]
        if ($line -match "^\s{0,$($propIndent - 1)}\S") { break }  # de-indented past properties:

        if ($line -match "^\s{$propIndent}'([^']+)':\s*$" -or $line -match "^\s{$propIndent}([^\s].*?):\s*$") {
            if ($current) { $results.Add([PSCustomObject]$current) }
            $current = [ordered]@{ Name = $Matches[1]; Type = $null; Nullable = $null; Description = $null }
            continue
        }
        if ($current -and $line -match "^\s{$childIndent}type:\s*(\S+)\s*$") { $current.Type = $Matches[1]; continue }
        if ($current -and $line -match "^\s{$childIndent}nullable:\s*(\S+)\s*$") { $current.Nullable = ($Matches[1] -eq 'true'); continue }
        if ($current -and $line -match "^\s{$childIndent}description:\s*(.*)\s*$") { $current.Description = $Matches[1].Trim("'").Trim('"'); continue }
    }
    if ($current) { $results.Add([PSCustomObject]$current) }

    return $results.ToArray()
}
