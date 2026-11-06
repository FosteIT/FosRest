function Resolve-FosRestSwaggerRef {
    <#
    .SYNOPSIS
        Internal: resolves a Swagger 2.0 '$ref' JSON pointer (e.g. '#/definitions/ResourceGroup')
        against the already-loaded document it came from.
    .DESCRIPTION
        Only resolves in-document pointers (starting with '#/'). Azure specs also reference
        genuinely external files for shared base types (e.g.
        '../../../../../../common-types/resource-management/v3/types.json#/definitions/TrackedResource'
        for every ARM resource's id/name/type/location/tags) — those return $null here rather
        than being fetched, same as the OpenAPI parser's own documented choice to not follow
        allOf-inherited base schemas automatically (see ConvertFrom-FosRestOpenApiSchemaBlock).
        Callers should treat a $null return as "inherited/base fields, review manually" rather
        than an error.
    .PARAMETER Document
        The parsed Swagger document the ref appears in (see Get-FosRestSwaggerDocument).
    .PARAMETER Ref
        The '$ref' value, e.g. '#/definitions/ResourceGroup' or '#/parameters/SubscriptionIdParameter'.
    #>
    [CmdletBinding()]
    [OutputType([PSCustomObject])]
    param(
        [Parameter(Mandatory)]
        [PSCustomObject]$Document,

        [Parameter(Mandatory)]
        [string]$Ref
    )

    if ($Ref -notmatch '^#/') { return $null }

    $segments = $Ref.TrimStart('#/').Split('/')
    $node = $Document
    foreach ($segment in $segments) {
        $node = $node.$segment
        if ($null -eq $node) { return $null }
    }
    return $node
}
