function Get-FosRestJsonRpcBodySchema {
    <#
    .SYNOPSIS
        Internal: finds the request-body 'data' schema for a JSON-RPC method operation - the
        JSON-RPC counterpart of Get-FosRestSwaggerBodySchema.
    .DESCRIPTION
        A JSON-RPC operation's body parameter wraps the actual per-resource schema several levels
        deeper than the REST side's flat 'body.schema' - how much deeper, and through which
        property names, is dialect-specific (-DialectConfig's schemaDataPath, e.g.
        'properties.params.items.properties.data' for FortiManager's own Swagger encoding).
        'get'/'delete' operations have no data property at all (nothing to resolve - returns
        $null, same as an unresolvable ARM external-file $ref on the REST side). Delegates '$ref'
        resolution to the existing Resolve-FosRestSwaggerRef, same as the REST side.
    .PARAMETER Document
        The parsed Swagger document the operation came from (see Get-FosRestSwaggerDocument).
    .PARAMETER Operation
        A single method's operation object (e.g. $pathsNode.'/foo (set)'.post). May be $null (a
        method the resource doesn't have) - returns $null in that case.
    .PARAMETER DialectConfig
        See Get-FosRestJsonRpcDialectConfig.
    #>
    [CmdletBinding()]
    [OutputType([PSCustomObject])]
    param(
        [Parameter(Mandatory)]
        [PSCustomObject]$Document,

        [PSCustomObject]$Operation,

        [Parameter(Mandatory)]
        [PSCustomObject]$DialectConfig
    )

    if (-not $Operation) { return $null }

    $bodyParam = $Operation.parameters | Where-Object { $_.in -eq 'body' } | Select-Object -First 1
    if (-not $bodyParam) { return $null }

    $dataSchema = $bodyParam.schema
    foreach ($segment in ($DialectConfig.schemaDataPath -split '\.')) {
        if (-not $dataSchema) { break }
        $dataSchema = $dataSchema.$segment
    }
    if (-not $dataSchema) { return $null }

    # 'add' (list-level create, can create more than one object per call) wraps data as an
    # array-of-objects ({"type":"array","items":{"$ref":...}}) instead of 'set'/item-level ops'
    # direct object $ref - unwrap one level if so.
    if ($dataSchema.type -eq 'array' -and $dataSchema.items) {
        $dataSchema = $dataSchema.items
    }

    $schemaRef = $dataSchema.'$ref'
    if ($schemaRef) {
        $resolved = Resolve-FosRestSwaggerRef -Document $Document -Ref $schemaRef
        if ($resolved) {
            return [PSCustomObject]@{ Schema = $resolved; RefName = ($schemaRef -split '/')[-1] }
        }
        return $null
    }

    if ($dataSchema.properties) {
        return [PSCustomObject]@{ Schema = $dataSchema; RefName = $null }
    }

    return $null
}
