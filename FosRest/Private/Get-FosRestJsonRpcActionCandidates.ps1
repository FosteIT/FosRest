function Get-FosRestJsonRpcActionCandidates {
    <#
    .SYNOPSIS
        Internal: enumerates action/"exec"-style JSON-RPC endpoints in a parsed FortiManager-style
        document - single commands with no CRUD get/set/add/delete shape at all (e.g.
        '/sys/login/user (exec)'), which Get-FosRestJsonRpcCandidates never discovers (its pass 2
        requires a Get-mapped method to exist at all, which an exec-only endpoint never has).
    .DESCRIPTION
        Definition, derived entirely from -DialectConfig's own methodVerbMap - no new config
        field, no hardcoded vendor method name ('exec' or otherwise) anywhere in FosRest: any path
        key whose method suffix ISN'T one of methodVerbMap's keys (get/add/set/delete today) is an
        action candidate.

        Scope resolution reuses Resolve-FosRestJsonRpcScope, the same helper
        Get-FosRestJsonRpcCandidates uses - a Global/Adom-scoped action and an unscoped one are
        handled identically. The same action reachable under more than one scope (structurally
        possible, not confirmed common) merges into one candidate carrying every scope it was
        found under, same as CRUD candidates do - not one duplicate cmdlet per scope.
    .PARAMETER Document
        A parsed Swagger document (see Get-FosRestSwaggerDocument).
    .PARAMETER DialectConfig
        See Get-FosRestJsonRpcDialectConfig.
    .OUTPUTS
        One object per action candidate:
            Trailing    - scope-stripped path, e.g. '/sys/login/user' (unchanged if 'Unscoped')
            Method      - the real raw JSON-RPC method name, e.g. 'exec'
            Scopes      - ordered, unique scopes found for this action, e.g. @('Unscoped')
            ActionPaths - hashtable: scope -> the real, unstripped path as it appears in the doc
            Operation   - the real operation object, for body-schema resolution
    #>
    [CmdletBinding()]
    [OutputType([PSCustomObject[]])]
    param(
        [Parameter(Mandatory)]
        [PSCustomObject]$Document,

        [Parameter(Mandatory)]
        [PSCustomObject]$DialectConfig
    )

    $crudMethods = [System.Collections.Generic.HashSet[string]]::new([string[]]@($DialectConfig.methodVerbMap.PSObject.Properties.Name))

    $pathsNode = $Document.paths
    if (-not $pathsNode) { return @() }

    # Pass 1: resolve scope + strip method suffix for every non-CRUD-method path key, bucketing by
    # (trailing-path, method) so the same action reachable under multiple scopes merges into one
    # candidate instead of generating duplicate cmdlets.
    $byPathAndMethod = @{}

    foreach ($prop in $pathsNode.PSObject.Properties) {
        $rawPath = $prop.Name
        $methodMatch = [regex]::Match($rawPath, $DialectConfig.pathMethodPattern)
        if (-not $methodMatch.Success) { continue }
        $basePath = $methodMatch.Groups[1].Value
        $method = $methodMatch.Groups[2].Value
        if ($crudMethods.Contains($method)) { continue }

        $resolved = Resolve-FosRestJsonRpcScope -BasePath $basePath -DialectConfig $DialectConfig

        $key = "$($resolved.Trailing)|$method"
        if (-not $byPathAndMethod.ContainsKey($key)) {
            $byPathAndMethod[$key] = [pscustomobject]@{
                Trailing    = $resolved.Trailing
                Method      = $method
                Scopes      = [System.Collections.Generic.List[string]]::new()
                ActionPaths = @{}
                Operation   = $prop.Value.post
            }
        }
        $entry = $byPathAndMethod[$key]
        if ($entry.Scopes -notcontains $resolved.Scope) { $entry.Scopes.Add($resolved.Scope) }
        $entry.ActionPaths[$resolved.Scope] = $basePath
    }

    # Same display-order convention as Get-FosRestJsonRpcCandidates.
    $scopeDisplayOrder = @($DialectConfig.scopes | ForEach-Object { $_.name }) + @('Unscoped')

    $candidates = [System.Collections.Generic.List[PSCustomObject]]::new()
    foreach ($entry in $byPathAndMethod.Values) {
        $orderedScopes = @($scopeDisplayOrder | Where-Object { $_ -in $entry.Scopes })
        $candidates.Add([pscustomobject]@{
            Trailing    = $entry.Trailing
            Method      = $entry.Method
            Scopes      = $orderedScopes
            ActionPaths = $entry.ActionPaths
            Operation   = $entry.Operation
        })
    }

    return $candidates.ToArray()
}
