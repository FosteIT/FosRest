function Get-FosRestModulePsm1Content {
    <#
    .SYNOPSIS
        Internal: builds the .psm1 loader source shared by every module in this family (New-
        FosRestModule for new modules, Update-FosRestModuleLoader to retrofit existing ones).
    .DESCRIPTION
        Same recursive-dot-source + before/after-diff export pattern as always, but each of
        Private/ and Public/ is now loaded from a single bundled file instead of one dot-source
        per .ps1 — dot-sourcing many small files pays a fixed parse/compile cost per file that
        dominates at scale (measured: ~19s for ~2900 separate files vs. ~1s for one combined
        file of the same functions). The bundle is self-healing, not a manual build step: it's
        rebuilt automatically whenever it's missing or older than the newest source .ps1 in that
        folder, so hand-editing an individual file (still fully supported — these stay
        checked-in, hand-editable source) never silently loads stale code. Bundles live in
        `.bundle/` alongside Public/Private, not inside them, so they're never picked up as
        their own source files.

        Also ensures FosRest.Engine is loaded before anything else - every generated cmdlet calls
        its functions (Invoke-FosRestRequest, Get-FosRestSessionAccessToken, ...) but this module
        has no formal RequiredModules dependency on it (FosRest.Engine typically isn't on
        PSModulePath in this project's current repo-checkout workflow, so a name-only
        RequiredModules entry would fail to resolve for most users). If it's not already imported
        and isn't found via PSModulePath either, searches upward from this module's own folder for
        a sibling 'FosRest\FosRest.Engine\FosRest.Engine.psd1' (true for anything built via this
        repo's build.ps1, regardless of -ModulesRoot's depth) and imports that instead - always
        with -Global, since an Import-Module called from inside another module's own script only
        loads into that module's own scope by default, not the caller's; without -Global,
        generated cmdlets would work (they run inside this module's scope) but a user calling
        FosRest.Engine functions directly (Disconnect-FosRestSession, Get-FosRestSession, ...)
        after only importing this module would still hit "term not recognized". Throws a
        clear, actionable error at import time if neither is found - the alternative is a wall of
        confusing "term not recognized" errors from every generated cmdlet instead of one clear
        one up front.

        If a folder already has zero or one .ps1 file (e.g. Invoke-FosRestGenerate -SingleFile
        already wrote everything into one Public/Public.ps1), there's nothing left to consolidate
        — that one file is dot-sourced directly, with no `.bundle/` copy of it ever created.
    .PARAMETER ModuleName
        The module's name, used only in the loader's own error message.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)]
        [string]$ModuleName
    )

    return @"
#  $ModuleName PowerShell Module
#  Module Name: $ModuleName.psm1
try {
    `$root = Split-Path -Parent `$MyInvocation.MyCommand.Definition

    if (-not (Get-Module -Name 'FosRest.Engine')) {
        `$engineAvailable = Get-Module -Name 'FosRest.Engine' -ListAvailable | Select-Object -First 1
        if (`$engineAvailable) {
            Import-Module -Name `$engineAvailable.Path -Global -ErrorAction Stop
        }
        else {
            `$searchDir = `$root
            `$foundEnginePath = `$null
            for (`$i = 0; `$i -lt 6 -and `$searchDir; `$i++) {
                `$candidate = Join-Path `$searchDir 'FosRest\FosRest.Engine\FosRest.Engine.psd1'
                if (Test-Path `$candidate) { `$foundEnginePath = `$candidate; break }
                `$searchDir = Split-Path -Parent `$searchDir
            }
            if (`$foundEnginePath) {
                Import-Module -Name `$foundEnginePath -Global -ErrorAction Stop
            }
            else {
                throw "FosRest.Engine is required but wasn't found (checked PSModulePath and by searching upward from '`$root' for 'FosRest\FosRest.Engine\FosRest.Engine.psd1'). Import it yourself first: Import-Module <path-to>\FosRest.Engine.psd1"
            }
        }
    }

    function script:Get-FosRestLoaderBundle {
        param([string]`$SourceDir, [string]`$BundlePath)
        `$sourceFiles = @(Get-ChildItem `$SourceDir -Recurse -Filter "*.ps1" -ErrorAction SilentlyContinue)
        if (`$sourceFiles.Count -eq 0) { return `$null }
        if (`$sourceFiles.Count -eq 1) { return `$sourceFiles[0].FullName }

        `$rebuild = -not (Test-Path `$BundlePath)
        if (-not `$rebuild) {
            `$bundleTime = (Get-Item `$BundlePath).LastWriteTimeUtc
            `$newest = (`$sourceFiles | Measure-Object -Property LastWriteTimeUtc -Maximum).Maximum
            `$rebuild = `$bundleTime -lt `$newest
        }
        if (`$rebuild) {
            `$sb = [System.Text.StringBuilder]::new()
            foreach (`$f in `$sourceFiles) {
                [void]`$sb.AppendLine((Get-Content -Path `$f.FullName -Raw))
                [void]`$sb.AppendLine()
            }
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent `$BundlePath) | Out-Null
            [System.IO.File]::WriteAllText(`$BundlePath, `$sb.ToString())
        }
        return `$BundlePath
    }

    `$bundleDir = Join-Path `$root '.bundle'
    `$privateBundle = Get-FosRestLoaderBundle -SourceDir "`$root/Private" -BundlePath (Join-Path `$bundleDir 'Private.ps1')
    if (`$privateBundle) { . `$privateBundle }

    `$sysfuncs   = Get-ChildItem Function:
    `$sysaliases = Get-ChildItem Alias:

    `$publicBundle = Get-FosRestLoaderBundle -SourceDir "`$root/Public" -BundlePath (Join-Path `$bundleDir 'Public.ps1')
    if (`$publicBundle) { . `$publicBundle }

    `$funcs   = Get-ChildItem Function: | Where-Object { `$sysfuncs   -notcontains `$_ }
    `$aliases = Get-ChildItem Alias:    | Where-Object { `$sysaliases -notcontains `$_ }

    if (`$funcs) {
        if (`$aliases) {
            Export-ModuleMember -Function (`$funcs.Name) -Alias `$aliases.Name
        }
        else {
            Export-ModuleMember -Function (`$funcs.Name)
        }
    }
}
catch {
    throw ("Failed to load the $ModuleName module. `$_")
}
finally {
    Remove-Item Function:\Get-FosRestLoaderBundle -ErrorAction SilentlyContinue
    Remove-Variable -Name 'root', 'bundleDir', 'privateBundle', 'publicBundle', 'sysfuncs', 'sysaliases', 'funcs', 'aliases' -ErrorAction SilentlyContinue
}
"@
}
