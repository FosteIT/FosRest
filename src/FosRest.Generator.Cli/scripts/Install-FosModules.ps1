<#
.SYNOPSIS
    Installs built modules - a family's out/modules, FosRest.Engine included - into your PowerShell module folder.
.DESCRIPTION
    After this, Import-Module Fos.Graph works from anywhere, and so does auto-loading: running Connect-FosGraph imports
    the module, and the module's manifest loads FosRest.Engine. Each module goes in <module folder>/<Name>/<Version>/, the
    layout Install-Module uses, so versions sit side by side and PowerShell loads the newest.

    Reinstalling a version replaces it. Close PowerShell sessions that have it imported first: a loaded binary module
    can't be overwritten.

    Ships with the fosrest tool: `fosrest install <modules folder>` runs it, and every family's build.ps1 -Install does
    after its build.
.PARAMETER Path
    The folder of built modules, e.g. Fos.Graph/out/modules.
.PARAMETER Destination
    The module folder to install into. Default: your own (the PSModulePath entry under your profile, e.g.
    Documents\PowerShell\Modules on Windows).
.EXAMPLE
    fosrest install ./out/modules
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)]
    [string]$Path,
    [string]$Destination
)

$ErrorActionPreference = 'Stop'
$Path = (Resolve-Path $Path).Path
if (-not $Destination) {
    $userHome = [Environment]::GetFolderPath('UserProfile')
    $Destination = $env:PSModulePath -split [IO.Path]::PathSeparator |
        Where-Object { $_ -and $_.StartsWith($userHome, [StringComparison]::OrdinalIgnoreCase) } | Select-Object -First 1
    if (-not $Destination) {
        $Destination = if ($IsWindows) { Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'PowerShell' 'Modules' }
                       else { Join-Path $userHome '.local/share/powershell/Modules' }
    }
}

$modules = Get-ChildItem $Path -Directory | Where-Object { Test-Path (Join-Path $_.FullName "$($_.Name).psd1") }
if (-not $modules) { throw "No built modules in '$Path' - build first." }
$installed = 0
foreach ($module in $modules) {
    $version = (Import-PowerShellDataFile (Join-Path $module.FullName "$($module.Name).psd1")).ModuleVersion
    $target = Join-Path $Destination $module.Name $version
    if (-not $PSCmdlet.ShouldProcess($target, "Install $($module.Name) $version")) { continue }
    try {
        if (Test-Path $target) { Remove-Item $target -Recurse -Force }
        New-Item -ItemType Directory -Force -Path $target | Out-Null
        Copy-Item (Join-Path $module.FullName '*') $target -Recurse -Force
        $installed++
    }
    catch {
        throw "Couldn't install $($module.Name) $version into '$target' - is it imported in an open PowerShell session? Close it and try again. ($($_.Exception.Message))"
    }
}
if ($installed) { Write-Host "Installed $installed module(s) into $Destination" -ForegroundColor Green }
