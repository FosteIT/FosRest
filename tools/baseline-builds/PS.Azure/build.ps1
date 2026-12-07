<#
.SYNOPSIS
    Generates one PS.Azure.<Service> module per Azure resource-manager service, from every spec
    file in Get-FosRestAzureSwaggerCatalog, using the ARM-path auto-discovery heuristic
    (Get-FosRestSwaggerTopLevelPaths) — with a global noun-collision pass across the ENTIRE
    catalog before anything is generated.
.DESCRIPTION
    This is Azure-specific build logic, not a generic FosRest capability, so it belongs alongside the
    module it builds rather than inside the generic codegen tool. FosRest.Engine/FosRest
    themselves (imported below, from a FosRest clone beside this repository) are generic — everything
    downstream of "here's the Azure catalog, here's the collision policy" lives here now.

    Two-phase, unlike a naive single-pass generator:

    Phase 1 (discovery) — fetch + parse every spec file, find its top-level CRUD candidates, and
    compute each one's default noun (Engine + singularized resource type, e.g. 'AzureAccount'),
    WITHOUT generating anything yet. Cheap relative to phase 3 (no schema/property resolution).

    Phase 2 (collision resolution) — across the whole catalog, any default noun produced by more
    than one distinct SERVICE is a collision (e.g. 'AzureAccount' is independently produced by 14
    different services — Cognitive Services, Data Lake Analytics, Purview, ...). Azure PowerShell
    itself hits this same problem and solves it by hand: their own contributor guide says to
    "prefix generic nouns ... with a shortened version of the product name" (e.g. SQLServer, not
    Server), enforced via PR review + a CI signature-conflict check. This mechanizes that same
    policy: ONLY colliding nouns get the service name folded in (e.g. 'AzureAccount' becomes
    'AzureCognitiveservicesAccount' for that service, 'AzureDatalakeAnalyticsAccount' for that
    one, etc.); the ~750 non-colliding nouns are untouched, so most cmdlets stay as short as
    'AzureVirtualMachine' rather than every noun growing a service qualifier.

    Phase 3 (generation) — resolved, final-noun candidates are drafted (New-FosRestSwaggerConfigDraft)
    and generated one Invoke-FosRestGenerate call per module (not per file), each wrapped in its
    own try/catch so one bad resource doesn't abort its module's whole batch.

    Known, deliberate gaps carried over from New-FosRestSwaggerConfigDraft: ARM's nested
    `properties: {...}` envelope and its external-file `allOf` base type (location/tags/etc.) are
    both skipped rather than resolved — review generated New/Set cmdlets before relying on them.

    Not run as part of setting this up — a full run fetches every ARM spec fresh and generates
    ~2900 cmdlets across ~266 modules (verified in a prior standalone run), real network/time
    cost. Run it yourself when you're ready, optionally scoped with -Service first.
.PARAMETER Service
    Only process the named service(s) from the catalog (wildcards allowed). Default: every
    service. Note: collision detection only sees whatever's included in this run.
.PARAMETER ReportPath
    Where to write the final report (JSON). Defaults to .\out\azure-build-report.json.
.PARAMETER Clean
    Delete module folders before regenerating them. Scoped to -Service when given (only the
    module(s) actually in scope for this run are removed); with no -Service filter, every
    PS.Azure.* module is removed. The combined PS.Azure module is only removed (and only
    regenerated) when -Combined is also given.
.PARAMETER Combined
    Also merge every resolved resource (already collision-free — see Phase 2) into one additional
    'PS.Azure' module alongside the normal per-service PS.Azure.<Service> ones. Convenient for
    exploration (one Import-Module gets everything), but noticeably slower to import — a full run
    measured ~49 seconds to Import-Module a combined ~2900-cmdlet module vs. a fraction of a
    second for any single per-service one (down to ~2s with the bundled loader — see
    Get-FosRestModulePsm1Content). The per-service modules are the better default for routine use;
    -Combined is an addition, not a replacement.
.PARAMETER CombinedOnly
    Like -Combined, but skips generating the 266 individual PS.Azure.<Service> modules entirely —
    Phase 1/2 (discovery, collision resolution) still run against the full catalog since noun
    uniqueness needs to see everything, but Phase 3 drafts straight into 'PS.Azure' instead of
    looping per-service first. For when you only ever wanted the combined module and don't want
    to pay for scaffolding/manifest-refreshing 266 module folders you're not going to use.
