function Get-FosRestJsonRpcScopeInfo {
    <#
    .SYNOPSIS
        Internal: computes the -Scope/-Adom parameter entries shared by all four JSON-RPC verb
        cmdlet-text generators (New-FosRestJsonRpc*CmdletText).
    .DESCRIPTION
        A single-scope resource (the common case - most resources only exist at one scope even
        though a file mixes e.g. Global/ADOM variants for different resources) gets no -Scope
        parameter at all - its one path template is just used directly. A resource with more than
        one scope gets a mandatory -Scope (ValidateSet of whatever scopes were found) plus, for
        each scope that carries its own URL placeholder (per -DialectConfig's scopes - see
        Get-FosRestJsonRpcDialectConfig, exposed here via $Config.scopePlaceholderParams, baked
        onto the draft by New-FosRestJsonRpcConfigDraft), an optional parameter for it -
        "optional" at the attribute level since it's only actually required for one particular
        -Scope value; see Get-FosRestJsonRpcPathSwitchText for the runtime check that enforces
        that.

        Returns each parameter as its own entry with NO trailing comma - callers combine these
        with a resource's other param entries (property params, id param, ...) into one list and
        join with ",`n`n" themselves, so nobody has to guess whether a given block happens to be
        the last one in the final param(...) list (a fixed trailing comma per block breaks the
        moment it's actually last).
    .PARAMETER Config
        A drafted resource config (see New-FosRestJsonRpcConfigDraft) with .scopes and
        .scopePlaceholderParams properties.
    #>
    [CmdletBinding()]
    [OutputType([PSCustomObject])]
    param(
        [Parameter(Mandatory)]
        [PSCustomObject]$Config
    )

    $scopes = @($Config.scopes)
    $hasMultipleScopes = $scopes.Count -gt 1

    $paramEntries = [System.Collections.Generic.List[string]]::new()
    if ($hasMultipleScopes) {
        $validateSetValues = ($scopes | ForEach-Object { "'$_'" }) -join ', '
        $paramEntries.Add("        [Parameter(Mandatory = `$true)]`n        [ValidateSet($validateSetValues)]`n        [string]`$Scope")

        $addedPlaceholderParams = [System.Collections.Generic.HashSet[string]]::new()
        foreach ($scope in $scopes) {
            $placeholderParam = $Config.scopePlaceholderParams.$scope
            if ($placeholderParam -and $addedPlaceholderParams.Add($placeholderParam)) {
                $paramEntries.Add("        [Parameter(Mandatory = `$false)]`n        [string]`$$placeholderParam")
            }
        }
    }

    return [PSCustomObject]@{
        Scopes            = $scopes
        HasMultipleScopes = $hasMultipleScopes
        ParamEntries       = $paramEntries.ToArray()
    }
}
