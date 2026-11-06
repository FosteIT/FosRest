function Get-FosRestJsonRpcCandidates {
    <#
    .SYNOPSIS
        Internal: enumerates top-level, CRUD-capable resource candidates in a parsed FortiManager-
        style JSON-RPC Swagger document - the JSON-RPC counterpart of Get-FosRestSwaggerTopLevelPaths.
    .DESCRIPTION
        Every 'paths' key here is a real resource path with the actual JSON-RPC method baked into
        the key as a trailing suffix (e.g. '.../profile/{profile} (set)', matched via
        -DialectConfig's pathMethodPattern) - HTTP verbs carry no meaning at all, every operation
        object is keyed 'post'. This strips that suffix to recover the real path, then strips a
        recognized scope prefix (-DialectConfig's scopes) so the same resource appearing under
        more than one scope in the same file becomes ONE candidate carrying every scope it was
        found under, rather than a separate candidate per scope. A path matching none of
        -DialectConfig's scope prefixes is silently skipped (e.g. FortiManager's device-scoped
        paths, a different prefix entirely living in separate spec files - see the JSON-RPC plan's
        "Deferred" notes).

        "Top-level" means: the scope-stripped trailing path ends in exactly one '{id}' placeholder
        whose parent (same path, id segment removed) also exists with the dialect's Get-mapped
        method - and no OTHER placeholder appears in the trailing path, which would mean this is
        actually a nested child under some other parent id (e.g. '.../profile/{profile}/cifs' is
        excluded - it has no trailing '{id}' of its own at all, so it's dropped at the
        id-detection step already).

        A path matching none of -DialectConfig's configured scope prefixes is no longer dropped
        (a real, common case - confirmed via FortiManager's Daemon/Database Modules docs, whose
        paths use prefixes like '/cli/global/...' that were never in the dialect config's scopes
        list) - see Resolve-FosRestJsonRpcScope, which becomes its own single 'Unscoped' candidate
        instead.
    .PARAMETER Document
        A parsed Swagger document (see Get-FosRestSwaggerDocument).
    .PARAMETER DialectConfig
        See Get-FosRestJsonRpcDialectConfig.
    .OUTPUTS
        One object per candidate resource:
            BasePath  - scope-stripped item path, e.g. '/obj/antivirus/profile/{profile}'
            ListPath  - scope-stripped list path, e.g. '/obj/antivirus/profile'
            IdParam   - the id placeholder name, e.g. 'profile'
            Scopes    - ordered, unique scopes found for this resource, e.g. @('Global','Adom')
            ItemPaths - hashtable: scope -> the real, unstripped item path as it appears in the doc
            ListPaths - hashtable: scope -> the real, unstripped list path
            Methods   - hashtable: method suffix ('get'/'add'/'set'/'delete'/...) -> the real
                        operation object, unioned across scopes (assumes method availability and
                        body schema are consistent across a resource's scope variants - true for
                        every case inspected while designing this)
    #>
    [CmdletBinding()]
    [OutputType([PSCustomObject[]])]
    param(
        [Parameter(Mandatory)]
        [PSCustomObject]$Document,

        [Parameter(Mandatory)]
        [PSCustomObject]$DialectConfig
    )

    $getMethodName = ($DialectConfig.methodVerbMap.PSObject.Properties | Where-Object { $_.Value -eq 'Get' } | Select-Object -First 1).Name

    $pathsNode = $Document.paths
    if (-not $pathsNode) { return @() }

    # Pass 1: strip the method suffix and resolve a scope (a configured one, or 'Unscoped' - see
    # Resolve-FosRestJsonRpcScope) from every path key, bucketing by (scope, trailing-path) ->
    # {methods found, real unstripped path}.
    $byScopeAndPath = @{}

    foreach ($prop in $pathsNode.PSObject.Properties) {
        $rawPath = $prop.Name
        $methodMatch = [regex]::Match($rawPath, $DialectConfig.pathMethodPattern)
        if (-not $methodMatch.Success) { continue }
        $basePath = $methodMatch.Groups[1].Value
        $method = $methodMatch.Groups[2].Value

        $resolved = Resolve-FosRestJsonRpcScope -BasePath $basePath -DialectConfig $DialectConfig
        $scope = $resolved.Scope
        $trailing = $resolved.Trailing

        $key = "$scope|$trailing"
        if (-not $byScopeAndPath.ContainsKey($key)) {
            $byScopeAndPath[$key] = [pscustomobject]@{
                Scope    = $scope
                Trailing = $trailing
                Methods  = @{}
                RealPath = $basePath
            }
        }
        $byScopeAndPath[$key].Methods[$method] = $prop.Value.post
    }

    # Pass 2: for each (scope, trailing) bucket that looks like a real item path (ends in one
    # {id}, has 'get', has a matching list path that also has 'get', no other placeholders).
    $itemEntries = [System.Collections.Generic.List[PSCustomObject]]::new()

    foreach ($entry in $byScopeAndPath.Values) {
        if (-not $entry.Methods.ContainsKey($getMethodName)) { continue }

        $idMatch = [regex]::Match($entry.Trailing, '\{([^/{}]+)\}$')
        if (-not $idMatch.Success) { continue }
        $idParam = $idMatch.Groups[1].Value

        $listTrailing = $entry.Trailing.Substring(0, $entry.Trailing.Length - $idMatch.Value.Length).TrimEnd('/')
        if (-not $listTrailing) { continue }

        $listKey = "$($entry.Scope)|$listTrailing"
        if (-not $byScopeAndPath.ContainsKey($listKey) -or -not $byScopeAndPath[$listKey].Methods.ContainsKey($getMethodName)) { continue }

        $otherTokens = [regex]::Matches($entry.Trailing, '\{([^/{}]+)\}') | ForEach-Object { $_.Groups[1].Value } | Where-Object { $_ -ne $idParam }
        if ($otherTokens) { continue }

        # 'add' (create) lives on the LIST path's own operations, not the item path's - merge
        # both buckets' methods together so it isn't silently missed.
        $combinedMethods = @{}
        foreach ($m in $entry.Methods.Keys) { $combinedMethods[$m] = $entry.Methods[$m] }
        foreach ($m in $byScopeAndPath[$listKey].Methods.Keys) {
            if (-not $combinedMethods.ContainsKey($m)) { $combinedMethods[$m] = $byScopeAndPath[$listKey].Methods[$m] }
        }

        $itemEntries.Add([pscustomobject]@{
            Scope        = $entry.Scope
            Trailing     = $entry.Trailing
            ListTrailing = $listTrailing
            IdParam      = $idParam
            RealItemPath = $entry.RealPath
            RealListPath = $byScopeAndPath[$listKey].RealPath
            Methods      = $combinedMethods
        })
    }

    # Pass 3: group by trailing path across scopes - the same trailing/idParam combination
    # appearing under more than one scope becomes one merged candidate.
    $candidates = [System.Collections.Generic.List[PSCustomObject]]::new()

    # Declaration order (plus 'Unscoped' last, since it's not itself a configured scope) becomes
    # the preferred display/default order of a resource's -Scope ValidateSet.
    $scopeDisplayOrder = @($DialectConfig.scopes | ForEach-Object { $_.name }) + @('Unscoped')

    foreach ($group in ($itemEntries | Group-Object Trailing)) {
        $first = $group.Group[0]
        $scopesFound = @($group.Group | Select-Object -ExpandProperty Scope -Unique)
        $orderedScopes = @($scopeDisplayOrder | Where-Object { $_ -in $scopesFound })

        $itemPaths = @{}
        $listPaths = @{}
        $mergedMethods = @{}
        foreach ($entry in $group.Group) {
            $itemPaths[$entry.Scope] = $entry.RealItemPath
            $listPaths[$entry.Scope] = $entry.RealListPath
            foreach ($m in $entry.Methods.Keys) {
                if (-not $mergedMethods.ContainsKey($m)) { $mergedMethods[$m] = $entry.Methods[$m] }
            }
        }

        $candidates.Add([pscustomobject]@{
            BasePath  = $first.Trailing
            ListPath  = $first.ListTrailing
            IdParam   = $first.IdParam
            Scopes    = $orderedScopes
            ItemPaths = $itemPaths
            ListPaths = $listPaths
            Methods   = $mergedMethods
        })
    }

    return $candidates.ToArray()
}
