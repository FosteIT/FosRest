function Get-FosRestLinkHeaderNextUrl {
    <#
    .SYNOPSIS
        Internal: extracts the rel="next" URL from an RFC 5988 HTTP Link header value.
    .DESCRIPTION
        A Link header can carry several relations in one comma-separated value, e.g.
        '<https://api.example.com/x?page=2>; rel="next", <https://api.example.com/x?page=1>;
        rel="prev"'. Matched with a regex anchored on the '<...>' bracket syntax rather than a
        naive comma-split, since a URL's own query string can legitimately contain commas -
        splitting on ", " blindly would cut a single link's URL in half.
    .PARAMETER HeaderValue
        The raw Link header value (see Invoke-FosRestRequest's -ResponseHeadersVariable capture).
        Confirmed real: Cisco Meraki's Dashboard API pages exactly this way (perPage/
        startingAfter/endingBefore query params, communicated via this header, not any JSON body
        field) - Register-FosRestEngine's -NextLinkPath (a body-only mechanism) has no way to
        express this at all, hence this header-side counterpart (-NextLinkHeaderName).
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [AllowNull()]
        [string]$HeaderValue
    )

    if ([string]::IsNullOrWhiteSpace($HeaderValue)) { return $null }

    $matches = [regex]::Matches($HeaderValue, '<(?<url>[^>]+)>\s*;\s*rel="(?<rel>[^"]+)"')
    foreach ($m in $matches) {
        if ($m.Groups['rel'].Value -eq 'next') { return $m.Groups['url'].Value }
    }
    return $null
}
