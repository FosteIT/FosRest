function Resolve-FosRestJsonRpcScope {
    <#
    .SYNOPSIS
        Internal: matches a scope-stripped JSON-RPC base path against -DialectConfig's configured
        scope prefixes - shared by Get-FosRestJsonRpcCandidates (CRUD resources) and
        Get-FosRestJsonRpcActionCandidates (exec-style commands), so this logic exists in exactly
        one place.
    .DESCRIPTION
        When -BasePath matches one of -DialectConfig's scopes[].pathPrefix entries, returns that
        scope's name and the path with the prefix stripped (e.g. '/pm/config/global/obj/x' with
        prefix '^/pm/config/global/' -> scope 'Global', trailing '/obj/x').

        When NO configured prefix matches - real and common: FortiManager's Daemon/Database
        Modules paths (e.g. '/cli/global/...', '/dvm/cmd/...', '/sys/...') don't use either
        configured prefix at all - this does NOT mean "not a candidate". Returns a constant scope
        name ('Unscoped') with the path unchanged (nothing configured to strip), rather than the
        caller silently dropping it. Safe as a shared constant: candidate bucketing elsewhere is
        keyed on (scope, trailing) together, and trailing is already basePath-unique here since
        nothing was stripped from it - two genuinely different unscoped resources never collide
        just because they share this same scope label.
    .PARAMETER BasePath
        The method-suffix-stripped path, e.g. '/pm/config/global/obj/firewall/address'.
    .PARAMETER DialectConfig
        See Get-FosRestJsonRpcDialectConfig.
    .OUTPUTS
        [PSCustomObject]@{ Scope; Trailing }
    #>
    [CmdletBinding()]
    [OutputType([PSCustomObject])]
    param(
        [Parameter(Mandatory)]
        [string]$BasePath,

        [Parameter(Mandatory)]
        [PSCustomObject]$DialectConfig
    )

    foreach ($scope in $DialectConfig.scopes) {
        if ($BasePath -match $scope.pathPrefix) {
            return [PSCustomObject]@{
                Scope    = $scope.name
                Trailing = $BasePath -replace $scope.pathPrefix, '/'
            }
        }
    }

    return [PSCustomObject]@{ Scope = 'Unscoped'; Trailing = $BasePath }
}
