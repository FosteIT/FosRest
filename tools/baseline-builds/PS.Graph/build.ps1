<#
.SYNOPSIS
    Regenerates the FosRest-driven Graph module variants (PS.Graph, PS.GraphBeta,
    PS.GraphCombined) from their source specs into this folder's own gitignored out/ — this is a
    dev-time build step, not something committed to git. The modules themselves are fully
    reproducible from the specs below at any time; nothing here is hand-curated source.
.DESCRIPTION
    This is Graph-specific build logic (like
    PS.Azure's own build.ps1), not a generic FosRest capability, so it belongs
    alongside the module(s) it builds rather than inside the generic codegen tool.

    Three variants are generated side by side, as alternatives to pick ONE of for a real app — not
    meant to be imported together. PS.Graph and PS.GraphCombined both use the 'Graph' engine name
    and would produce colliding cmdlet names (Get-PSGraphUser etc.) if both were imported into the
    same session at once.

    - PS.Graph          v1.0 spec only. Engine 'Graph' (pre-seeded by FosRest.Engine with Graph's
                        real pagination/error shape — see Get-FosRestEngineRegistry — so this
                        relies on Invoke-FosRestFromSpec NOT clobbering that with a generic one).
    - PS.GraphBeta      beta spec only, entirely separate module + engine ('GraphBeta'), so every
                        resource defaults -APIVersion to 'beta'. Registered here explicitly with
                        the same pagination/error shape as 'Graph', since it isn't pre-seeded.
    - PS.GraphCombined  v1.0 primary pass, then a beta "gap-fill" pass (-SkipExisting) that only
                        adds resources that don't already exist as a cmdlet from the v1.0 pass,
                        stamped with apiVersion 'beta' as their default. One cmdlet per resource
                        either way — see Invoke-FosRestGenerate's own docstring on why FosRest
                        avoids *-MgBeta-style module duplication for resources present in both.

    api-docs/ (this folder) is dual-purpose: it's where the v1.0/beta specs actually get cached —
    Resolve-FosRestSpecSource is pointed at it instead of FosRest's own shared, hash-named cache —
    so it's simultaneously a real cache (repeated debugging runs reuse the local file instead of
    re-fetching, unless -Update is passed) and a plain, readable copy sitting right next to the
    module for manual reference. Downstream calls are given the already-resolved LOCAL FILE PATH,
    not the original URL — Resolve-FosRestSpecSource (and everything that takes a plain -Spec/
    -SwaggerPath) treats a local path as already-resolved and never touches the network for it.

    Pure OpenAPI-spec generation needs no live credentials at all — it only parses a
    downloaded/cached YAML file.

    Not run as part of setting this up — Graph's v1.0/beta specs are enormous (thousands of
    paths); a full run per variant is a real, slow, one-time generation pass. Run it yourself when
    ready.
.PARAMETER Clean
    Delete each target module's folder before regenerating it, so cmdlets for resources removed
    from a spec don't linger as stale leftovers.
.PARAMETER Only
    Only regenerate the named module(s) (e.g. -Only PS.Graph), skipping the rest.
.PARAMETER Update
    Re-download the v1.0/beta specs into api-docs/ even if a local copy already exists there.
    Without this, repeated runs (e.g. while iterating on generation logic) reuse whatever's
    already cached — no network call at all.
.EXAMPLE
    .\build.ps1
.EXAMPLE
    .\build.ps1 -Only PS.GraphCombined -Clean
.EXAMPLE
    .\build.ps1 -Update
    # refresh both specs, then regenerate everything from the new copies
#>
[CmdletBinding()]
param(
    [switch]$Clean,
    [string[]]$Only,
    [switch]$Update
)

$ErrorActionPreference = 'Stop'

# build-log.txt -- full transcript of this run, sitting right next to build.ps1. Gitignored,
# overwritten on every run -- same disposable, regenerate-anytime convention as out/ and
# api-docs/. The trap ensures it's closed even if the script throws before its normal end.
$buildLogPath = Join-Path $PSScriptRoot 'build-log.txt'
Start-Transcript -Path $buildLogPath -Force | Out-Null
trap { Stop-Transcript | Out-Null }

Import-Module (Join-Path $PSScriptRoot '..\..\..\FosRest.Engine\FosRest.Engine.psd1') -Force
Import-Module (Join-Path $PSScriptRoot '..\..\..\FosRest\FosRest.psd1') -Force

$modulesRoot = Join-Path $PSScriptRoot 'out'
New-Item -ItemType Directory -Force -Path $modulesRoot | Out-Null

$graphTokenUrl = 'https://login.microsoftonline.com/{TenantId}/oauth2/v2.0/token'
$graphScope = 'https://graph.microsoft.com/.default'

# The resource configs drafted from the spec, beside this script in ResourceConfig/ (ignored, drafted again each run).
$configDir = Join-Path $PSScriptRoot 'ResourceConfig'
New-Item -ItemType Directory -Force -Path $configDir | Out-Null

