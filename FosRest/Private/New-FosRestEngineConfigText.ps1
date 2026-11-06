function New-FosRestEngineConfigText {
    <#
    .SYNOPSIS
        Internal: generates the full .ps1 source for a module's Private/EngineConfig.ps1 — a
        literal, human-readable Register-FosRestEngine call that reproduces exactly the config
        this engine was registered with at generation time.
    .DESCRIPTION
        Unlike the Get/New/Set/Remove cmdlet templates, this file's body is a top-level
        statement, not a function — it's meant to execute the moment it's dot-sourced by the
        module's self-healing Private/ bundle loader (see Get-FosRestModulePsm1Content), so the
        engine is auto-registered on Import-Module with no manual Register-FosRestEngine call
        required. Only routing/shape metadata is ever written here (BaseUrl, paging paths,
        AuthScheme, TokenUrl, DefaultScope) — never ClientId/ClientSecret/tokens, which stay
        session-only via Connect-FosRestSession.
    .PARAMETER Engine
        The engine name, e.g. 'BusinessCentral'.
    .PARAMETER Config
        The engine's config hashtable, as returned by FosRest.Engine's Get-FosRestEngineConfig.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)]
        [string]$Engine,

        [Parameter(Mandatory)]
        [hashtable]$Config
    )

    function ConvertTo-FosRestPSStringLiteral([string]$Value) {
        return "'$($Value -replace "'", "''")'"
    }

    function ConvertTo-FosRestPSStringArrayLiteral([string[]]$Values) {
        return "@($(($Values | ForEach-Object { ConvertTo-FosRestPSStringLiteral $_ }) -join ', '))"
    }

    $parts = [System.Collections.Generic.List[string]]::new()
    $parts.Add("-Name $(ConvertTo-FosRestPSStringLiteral $Engine)")
    $parts.Add("-BaseUrl $(ConvertTo-FosRestPSStringLiteral $Config.BaseUrl)")

    if ($Config.ApiVersionMode) { $parts.Add("-ApiVersionMode $(ConvertTo-FosRestPSStringLiteral $Config.ApiVersionMode)") }
    if ($Config.ApiVersionRequired) { $parts.Add('-ApiVersionRequired') }
    if ($Config.ApiVersionDefault) { $parts.Add("-ApiVersionDefault $(ConvertTo-FosRestPSStringLiteral $Config.ApiVersionDefault)") }
    if ($Config.ApiVersionValidateSet -and $Config.ApiVersionValidateSet.Count -gt 0) { $parts.Add("-ApiVersionValidateSet $(ConvertTo-FosRestPSStringArrayLiteral $Config.ApiVersionValidateSet)") }

    if ($Config.EncodeFilter) { $parts.Add('-EncodeFilter') }
    if ($Config.AddConsistencyLevel) { $parts.Add('-AddConsistencyLevel') }

    if ($Config.NextLinkPath -and $Config.NextLinkPath.Count -gt 0) { $parts.Add("-NextLinkPath $(ConvertTo-FosRestPSStringArrayLiteral $Config.NextLinkPath)") }
    if ($Config.NextLinkIsRelative) { $parts.Add('-NextLinkIsRelative') }
    if ($Config.NextLinkHeaderName) { $parts.Add("-NextLinkHeaderName $(ConvertTo-FosRestPSStringLiteral $Config.NextLinkHeaderName)") }
    if ($Config.ItemsPaths -and $Config.ItemsPaths.Count -gt 0) { $parts.Add("-ItemsPaths $(ConvertTo-FosRestPSStringArrayLiteral $Config.ItemsPaths)") }
    if ($Config.PageParamName) {
        $parts.Add("-PageParamName $(ConvertTo-FosRestPSStringLiteral $Config.PageParamName)")
        if ($Config.PageStartValue -and $Config.PageStartValue -ne 1) { $parts.Add("-PageStartValue $($Config.PageStartValue)") }
        if ($Config.PageValuePath -and $Config.PageValuePath.Count -gt 0) { $parts.Add("-PageValuePath $(ConvertTo-FosRestPSStringArrayLiteral $Config.PageValuePath)") }
        if ($Config.TotalCountPath -and $Config.TotalCountPath.Count -gt 0) { $parts.Add("-TotalCountPath $(ConvertTo-FosRestPSStringArrayLiteral $Config.TotalCountPath)") }
    }
    if ($Config.EmptyCountPath -and $Config.EmptyCountPath.Count -gt 0) { $parts.Add("-EmptyCountPath $(ConvertTo-FosRestPSStringArrayLiteral $Config.EmptyCountPath)") }
    if ($Config.ErrorMessagePath -and $Config.ErrorMessagePath.Count -gt 0) { $parts.Add("-ErrorMessagePath $(ConvertTo-FosRestPSStringArrayLiteral $Config.ErrorMessagePath)") }
    if ($Config.ErrorCodePath -and $Config.ErrorCodePath.Count -gt 0) { $parts.Add("-ErrorCodePath $(ConvertTo-FosRestPSStringArrayLiteral $Config.ErrorCodePath)") }

    if ($Config.NotFoundBehavior -and $Config.NotFoundBehavior -ne 'Default') { $parts.Add("-NotFoundBehavior $(ConvertTo-FosRestPSStringLiteral $Config.NotFoundBehavior)") }
    if ($Config.NotFoundMessage) { $parts.Add("-NotFoundMessage $(ConvertTo-FosRestPSStringLiteral $Config.NotFoundMessage)") }

    if ($Config.AuthHeaderName) { $parts.Add("-AuthHeaderName $(ConvertTo-FosRestPSStringLiteral $Config.AuthHeaderName)") }
    if ($Config.AuthHeaderValueTemplate) { $parts.Add("-AuthHeaderValueTemplate $(ConvertTo-FosRestPSStringLiteral $Config.AuthHeaderValueTemplate)") }

    if ($Config.AuthScheme) { $parts.Add("-AuthScheme $(ConvertTo-FosRestPSStringLiteral $Config.AuthScheme)") }
    if ($Config.TokenUrl) { $parts.Add("-TokenUrl $(ConvertTo-FosRestPSStringLiteral $Config.TokenUrl)") }
    if ($Config.DefaultScope) { $parts.Add("-DefaultScope $(ConvertTo-FosRestPSStringLiteral $Config.DefaultScope)") }

    $backtick = [char]96
    $lineContinuation = " $backtick`n"
    $callLines = ($parts | ForEach-Object { "    $_" }) -join $lineContinuation

    $header = @"
# Generated by FosRest. Registers this module's engine with FosRest.Engine automatically on
# Import-Module, so no manual Register-FosRestEngine call is needed before using this module's
# cmdlets. Contains routing/shape metadata only -- never credentials. Regenerate (don't
# hand-edit) by re-running the same FosRest generation call that produced this module.
"@

    return "$header`nRegister-FosRestEngine $backtick`n$callLines`n"
}