.PARAMETER BundleOnly
    Skip discovery/generation entirely (no spec fetching, no cmdlet regeneration) — just
    (re)build the `.bundle/` cache (see Update-FosRestModuleBundle) for every module already on
    disk under .\out\, scoped to -Service if given. For pre-warming import speed after a bulk
    edit, without re-running the whole catalog sweep.
.PARAMETER Force
    With -BundleOnly, rebuild every bundle even if it's already newer than its source files.
.PARAMETER Update
    Re-download each service's spec file into api-docs/ even if a local copy already exists there
    (scoped to -Service when given). Without this, repeated runs (e.g. while iterating on the
    collision/generation logic) reuse whatever's already cached — no network re-fetch of the same
    ~266 spec files every time. api-docs/ is dual-purpose: it's the real cache
    (Resolve-FosRestSpecSource is pointed at it instead of FosRest's shared, hash-named one) AND a
    plain, readable mirror of every spec this catalog run touched, one file per spec, named after
    its path in azure-rest-api-specs.
.PARAMETER ThrottleLimit
    How many spec files (Phase 1) / modules (Phase 3) to process concurrently via
    ForEach-Object -Parallel. Both phases are embarrassingly parallel — every file/module is
    independent, reads its own spec, writes its own output — and were confirmed to be the real
    cost of a full-catalog run (not the per-item work itself), so this is where the win is.
    Defaults to the machine's logical processor count (capped at 16, since this is CPU/disk-bound
    work once api-docs/ is warm, not network-bound — more runspaces than cores just adds
    contention). Each of the ThrottleLimit runspaces imports FosRest/FosRest.Engine once and
    reuses that for every item it's handed (no -Force per item) — pass 1 to effectively go back to
    sequential (e.g. to get clean, non-interleaved Write-Host output while debugging).
.PARAMETER SingleFile
    Passed straight through to Invoke-FosRestGenerate -SingleFile — every generated function for
    a module goes into one `Public/Public.ps1` instead of one file per cmdlet. Most useful with
    -CombinedOnly: merge every spec into one candidate set (Phase 1/2, unchanged) and write the
    result as a single file, never touching disk with 2907 individual per-cmdlet files at all.
.EXAMPLE
    .\build.ps1 -Service Compute,Storage,Network -Clean
    # pilot a handful of services before committing to the full catalog
.EXAMPLE
    .\build.ps1 -Clean
    # full catalog
.EXAMPLE
    .\build.ps1 -Clean -Combined
.EXAMPLE
    .\build.ps1 -Clean -CombinedOnly
.EXAMPLE
    .\build.ps1 -Clean -CombinedOnly -SingleFile
.EXAMPLE
    .\build.ps1 -BundleOnly
#>
[CmdletBinding()]
param(
    [string[]]$Service,
    [string]$ReportPath,
    [switch]$Clean,
    [switch]$Combined,
    [switch]$CombinedOnly,
    [switch]$BundleOnly,
    [switch]$Force,
    [switch]$SingleFile,
    [switch]$Update,
    [int]$ThrottleLimit = [Math]::Min([Environment]::ProcessorCount, 16)
)

$ErrorActionPreference = 'Stop'

# build-log.txt -- full transcript of this run (everything Write-Host/-Warning/-Error would show),
# sitting right next to build.ps1. Gitignored, overwritten on every run -- same disposable,
# regenerate-anytime convention as out/ and api-docs/. The trap ensures it's closed even if the
# script throws before reaching its normal end (e.g. a bad -Service filter).
$buildLogPath = Join-Path $PSScriptRoot 'build-log.txt'
Start-Transcript -Path $buildLogPath -Force | Out-Null
trap { Stop-Transcript | Out-Null }

# Named vars (not just inline paths) so both -Parallel blocks below can re-import inside their
# own runspaces via $using: - a fresh runspace has none of this session's loaded modules.
$fosRestEnginePsd1 = Join-Path $PSScriptRoot '..\..\..\FosRest.Engine\FosRest.Engine.psd1'
$fosRestPsd1 = Join-Path $PSScriptRoot '..\..\..\FosRest\FosRest.psd1'
Import-Module $fosRestEnginePsd1 -Force
Import-Module $fosRestPsd1 -Force

$modulesRoot = Join-Path $PSScriptRoot 'out'
New-Item -ItemType Directory -Force -Path $modulesRoot | Out-Null

