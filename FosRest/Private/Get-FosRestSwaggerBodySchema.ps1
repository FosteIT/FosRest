function Get-FosRestSwaggerBodySchema {
    <#
    .SYNOPSIS
        Internal: finds the first resolvable request-body schema across a list of candidate
        Swagger operations, in priority order.
    .DESCRIPTION
        ARM specs reference a shared schema via '$ref' (e.g. '#/definitions/ResourceGroup');
        other Swagger 2.0 APIs (e.g. Fortinet's FortiOS CMDB docs) inline the schema directly
        in the body parameter instead, with no top-level 'definitions' object at all. This
        checks each candidate operation's body parameter for either shape, in order, returning
        the first one found — so New-FosRestSwaggerConfigDraft doesn't need convention-specific
        schema-resolution logic, only a convention-specific candidate order (see its -Convention
        parameter).

        Also handles OpenAPI 3.x operations, which have no 'in: body' parameter kind at all —
        confirmed against real reconstructed FortiZTP docs (FortiAPIDocs/FortiZTP/v2.0/*.json):
        the body lives in a sibling 'requestBody.content' object instead, keyed by media type.
        Real media-type keys seen: 'application/json;charset=UTF-8' and even the wildcard '*/*' —
        never a bare 'application/json' — so this does NOT do exact-string media-type matching;
        it prefers an exact 'application/json' match, falls back to any 'application/json*'
        prefix, then '*/*', then just takes whatever key is actually present. Also unwraps an
        array-wrapped body (`{"type":"array","items":{"$ref":...}}`, confirmed real: FortiZTP's
        list-level `PUT /devices` sends one) the same way Get-FosRestJsonRpcBodySchema already
        does for JSON-RPC's 'add' method — same shape, different dialect.
    .PARAMETER Document
        The parsed Swagger document the operations came from (see Get-FosRestSwaggerDocument).
    .PARAMETER Operations
        Candidate operation objects to check, in priority order (e.g. @($itemOps.put,
        $listOps.post, $itemOps.patch)). $null entries are skipped, so callers can pass
        operations that may not exist on a given path without pre-filtering.
    #>
    [CmdletBinding()]
    [OutputType([PSCustomObject])]
    param(
        [Parameter(Mandatory)]
        [PSCustomObject]$Document,

        # Deliberately not [Parameter(Mandatory)]: PowerShell's binder rejects an entire array
        # bound to a Mandatory typed-array parameter if ANY element is $null - and $null entries
        # here (an operation that doesn't exist on this path, e.g. $itemOps.patch) are the normal
        # case, not an error. The loop below already treats a $null entry as "skip this candidate".
        [object[]]$Operations
    )

    foreach ($op in $Operations) {
        if (-not $op) { continue }

        $schema = $null

        # Swagger 2.0: an 'in: body' parameter carries the schema directly.
        $bodyParam = $op.parameters | Where-Object { $_.in -eq 'body' } | Select-Object -First 1
        if ($bodyParam) { $schema = $bodyParam.schema }

        # OpenAPI 3.x fallback: no 'in: body' parameter exists - check requestBody.content instead.
        if (-not $schema -and $op.requestBody.content) {
            $contentProps = @($op.requestBody.content.PSObject.Properties)
            $mediaProp = $contentProps | Where-Object { $_.Name -eq 'application/json' } | Select-Object -First 1
            if (-not $mediaProp) { $mediaProp = $contentProps | Where-Object { $_.Name -like 'application/json*' } | Select-Object -First 1 }
            if (-not $mediaProp) { $mediaProp = $contentProps | Where-Object { $_.Name -eq '*/*' } | Select-Object -First 1 }
            if (-not $mediaProp) { $mediaProp = $contentProps | Select-Object -First 1 }
            $schema = $mediaProp.Value.schema
        }

        if (-not $schema) { continue }

        # Array-wrapped body ({"type":"array","items":{"$ref":...}}) - unwrap one level, same
        # pattern as Get-FosRestJsonRpcBodySchema's 'add' handling.
        if ($schema.type -eq 'array' -and $schema.items) { $schema = $schema.items }

        $schemaRef = $schema.'$ref'
        if ($schemaRef) {
            $resolved = Resolve-FosRestSwaggerRef -Document $Document -Ref $schemaRef
            if ($resolved) {
                return [PSCustomObject]@{ Schema = $resolved; RefName = ($schemaRef -split '/')[-1] }
            }
            # Unresolvable (external-file ref) - keep checking other candidates rather than
            # giving up, in case a later one resolves.
            continue
        }

        if ($schema.properties) {
            return [PSCustomObject]@{ Schema = $schema; RefName = $null }
        }
    }

    return $null
}
