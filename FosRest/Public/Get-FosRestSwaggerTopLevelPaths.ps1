function Get-FosRestSwaggerTopLevelPaths {
    <#
    .SYNOPSIS
        Internal: enumerates top-level, CRUD-capable resource candidates in a parsed Swagger 2.0
        document — the ARM-path-aware counterpart of Get-FosRestOpenApiTopLevelPaths.
    .DESCRIPTION
        A candidate is any path ending in a '{id}' placeholder whose collection path (the same
        path with the trailing '/{id}' segment removed) also exists in the document and supports
        GET. "Top-level" means the item path's only other placeholders are ARM's standard scoping
        tokens (subscriptionId, resourceGroupName) — a path with an extra parent-resource
        placeholder (a nested/child resource, e.g.
        '.../virtualMachines/{vmName}/extensions/{extensionName}') is excluded, the same
        single-path-segment scoping decision Get-FosRestOpenApiTopLevelPaths makes for Graph.

        A second pass also picks up "list-only" resources - a bare collection path with GET but no
        corresponding item-level GET-by-id at all (confirmed real: FortiZTP's reconstructed
        'GET /accounts' has no 'GET /accounts/{id}' anywhere in its doc). These get their own
        candidate with ItemPath/IdParam left $null - New-FosRestSwaggerConfigDraft drafts a
        Get-only resource from that (no New/Set/Remove, since there's no item path to target).
        Excluded from this pass: any path already claimed as an item-pass candidate's ListPath
        (it's already represented), and any path with a placeholder ANYWHERE in it (a nested list
        under some other resource's id, e.g. '.../devices/{deviceSN}/regions/{region}/firmware
        profiles' - out of scope, matches this function's existing top-level-only philosophy).
    .PARAMETER Document
        A parsed Swagger document (see Get-FosRestSwaggerDocument).
    .PARAMETER ScopeTokens
        Path placeholder names, other than the id itself, that don't disqualify a path from
        being "top-level" — ARM's own scoping tokens by default. A non-ARM API with its own
        legitimate multi-segment scoping (e.g. a tenant id in every path) can pass its own list
        here instead of being excluded entirely.
    #>
    [CmdletBinding()]
    [OutputType([PSCustomObject[]])]
    param(
        [Parameter(Mandatory)]
        [PSCustomObject]$Document,

        [string[]]$ScopeTokens = @('subscriptionId', 'resourceGroupName')
    )

    $scopeTokens = $ScopeTokens
    $pathsNode = $Document.paths
    if (-not $pathsNode) { return @() }

    $results = [System.Collections.Generic.List[PSCustomObject]]::new()
    foreach ($prop in $pathsNode.PSObject.Properties) {
        $itemPath = $prop.Name
        $idMatch = [regex]::Match($itemPath, '\{([^/{}]+)\}$')
        if (-not $idMatch.Success) { continue }

        $ops = $prop.Value
        if (-not $ops.get) { continue }

        $idParam = $idMatch.Groups[1].Value
        $listPath = $itemPath.Substring(0, $itemPath.Length - ($idMatch.Value.Length)).TrimEnd('/')
        if (-not $listPath) { continue }

        $listOps = $pathsNode.$listPath
        if (-not $listOps -or -not $listOps.get) { continue }

        $allTokens = [regex]::Matches($itemPath, '\{([^/{}]+)\}') | ForEach-Object { $_.Groups[1].Value }
        $otherTokens = $allTokens | Where-Object { $_ -ne $idParam }
        $isTopLevel = -not ($otherTokens | Where-Object { $_ -notin $scopeTokens })
        if (-not $isTopLevel) { continue }

        $results.Add([PSCustomObject]@{
            ItemPath    = $itemPath
            ListPath    = $listPath
            IdParam     = $idParam
            HasPut      = [bool]$ops.put
            HasPatch    = [bool]$ops.patch
            HasDelete   = [bool]$ops.delete
            HasListPost = [bool]$listOps.post
        })
    }

    # Pass 2: list-only resources - a bare collection path with GET, no placeholders anywhere in
    # it, and not already claimed as an item-pass candidate's ListPath above.
    $claimedListPaths = [System.Collections.Generic.HashSet[string]]::new()
    foreach ($r in $results) { [void]$claimedListPaths.Add($r.ListPath) }

    foreach ($prop in $pathsNode.PSObject.Properties) {
        $path = $prop.Name
        if ([regex]::IsMatch($path, '\{[^/{}]+\}')) { continue }
        if (-not $prop.Value.get) { continue }
        if ($claimedListPaths.Contains($path)) { continue }

        $results.Add([PSCustomObject]@{
            ItemPath    = $null
            ListPath    = $path
            IdParam     = $null
            HasPut      = $false
            HasPatch    = $false
            HasDelete   = $false
            HasListPost = [bool]$prop.Value.post
        })
    }

    return $results.ToArray()
}
