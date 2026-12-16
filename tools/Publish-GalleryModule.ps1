<#
.SYNOPSIS
    Checks the FosRest.Engine module as the PowerShell Gallery gets it, and with -Publish publishes it there.

.DESCRIPTION
    The module is the module/ folder of the FosRest.Engine.PowerShell package, so the Gallery gets what nuget.org has.
    It is checked first: the manifest's version against the package's, then published to a folder repository (which runs
    PSResourceGet's own checks), saved from there and imported. -Publish then publishes it to the PowerShell Gallery,
    unless that version is there already (a re-run of the release job).

.EXAMPLE
    ./tools/Publish-GalleryModule.ps1 -Package out/packages/FosRest.Engine.PowerShell.0.3.0-preview.2.nupkg -Version 0.3.0-preview.2

.EXAMPLE
    ./tools/Publish-GalleryModule.ps1 -Package <nupkg> -Version 0.3.0 -Publish   # the API key in $env:PSGALLERY_API_KEY
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Package,
    # The package's version (0.3.0-preview.1): the module's is 0.3.0 with Prerelease preview1.
    [Parameter(Mandatory)] [string] $Version,
    [switch] $Publish,
    [string] $ApiKey = $env:PSGALLERY_API_KEY,
    [string] $WorkDir = (Join-Path ([IO.Path]::GetTempPath()) "fosrest-gallery-$PID")
)

$ErrorActionPreference = 'Stop'
$name = 'FosRest.Engine'
$moduleVersion = $Version -replace '[-+].*$', ''
$prerelease = (($Version -replace '^[^-+]*-?', '') -replace '\+.*$', '') -replace '[^A-Za-z0-9]', ''
$galleryVersion = if ($prerelease) { "$moduleVersion-$prerelease" } else { $moduleVersion }

if (Test-Path $WorkDir) { Remove-Item $WorkDir -Recurse -Force }
$unzipped = Join-Path $WorkDir 'package'
# A .nupkg is a zip; Expand-Archive takes only .zip names.
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::ExtractToDirectory((Resolve-Path $Package).Path, $unzipped)
# Publish-PSResource wants a folder named as the module.
$module = Join-Path $WorkDir $name
Copy-Item (Join-Path $unzipped 'module') $module -Recurse

$manifest = Test-ModuleManifest (Join-Path $module "$name.psd1")
$hasPrerelease = [string]$manifest.PrivateData.PSData.Prerelease
if ("$($manifest.Version)" -ne $moduleVersion -or $hasPrerelease -ne $prerelease) {
    throw "The manifest says $($manifest.Version) '$hasPrerelease'; the package is $Version, so it should say $moduleVersion '$prerelease'."
}
Write-Host "$name $galleryVersion`: $(@($manifest.ExportedCmdlets.Keys).Count) cmdlet(s) in the manifest."

# The Gallery's checks, against a folder: the manifest, the files, the version.
$repository = "FosRestCheck$PID"
$local = Join-Path $WorkDir 'repository'
New-Item -ItemType Directory $local | Out-Null
Register-PSResourceRepository -Name $repository -Uri $local -Trusted
try {
    Publish-PSResource -Path $module -Repository $repository
    $saved = Join-Path $WorkDir 'saved'
    New-Item -ItemType Directory $saved | Out-Null
    Save-PSResource -Name $name -Version $galleryVersion -Prerelease -Repository $repository -Path $saved -TrustRepository
}
finally {
    Unregister-PSResourceRepository -Name $repository
}
$savedManifest = Get-ChildItem $saved -Recurse -Filter "$name.psd1" | Select-Object -First 1
if (-not $savedManifest) { throw "Saving $name $galleryVersion from the folder repository gave no module." }
# In a child process: this one may have another FosRest.Engine loaded, and an assembly loads once per process.
$count = pwsh -NoProfile -NonInteractive -Command "Import-Module '$($savedManifest.FullName)' -ErrorAction Stop; @(Get-Command -Module $name).Count"
if ($LASTEXITCODE -ne 0 -or [int]$count -lt 1) { throw "$name didn't import from the folder repository: $count" }
Write-Host "Published to a folder repository, saved and imported: $count command(s)."

if (-not $Publish) { return }

if (-not $ApiKey) { throw 'No PowerShell Gallery API key: set PSGALLERY_API_KEY (the release job takes it from the FOSTEIT_PSGALLERY_APIKEY secret).' }
if (Find-PSResource -Name $name -Version $galleryVersion -Prerelease -Repository PSGallery -ErrorAction SilentlyContinue) {
    Write-Host "$name $galleryVersion is on the PowerShell Gallery already."
    return
}
Publish-PSResource -Path $module -Repository PSGallery -ApiKey $ApiKey
Write-Host "Published $name $galleryVersion to the PowerShell Gallery."
