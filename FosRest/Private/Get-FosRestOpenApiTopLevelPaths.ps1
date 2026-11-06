function Get-FosRestOpenApiTopLevelPaths {
    <#
    .SYNOPSIS
        Internal: enumerates every top-level (single path-segment), collection-shaped
        `paths:` entry in an OpenAPI spec, e.g. '/users', '/groups', '/directoryRoles'.
    .DESCRIPTION
        Two streaming passes over the file (same approach as the other OpenAPI helpers — no
        YAML parser, indentation/regex-based; a per-candidate re-scan would mean 70+ full-file
        passes, so both passes below check every candidate at once instead).
        Pass 1 collects every top-level path key. Pass 2 checks, in the same single scan,
        whether each candidate has a matching single-item child path (e.g. '/users/{user-id}')
        and captures its exact id-parameter placeholder name — the signal (combined with
        whether the collection itself supports POST) used to decide what's a real CRUD-capable
        entity set versus a read-only or purely-organizational "menu" path (e.g. '/admin',
        '/identityGovernance', which have no item path and exist only to hold deeply-nested
        sub-paths).
    .PARAMETER SpecPath
        Path to the OpenAPI YAML file.
    #>
    [CmdletBinding()]
    [OutputType([PSCustomObject[]])]
    param(
        [Parameter(Mandatory)]
        [ValidateScript({ Test-Path $_ })]
        [string]$SpecPath
    )

    $topLevelPattern = "^  '?(/[a-zA-Z0-9_.]+)'?:\s*$"
    $candidates = [System.Collections.Generic.List[string]]::new()
    $inPaths = $false

    foreach ($line in [System.IO.File]::ReadLines($SpecPath)) {
        if (-not $inPaths) {
            if ($line -eq 'paths:') { $inPaths = $true }
            continue
        }
        if ($line -eq 'components:') { break }
        if ($line -match $topLevelPattern) { $candidates.Add($Matches[1]) }
    }

    # Pass 2: one scan, checking every candidate's item-path pattern against every line.
    $itemLookup = @{}
    foreach ($path in $candidates) { $itemLookup[$path] = $null }
    $postLookup = @{}
    foreach ($path in $candidates) { $postLookup[$path] = $false }

    $currentPath = $null
    $inPaths = $false
    foreach ($line in [System.IO.File]::ReadLines($SpecPath)) {
        if (-not $inPaths) {
            if ($line -eq 'paths:') { $inPaths = $true }
            continue
        }
        if ($line -eq 'components:') { break }

        if ($line -match $topLevelPattern) {
            $currentPath = $Matches[1]
            continue
        }
        if ($null -ne $currentPath -and $line -match '^\s{4}post:\s*$') {
            $postLookup[$currentPath] = $true
        }
        # Any single-quoted item-path key: '/foo/{bar-id}':
        if ($line -match "^  '(/[a-zA-Z0-9_.]+)/\{([a-zA-Z0-9_-]+)\}':\s*$") {
            $parentPath = $Matches[1]
            if ($itemLookup.ContainsKey($parentPath)) { $itemLookup[$parentPath] = $Matches[2] }
        }
    }

    $results = [System.Collections.Generic.List[PSCustomObject]]::new()
    foreach ($path in $candidates) {
        $results.Add([PSCustomObject]@{
            Path        = $path
            HasPost     = $postLookup[$path]
            HasItemPath = ($null -ne $itemLookup[$path])
            ItemIdParam = $itemLookup[$path]
        })
    }

    return $results.ToArray()
}
