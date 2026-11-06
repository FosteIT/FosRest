function Get-FosRestErrorDetail {
    <#
    .SYNOPSIS
        Internal: resolves -ErrorMessagePath/-ErrorCodePath against a parsed error response body,
        tolerating an array showing up ANYWHERE along the path - not just Graph's single nested
        object (`{ error: { code, message } }`), which is all Get-FosRestPropertyByPath's plain
        property-walk was ever built for.
    .DESCRIPTION
        Real APIs commonly report more than one error at once as a JSON array - confirmed live:
        Cloudflare's `{ errors: [{code, message}, ...] }` (array of objects - 'message' has to be
        read from EVERY element, not attempted once against the array itself, which
        Get-FosRestPropertyByPath correctly can't do) and Meraki's `{ errors: ["msg", ...] }`
        (array of bare strings - the path ends AT the array, nothing further to walk). Whenever a
        node about to be walked is itself a collection (not a string - strings are technically
        IEnumerable too), the remaining path segments are applied to every element instead of
        failing; multiple resulting values are '; '-joined into one displayable string. A path
        that never encounters an array behaves identically to a plain property walk (Graph's
        shape, verified unchanged).
    .PARAMETER InputObject
        The parsed error response body.
    .PARAMETER Path
        Property-path segments - same shape/meaning as Get-FosRestPropertyByPath's -Path.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [AllowNull()]
        [object]$InputObject,

        [AllowEmptyCollection()]
        [string[]]$Path
    )

    if (-not $Path -or $Path.Count -eq 0) { return $null }

    $nodes = [System.Collections.Generic.List[object]]::new()
    $nodes.Add($InputObject)

    foreach ($segment in $Path) {
        $next = [System.Collections.Generic.List[object]]::new()
        foreach ($node in $nodes) {
            if ($null -eq $node) { continue }
            if ($node -is [System.Collections.IEnumerable] -and $node -isnot [string]) {
                # An array turned up before this segment was consumed (e.g. Cloudflare's 'errors'
                # is itself the array, and 'message' still needs reading off each element) -
                # apply this segment to every element instead of failing outright.
                foreach ($el in $node) {
                    if ($null -eq $el) { continue }
                    $prop = $el.PSObject.Properties[$segment]
                    if ($prop) { $next.Add($prop.Value) }
                }
            }
            else {
                $prop = $node.PSObject.Properties[$segment]
                if ($prop) { $next.Add($prop.Value) }
            }
        }
        $nodes = $next
    }

    # One more flatten pass: the path may have ENDED on an array (Meraki's bare ('errors') path -
    # already a string array, no further segments to walk it with).
    $flat = [System.Collections.Generic.List[object]]::new()
    foreach ($v in $nodes) {
        if ($v -is [System.Collections.IEnumerable] -and $v -isnot [string]) {
            foreach ($x in $v) { $flat.Add($x) }
        }
        else {
            $flat.Add($v)
        }
    }

    $strings = [System.Collections.Generic.List[string]]::new()
    foreach ($v in $flat) {
        if ($null -ne $v) {
            $s = [string]$v
            if ($s -ne '') { $strings.Add($s) }
        }
    }

    if ($strings.Count -eq 0) { return $null }
    return ($strings -join '; ')
}