if ($BundleOnly) {
    $targetDirs = Get-ChildItem $modulesRoot -Directory | Where-Object { $_.Name -like 'PS.Azure*' }
    if ($Service) {
        $scopedNames = @($Service | ForEach-Object { "PS.Azure.$(ConvertTo-FosRestPascalCase -Value $_)" })
        $targetDirs = $targetDirs | Where-Object { $_.Name -in $scopedNames }
    }

    Write-Host "Rebuilding bundles for $($targetDirs.Count) module(s)..." -ForegroundColor Cyan
    foreach ($dir in $targetDirs) {
        $versionDir = Get-ChildItem $dir.FullName -Directory -ErrorAction SilentlyContinue | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
        if ($versionDir) {
            Update-FosRestModuleBundle -ModulePath $versionDir.FullName -Force:$Force
        }
    }
    Write-Host "Done." -ForegroundColor Green
    Stop-Transcript | Out-Null
    return
}

# The resource configs drafted from the spec, beside this script in ResourceConfig/ (ignored, drafted again each run).
$configDir = Join-Path $PSScriptRoot 'ResourceConfig'
New-Item -ItemType Directory -Force -Path $configDir | Out-Null

# api-docs/ — dual-purpose cache + readable mirror, see -Update's own doc above. One file per
# spec, named after its path in azure-rest-api-specs (guaranteed unique and traceable back to
# source — most services' bare file names collide, e.g. almost every one is literally
# 'resources.json' at a different path).
$apiDocsDir = Join-Path $PSScriptRoot 'api-docs'
New-Item -ItemType Directory -Force -Path $apiDocsDir | Out-Null

if (-not $ReportPath) { $ReportPath = Join-Path $modulesRoot 'azure-build-report.json' }

$catalogParams = @{}
if ($Service) { $catalogParams.Service = $Service }
$catalog = Get-FosRestAzureSwaggerCatalog @catalogParams
Write-Host "Catalog: $($catalog.Count) spec file(s) across $((@($catalog.Service | Select-Object -Unique)).Count) service(s)." -ForegroundColor Cyan

if ($Clean) {
    # Scoped to -Service when given -- NEVER wipe modules outside the current run's scope.
    # (Bug history: an earlier version always deleted every PS.Azure.* folder regardless of
    # -Service, so "-Service compute -Clean" silently destroyed the other 265 modules too.)
    if (-not $CombinedOnly) {
        if ($Service) {
            $scopedModuleNames = @($catalog | ForEach-Object {
                $pascal = ConvertTo-FosRestPascalCase -Value $_.Service
                "PS.Azure.$pascal"
            } | Select-Object -Unique)
            foreach ($name in $scopedModuleNames) {
                $dir = Join-Path $modulesRoot $name
                if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
            }
            Write-Host "Cleaned $($scopedModuleNames.Count) module(s) in scope for -Service $($Service -join ', ')." -ForegroundColor Yellow
        }
        else {
            Get-ChildItem $modulesRoot -Directory -Filter 'PS.Azure.*' | Where-Object { $_.Name -ne 'PS.Azure' } | Remove-Item -Recurse -Force
            Write-Host "Cleaned existing PS.Azure.* modules." -ForegroundColor Yellow
        }
    }
    if ($Combined -or $CombinedOnly) {
        $combinedDir = Join-Path $modulesRoot 'PS.Azure'
        if (Test-Path $combinedDir) { Remove-Item $combinedDir -Recurse -Force }
    }
}

# --- Phase 1: discovery (parallel — every spec file is independent: reads its own file, returns
# its own candidate list. Confirmed to be a real, dominant cost of a full-catalog run once
# api-docs/ is warm — pure CPU/parse work over ~1700+ files, not network wait.) ---
Write-Host "`n=== Phase 1: discovery (parallel, throttle $ThrottleLimit) ===" -ForegroundColor Magenta
$catalogCount = $catalog.Count
$progress = [hashtable]::Synchronized(@{ Count = 0 })

