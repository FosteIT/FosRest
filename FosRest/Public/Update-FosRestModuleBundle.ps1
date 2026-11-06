function Update-FosRestModuleBundle {
    <#
    .SYNOPSIS
        Builds (or refreshes, if stale) a module's `.bundle/Private.ps1` and `.bundle/Public.ps1`
        — the same self-healing bundle the module's own loader maintains automatically on
        Import-Module (see Get-FosRestModulePsm1Content) — without actually importing the module.
    .DESCRIPTION
        Deliberately a separate, independent implementation from the bundle-building logic
        embedded in each module's own .psm1, not a shared call into FosRest — generated modules
        must stay self-contained at runtime (a consumer of e.g. PS.Azure shouldn't need FosRest
        itself installed just to Import-Module it), so the loader template keeps its own copy of
        this logic. This cmdlet exists purely for pre-warming: e.g. as a build/CI step so a
        consumer's first real Import-Module is already fast, without Import-Module's own side
        effects (loading a few thousand functions into your current session just to warm a
        cache). Distinct from Export-FosRestModuleBundle, which produces a portable, standalone
        file you take elsewhere — this only ever touches the module's own `.bundle/` folder.

        A folder with zero or one .ps1 file (e.g. Invoke-FosRestGenerate -SingleFile output) has
        nothing to consolidate — skipped, and any stale `.bundle/` copy left over from before is
        removed, matching the loader's own behavior.
    .PARAMETER ModulePath
        Path to the module's versioned folder, e.g. .../PS.Azure/0.1.0.
    .PARAMETER Force
        Rebuild even if the existing bundle is already newer than every source file.
    .EXAMPLE
        Update-FosRestModuleBundle -ModulePath .\Modules\PS.Azure\0.1.0
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]
        [ValidateScript({ Test-Path $_ })]
        [string]$ModulePath,

        [switch]$Force
    )

    $bundleDir = Join-Path $ModulePath '.bundle'

    foreach ($part in 'Private', 'Public') {
        $sourceDir = Join-Path $ModulePath $part
        $bundlePath = Join-Path $bundleDir "$part.ps1"

        $sourceFiles = @(Get-ChildItem $sourceDir -Recurse -Filter '*.ps1' -ErrorAction SilentlyContinue)
        if ($sourceFiles.Count -eq 0) {
            Write-Verbose "No $part source files under '$ModulePath' -- skipping."
            continue
        }
        if ($sourceFiles.Count -eq 1) {
            Write-Verbose "Only one $part source file under '$ModulePath' -- nothing to consolidate, skipping (see Get-FosRestModulePsm1Content)."
            if (Test-Path $bundlePath) { Remove-Item $bundlePath -Force }
            continue
        }

        $rebuild = $Force -or -not (Test-Path $bundlePath)
        if (-not $rebuild) {
            $bundleTime = (Get-Item $bundlePath).LastWriteTimeUtc
            $newest = ($sourceFiles | Measure-Object -Property LastWriteTimeUtc -Maximum).Maximum
            $rebuild = $bundleTime -lt $newest
        }

        if ($rebuild) {
            $sb = [System.Text.StringBuilder]::new()
            foreach ($f in $sourceFiles) {
                [void]$sb.AppendLine((Get-Content -Path $f.FullName -Raw))
                [void]$sb.AppendLine()
            }
            New-Item -ItemType Directory -Force -Path $bundleDir | Out-Null
            [System.IO.File]::WriteAllText($bundlePath, $sb.ToString())
            Write-Host "Rebuilt $part bundle: $bundlePath ($($sourceFiles.Count) file(s))" -ForegroundColor Green
        }
        else {
            Write-Host "$part bundle already up to date: $bundlePath" -ForegroundColor Cyan
        }
    }
}
