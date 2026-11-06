function ConvertTo-FosRestJsonObjectGraph {
    <#
    .SYNOPSIS
        Recursively rebuilds a hashtable-based JSON tree (from ConvertFrom-Json -AsHashtable) into
        PSCustomObjects wherever safe, falling back to a plain Hashtable only at the specific
        level(s) where two sibling keys collide case-insensitively.
    .DESCRIPTION
        Exists purely to work around a real, live-confirmed gap: plain `ConvertFrom-Json` builds a
        strict PSCustomObject whose member collection enforces case-INSENSITIVE uniqueness, and
        throws ("...contains keys with different casing...") the moment a JSON document has two
        sibling keys differing only by capitalization — confirmed against a real spec (a UniFi
        Network API OpenAPI document has two schema names, 'IP Address selector' and
        'IP address selector', both real and both meant to coexist). `-AsHashtable` sidesteps that
        (a Hashtable enforces no such uniqueness — confirmed both keys survive intact), but a
        Hashtable-only doc would leave everything downstream on a different, weaker API than plain
        ConvertFrom-Json's PSCustomObject dot-notation. This walks the parsed hashtable tree and
        reconstructs PSCustomObjects everywhere it's safe to (i.e., every level with no colliding
        keys — the overwhelming majority of any real document), leaving a plain Hashtable only at
        the rare level that actually needs it. Dot-notation access (`.paths`, `.components`, etc.)
        works identically either way — PowerShell supports member-style access on Hashtable
        objects too — so nothing downstream needs to know or care which representation a given
        node ended up as.
    .PARAMETER InputObject
        A value from a ConvertFrom-Json -AsHashtable parse: a Hashtable/OrderedHashtable, an array,
        or a scalar (string/number/bool/$null).
    #>
    [CmdletBinding()]
    param(
        [Parameter(ValueFromPipeline)]
        [AllowNull()]
        $InputObject
    )

    process {
        if ($null -eq $InputObject) { return $null }

        if ($InputObject -is [System.Collections.IDictionary]) {
            $keysLower = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
            $hasCollision = $false
            foreach ($key in $InputObject.Keys) {
                if (-not $keysLower.Add($key)) { $hasCollision = $true; break }
            }

            if ($hasCollision) {
                # Keep this level as a Hashtable (no uniqueness enforcement) — still recurse into
                # each value so nested levels get the PSCustomObject treatment wherever they can.
                $result = [ordered]@{}
                foreach ($key in $InputObject.Keys) {
                    $result[$key] = ConvertTo-FosRestJsonObjectGraph -InputObject $InputObject[$key]
                }
                return $result
            }

            $props = [ordered]@{}
            foreach ($key in $InputObject.Keys) {
                $props[$key] = ConvertTo-FosRestJsonObjectGraph -InputObject $InputObject[$key]
            }
            return [PSCustomObject]$props
        }

        if ($InputObject -is [System.Collections.IList]) {
            $list = [System.Collections.Generic.List[object]]::new()
            foreach ($item in $InputObject) {
                $list.Add((ConvertTo-FosRestJsonObjectGraph -InputObject $item))
            }
            return $list.ToArray()
        }

        # Scalar (string/number/bool) — nothing to convert.
        return $InputObject
    }
}