$discoveryResults = $catalog | ForEach-Object -ThrottleLimit $ThrottleLimit -Parallel {
    $row = $_
    $apiDocsDir = $using:apiDocsDir
    $updateSpecs = $using:Update
    $totalCount = $using:catalogCount
    $progress = $using:progress

    # Each of the ThrottleLimit runspaces is reused across many items - an already-imported
    # module here is a cheap no-op, so only the first item a given runspace handles pays the
    # real import cost, not every one of ~1700+ files.
    if (-not (Get-Module FosRest.Engine)) { Import-Module $using:fosRestEnginePsd1 }
    if (-not (Get-Module FosRest)) { Import-Module $using:fosRestPsd1 }

    $result = [PSCustomObject]@{ Service = $row.Service; Path = $row.Path; Candidates = @(); Error = $null }
    try {
        # Flattened full repo-relative path, not just the bare file name — most Azure spec files
        # share the same bare name ('resources.json', etc.) at different paths/versions, so the
        # bare name alone would collide constantly across services in a shared api-docs/ folder.
        $apiDocFileName = ($row.Path -replace '[\\/]', '__')
        $localPath = Resolve-FosRestSpecSource -Spec $row.RawUrl -CacheDir $apiDocsDir -FileName $apiDocFileName -Force:$updateSpecs
        $doc = Get-FosRestSwaggerDocument -SwaggerPath $localPath
        $topLevel = Get-FosRestSwaggerTopLevelPaths -Document $doc

        $pascalService = ConvertTo-FosRestPascalCase -Value $row.Service
        $moduleName = "PS.Azure.$pascalService"

        $result.Candidates = @(foreach ($c in $topLevel) {
            $resourceName = ($c.ListPath -split '/')[-1]
            $singular = ConvertTo-FosRestSingularNoun -Plural $resourceName
            $singularPascal = ConvertTo-FosRestPascalCase -Value $singular
            $area = "API/$singularPascal"

            [PSCustomObject]@{
                Service        = $row.Service
                PascalService  = $pascalService
                Module         = $moduleName
                SwaggerPath    = $localPath
                ApiVersion     = $row.Version
                ItemPath       = $c.ItemPath
                ListPath       = $c.ListPath
                IdParam        = $c.IdParam
                SingularPascal = $singularPascal
                DefaultNoun    = "Azure$singularPascal"
                Area           = $area
            }
        })
    }
    catch {
        $result.Error = $_.Exception.Message
    }

    [System.Threading.Monitor]::Enter($progress)
    try {
        $progress.Count++
        if ($progress.Count % 100 -eq 0) { Write-Host "  ...$($progress.Count) / $totalCount files discovered" -ForegroundColor DarkCyan }
    }
    finally { [System.Threading.Monitor]::Exit($progress) }

    $result
}

$candidates = [System.Collections.Generic.List[PSCustomObject]]::new()
$discoveryFailures = [System.Collections.Generic.List[PSCustomObject]]::new()
foreach ($r in $discoveryResults) {
    if ($r.Error) {
        $discoveryFailures.Add([PSCustomObject]@{ Service = $r.Service; File = $r.Path; Error = $r.Error })
    }
    else {
        foreach ($c in $r.Candidates) { $candidates.Add($c) }
    }
}
Write-Host "Discovered $($candidates.Count) candidate(s) across $($catalog.Count - $discoveryFailures.Count) file(s); $($discoveryFailures.Count) file(s) failed to fetch/parse." -ForegroundColor Cyan

# --- Phase 2: dedup + global collision resolution ---
Write-Host "`n=== Phase 2: collision resolution ===" -ForegroundColor Magenta

# Same resource can appear in more than one file within a service (e.g. storage.json AND
# openapi.json both defining storageAccounts) -- keep the first occurrence per (Module, Noun).
$deduped = $candidates | Group-Object Module, DefaultNoun | ForEach-Object { $_.Group[0] }
Write-Host "After within-module dedup: $($deduped.Count) candidate(s) (from $($candidates.Count))." -ForegroundColor Cyan

$collisionGroups = $deduped | Group-Object { $_.DefaultNoun.ToLowerInvariant() } | Where-Object {
    (@($_.Group | Select-Object -ExpandProperty Service -Unique)).Count -gt 1
}
$collisionSet = [System.Collections.Generic.HashSet[string]]::new()
foreach ($name in @($collisionGroups | ForEach-Object Name)) { $collisionSet.Add($name) | Out-Null }
Write-Host "Cross-service noun collisions: $($collisionSet.Count) (affecting $((@($collisionGroups.Group)).Count) candidates across $((@($collisionGroups.Group | Select-Object -ExpandProperty Service -Unique)).Count) services)." -ForegroundColor Cyan

foreach ($cand in $deduped) {
    $finalNoun = if ($collisionSet.Contains($cand.DefaultNoun.ToLowerInvariant())) {
        "Azure$($cand.PascalService)$($cand.SingularPascal)"
    } else {
        $cand.DefaultNoun
    }
    $cand | Add-Member -NotePropertyName FinalNoun -NotePropertyValue $finalNoun -Force
}