# api-docs/ — dual-purpose cache + readable reference copy, see DESCRIPTION above.
$apiDocsDir = Join-Path $PSScriptRoot 'api-docs'
New-Item -ItemType Directory -Force -Path $apiDocsDir | Out-Null
$graphSpecV1 = Resolve-FosRestSpecSource -Spec 'https://raw.githubusercontent.com/microsoftgraph/msgraph-metadata/refs/heads/master/openapi/v1.0/default.yaml' `
    -CacheDir $apiDocsDir -FileName 'v1.0.yaml' -Force:$Update
$graphSpecBeta = Resolve-FosRestSpecSource -Spec 'https://raw.githubusercontent.com/microsoftgraph/msgraph-metadata/refs/heads/master/openapi/beta/openapi.yaml' `
    -CacheDir $apiDocsDir -FileName 'beta.yaml' -Force:$Update

function Clear-FosRestBuildModule {
    param([string]$Module)
    $moduleDir = Join-Path $modulesRoot $Module
    if (Test-Path $moduleDir) {
        Write-Host "Cleaning $Module..." -ForegroundColor Yellow
        Remove-Item -Path $moduleDir -Recurse -Force
    }
}

# --- PS.Graph (v1.0 only) ---
if (-not $Only -or 'PS.Graph' -in $Only) {
    if ($Clean) { Clear-FosRestBuildModule -Module 'PS.Graph' }
    Write-Host "Generating PS.Graph from the v1.0 spec..." -ForegroundColor Cyan
    $result = Invoke-FosRestFromSpec -Spec $graphSpecV1 -ModulesRoot $modulesRoot -Module 'PS.Graph' -Engine 'Graph' `
        -AuthScheme OAuth2RefreshToken -TokenUrl $graphTokenUrl -DefaultScope $graphScope
    Write-Host "PS.Graph: $($result.Generated.Count) cmdlet(s) generated." -ForegroundColor Green
}

# --- PS.GraphBeta (beta only, fully separate module + engine) ---
if (-not $Only -or 'PS.GraphBeta' -in $Only) {
    if ($Clean) { Clear-FosRestBuildModule -Module 'PS.GraphBeta' }

    # 'GraphBeta' isn't pre-seeded like 'Graph' — register it explicitly with the same shape,
    # defaulting -APIVersion to 'beta' instead of 'v1.0'.
    Register-FosRestEngine -Name 'GraphBeta' -BaseUrl 'https://graph.microsoft.com' `
        -ApiVersionMode PathSegment -ApiVersionDefault 'beta' -ApiVersionValidateSet @('Beta', 'v1.0') `
        -AddConsistencyLevel `
        -NextLinkPath @('@odata.nextLink') -ItemsPaths @('value') -EmptyCountPath @('@odata.count') `
        -ErrorMessagePath @('error', 'message') -ErrorCodePath @('error', 'code') `
        -AuthScheme OAuth2RefreshToken -TokenUrl $graphTokenUrl -DefaultScope $graphScope

    Write-Host "Generating PS.GraphBeta from the beta spec..." -ForegroundColor Cyan
    $result = Invoke-FosRestFromSpec -Spec $graphSpecBeta -ModulesRoot $modulesRoot -Module 'PS.GraphBeta' -Engine 'GraphBeta' `
        -AuthScheme OAuth2RefreshToken -TokenUrl $graphTokenUrl -DefaultScope $graphScope
    Write-Host "PS.GraphBeta: $($result.Generated.Count) cmdlet(s) generated." -ForegroundColor Green
}

# --- PS.GraphCombined (v1.0 primary + beta gap-fill) ---
if (-not $Only -or 'PS.GraphCombined' -in $Only) {
    if ($Clean) { Clear-FosRestBuildModule -Module 'PS.GraphCombined' }

    # $graphSpecV1/$graphSpecBeta are already-resolved local paths (from api-docs/ above) —
    # no re-resolution needed here.
    Write-Host "Generating PS.GraphCombined, pass 1/2 (v1.0 primary)..." -ForegroundColor Cyan
    $pass1 = Invoke-FosRestBulkGenerate -SpecPath $graphSpecV1 -ModulesRoot $modulesRoot -Module 'PS.GraphCombined' -Engine 'Graph' `
        -ApiVersion 'v1.0' -ConfigOutputPath (Join-Path $configDir 'PS-GraphCombined-v1-bulk.json')
    Write-Host "  Pass 1: $($pass1.Generated.Count) cmdlet(s) generated." -ForegroundColor Green

    Write-Host "Generating PS.GraphCombined, pass 2/2 (beta gap-fill)..." -ForegroundColor Cyan
    $pass2 = Invoke-FosRestBulkGenerate -SpecPath $graphSpecBeta -ModulesRoot $modulesRoot -Module 'PS.GraphCombined' -Engine 'Graph' `
        -ApiVersion 'beta' -SkipExisting -ConfigOutputPath (Join-Path $configDir 'PS-GraphCombined-beta-bulk.json')
    Write-Host "  Pass 2: $($pass2.Generated.Count) cmdlet(s) generated (beta-exclusive)." -ForegroundColor Green
}

Write-Host "Done. Generated modules are in $modulesRoot (gitignored, regenerate anytime)." -ForegroundColor Green

Stop-Transcript | Out-Null
