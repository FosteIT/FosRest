function Set-FosRestUriQueryParam {
    <#
    .SYNOPSIS
        Internal: sets (adding or replacing) a single query-string parameter on a URL string,
        leaving every other part of the URL (path, other query params, fragment) untouched.
    .DESCRIPTION
        Deliberately dependency-free (no [System.Web.HttpUtility], which isn't guaranteed loaded
        in a plain PowerShell process) - plain string/regex manipulation instead, same spirit as
        the rest of FosRest.Engine having zero NuGet dependencies. Used by Invoke-FosRestRequest's
        computed ("page number") pagination mode to bump -PageParamName's value on each
        subsequent request without disturbing whatever else the caller's own -Resource query
        string already had (e.g. a caller-supplied 'per_page' or filter param).
    .PARAMETER Uri
        The URL (or path+query) to modify.
    .PARAMETER Name
        The query parameter name to set.
    .PARAMETER Value
        The value to set it to (URL-encoded automatically).
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)]
        [string]$Uri,

        [Parameter(Mandatory)]
        [string]$Name,

        [Parameter(Mandatory)]
        [string]$Value
    )

    $encodedName = [uri]::EscapeDataString($Name)
    $encodedValue = [uri]::EscapeDataString($Value)
    $pair = "$encodedName=$encodedValue"

    $fragment = ''
    $hashIndex = $Uri.IndexOf('#')
    $uriNoFragment = $Uri
    if ($hashIndex -ge 0) {
        $fragment = $Uri.Substring($hashIndex)
        $uriNoFragment = $Uri.Substring(0, $hashIndex)
    }

    $qIndex = $uriNoFragment.IndexOf('?')
    if ($qIndex -lt 0) {
        # Braces around the variable names are load-bearing, not stylistic: '?' is a legal
        # PowerShell variable-name character, so "$uriNoFragment?..." parses 'uriNoFragment?' as
        # ONE (nonexistent, silently-empty) variable token, not "$uriNoFragment" + a literal '?' -
        # confirmed live to silently swallow the entire base URL without the braces.
        return "${uriNoFragment}?${pair}${fragment}"
    }

    $base = $uriNoFragment.Substring(0, $qIndex)
    $query = $uriNoFragment.Substring($qIndex + 1)
    $segments = if ($query) { @($query -split '&') } else { @() }

    $replaced = $false
    $newSegments = foreach ($seg in $segments) {
        $segName = ($seg -split '=', 2)[0]
        if ($segName -eq $encodedName -or [uri]::UnescapeDataString($segName) -eq $Name) {
            $replaced = $true
            $pair
        }
        else {
            $seg
        }
    }
    if (-not $replaced) { $newSegments = @($newSegments) + $pair }

    # Same '?' -is-a-legal-variable-char gotcha as above - braces are load-bearing here too.
    return "${base}?$($newSegments -join '&')${fragment}"
}
