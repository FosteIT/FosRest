<#
.SYNOPSIS
    Compares the C# generator's Microsoft modules (Graph v1.0, a slice of Azure) with the PowerShell generator's.
.DESCRIPTION
    Three levels, each written to artifacts/compare/:

    1. Resource configs - the C# drafter against the PowerShell drafter's ResourceConfig files. Azure is compared per
       spec file (the C# side keeps every duplicate noun), because which file won a duplicate was nondeterministic in
       the PowerShell generator.
    2. Cmdlet parameters - every command's parameter sets, names, types, mandatory flags and validation.
    3. Calls - every Get/New/Set/Remove cmdlet, each parameter set, against a recording server that succeeds, then
       one that answers 400: requests (method, path, query, auth header, body), output, warnings and errors.

    Levels 2 and 3 run on modules the C# generator built from the PowerShell generator's own resource configs (so
    they test the emitter and engine alone), and for Graph also on the C# generator's own drafts.

    Needs the PowerShell generator's output first: -RunOldBuilds runs its Graph and Azure builds (tools/baseline-builds,
    the PS.Graph and PS.Azure build.ps1 FosRest.Modules used to have) and snapshots out/ and ResourceConfig/ into
    artifacts/baseline/.
.PARAMETER ModulesRepo
    The FosRest.Modules checkout: the spec caches of its Fos.Graph and Fos.Azure builds are reused.
.PARAMETER AzureServices
    The Azure services to compare.
.PARAMETER RunOldBuilds
    Run the PowerShell generator's builds and refresh artifacts/baseline first.
.EXAMPLE
    ./tools/Compare-Microsoft.ps1 -RunOldBuilds
