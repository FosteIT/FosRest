function Invoke-FosRestDeviceCodeFlow {
    <#
    .SYNOPSIS
        Internal: performs the OAuth2 Device Authorization Grant (RFC 8628) — the interactive,
        no-redirect-listener flow that actually PRODUCES an initial access_token/refresh_token
        pair. This is the missing piece 'OAuth2RefreshToken' alone can't provide: a refresh token
        has to come from somewhere, and it's normally handed back as part of an initial
        interactive sign-in, not something the caller is expected to already have.
    .DESCRIPTION
        Prints the user_code/verification_uri to the host, then polls the token endpoint every
        -interval- seconds (as told by the server) until the user completes sign-in, declines, or
        it expires. Works for both public clients (no -ClientSecret — the normal case; most
        device-code app registrations are public/native, since a CLI can't keep a secret) and
        confidential clients (rare for this flow, but supported if given).
    .PARAMETER DeviceCodeUrl
        The device authorization endpoint.
    .PARAMETER TokenUrl
        The token endpoint to poll.
    .PARAMETER ClientId
        OAuth2 client (application) ID.
    .PARAMETER ClientSecret
        Optional, as a SecureString — omit for public/native client app registrations (the normal
        case for device code flow). Decrypted to plaintext only for the moment it's embedded in a
        request body, never stored.
    .PARAMETER Scope
        OAuth2 scope(s) to request.
    #>
    [CmdletBinding()]
    [OutputType([PSCustomObject])]
    param(
        [Parameter(Mandatory)]
        [string]$DeviceCodeUrl,

        [Parameter(Mandatory)]
        [string]$TokenUrl,

        [Parameter(Mandatory)]
        [string]$ClientId,

        [SecureString]$ClientSecret,
        [string]$Scope
    )

    $plainClientSecret = ConvertFrom-FosRestSecureStringToPlainText -SecureString $ClientSecret

    $deviceBodyParts = [System.Collections.Generic.List[string]]::new()
    $deviceBodyParts.Add("client_id=$([System.Web.HttpUtility]::UrlEncode($ClientId))")
    if ($Scope) { $deviceBodyParts.Add("scope=$([System.Web.HttpUtility]::UrlEncode($Scope))") }
    # Not in Microsoft's documented /devicecode parameters (client_id + scope only), but for a
    # confidential-client app registration the auth method may be tied to this first request --
    # sending it here too is harmless (an OAuth2 server ignores fields it doesn't need) and fixes
    # a real "missing client_secret" rejection on the later poll for confidential clients.
    if ($plainClientSecret) { $deviceBodyParts.Add("client_secret=$([System.Web.HttpUtility]::UrlEncode($plainClientSecret))") }

    $deviceResponse = Invoke-RestMethod -Method Post -Uri $DeviceCodeUrl -Body ($deviceBodyParts -join '&') -ContentType 'application/x-www-form-urlencoded' -ErrorAction Stop

    if ($deviceResponse.message) {
        Write-Host $deviceResponse.message -ForegroundColor Yellow
    }
    else {
        Write-Host "To sign in, go to $($deviceResponse.verification_uri) and enter the code $($deviceResponse.user_code)" -ForegroundColor Yellow
    }

    $intervalSeconds = if ($deviceResponse.interval) { [int]$deviceResponse.interval } else { 5 }
    $expiresAt = (Get-Date).AddSeconds([int]$deviceResponse.expires_in)

    $pollBodyParts = [System.Collections.Generic.List[string]]::new()
    $pollBodyParts.Add('grant_type=urn:ietf:params:oauth:grant-type:device_code')
    $pollBodyParts.Add("device_code=$([System.Web.HttpUtility]::UrlEncode($deviceResponse.device_code))")
    $pollBodyParts.Add("client_id=$([System.Web.HttpUtility]::UrlEncode($ClientId))")
    if ($plainClientSecret) { $pollBodyParts.Add("client_secret=$([System.Web.HttpUtility]::UrlEncode($plainClientSecret))") }
    $pollBody = $pollBodyParts -join '&'

    while ((Get-Date) -lt $expiresAt) {
        Start-Sleep -Seconds $intervalSeconds
        try {
            $tokenResponse = Invoke-RestMethod -Method Post -Uri $TokenUrl -Body $pollBody -ContentType 'application/x-www-form-urlencoded' -ErrorAction Stop
            $expiresOn = if ($tokenResponse.expires_in) { (Get-Date).ToUniversalTime().AddSeconds([int]$tokenResponse.expires_in) } else { $null }
            return [PSCustomObject]@{
                AccessToken  = $tokenResponse.access_token
                ExpiresOn    = $expiresOn
                RefreshToken = $tokenResponse.refresh_token
            }
        }
        catch {
            $errorItem = $PSItem
            $errorBody = $null
            switch ($PSVersionTable.PSVersion.Major) {
                "5" {
                    try {
                        $streamReader = New-Object -TypeName "System.IO.StreamReader" -ArgumentList @($errorItem.Exception.Response.GetResponseStream())
                        $streamReader.BaseStream.Position = 0
                        $streamReader.DiscardBufferedData()
                        $errorBody = ($streamReader.ReadToEnd() | ConvertFrom-Json)
                    }
                    catch {}
                }
                default {
                    if ($errorItem.ErrorDetails.Message) {
                        try { $errorBody = $errorItem.ErrorDetails.Message | ConvertFrom-Json } catch {}
                    }
                }
            }

            $errorCode = if ($errorBody) { $errorBody.error } else { $null }
            switch ($errorCode) {
                'authorization_pending' { continue }
                'slow_down' { $intervalSeconds += 5; continue }
                default {
                    if ($errorBody.error_description -match 'AADSTS7000218') {
                        throw "Device code sign-in failed: $errorCode - $($errorBody.error_description)`n`nThis app registration doesn't have 'Allow public client flows' enabled, so Azure AD is treating it as confidential and demanding a secret on every token request. Fix: Entra portal -> this app -> Authentication -> Advanced settings -> 'Allow public client flows' -> Yes. Or, if it's genuinely meant to be a confidential client, pass -ClientSecret."
                    }
                    if ($errorCode) {
                        throw "Device code sign-in failed: $errorCode - $($errorBody.error_description)"
                    }
                    throw
                }
            }
        }
    }

    throw "Device code sign-in timed out waiting for the user to complete authentication."
}
