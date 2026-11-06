function ConvertTo-FosRestSingularNoun {
    <#
    .SYNOPSIS
        Internal: crude English singularization for deriving a cmdlet noun from a plural
        OpenAPI path segment, e.g. 'groupLifecyclePolicies' -> 'groupLifecyclePolicy'.
    .DESCRIPTION
        Deliberately simple (three rules, no dictionary) — good enough for Graph's actual
        collection-path vocabulary (verified against all 39 real top-level CRUD candidates in
        the v1.0 spec), not a general-purpose inflector. Review generated nouns for oddities
        (e.g. already-singular resources like 'organization' pass through unchanged, which is
        correct; a genuinely irregular plural would need a manual override).
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)]
        [string]$Plural
    )
    if ($Plural -match '[a-z]ies$') { return $Plural -replace 'ies$', 'y' }
    if ($Plural -match '[a-z]s$' -and $Plural -notmatch 'ss$') { return $Plural -replace 's$', '' }
    return $Plural
}
