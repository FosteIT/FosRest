function Invoke-FosRestTokenExchange {
    <#
    .SYNOPSIS
        Internal: POSTs an OAuth2 token-endpoint request body and returns the token response
        (AccessToken/ExpiresOn/RefreshToken), or $null with a warning on failure. Shared by both
        OAuth2 grant types Get-FosRestAccessToken supports, and by Get-FosRestSessionToken's
        silent-refresh path.
    .PARAMETER TokenUrl
        The OAuth2 token endpoint.
    .PARAMETER Body
        The already-URL-encoded application/x-www-form-urlencoded request body.
    #>
    [CmdletBinding()]
    [OutputType([PSCustomObject])]
    param(
        [Parameter(Mandatory)]
        [string]$TokenUrl,

        [Parameter(Mandatory)]
        [string]$Body
    )

    try {
        $Response = Invoke-RestMethod -Method Post -Uri $TokenUrl -Body $Body -ContentType 'application/x-www-form-urlencoded' -ErrorAction Stop

        if (![string]::IsNullOrWhiteSpace($Response.error)) {
            Write-Warning -Message "Failed to obtain access token: $($Response.error) - $($Response.error_description)"
            return $null
        }

        $expiresOn = if ($Response.expires_in) { (Get-Date).ToUniversalTime().AddSeconds([int]$Response.expires_in) } else { $null }
        return [PSCustomObject]@{
            AccessToken  = $Response.access_token
            ExpiresOn    = $expiresOn
            RefreshToken = $Response.refresh_token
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
                $ResponseBody.ErrorMessage = $ResponseReader.error_description
                $ResponseBody.ErrorCode = $ResponseReader.error
            }
            default {
                if ($ExceptionItem.ErrorDetails.Message) {
                    try {
                        $ErrorDetails = $ExceptionItem.ErrorDetails.Message | ConvertFrom-Json
                        $ResponseBody.ErrorMessage = $ErrorDetails.error_description
                        $ResponseBody.ErrorCode = $ErrorDetails.error
                    }
                    catch {
                        $ResponseBody.ErrorMessage = $ExceptionItem.ErrorDetails.Message
                    }
                }
            }
        }

        Write-Warning -Message "Token exchange request failed: $($ResponseBody.ErrorCode) - $($ResponseBody.ErrorMessage)"
        return $null
    }
}
