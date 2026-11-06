function Get-FosRestJsonRpcPathSwitchText {
    <#
    .SYNOPSIS
        Internal: builds the PowerShell source text that resolves a $<VariableName> variable from
        a per-scope path-template property on a drafted config (Config.itemPathTemplates or
        Config.listPathTemplates) - either a single fixed interpolated path (one scope) or a
        switch on $Scope (multiple scopes, with a runtime check that a scope's own placeholder
        param - see Config.scopePlaceholderParams - was actually supplied when -Scope selects it,
        since that can't be expressed as a static parameter attribute).
    .PARAMETER Config
        A drafted resource config (see New-FosRestJsonRpcConfigDraft) with .scopes and
        .scopePlaceholderParams properties.
    .PARAMETER TemplatesPropertyName
        Which per-scope template property to read: 'itemPathTemplates' or 'listPathTemplates' (CRUD
        resources - see New-FosRestJsonRpcConfigDraft) or 'actionPathTemplates' (action/"exec"-style
        endpoints - see New-FosRestJsonRpcActionConfigDraft).
    .PARAMETER VariableName
        The PowerShell variable name to assign, e.g. 'resourcePath'.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)]
        [PSCustomObject]$Config,

        [Parameter(Mandatory)]
        [ValidateSet('itemPathTemplates', 'listPathTemplates', 'actionPathTemplates')]
        [string]$TemplatesPropertyName,

        [Parameter(Mandatory)]
        [string]$VariableName
    )

    $scopes = @($Config.scopes)
    $templates = $Config.$TemplatesPropertyName

    if ($scopes.Count -eq 1) {
        $expr = ConvertTo-FosRestInterpolatedPath -Template $templates.($scopes[0])
        return "    `$$VariableName = $expr`n"
    }

    $lines = "    `$$VariableName = switch (`$Scope) {`n"
    foreach ($scope in $scopes) {
        $expr = ConvertTo-FosRestInterpolatedPath -Template $templates.($scope)
        $placeholderParam = $Config.scopePlaceholderParams.$scope
        if ($placeholderParam) {
            $lines += "        '$scope' {`n            if (-not `$$placeholderParam) { throw `"-$placeholderParam is required when -Scope is '$scope'.`" }`n            $expr`n        }`n"
        }
        else {
            $lines += "        '$scope' { $expr }`n"
        }
    }
    $lines += "    }`n"
    return $lines
}
