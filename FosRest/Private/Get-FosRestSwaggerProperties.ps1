function Get-FosRestSwaggerProperties {
    <#
    .SYNOPSIS
        Internal: builds a resource's flat settable-property list from a resolved Swagger schema,
        deduplicating case-insensitive name collisions - shared by both the REST-shaped
        (New-FosRestSwaggerConfigDraft) and JSON-RPC-shaped (New-FosRestJsonRpcConfigDraft) draft
        generators.
    .DESCRIPTION
        Read-only properties are skipped. A property that's itself a nested object reference
        ('$ref') is resolved (when -Document is given):
        - Resolves to an object schema (has its own 'properties', or 'type: object') -> treated
          exactly like an inline 'type: object' property below - a single [hashtable] parameter,
          JSON-serialized as-is by the generated cmdlet. Full recursive flattening into named
          sub-parameters (e.g. -Radio2Band instead of -Radio2 @{ band = ... }) is a separate,
          bigger feature, not attempted here.
        - Resolves to a plain scalar (or array) - some specs wrap even simple scalar types in a
          named $ref purely for documentation reuse across many resources (confirmed live:
          Cloudflare's 'zones_name' resolves to nothing but { type: string, pattern: ... }, no
          object at all - New-PSCloudflareZone had no way to set the zone's own name until this
          was handled) - treated exactly like an inline property of that resolved type, same
          mapping as the plain (non-$ref) branch below.
        - Doesn't resolve at all (external files - e.g. Azure's common-types cross-file refs -
          Resolve-FosRestSwaggerRef returns $null for those) - still skipped with a warning, same
          as before.

        After building the raw list, collapses case-insensitive name collisions - Fortinet's own
        docs sometimes list two distinctly-cased near-duplicate JSON keys for what PowerShell
        treats as the same parameter (e.g. FortiOS's interface schema has both 'secondary-IP' and
        'secondaryip'), and a property can also collide with a name the generated cmdlet templates
        always add themselves (e.g. a body property literally called 'api-version', which
        PascalCases to 'ApiVersion' - the same name, case-insensitively, as the -APIVersion every
        REST New/Set/Get cmdlet already has). Either way produces a "duplicate parameter" syntax
        error at import time, not generation time, so this has to be caught here - keeps only the
        first occurrence, warns about the rest.
    .PARAMETER ResolvedSchema
        A resolved schema object with a '.properties' member (see Resolve-FosRestSwaggerRef,
        Get-FosRestSwaggerBodySchema, or Get-FosRestJsonRpcBodySchema).
    .PARAMETER SchemaName
        Used only in warning messages, e.g. the resolved $ref's name.
    .PARAMETER ReservedParamNames
        Parameter names (case-insensitive) the generated cmdlet templates always add themselves -
        any property colliding with one of these is dropped with a warning instead of silently
        producing a duplicate-parameter error later.
    .PARAMETER Document
        The parsed Swagger document ResolvedSchema came from (see Get-FosRestSwaggerDocument) -
        needed to resolve in-document '$ref' properties via Resolve-FosRestSwaggerRef. Omit to
        keep the old behavior of always skipping '$ref' properties (e.g. if a caller doesn't have
        the source document handy for some reason).
    #>
    [CmdletBinding()]
    [OutputType([PSCustomObject[]])]
    param(
        [PSCustomObject]$ResolvedSchema,
        [string]$SchemaName,
        [string[]]$ReservedParamNames = @(),
        [PSCustomObject]$Document
    )

    if (-not $ResolvedSchema -or -not $ResolvedSchema.properties) { return @() }

    $properties = foreach ($prop in $ResolvedSchema.properties.PSObject.Properties) {
        $propName = $prop.Name
        $propSchema = $prop.Value
        if ($propSchema.readOnly -eq $true) { continue }

        if ($propSchema.'$ref') {
            $refResolved = if ($Document) { Resolve-FosRestSwaggerRef -Document $Document -Ref $propSchema.'$ref' } else { $null }
            if ($refResolved -and ($refResolved.type -eq 'object' -or $refResolved.properties)) {
                # Resolves to an object schema - fall through and treat it like an inline
                # 'type: object' property (a single [hashtable] param), same as below.
                $psType = 'hashtable'
            }
            elseif ($refResolved -and $refResolved.type) {
                # Resolves to a plain scalar/array, not an object - same type mapping as the
                # non-$ref branch below, just resolved through the $ref first.
                $psType = switch ($refResolved.type) {
                    'boolean' { 'bool' }
                    'integer' { 'int' }
                    'number'  { 'decimal' }
                    # NOT 'hashtable' — a PowerShell hashtable can never hold an array value
                    # (confirmed live: binding an array to a [hashtable]-typed parameter throws a
                    # type conversion error). New-FosRestNewCmdletText/New-FosRestSetCmdletText
                    # map this 'array' tag to a real [object[]] parameter type.
                    'array'   { 'array' }
                    default   { 'string' }
                }
            }
            else {
                Write-Warning "Property '$propName' on '$SchemaName' is a nested object reference (`$ref: $($propSchema.'$ref')) — FosRest's flat JSON-body templates don't support nested property paths yet. Skipping; add '$propName' by hand if it needs to be settable."
                continue
            }
        }
        else {
            $psType = switch ($propSchema.type) {
                'boolean' { 'bool' }
                'integer' { 'int' }
                'number' { 'decimal' }
                'object' { 'hashtable' }
                # NOT 'hashtable' — see the identical note in the $ref-resolved branch above.
                'array' { 'array' }
                default { 'string' }
            }
        }

        $paramName = ConvertTo-FosRestPascalCase -Value $propName
        [PSCustomObject][ordered]@{
            jsonName       = $propName
            param          = $paramName
            type           = $psType
            requiredForNew = $false
            excludeFromSet = $false
        }
    }

    $seenParamNames = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($reserved in $ReservedParamNames) { [void]$seenParamNames.Add($reserved) }

    $deduped = [System.Collections.Generic.List[object]]::new()
    foreach ($p in $properties) {
        if (-not $seenParamNames.Add($p.param)) {
            Write-Warning "Property '$($p.jsonName)' on '$SchemaName' produces parameter name '$($p.param)', which collides case-insensitively with another property or a reserved cmdlet parameter ($($ReservedParamNames -join '/')) — skipping; rename/merge by hand if it needs to be settable."
            continue
        }
        $deduped.Add($p)
    }

    return @($deduped)
}
