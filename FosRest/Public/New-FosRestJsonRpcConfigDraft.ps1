function New-FosRestJsonRpcConfigDraft {
    <#
    .SYNOPSIS
        Reads a resource's real definition out of a JSON-RPC-via-Swagger spec and drafts a
        ResourceConfig entry for it - the JSON-RPC counterpart of New-FosRestSwaggerConfigDraft.
    .DESCRIPTION
        This is a DRAFT, same caveats as New-FosRestSwaggerConfigDraft - review before generating.
        All vendor-specific knowledge (scope names/prefixes/placeholders, which raw method maps to
        which cmdlet verb, the identifying body field, the request envelope's field names, the
        response's status/data layout) comes from -DialectConfig (see
        Get-FosRestJsonRpcDialectConfig) - this function itself has no per-vendor special cases.

        Property discovery prefers the Set-verb method's schema (item-scoped, a single object) and
        falls back to the New-verb method's (list-scoped, array-wrapped - see
        Get-FosRestJsonRpcBodySchema, which unwraps that automatically) if the resource has no Set.
        This assumes the schema is consistent across a resource's available methods and scopes -
        true for every FortiManager case inspected while designing this.

        Unlike the REST side, FortiManager has no id-vs-body-property collision to resolve: its
        resources' URL id placeholders (e.g. '{profile}') and their body's identifying field are
        different names by convention (the body field is consistently called 'name' regardless of
        what the URL segment is called) - so the drafted property list needs no path-param
        exclusion logic; it just marks whichever property matches -DialectConfig's
        identifyingBodyField as required for New. A different dialect where the id and the body
        field genuinely collide would need this function extended - not encountered yet.
    .PARAMETER Document
        A parsed Swagger document (see Get-FosRestSwaggerDocument).
    .PARAMETER Candidate
        One candidate object from Get-FosRestJsonRpcCandidates.
    .PARAMETER DialectConfig
        See Get-FosRestJsonRpcDialectConfig. Baked onto the returned draft (scopePlaceholderParams,
        methodByVerb, envelope, response, resource) so every New-FosRestJsonRpc*CmdletText
        generator can read everything it needs from -Config alone, without loading the dialect
        file itself.
    .PARAMETER Module
        Target module name, e.g. 'PS.FortiManager'.
    .PARAMETER Engine
        Target engine name for Invoke-FosRestRequest, e.g. 'FortiManager'.
    .PARAMETER Area
        Target subfolder under the module's Public/ folder, e.g. 'API/AntivirusProfile'.
    .PARAMETER Noun
        Cmdlet noun suffix, e.g. 'FortiManagerAntivirusProfile'.
    #>
    [CmdletBinding()]
    [OutputType([PSCustomObject])]
    param(
        [Parameter(Mandatory)]
        [PSCustomObject]$Document,

        [Parameter(Mandatory)]
        [PSCustomObject]$Candidate,

        [Parameter(Mandatory)]
        [PSCustomObject]$DialectConfig,

        [Parameter(Mandatory)]
        [string]$Module,

        [Parameter(Mandatory)]
        [string]$Engine,

        [Parameter(Mandatory)]
        [string]$Area,

        [Parameter(Mandatory)]
        [string]$Noun
    )

    # Raw JSON-RPC method name -> cmdlet verb, restricted to methods this candidate actually has.
    # 'Get' is guaranteed present - Get-FosRestJsonRpcCandidates only produces candidates that have
    # the dialect's Get-mapped method.
    $methodByVerb = [ordered]@{}
    foreach ($prop in $DialectConfig.methodVerbMap.PSObject.Properties) {
        if ($Candidate.Methods.ContainsKey($prop.Name)) { $methodByVerb[$prop.Value] = $prop.Name }
    }
    $verbs = [System.Collections.Generic.List[string]]::new()
    if ($methodByVerb.Contains('Get')) { $verbs.Add('Get') }
    foreach ($verb in $methodByVerb.Keys) {
        if ($verb -ne 'Get') { $verbs.Add($verb) }
    }

    $idParamName = ConvertTo-FosRestPascalCase -Value $Candidate.IdParam

    # Scopes that carry their own URL placeholder (per -DialectConfig), and the param/token names
    # for them. A scope with neither set (e.g. FortiManager's 'Global') has no placeholder of its
    # own - only the resource's id and, for other scopes, their own extra token appear in the URL.
    $scopePlaceholderParams = @{}
    $scopeUrlTokens = @{}
    foreach ($scope in $DialectConfig.scopes) {
        if ($scope.placeholderParam) { $scopePlaceholderParams[$scope.name] = $scope.placeholderParam }
        if ($scope.urlToken) { $scopeUrlTokens[$scope.name] = $scope.urlToken }
    }
    $hasMultipleScopes = @($Candidate.Scopes).Count -gt 1

    $reservedParamNames = [System.Collections.Generic.List[string]]::new()
    $reservedParamNames.Add($idParamName)
    if ($hasMultipleScopes) {
        $reservedParamNames.Add('Scope')
        foreach ($scope in $Candidate.Scopes) {
            if ($scopePlaceholderParams.ContainsKey($scope)) { $reservedParamNames.Add($scopePlaceholderParams[$scope]) }
        }
    }

    $bodySchemaResult = $null
    if ($methodByVerb.Contains('Set')) {
        $bodySchemaResult = Get-FosRestJsonRpcBodySchema -Document $Document -Operation $Candidate.Methods[$methodByVerb['Set']] -DialectConfig $DialectConfig
    }
    if (-not $bodySchemaResult -and $methodByVerb.Contains('New')) {
        $bodySchemaResult = Get-FosRestJsonRpcBodySchema -Document $Document -Operation $Candidate.Methods[$methodByVerb['New']] -DialectConfig $DialectConfig
    }
    $schemaName = $bodySchemaResult.RefName

    $properties = @()
    if ($bodySchemaResult) {
        $properties = @(Get-FosRestSwaggerProperties -ResolvedSchema $bodySchemaResult.Schema -SchemaName $schemaName -ReservedParamNames $reservedParamNames -Document $Document)
    }
    else {
        Write-Warning "No resolvable body schema found for '$($Candidate.BasePath)' (checked Set/New methods) - New/Set property list left empty; fill in manually."
    }

    foreach ($p in $properties) {
        if ($p.jsonName -eq $DialectConfig.identifyingBodyField) { $p.requiredForNew = $true }
    }

    # Path templates per scope: PascalCase the id placeholder and (if present) the scope's own
    # placeholder for interpolation, e.g. '{profile}' -> '{Profile}', '{adom}' -> '{Adom}'.
    $itemPathTemplates = @{}
    $listPathTemplates = @{}
    foreach ($scope in $Candidate.Scopes) {
        $itemTemplate = $Candidate.ItemPaths[$scope] -replace [regex]::Escape("{$($Candidate.IdParam)}"), "{$idParamName}"
        $listTemplate = $Candidate.ListPaths[$scope]
        if ($scopeUrlTokens.ContainsKey($scope)) {
            $scopeToken = $scopeUrlTokens[$scope]
            $scopeParamName = $scopePlaceholderParams[$scope]
            $itemTemplate = $itemTemplate -replace [regex]::Escape("{$scopeToken}"), "{$scopeParamName}"
            $listTemplate = $listTemplate -replace [regex]::Escape("{$scopeToken}"), "{$scopeParamName}"
        }
        $itemPathTemplates[$scope] = $itemTemplate
        $listPathTemplates[$scope] = $listTemplate
    }

    $draft = [ordered]@{
        module                  = $Module
        engine                  = $Engine
        area                    = $Area
        noun                    = $Noun
        idParam                 = $idParamName
        scopes                  = @($Candidate.Scopes)
        scopePlaceholderParams  = $scopePlaceholderParams
        itemPathTemplates       = $itemPathTemplates
        listPathTemplates       = $listPathTemplates
        verbs                   = @($verbs)
        methodByVerb            = $methodByVerb
        resource                = $DialectConfig.resource
        envelope                = $DialectConfig.envelope
        response                = $DialectConfig.response
        properties              = @($properties)
    }

    return [PSCustomObject]@{ Draft = [PSCustomObject]$draft; SchemaName = $schemaName }
}
