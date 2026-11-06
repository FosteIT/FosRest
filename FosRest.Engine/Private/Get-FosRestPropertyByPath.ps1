function Get-FosRestPropertyByPath {
    <#
    .SYNOPSIS
        Internal: walks a sequence of property names against an object, returning $null on any
        missing segment instead of throwing.
    .DESCRIPTION
        Used to read the engine-specific paging/error fields declared in Get-FosRestEngineConfig.
        A single-element path (e.g. '@odata.nextLink') is a literal property name lookup, not a
        nested walk — Graph's '@odata.nextLink' is one property key, not two levels of nesting.
        Multi-element paths (e.g. 'links','next','uri') walk real nested objects.
    .PARAMETER InputObject
        The object to read from (typically a response parsed from JSON).
    .PARAMETER Path
        One or more property name segments to walk in order. An empty array means "this engine
        has no such field" (e.g. an engine with no paging) and always returns $null — walking
        zero segments must not be treated as "found", or every response would look like it has
        whatever the empty path was checking for.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]
        [AllowNull()]
        [object]$InputObject,

        [Parameter(Mandatory)]
        [AllowEmptyCollection()]
        [string[]]$Path
    )

    if ($Path.Count -eq 0) { return $null }

    $current = $InputObject
    foreach ($segment in $Path) {
        if ($null -eq $current) { return $null }
        $prop = $current.PSObject.Properties[$segment]
        if (-not $prop) { return $null }
        $current = $prop.Value
    }

    # A plain 'return $current' here silently unwraps a 1-element array/collection into a bare
    # scalar - normal PowerShell function-output behavior (the pipeline enumerates a collection
    # before it reaches the caller's assignment), NOT specific to this function, but a real,
    # previously-undiscovered bug for every ItemsPaths caller: a list response with exactly ONE
    # item would come back as a bare object, and $ResponseList.AddRange($items) in
    # Invoke-FosRestRequest would throw ("Cannot convert ... to ICollection") instead of adding
    # one item - confirmed live via a genuine multi-page local-server round trip whose LAST page
    # happened to have exactly one item, not something a synthetic/mocked test would likely catch.
    # The unary ',' forces the whole array to be emitted as one pipeline object instead of being
    # enumerated - only applied when $current really is a collection (never a string, since
    # strings are IEnumerable too but every scalar caller here - NextLinkPath, ErrorMessagePath,
    # TotalCountPath, EmptyCountPath - expects a plain string/int/bool back untouched).
    if ($current -is [System.Collections.IEnumerable] -and $current -isnot [string]) {
        return , $current
    }
    return $current
}