# Second-order check: qualifying one collision (e.g. Edge's 'Site' -> 'EdgeSite' because it
# collided with hybridnetwork/web) can coincidentally land on a noun an entirely different,
# never-flagged service already uses unqualified (Orbital's 'edgeSites' -> 'EdgeSite' on its
# own). Re-check the resulting FinalNoun set itself; anything still non-unique gets qualified
# too, even members that didn't need it in the first round -- since they come from different
# services, qualifying both sides is guaranteed to break the tie.
$residualCollisions = $deduped | Group-Object { $_.FinalNoun.ToLowerInvariant() } | Where-Object { $_.Count -gt 1 }
foreach ($group in $residualCollisions) {
    foreach ($cand in $group.Group) {
        $cand.FinalNoun = "Azure$($cand.PascalService)$($cand.SingularPascal)"
    }
}
if ($residualCollisions.Count -gt 0) {
    Write-Host "Second-order noun collisions resolved: $($residualCollisions.Count)." -ForegroundColor Cyan
}

# --- Phase 3: generation ---
Write-Host "`n=== Phase 3: generation ===" -ForegroundColor Magenta
$draftFailures = [System.Collections.Generic.List[PSCustomObject]]::new()
$moduleReport = [System.Collections.Generic.List[PSCustomObject]]::new()
$allConfigsForCombined = [System.Collections.Generic.List[PSCustomObject]]::new()
$byModule = $deduped | Group-Object Module

