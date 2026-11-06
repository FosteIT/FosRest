function ConvertFrom-FosRestSecureStringToPlainText {
    <#
    .SYNOPSIS
        Internal: decrypts a SecureString to plaintext for the single moment it's actually needed
        (e.g. embedding a client secret in a request body), immediately zeroing the intermediate
        BSTR afterward — the same pattern PSD365BusinessCentral's Get-PSD365BCAccessToken uses.
    .DESCRIPTION
        Callers must treat the returned string as sensitive and let it go out of scope as soon as
        it's used. This does not (and cannot) zero the returned plain .NET string itself — strings
        are immutable, so there's nothing to overwrite after the fact, only the BSTR used to
        extract it, which this does free. That's the same "best effort" ceiling
        Get-PSD365BCAccessToken operates under too; true secret-zeroing isn't achievable with a
        regular System.String at all.
    .PARAMETER SecureString
        The value to decrypt. $null passes through as $null.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [SecureString]$SecureString
    )

    if (-not $SecureString) { return $null }

    $bstr = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($SecureString)
    try {
        return [System.Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)
    }
    finally {
        if ($bstr -ne [IntPtr]::Zero) {
            [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
        }
    }
}
