<#
.SYNOPSIS
    Builds every Fos.* family beside this FosRest checkout, one after another, in one separate pwsh process that logs to
    artifacts/build-log.txt.
.DESCRIPTION
    A family is a Fos.* folder with a product.json and a build.ps1: in the folder that holds this checkout
    (C:\Dev\Fos.Meraki beside C:\Dev\FosRest), or one level further down (C:\Dev\FosRest.Modules\Fos.Meraki). -Path
    names other folders to look in.

    One after another, not in parallel: each family's build.ps1 builds the fosrest tool first, and two of those at once
    trip over each other.

    Nothing else may build the generated projects meanwhile. VS Code's C# Dev Kit does, when it gathers every project in
    the workspace (no dotnet.defaultSolution set): the build then fails on files in out\src\*\obj "being used by another
    process". Point dotnet.defaultSolution at the solution you work on.
.PARAMETER Only
    Only build these families (e.g. -Only Graph,UniFi, or Fos.Graph). For some Azure services only, run
    Fos.Azure/build.ps1 -Service directly.
.PARAMETER Path
    The folders to look for families in, instead of beside this checkout.
.PARAMETER Update
    Download the specs again first, for the families whose build.ps1 can (-Update). Fos.Forti's and Fos.D365BC's specs
    need a sign-in (an FNDN login, Get-D365BCMetadata.ps1), so they have none.
.PARAMETER Install
    Install each family's modules into your PowerShell module folder after its build (build.ps1 -Install).
.PARAMETER Wait
    Wait for the builds and print whether they passed (default). -Wait:$false returns the Process object at once;
    follow the log for progress.
.PARAMETER NoImport
    Leave this session as it was. By default, when every build passes, each family's out/modules goes first on
    $env:PSModulePath (for this session only) and FosRest.Engine is imported - one engine for all the families, so
    Import-Module Fos.Graph, auto-loading (just run Connect-FosGraph) and every family's Test-Fos*.ps1 work side by
    side in this session. Its modules are then loaded from the build folders: rebuild from a new PowerShell window.
.EXAMPLE
    ../FosRest/tools/build-all.ps1
    ./Fos.Graph/Test-FosGraph.ps1; ./Fos.Meraki/Test-FosMeraki.ps1
.EXAMPLE
    ../FosRest/tools/build-all.ps1 -Only Graph,UniFi -Update
#>
[CmdletBinding()]
param(
    [string[]]$Only,
    [string[]]$Path,
    [switch]$Update,
    [switch]$Install,
    [bool]$Wait = $true,
    [switch]$NoImport
)

$ErrorActionPreference = 'Stop'
$checkout = Split-Path $PSScriptRoot

# The families: Fos.* folders with a product.json and a build.ps1, beside the checkout or one level down.
if (-not $Path) {
    $beside = Split-Path $checkout
    $Path = @($beside) + @(Get-ChildItem $beside -Directory | Where-Object Name -ne (Split-Path $checkout -Leaf) | ForEach-Object FullName)
}
$families = @($Path | ForEach-Object { Get-ChildItem $_ -Directory -Filter 'Fos.*' -ErrorAction SilentlyContinue } |
        Where-Object { (Test-Path (Join-Path $_.FullName 'product.json')) -and (Test-Path (Join-Path $_.FullName 'build.ps1')) } |
        Sort-Object FullName -Unique)
if ($Only) {
    $wanted = @($Only | ForEach-Object { $_ -replace '^Fos\.', '' })
    $unknown = @($wanted | Where-Object { "Fos.$_" -notin $families.Name })
    if ($unknown) { throw "No family $($unknown -join ', ') - found $(($families.Name -replace '^Fos\.', '') -join ', ')." }
    $families = @($families | Where-Object { ($_.Name -replace '^Fos\.', '') -in $wanted })
}
if (-not $families) { throw "No Fos.* families in $($Path -join ', ')." }

# A module loaded from a build folder locks its files, and the build would fail halfway through overwriting them.
$loaded = @(Get-Module | Where-Object { $base = $_.ModuleBase; $families | Where-Object { $base -like "$($_.FullName)*" } })
if ($loaded) {
    throw "This session has $($loaded.Name -join ', ') loaded from the build folders, which locks them. Open a new PowerShell window to rebuild."
}

# The same pwsh that runs this script, so a version-pinned caller stays pinned.
$pwshPath = (Get-Process -Id $PID).Path
$script = ($families | ForEach-Object {
        $build = Join-Path $_.FullName 'build.ps1'
        $canUpdate = (Get-Command $build).Parameters.ContainsKey('Update')
        "Write-Host '=== $($_.Name)'; & '$build'$(if ($Update -and $canUpdate) { ' -Update' })$(if ($Install) { ' -Install' }); if (-not `$?) { `$failed += @('$($_.Name)') }"
    }) -join '; '
$log = Join-Path $checkout 'artifacts' 'build-log.txt'
New-Item -ItemType Directory -Force -Path (Split-Path $log) | Out-Null
# No window of its own on Windows; -WindowStyle exists only there.
$hidden = if ($IsWindows) { @{ WindowStyle = 'Hidden' } } else { @{} }
$proc = Start-Process -FilePath $pwshPath -WorkingDirectory $checkout @hidden -PassThru -RedirectStandardOutput $log `
    -ArgumentList @('-NoProfile', '-NoLogo', '-Command', "`$failed = @(); $script; if (`$failed) { Write-Host ""Failed: `$(`$failed -join ', ')""; exit 1 }")
Write-Host "Building $($families.Name -join ', ') (PID $($proc.Id)) -> $log" -ForegroundColor Cyan

if (-not $Wait) { return $proc }

$proc.WaitForExit()
# exit, not return: a caller (CI) sees the failure in $LASTEXITCODE; a window running ./build-all.ps1 stays open.
if ($proc.ExitCode -ne 0) { Write-Warning "A build failed - see $log."; exit 1 }
Write-Host 'All builds passed.' -ForegroundColor Green
if ($NoImport) { return }

# Every family's modules found by name, ahead of any installed copy; and one FosRest.Engine, imported now, that each
# module's manifest (and each Test-Fos*.ps1) then uses instead of loading a second copy of the same assembly.
$built = @($families | ForEach-Object { Join-Path $_.FullName 'out' 'modules' } | Where-Object { Test-Path $_ })
$separator = [IO.Path]::PathSeparator
$env:PSModulePath = (@($built) + @($env:PSModulePath -split $separator | Where-Object { $_ -and $_ -notin $built })) -join $separator
Import-Module (Join-Path $built[0] 'FosRest.Engine') -Global
Write-Host "Imported FosRest.Engine; $($families.Name -join ', ') import by name in this session." -ForegroundColor Green