if (-not $CombinedOnly) {
    # One Invoke-FosRestGenerate call per PS.Azure.<Service> module - independent of every other
    # module (own config file, own module folder, own manifest refresh), so parallel across
    # modules for the same reason Phase 1 is parallel across files.
    Write-Host "Generating $($byModule.Count) module(s) (parallel, throttle $ThrottleLimit)..." -ForegroundColor Cyan

    $genResults = $byModule | ForEach-Object -ThrottleLimit $ThrottleLimit -Parallel {
        $modGroup = $_
        $moduleName = $modGroup.Name
        $modulesRoot = $using:modulesRoot
        $configDir = $using:configDir
        $singleFileSwitch = $using:SingleFile
        $wantCombined = $using:Combined

        if (-not (Get-Module FosRest.Engine)) { Import-Module $using:fosRestEnginePsd1 }
        if (-not (Get-Module FosRest)) { Import-Module $using:fosRestPsd1 }

        $configs = [System.Collections.Generic.List[PSCustomObject]]::new()
        $modDraftFailures = [System.Collections.Generic.List[PSCustomObject]]::new()
        $modCombinedConfigs = [System.Collections.Generic.List[PSCustomObject]]::new()

        foreach ($cand in $modGroup.Group) {
            try {
                $draftResult = New-FosRestSwaggerConfigDraft -SwaggerPath $cand.SwaggerPath -ItemPath $cand.ItemPath -ListPath $cand.ListPath `
                    -Module $moduleName -Engine 'Azure' -Area $cand.Area -Noun $cand.FinalNoun -IdParam $cand.IdParam -ApiVersion $cand.ApiVersion

                $draft = $draftResult.Draft
                $draft | Add-Member -NotePropertyName 'prefix' -NotePropertyValue 'PS' -Force
                $draft | Add-Member -NotePropertyName 'requestFunction' -NotePropertyValue 'Invoke-FosRestRequest' -Force
                $draft | Add-Member -NotePropertyName 'uriFunction' -NotePropertyValue 'New-FosRestUri' -Force
                $configs.Add($draft)
                if ($wantCombined) { $modCombinedConfigs.Add(($draft | Select-Object -Property *)) }
            }
            catch {
                $modDraftFailures.Add([PSCustomObject]@{ Module = $moduleName; Noun = $cand.FinalNoun; ItemPath = $cand.ItemPath; Error = $_.Exception.Message })
            }
        }

        $safeModuleName = $moduleName -replace '[\\/:]', '-'
        $configOutPath = Join-Path $configDir "$safeModuleName.json"
        $configs | ConvertTo-Json -Depth 6 | Set-Content -Path $configOutPath -Encoding utf8NoBOM

        $generated = if ($configs.Count -gt 0) { Invoke-FosRestGenerate -ConfigPath $configOutPath -ModulesRoot $modulesRoot -SingleFile:$singleFileSwitch } else { @() }
        Write-Host "  [$moduleName] $($modGroup.Group.Count) resource(s) -> $($generated.Count) cmdlet(s)" -ForegroundColor Green

        [PSCustomObject]@{
            Module           = $moduleName
            ResourceCount    = $modGroup.Group.Count
            CmdletsGenerated = $generated.Count
            DraftFailures    = @($modDraftFailures)
            CombinedConfigs  = @($modCombinedConfigs)
        }
    }

    foreach ($r in $genResults) {
        $moduleReport.Add([PSCustomObject]@{ Module = $r.Module; ResourceCount = $r.ResourceCount; CmdletsGenerated = $r.CmdletsGenerated })
        foreach ($f in $r.DraftFailures) { $draftFailures.Add($f) }
        if ($Combined) { foreach ($cfg in $r.CombinedConfigs) { $allConfigsForCombined.Add($cfg) } }
    }
}
else {
    # Skip the per-service loop entirely -- draft straight into 'PS.Azure' from $deduped.
    Write-Host "Drafting $($deduped.Count) resource(s) directly into PS.Azure (skipping per-service modules)..." -ForegroundColor Cyan
    foreach ($cand in $deduped) {
        try {
            $draftResult = New-FosRestSwaggerConfigDraft -SwaggerPath $cand.SwaggerPath -ItemPath $cand.ItemPath -ListPath $cand.ListPath `
                -Module 'PS.Azure' -Engine 'Azure' -Area $cand.Area -Noun $cand.FinalNoun -IdParam $cand.IdParam -ApiVersion $cand.ApiVersion

            $draft = $draftResult.Draft
            $draft | Add-Member -NotePropertyName 'prefix' -NotePropertyValue 'PS' -Force
            $draft | Add-Member -NotePropertyName 'requestFunction' -NotePropertyValue 'Invoke-FosRestRequest' -Force
            $draft | Add-Member -NotePropertyName 'uriFunction' -NotePropertyValue 'New-FosRestUri' -Force
            $allConfigsForCombined.Add($draft)
        }
        catch {
            $draftFailures.Add([PSCustomObject]@{ Module = 'PS.Azure'; Noun = $cand.FinalNoun; ItemPath = $cand.ItemPath; Error = $_.Exception.Message })
        }
    }
}

$combinedCmdletCount = 0
if ($Combined -or $CombinedOnly) {
    Write-Host "`n=== Combining into PS.Azure ===" -ForegroundColor Magenta
    foreach ($cfg in $allConfigsForCombined) { $cfg.module = 'PS.Azure' }

    $combinedConfigPath = Join-Path $configDir 'PS.Azure-combined.json'
    $allConfigsForCombined | ConvertTo-Json -Depth 6 | Set-Content -Path $combinedConfigPath -Encoding utf8NoBOM

    $combinedGenerated = Invoke-FosRestGenerate -ConfigPath $combinedConfigPath -ModulesRoot $modulesRoot -SingleFile:$SingleFile
    $combinedCmdletCount = $combinedGenerated.Count
    Write-Host "PS.Azure (combined): $combinedCmdletCount cmdlet(s)." -ForegroundColor Green
}

$report = [PSCustomObject]@{
    DiscoveryFailures  = $discoveryFailures
    DraftFailures      = $draftFailures
    CollidingNouns     = @($collisionGroups | ForEach-Object { [PSCustomObject]@{ Noun = $_.Name; Services = @($_.Group | Select-Object -ExpandProperty Service -Unique) } })
    Modules            = $moduleReport
    CombinedCmdletCount = $combinedCmdletCount
}
$report | ConvertTo-Json -Depth 6 | Set-Content -Path $ReportPath -Encoding utf8NoBOM

if ($CombinedOnly) {
    Write-Host "`nDone. $combinedCmdletCount cmdlet(s) generated into combined PS.Azure (per-service modules skipped). $($discoveryFailures.Count) discovery failure(s), $($draftFailures.Count) draft failure(s), $($collisionSet.Count) colliding noun(s) resolved. Full report: $ReportPath" -ForegroundColor Green
}
else {
    $totalCmdlets = ($moduleReport | Measure-Object CmdletsGenerated -Sum).Sum
    Write-Host "`nDone. $totalCmdlets cmdlet(s) generated across $($byModule.Count) module(s)$(if ($Combined) { " (+ $combinedCmdletCount into combined PS.Azure)" }). $($discoveryFailures.Count) discovery failure(s), $($draftFailures.Count) draft failure(s), $($collisionSet.Count) colliding noun(s) resolved. Full report: $ReportPath" -ForegroundColor Green
}

Stop-Transcript | Out-Null
