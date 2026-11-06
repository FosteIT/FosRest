function New-FosRestJsonRpcActionConfigDraft {
    <#
    .SYNOPSIS
        Drafts a ResourceConfig-shaped object for one action/"exec"-style JSON-RPC candidate (see
        Get-FosRestJsonRpcActionCandidates) - the action counterpart of New-FosRestJsonRpcConfigDraft.
    .DESCRIPTION
        Property discovery reads the action's own operation directly via Get-FosRestJsonRpcBodySchema
        (no Set/New fallback needed - an action only ever has the one real method). Every property
        is left optional - there's no Swagger 'required' signal Get-FosRestSwaggerProperties
        surfaces to act on, same as the existing Set convention.
    .PARAMETER Document
        A parsed Swagger document (see Get-FosRestSwaggerDocument).
    .PARAMETER Candidate
        One candidate from Get-FosRestJsonRpcActionCandidates.
    .PARAMETER DialectConfig
        See Get-FosRestJsonRpcDialectConfig.
    .PARAMETER Module
        Target module name, e.g. 'PS.FortiManager'.
    .PARAMETER Engine
        Target engine name for Invoke-FosRestRequest, e.g. 'FortiManager'.
    .PARAMETER Area
        Target subfolder under the module's Public/ folder, e.g. 'API/SysLoginUser'.
    .PARAMETER Noun
        Cmdlet noun suffix, e.g. 'FortiManagerSysLoginUser' (-> Invoke-PSFortiManagerSysLoginUser).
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

    $scopePlaceholderParams = @{}
    $scopeUrlTokens = @{}
    foreach ($scope in $DialectConfig.scopes) {
        if ($scope.placeholderParam) { $scopePlaceholderParams[$scope.name] = $scope.placeholderParam }
        if ($scope.urlToken) { $scopeUrlTokens[$scope.name] = $scope.urlToken }
    }
    $hasMultipleScopes = @($Candidate.Scopes).Count -gt 1

    $reservedParamNames = [System.Collections.Generic.List[string]]::new()
    if ($hasMultipleScopes) {
        $reservedParamNames.Add('Scope')
        foreach ($scope in $Candidate.Scopes) {
            if ($scopePlaceholderParams.ContainsKey($scope)) { $reservedParamNames.Add($scopePlaceholderParams[$scope]) }
        }
    }

    $bodySchemaResult = Get-FosRestJsonRpcBodySchema -Document $Document -Operation $Candidate.Operation -DialectConfig $DialectConfig
    $schemaName = $bodySchemaResult.RefName

    $properties = @()
    if ($bodySchemaResult) {
        $properties = @(Get-FosRestSwaggerProperties -ResolvedSchema $bodySchemaResult.Schema -SchemaName $schemaName -ReservedParamNames $reservedParamNames -Document $Document)
    }
    else {
        Write-Verbose "No resolvable request body schema for action '$($Candidate.Trailing)' ($($Candidate.Method)) - '$Noun' will have no typed data parameters beyond scope/path ones."
    }

    # Path templates per scope - same scope-token PascalCase substitution CRUD resources get (no
    # id placeholder to rename here - an action endpoint has no {id} of its own).
    $actionPathTemplates = @{}
    foreach ($scope in $Candidate.Scopes) {
        $template = $Candidate.ActionPaths[$scope]
        if ($scopeUrlTokens.ContainsKey($scope)) {
            $scopeToken = $scopeUrlTokens[$scope]
            $scopeParamName = $scopePlaceholderParams[$scope]
            $template = $template -replace [regex]::Escape("{$scopeToken}"), "{$scopeParamName}"
        }
        $actionPathTemplates[$scope] = $template
    }

    $draft = [ordered]@{
        module                 = $Module
        engine                 = $Engine
        area                   = $Area
        noun                   = $Noun
        method                 = $Candidate.Method
        scopes                 = @($Candidate.Scopes)
        scopePlaceholderParams = $scopePlaceholderParams
        actionPathTemplates    = $actionPathTemplates
        resource               = $DialectConfig.resource
        envelope               = $DialectConfig.envelope
        response               = $DialectConfig.response
        properties             = @($properties)
    }

    return [PSCustomObject]@{ Draft = [PSCustomObject]$draft; SchemaName = $schemaName }
}