#>
[CmdletBinding()]
param(
    [string]$ModulesRepo = (Join-Path $PSScriptRoot '..\..\FosRest.Modules'),
    [string[]]$AzureServices = @('resources', 'storage', 'compute', 'network', 'keyvault', 'web', 'sql', 'monitor', 'authorization', 'containerservice'),
    [switch]$RunOldBuilds
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$baseline = Join-Path $artifacts 'baseline'
$work = Join-Path $artifacts 'compare'
$ModulesRepo = (Resolve-Path $ModulesRepo).Path
New-Item -ItemType Directory -Force -Path $work | Out-Null

function Invoke-Native([string]$File, [string[]]$Arguments) {
    & $File @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$File $($Arguments -join ' ') failed with exit code $LASTEXITCODE." }
}

if ($RunOldBuilds) {
    Write-Host 'Running the PowerShell generator (PS.Graph, PS.Azure)...' -ForegroundColor Cyan
    $oldBuilds = Join-Path $PSScriptRoot 'baseline-builds'
    & (Join-Path $oldBuilds 'PS.Graph\build.ps1') -Only PS.Graph -Clean
    & (Join-Path $oldBuilds 'PS.Azure\build.ps1') -Service $AzureServices -Clean
    Remove-Item $baseline -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force -Path "$baseline\Graph", "$baseline\Azure" | Out-Null
    Copy-Item (Join-Path $oldBuilds 'PS.Graph\out') "$baseline\Graph\out" -Recurse
    Copy-Item (Join-Path $root 'FosRest\ResourceConfig\PS-Graph-bulk.json') "$baseline\Graph\"
    Copy-Item (Join-Path $oldBuilds 'PS.Azure\out') "$baseline\Azure\out" -Recurse
    Copy-Item (Join-Path $oldBuilds 'PS.Azure\ResourceConfig') "$baseline\Azure\ResourceConfig" -Recurse
}
if (-not (Test-Path "$baseline\Graph\PS-Graph-bulk.json") -or -not (Test-Path "$baseline\Azure\ResourceConfig")) {
    throw "No PowerShell generator output in $baseline - run with -RunOldBuilds."
}

Write-Host 'Building FosRest and the comparison tools...' -ForegroundColor Cyan
Invoke-Native dotnet @('build', (Join-Path $root 'FosRest.slnx'), '-c', 'Release', '-nologo', '-v', 'q')
$fosrest = Join-Path $root 'src\FosRest.Generator.Cli\bin\Release\net10.0\fosrest.exe'
$compareConfigs = Join-Path $root 'tools\FosRest.Compare\bin\Release\net10.0\FosRest.Compare.exe'
$compareModules = Join-Path $root 'tools\FosRest.CompareModules\bin\Release\net10.0\FosRest.CompareModules.exe'
$oldEngine = Join-Path $root 'FosRest.Engine\FosRest.Engine.psd1'
# The old generator's naming (PS.Graph, Get-PSGraphUser), so both sides line up; real builds use Fos.* product files.
$graphProduct = Join-Path $PSScriptRoot 'compare-products\graph.json'
$azureProduct = Join-Path $PSScriptRoot 'compare-products\azure.json'
# Reuse the specs FosRest.Modules' builds already downloaded.
$graphCache = @('--spec-cache', (Join-Path $ModulesRepo 'Fos.Graph\api-docs'))
$azureCache = @('--spec-cache', (Join-Path $ModulesRepo 'Fos.Azure\api-docs'), '--azure-repo-cache', (Join-Path $ModulesRepo 'Fos.Azure\.cache'))
$services = $AzureServices -join ','

Write-Host '1. Resource configs' -ForegroundColor Cyan
Invoke-Native $fosrest (@('draft', $graphProduct, '--out', "$work\Graph", '--clean') + $graphCache)
Invoke-Native $fosrest (@('draft', $azureProduct, '--out', "$work\Azure-all", '--clean', '--keep-duplicates', '--service', $services) + $azureCache)
Invoke-Native $compareConfigs @('configs', '--title', 'Graph v1.0: resource configs', '--old', "$baseline\Graph\PS-Graph-bulk.json", '--new', "$work\Graph\ResourceConfig",
    '--report', "$work\1-graph-configs.md", '--details', "$work\1-graph-configs.tsv")
Invoke-Native $compareConfigs @('configs', '--title', 'Azure: resource configs, per spec file', '--old', "$baseline\Azure\ResourceConfig", '--new', "$work\Azure-all\ResourceConfig",
    '--report', "$work\1-azure-configs.md", '--details', "$work\1-azure-configs.tsv")

Write-Host '2-3. Cmdlets and calls' -ForegroundColor Cyan
foreach ($family in @(
        @{ Name = 'Graph'; Product = $graphProduct; Configs = "$baseline\Graph\PS-Graph-bulk.json" },
        @{ Name = 'Azure'; Product = $azureProduct; Configs = "$baseline\Azure\ResourceConfig" })) {
    $out = "$work\$($family.Name)-oldcfg"
    Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force -Path "$out\ResourceConfig" | Out-Null
    if (Test-Path $family.Configs -PathType Leaf) { Copy-Item $family.Configs "$out\ResourceConfig\PS.$($family.Name).json" }
    else { Copy-Item "$($family.Configs)\*.json" "$out\ResourceConfig\" }
    Invoke-Native $fosrest @('generate', $family.Product, '--out', $out)
    Invoke-Native $compareModules @('--old-engine', $oldEngine, '--old-modules', "$baseline\$($family.Name)\out", '--new-modules', "$out\modules",
        '--engines', $family.Name, '--title', "$($family.Name): cmdlets and calls, built from the old generator's resource configs", '--report', "$work\2-$($family.Name.ToLower())-modules-same-configs.md", '--details', "$work\2-$($family.Name.ToLower())-modules-same-configs.tsv")
}

Invoke-Native $fosrest (@('build', $graphProduct, '--out', "$work\Graph") + $graphCache)
Invoke-Native $compareModules @('--old-engine', $oldEngine, '--old-modules', "$baseline\Graph\out", '--new-modules', "$work\Graph\modules",
    '--engines', 'Graph', '--title', 'Graph v1.0: cmdlets and calls, built from the new drafts', '--report', "$work\3-graph-modules-new-drafts.md", '--details', "$work\3-graph-modules-new-drafts.tsv")

# Read every section first, then write the summary outside the folder being read - it must never read itself back.
$summary = Join-Path $artifacts 'compare-report.md'
$sections = @(Get-ChildItem $work -Filter '*.md' | Where-Object Name -match '^\d-' | Sort-Object Name | ForEach-Object { Get-Content -Raw $_.FullName })
Set-Content -Path $summary -Value ($sections -join "`n")
Write-Host "Done: $summary" -ForegroundColor Green
