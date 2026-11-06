function Invoke-FosRestRequest {
    <#
    .SYNOPSIS
        Perform a call to any registered REST API engine using GET, POST, PATCH, PUT or DELETE.

    .DESCRIPTION
        Generic, data-driven request engine — not Microsoft-specific. Behavior for a given
        -Engine (base URL, how api-version is applied, paging-response shape, error-body shape,
        404 handling, and auth header format) comes from Get-FosRestEngineConfig, which looks the
        engine up in a runtime registry populated via Register-FosRestEngine — this function
        itself contains no per-engine special cases. Register any REST API (Microsoft or
        otherwise) before calling it here; five Microsoft engines (Graph, Azure, PartnerCenter,
        Defender, PowerBI) are pre-registered for convenience, through that exact same mechanism.

        Also serves as the intentional "escape hatch" for anything the thin per-resource wrapper
        cmdlets don't cover yet (mirrors Invoke-AzRestMethod / Invoke-MgGraphRequest).

    .PARAMETER Engine
        The target, previously-registered engine name (see Register-FosRestEngine).

    .PARAMETER Get / -Post / -Patch / -Put / -Delete
        The HTTP method to use.

    .PARAMETER AccessToken
        The credential for authentication — a bearer token, API key, or pre-encoded Basic auth
        value, depending on the engine's registered AuthHeaderName/AuthHeaderValueTemplate.
        Optional: if omitted, resolved from the session Connect-FosRestSession established for
        -Engine (transparently refreshed if expired). Pass it explicitly — e.g. from
        Get-FosRestAccessToken — to bypass sessions for a one-off call.

    .PARAMETER Resource
        The resource path, e.g. 'users' (Graph) or 'subscriptions/{id}/resourceGroups' (Azure).
        May already include a query string (e.g. from New-FosRestUri). Pass a full 'http(s)://...'
        URL instead to bypass the registered -BaseUrl (and -ApiVersionMode) entirely and hit that
        exact host/path as-is - useful for testing whether a registered BaseUrl is actually wrong,
        without re-registering the engine. Auth still applies normally either way.

    .PARAMETER Body
        The request body for POST/PATCH/PUT.

    .PARAMETER APIVersion
        API version override. Defaults to each engine's own default (Graph: v1.0, PartnerCenter:
        v1); mandatory with no default for Azure; not applicable to Defender/PowerBI.

    .PARAMETER ContentType
        Content type for the request. Defaults to application/json.

    .NOTES
        Author: Birk Foste - FosteIT
    #>
    param(
        [parameter(Mandatory = $true)]
        [string]$Engine,

        [parameter(Mandatory = $true, ParameterSetName = "GET")]
        [switch]$Get,

        [parameter(Mandatory = $true, ParameterSetName = "POST")]
        [switch]$Post,

        [parameter(Mandatory = $true, ParameterSetName = "PATCH")]
        [switch]$Patch,

        [parameter(Mandatory = $true, ParameterSetName = "PUT")]
        [switch]$Put,

        [parameter(Mandatory = $true, ParameterSetName = "DELETE")]
        [switch]$Delete,

        [parameter(Mandatory = $false, ParameterSetName = "GET")]
        [parameter(Mandatory = $false, ParameterSetName = "POST")]
        [parameter(Mandatory = $false, ParameterSetName = "PATCH")]
        [parameter(Mandatory = $false, ParameterSetName = "PUT")]
        [parameter(Mandatory = $false, ParameterSetName = "DELETE")]
        [ValidateNotNullOrEmpty()]
        [string]$AccessToken,

        [parameter(Mandatory = $false, ParameterSetName = "GET")]
        [parameter(Mandatory = $false, ParameterSetName = "POST")]
        [parameter(Mandatory = $false, ParameterSetName = "PATCH")]
        [parameter(Mandatory = $false, ParameterSetName = "PUT")]
        [parameter(Mandatory = $false, ParameterSetName = "DELETE")]
        [ValidateNotNullOrEmpty()]
        [hashtable]$Headers,

        [parameter(Mandatory = $true, ParameterSetName = "GET")]
        [parameter(Mandatory = $true, ParameterSetName = "POST")]
        [parameter(Mandatory = $true, ParameterSetName = "PATCH")]
        [parameter(Mandatory = $true, ParameterSetName = "PUT")]
        [parameter(Mandatory = $true, ParameterSetName = "DELETE")]
        [ValidateNotNullOrEmpty()]
        [string]$Resource,

        [parameter(Mandatory = $true, ParameterSetName = "POST")]
        [parameter(Mandatory = $true, ParameterSetName = "PATCH")]
        [parameter(Mandatory = $true, ParameterSetName = "PUT")]
        [ValidateNotNullOrEmpty()]
        [System.Object]$Body,

        [parameter(Mandatory = $false, ParameterSetName = "GET")]
        [parameter(Mandatory = $false, ParameterSetName = "POST")]
        [parameter(Mandatory = $false, ParameterSetName = "PATCH")]
        [parameter(Mandatory = $false, ParameterSetName = "PUT")]
        [parameter(Mandatory = $false, ParameterSetName = "DELETE")]
        [string]$APIVersion,

        [parameter(Mandatory = $false, ParameterSetName = "GET")]
        [parameter(Mandatory = $false, ParameterSetName = "POST")]
        [parameter(Mandatory = $false, ParameterSetName = "PATCH")]
        [parameter(Mandatory = $false, ParameterSetName = "PUT")]
        [parameter(Mandatory = $false, ParameterSetName = "DELETE")]
        [ValidateNotNullOrEmpty()]
        [ValidateSet("application/json", "application/octet-stream", "image/png")]
        [string]$ContentType = "application/json"
    )
    Begin {
        if (-not $AccessToken) {
            $AccessToken = Get-FosRestSessionToken -Engine $Engine
        }

        $Config = Get-FosRestEngineConfig -Engine $Engine

        # Resolve API version per engine config
        $ResolvedApiVersion = if ($PSBoundParameters.ContainsKey('APIVersion')) {
            $APIVersion
        }
        else {
            $Config.ApiVersionDefault
        }
        if ($Config.ApiVersionRequired -and [string]::IsNullOrWhiteSpace($ResolvedApiVersion)) {
            throw "The '$Engine' engine requires -APIVersion; it has no default."
        }
        if ($Config.ApiVersionValidateSet -and $ResolvedApiVersion -and ($ResolvedApiVersion -notin $Config.ApiVersionValidateSet)) {
            throw "Invalid -APIVersion '$ResolvedApiVersion' for engine '$Engine'. Valid values: $($Config.ApiVersionValidateSet -join ', ')"
        }

        $Script:AuthenticationHeader = @{}
        $Script:AuthQueryValue = $null
        if ($Config.AuthLocation -eq 'Query') {
            # Credential goes on the URL instead of a header (e.g. FortiOS's own apiKey security
            # scheme: "in": "query", "name": "access_token") - mutually exclusive with the header
            # path below, same effect as -SuppressAuthHeader just for a different reason.
            $authQueryParamName = if ($Config.AuthQueryParamName) { $Config.AuthQueryParamName } else { 'access_token' }
            $Script:AuthQueryValue = "$authQueryParamName=$([uri]::EscapeDataString($AccessToken))"
        }
        elseif (-not $Config.SuppressAuthHeader) {
            $authHeaderName = if ($Config.AuthHeaderName) { $Config.AuthHeaderName } else { 'Authorization' }
            $authHeaderTemplate = if ($Config.AuthHeaderValueTemplate) { $Config.AuthHeaderValueTemplate } else { 'Bearer {0}' }
            $Script:AuthenticationHeader[$authHeaderName] = ($authHeaderTemplate -f $AccessToken)
        }
        if ($Headers) {
            foreach ($key in $Headers.Keys) {
                $Script:AuthenticationHeader[$key] = $Headers[$key]
            }
        }
        if ($Config.AddConsistencyLevel -and $Resource -match '\$count=true') {
            $Script:AuthenticationHeader['ConsistencyLevel'] = 'eventual'
        }
    }
    Process {
        $ResponseList = New-Object -TypeName "System.Collections.ArrayList"

        # Construct the full request URI per the engine's ApiVersionMode - unless -Resource is
        # already a full absolute URL (e.g. testing whether the registered -BaseUrl itself is
        # wrong), in which case it's used as-is and BaseUrl/ApiVersionMode are skipped entirely.
        # Auth (header or query param, see AuthLocation below) still applies either way - this
        # only changes which host/path gets hit.
        $RequestUri = if ($Resource -match '^https?://') {
            $Resource
        }
        else {
            # TrimEnd/TrimStart matter here: BaseUrl never has a trailing slash in practice, but
            # Resource legitimately does have a LEADING one for any engine whose real API paths
            # come straight from a Swagger 'paths' key (e.g. FortiOS/FortiZTP's '/devices',
            # '/api/v2/cmdb/...') - naively joining with a single hardcoded '/' produced a real
            # double-slash URL ('https://host//devices') that silently 404'd against FortiCloud's
            # front-end, found live via a real FortiZTP call. Normalizing both sides once here
            # makes the join correct regardless of whether the caller's Resource has its own
            # leading slash or not.
            $trimmedBase = $Config.BaseUrl.TrimEnd('/')
            $trimmedResource = $Resource.TrimStart('/')
            switch ($Config.ApiVersionMode) {
                'PathSegment' { "$trimmedBase/$ResolvedApiVersion/$trimmedResource" }
                'QueryParam'  {
                    $sep = if ($trimmedResource -match '\?') { '&' } else { '?' }
                    "$trimmedBase/$trimmedResource${sep}api-version=$ResolvedApiVersion"
                }
                'None'        { "$trimmedBase/$trimmedResource" }
            }
        }
        # Computed ("page number") pagination - see Register-FosRestEngine's -PageParamName doc.
        # Set explicitly on the very FIRST request too (never left to the API's own default), so
        # behavior doesn't depend on what an omitted param happens to default to server-side.
        $currentPageValue = if ($Config.PageParamName) { [string]$Config.PageStartValue } else { $null }
        if ($Config.PageParamName) {
            $RequestUri = Set-FosRestUriQueryParam -Uri $RequestUri -Name $Config.PageParamName -Value $currentPageValue
        }

        Write-Verbose -Message "[$Engine] $($PSCmdlet.ParameterSetName) $RequestUri"

        # -SkipCertificateCheck on Windows PowerShell 5.1: Invoke-RestMethod has no per-call
        # option there, so fall back to a process-wide ServicePointManager.CertificatePolicy
        # override for the lifetime of this request (restored in the finally below regardless of
        # how the loop exits) - a known limitation of that platform's HTTP stack, not this engine.
        $usesLegacyCertBypass = $Config.SkipCertificateCheck -and $PSVersionTable.PSVersion.Major -lt 6
        if ($usesLegacyCertBypass) {
            if (-not ("FosRestTrustAllCertsPolicy" -as [type])) {
                Add-Type -TypeDefinition @"
using System.Net;
using System.Security.Cryptography.X509Certificates;
public class FosRestTrustAllCertsPolicy : ICertificatePolicy {
    public bool CheckValidationResult(ServicePoint sp, X509Certificate cert, WebRequest req, int problem) { return true; }
}
"@
            }
            $originalCertPolicy = [System.Net.ServicePointManager]::CertificatePolicy
            [System.Net.ServicePointManager]::CertificatePolicy = New-Object -TypeName FosRestTrustAllCertsPolicy
        }

        $ProcessResponse = $true
        try {
            do {
                try {
                # Credential is appended here, not baked into $RequestUri itself, so it's re-applied
                # on every paginated follow-up request too, and never lands in the Write-Verbose line
                # above or in NextLink comparisons below.
                $requestUriWithAuth = if ($Script:AuthQueryValue) {
                    $authSep = if ($RequestUri -match '\?') { '&' } else { '?' }
                    "$RequestUri$authSep$($Script:AuthQueryValue)"
                }
                else { $RequestUri }

                $RequestParams = @{
                    "Uri"         = $requestUriWithAuth
                    "Headers"     = $Script:AuthenticationHeader
                    "Method"      = $PSCmdlet.ParameterSetName
                    "ErrorAction" = "Stop"
                    "Verbose"     = $false
                }
                if ($Config.SkipCertificateCheck -and $PSVersionTable.PSVersion.Major -ge 6) {
                    $RequestParams["SkipCertificateCheck"] = $true
                }
                # Only asked for when actually needed - -NextLinkHeaderName is the one case this
                # function cares about response headers at all, and -ResponseHeadersVariable is
                # PS6+ only (see Register-FosRestEngine's own doc on the PS 5.1 limitation there).
                if ($Config.NextLinkHeaderName -and $PSVersionTable.PSVersion.Major -ge 6) {
                    $RequestParams["ResponseHeadersVariable"] = 'FosRestResponseHeaders'
                }

                switch ($PSCmdlet.ParameterSetName) {
                    "POST"  { $RequestParams.Add("Body", $Body); $RequestParams.Add("ContentType", $ContentType) }
                    "PATCH" { $RequestParams.Add("Body", $Body); $RequestParams.Add("ContentType", $ContentType) }
                    "PUT"   { $RequestParams.Add("Body", $Body); $RequestParams.Add("ContentType", $ContentType) }
                }

                $Response = Invoke-RestMethod @RequestParams

                # Body-field next-link (Graph/Azure/PartnerCenter-style) checked first; a header-
                # carried one (Meraki-style RFC 5988 Link, see -NextLinkHeaderName) only matters
                # when the body didn't have one - either way, "found a ready next-page URL" is the
                # exact same follow-it-verbatim handling from here on.
                $NextLink = Get-FosRestPropertyByPath -InputObject $Response -Path $Config.NextLinkPath
                if ($null -eq $NextLink -and $Config.NextLinkHeaderName -and $FosRestResponseHeaders) {
                    $linkHeaderValues = $FosRestResponseHeaders[$Config.NextLinkHeaderName]
                    if ($linkHeaderValues) { $NextLink = Get-FosRestLinkHeaderNextUrl -HeaderValue ($linkHeaderValues -join ', ') }
                }

                if ($null -ne $NextLink) {
                    $pageItemsAdded = $false
                    foreach ($itemsPath in $Config.ItemsPaths) {
                        $items = Get-FosRestPropertyByPath -InputObject $Response -Path @($itemsPath)
                        if ($items) { $ResponseList.AddRange($items) | Out-Null; $pageItemsAdded = $true; break }
                    }
                    if (-not $pageItemsAdded -and $Response -is [System.Collections.IList]) {
                        # Same bare-array shape the no-NextLink branch below already handles
                        # (confirmed live: a header-paginated bare-array API - e.g. Meraki - hits
                        # THIS branch on every non-final page, since it always has a next link
                        # until the last one; without this, every page but the last silently
                        # contributed zero items instead of ItemsPaths' empty array just meaning
                        # "no wrapper, the response IS the list").
                        $ResponseList.AddRange($Response) | Out-Null
                    }
                    $RequestUri = if ($Config.NextLinkIsRelative) { "$($Config.BaseUrl)$NextLink" } else { $NextLink }
                    Write-Verbose -Message "NextLink: $RequestUri"
                }
                elseif ($Config.PageParamName) {
                    # Computed pagination - no ready next-page URL anywhere (body or header); this
                    # engine only ever hands back page/total metadata, so the next request has to
                    # be built by hand. See Register-FosRestEngine's -PageParamName doc.
                    $pageItemCount = 0
                    foreach ($itemsPath in $Config.ItemsPaths) {
                        $items = Get-FosRestPropertyByPath -InputObject $Response -Path @($itemsPath)
                        if ($items) { $ResponseList.AddRange($items) | Out-Null; $pageItemCount = @($items).Count; break }
                    }
                    if ($pageItemCount -eq 0 -and $Response -is [System.Collections.IList]) {
                        # Same bare-array shape Meraki's non-paginated branch below handles - kept
                        # symmetric in case a future page-based API also skips a wrapper envelope.
                        $ResponseList.AddRange($Response) | Out-Null
                        $pageItemCount = @($Response).Count
                    }

                    $shouldContinue = if ($Config.TotalCountPath -and $Config.TotalCountPath.Count -gt 0) {
                        $totalCount = Get-FosRestPropertyByPath -InputObject $Response -Path $Config.TotalCountPath
                        ($null -ne $totalCount) -and ($ResponseList.Count -lt $totalCount)
                    }
                    else {
                        # No total-count field to check against - safe, general default: keep
                        # going as long as pages keep coming back non-empty, stop the first time
                        # one doesn't (worst case, one extra request that returns nothing).
                        $pageItemCount -gt 0
                    }

                    if ($shouldContinue) {
                        $nextPageValue = if ($Config.PageValuePath -and $Config.PageValuePath.Count -gt 0) {
                            # Cursor-style: the next value to send comes FROM this response (e.g. a
                            # returned 'nextCursor' field), not a simple increment.
                            Get-FosRestPropertyByPath -InputObject $Response -Path $Config.PageValuePath
                        }
                        else {
                            [int]$currentPageValue + 1
                        }
                        if ($null -eq $nextPageValue -or [string]::IsNullOrEmpty([string]$nextPageValue)) {
                            $ProcessResponse = $false
                        }
                        else {
                            $currentPageValue = [string]$nextPageValue
                            $RequestUri = Set-FosRestUriQueryParam -Uri $RequestUri -Name $Config.PageParamName -Value $currentPageValue
                            Write-Verbose -Message "Next page ($($Config.PageParamName)=$currentPageValue): $RequestUri"
                        }
                    }
                    else {
                        $ProcessResponse = $false
                    }
                }
                else {
                    $itemsAdded = $false
                    foreach ($itemsPath in $Config.ItemsPaths) {
                        $items = Get-FosRestPropertyByPath -InputObject $Response -Path @($itemsPath)
                        if ($items) { $ResponseList.AddRange($items) | Out-Null; $itemsAdded = $true; break }
                    }
                    if (-not $itemsAdded) {
                        $emptyCount = Get-FosRestPropertyByPath -InputObject $Response -Path $Config.EmptyCountPath
                        if ($emptyCount -eq 0) {
                            # Do nothing to return empty
                        }
                        elseif ($Response -is [System.Collections.IList]) {
                            # Bare top-level JSON array response - no wrapper property at all (e.g.
                            # Meraki's list endpoints return the array directly, not { value: [...] }
                            # or similar), so none of ItemsPaths ever matches: Get-FosRestPropertyByPath
                            # deliberately returns $null for every lookup against an array. The response
                            # itself IS the item list here - AddRange, not Add, or every list call would
                            # come back as a single ResponseList entry holding the whole array nested
                            # inside it instead of N flat items.
                            $ResponseList.AddRange($Response) | Out-Null
                        }
                        else {
                            $ResponseList.Add($Response) | Out-Null
                        }
                    }
                    $ProcessResponse = $false
                }
            }
            catch [System.Exception] {
                $ExceptionItem = $PSItem

                $ResponseBody = [PSCustomObject]@{
                    "ErrorMessage" = [string]::Empty
                    "ErrorCode"    = [string]::Empty
                }

                switch ($PSVersionTable.PSVersion.Major) {
                    "5" {
                        $StreamReader = New-Object -TypeName "System.IO.StreamReader" -ArgumentList @($ExceptionItem.Exception.Response.GetResponseStream())
                        $StreamReader.BaseStream.Position = 0
                        $StreamReader.DiscardBufferedData()
                        $ResponseReader = ($StreamReader.ReadToEnd() | ConvertFrom-Json)
                        $ResponseBody.ErrorMessage = Get-FosRestErrorDetail -InputObject $ResponseReader -Path $Config.ErrorMessagePath
                        $ResponseBody.ErrorCode = Get-FosRestErrorDetail -InputObject $ResponseReader -Path $Config.ErrorCodePath
                    }
                    default {
                        # Some error responses (e.g. 403 with no body) have no content — piping
                        # $null into ConvertFrom-Json throws and would crash this catch block.
                        if ($ExceptionItem.ErrorDetails.Message) {
                            try {
                                $ErrorDetails = $ExceptionItem.ErrorDetails.Message | ConvertFrom-Json
                                $ResponseBody.ErrorMessage = Get-FosRestErrorDetail -InputObject $ErrorDetails -Path $Config.ErrorMessagePath
                                $ResponseBody.ErrorCode = Get-FosRestErrorDetail -InputObject $ErrorDetails -Path $Config.ErrorCodePath
                            }
                            catch {
                                $ResponseBody.ErrorMessage = $ExceptionItem.ErrorDetails.Message
                            }
                        }
                    }
                }

                $statusCode = $ExceptionItem.Exception.Response.StatusCode
                if ($statusCode -eq [System.Net.HttpStatusCode]::NotFound -and $Config.NotFoundBehavior -ne 'Default') {
                    if ($Config.NotFoundBehavior -eq 'EmptyResultWithWarning') {
                        Write-Warning -Message "$Engine API returned 404 (NotFound) for '$Resource'. $($Config.NotFoundMessage)"
                    }
                    else {
                        Write-Verbose -Message "$Engine API returned 404 Not Found for '$RequestUri'. Returning empty result."
                    }
                    $ProcessResponse = $false
                }
                elseif (-not $statusCode) {
                    # No HTTP response at all (DNS failure, connection refused, TLS failure, or a
                    # timeout before any response arrived - exactly what a wrong -BaseUrl produces)
                    # - there's no status code to interpret, so surface the real underlying
                    # exception message instead of falling into the switch below, where casting
                    # $null to [System.Net.HttpStatusCode] would mask it behind an unrelated
                    # "Cannot convert null" error.
                    switch ($PSCmdlet.ParameterSetName) {
                        "GET" {
                            Write-Warning -Message "$Engine API request to '$RequestUri' failed: $($ExceptionItem.Exception.Message)"
                        }
                        default {
                            $SystemException = New-Object -TypeName "System.Management.Automation.RuntimeException" -ArgumentList "$Engine API request to '$RequestUri' failed: $($ExceptionItem.Exception.Message)"
                            $ErrorRecord = New-Object -TypeName "System.Management.Automation.ErrorRecord" -ArgumentList @($SystemException, $ErrorID, [System.Management.Automation.ErrorCategory]::ConnectionError, [string]::Empty)
                            $PSCmdlet.ThrowTerminatingError($ErrorRecord)
                        }
                    }
                    $ProcessResponse = $false
                }
                else {
                    switch ($statusCode) {
                        "TooManyRequests" {
                            $RetryInSeconds = $ExceptionItem.Exception.Response.Headers["Retry-After"]
                            if ($null -ne $RetryInSeconds) {
                                Write-Warning -Message "$Engine API is throttling the request, will retry in '$RetryInSeconds' seconds"
                                Start-Sleep -Seconds $RetryInSeconds
                            }
                            else {
                                Write-Warning -Message "$Engine API is throttling the request, will retry in default '300' seconds"
                                Start-Sleep -Seconds 300
                            }
                        }
                        "GatewayTimeout" {
                            Write-Warning -Message "$Engine API returned Gateway Timeout for the request, will retry in default '60' seconds"
                            Start-Sleep -Seconds 60
                        }
                        default {
                            $HttpStatusCodeInteger = ([int][System.Net.HttpStatusCode]$statusCode)

                            switch ($PSCmdlet.ParameterSetName) {
                                "GET" {
                                    Write-Warning -Message "$Engine API request failed with status code '$HttpStatusCodeInteger ($statusCode)'. Error details: $($ResponseBody.ErrorCode) - $($ResponseBody.ErrorMessage)"
                                    $ProcessResponse = $false
                                }
                                default {
                                    $SystemException = New-Object -TypeName "System.Management.Automation.RuntimeException" -ArgumentList ("{0}: {1}" -f $ResponseBody.ErrorCode, $ResponseBody.ErrorMessage)
                                    $ErrorRecord = New-Object -TypeName "System.Management.Automation.ErrorRecord" -ArgumentList @($SystemException, $ErrorID, [System.Management.Automation.ErrorCategory]::NotImplemented, [string]::Empty)
                                    $PSCmdlet.ThrowTerminatingError($ErrorRecord)
                                }
                            }
                            $ProcessResponse = $false
                        }
                    }
                }
            }
        }
        until ($ProcessResponse -eq $false)
        }
        finally {
            if ($usesLegacyCertBypass) {
                [System.Net.ServicePointManager]::CertificatePolicy = $originalCertPolicy
            }
        }
    }
    End {
        return $ResponseList
    }
}
