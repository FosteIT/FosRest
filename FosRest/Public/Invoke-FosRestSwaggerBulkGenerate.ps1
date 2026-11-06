function Invoke-FosRestSwaggerBulkGenerate {
    <#
    .SYNOPSIS
        Drafts ResourceConfig entries for every top-level, CRUD-capable resource in a single
        Swagger 2.0 spec file in one pass, writes the consolidated config to disk, and (unless
        -DraftOnly) runs Invoke-FosRestGenerate against it. The Swagger counterpart of
        Invoke-FosRestBulkGenerate.
    .DESCRIPTION
        One spec FILE at a time (Azure has no single "all of Azure" document — see
        Get-FosRestAzureSwaggerCatalog); call this once per file, into the same -Module, to build
        up a service's module across its several spec files (e.g. Microsoft.Resources'
        resources.json, deployments.json, links.json, ... all into PS.Azure.Resources) —
        Invoke-FosRestGenerate is additive per resource area, so repeated calls into the same
        module don't conflict as long as different files' resources don't share a Noun.

        Same heuristics/limitations as New-FosRestSwaggerConfigDraft (which this is built on):
        read-only properties auto-excluded, ARM's nested `properties: {...}` envelope and
        external-file `allOf` base type fields (location/tags/etc.) skipped with a warning rather
        than resolved — review generated New/Set cmdlets before relying on them.
    .PARAMETER SwaggerPath
        Local path to a Swagger 2.0 JSON file (see Resolve-FosRestSpecSource to download one, or
        Get-FosRestAzureSwaggerCatalog to find one).
    .PARAMETER ModulesRoot
        Root folder containing the target module's versioned folder (passed through to
        Invoke-FosRestGenerate).
    .PARAMETER Module
        Target module name, e.g. 'PS.Azure.Resources'.
    .PARAMETER Engine
        Target engine name for Invoke-FosRestRequest, e.g. 'Azure'.
    .PARAMETER Prefix
        Cmdlet prefix. Defaults to 'PS'.
    .PARAMETER RequestFunction
        Engine request function name. Defaults to 'Invoke-FosRestRequest'.
    .PARAMETER UriFunction
        Engine URI-builder function name. Defaults to 'New-FosRestUri'.
    .PARAMETER ApiVersion
        Default -APIVersion baked into generated cmdlets — this spec file's own api-version (see
        Get-FosRestAzureSwaggerCatalog's Version column).
    .PARAMETER Convention
        Passed through to New-FosRestSwaggerConfigDraft — 'Arm' (default, Azure's create-via-
        item-PUT/update-via-item-PATCH) or 'Rest' (ordinary REST APIs that create via list-POST
        and update via item-PUT, e.g. FortiOS's CMDB docs). See its help for details.
    .PARAMETER ScopeTokens
        Passed through to Get-FosRestSwaggerTopLevelPaths — path placeholders other than the id
        itself that don't disqualify a path from being "top-level". Defaults to ARM's own scoping
        tokens; override for APIs with their own legitimate multi-segment scoping.
    .PARAMETER ServerVariableParams
        Passed through to New-FosRestSwaggerConfigDraft — names of servers[0].variables entries
        that are actually per-deployment identifiers (e.g. UniFi's 'consoleId') rather than
        genuine constants, and so should become a real cmdlet parameter instead of being baked in
        via the spec's declared default. See its own -ServerVariableParams help for details.
    .PARAMETER RequirePut
        Only include candidates capable of a create operation for the given -Convention: item
        PUT under 'Arm' (skip read-only/GET-only resources - no New cmdlet would be generated for
        them anyway), or collection POST under 'Rest'.
    .PARAMETER ConfigOutputPath
        Where to write the consolidated ResourceConfig JSON. Required.
    .PARAMETER DraftOnly
        Write the consolidated config but don't call Invoke-FosRestGenerate.
    .PARAMETER SkipExisting
        Skip any candidate whose Get-<Prefix><Noun>.ps1 already exists in the target module —
        for layering another spec file's resources into an already-generated module without
        duplicating what's there.
    .PARAMETER SkipManifestRefresh
        Forwarded to the internal Invoke-FosRestGenerate call — skip refreshing the target
        module's manifest this pass. See Invoke-FosRestGenerate's own -SkipManifestRefresh doc:
        matters when a caller invokes this function once per spec file for the same module (e.g.
        PS.Forti/build.ps1's FortiOS loop) — call Update-FosRestModuleManifest yourself once after
        the whole per-file loop instead of paying for a full Public/ rescan on every file.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]
        [ValidateScript({ Test-Path $_ })]
        [string]$SwaggerPath,

        [Parameter(Mandatory)]
        [ValidateScript({ Test-Path $_ })]
        [string]$ModulesRoot,

        [Parameter(Mandatory)]
        [string]$Module,

        [Parameter(Mandatory)]
        [string]$Engine,

        [string]$Prefix = 'PS',
        [string]$RequestFunction = 'Invoke-FosRestRequest',
        [string]$UriFunction = 'New-FosRestUri',
        [string]$ApiVersion,

        [ValidateSet('Arm', 'Rest')]
        [string]$Convention = 'Arm',

        [string[]]$ScopeTokens = @('subscriptionId', 'resourceGroupName'),

        [string[]]$ServerVariableParams = @(),

        [switch]$RequirePut,

        [Parameter(Mandatory)]
        [string]$ConfigOutputPath,

        [switch]$DraftOnly,
        [switch]$SkipExisting,
        [switch]$SkipManifestRefresh
    )

    $doc = Get-FosRestSwaggerDocument -SwaggerPath $SwaggerPath
    $allPaths = Get-FosRestSwaggerTopLevelPaths -Document $doc -ScopeTokens $ScopeTokens
    $candidates = $allPaths | Where-Object {
        if (-not $RequirePut) { return $true }
        if ($Convention -eq 'Rest') { $_.HasListPost } else { $_.HasPut }
    }

    Write-Host "Found $($allPaths.Count) top-level candidate(s); $($candidates.Count) after filtering." -ForegroundColor Cyan

    $existingModuleVersionDir = Get-ChildItem -Path (Join-Path $ModulesRoot $Module) -Directory -ErrorAction SilentlyContinue |
        Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1

    $configs = [System.Collections.Generic.List[PSCustomObject]]::new()
    $failures = [System.Collections.Generic.List[PSCustomObject]]::new()
    $skipped = 0
    $seenNouns = [System.Collections.Generic.HashSet[string]]::new()

    foreach ($c in $candidates) {
        try {
            # .TrimEnd('/') matters here: item-derived candidates' ListPath is already trimmed by
            # Get-FosRestSwaggerTopLevelPaths pass 1, but list-only candidates (pass 2) carry the
            # real path text as-is - some real specs use a trailing slash (confirmed: FortiOS's
            # Service API '/security-rating/report/'), and splitting that by '/' yields an empty
            # last segment, which used to crash ConvertTo-FosRestSingularNoun with "Cannot bind
            # argument to parameter 'Plural' because it is an empty string." The trailing slash is
            # preserved everywhere else (the real HTTP resource path) - this only affects naming.
            $resourceName = ($c.ListPath.TrimEnd('/') -split '/')[-1]
            $singular = ConvertTo-FosRestSingularNoun -Plural $resourceName
            $noun = "$Engine$(ConvertTo-FosRestPascalCase -Value $singular)"
            $area = "API/$(ConvertTo-FosRestPascalCase -Value $singular)"

            if (-not $seenNouns.Add($noun)) { continue }

            if ($SkipExisting -and $existingModuleVersionDir) {
                $existingFile = Join-Path $existingModuleVersionDir.FullName "Public\$area\Get-$Prefix$noun.ps1"
                if (Test-Path $existingFile) {
                    $skipped++
                    continue
                }
            }

            $draftResult = New-FosRestSwaggerConfigDraft -SwaggerPath $SwaggerPath -ItemPath $c.ItemPath -ListPath $c.ListPath `
                -Module $Module -Engine $Engine -Area $area -Noun $noun -IdParam $c.IdParam -ApiVersion $ApiVersion -Convention $Convention `
                -ServerVariableParams $ServerVariableParams

            $draft = $draftResult.Draft
            $draft | Add-Member -NotePropertyName 'prefix' -NotePropertyValue $Prefix -Force
            $draft | Add-Member -NotePropertyName 'requestFunction' -NotePropertyValue $RequestFunction -Force
            $draft | Add-Member -NotePropertyName 'uriFunction' -NotePropertyValue $UriFunction -Force

            $configs.Add($draft)
        }
        catch {
            $failures.Add([PSCustomObject]@{ ItemPath = $c.ItemPath; Error = $_.Exception.Message })
        }
    }

    if ($SkipExisting -and $skipped -gt 0) {
        Write-Host "Skipped $skipped candidate(s) already present in '$Module'." -ForegroundColor Cyan
    }
    Write-Host "Drafted $($configs.Count) resource configs; $($failures.Count) failures." -ForegroundColor Cyan
    if ($failures.Count -gt 0) {
        Write-Host "Failures:" -ForegroundColor Yellow
        $failures | ForEach-Object { Write-Host "  $($_.ItemPath): $($_.Error)" -ForegroundColor Yellow }
    }

    $configs | ConvertTo-Json -Depth 6 | Set-Content -Path $ConfigOutputPath -Encoding utf8NoBOM
    Write-Host "Wrote consolidated config: $ConfigOutputPath" -ForegroundColor Green

    if ($DraftOnly) {
        return [PSCustomObject]@{ Configs = $configs; Failures = $failures }
    }

    $generated = if ($configs.Count -gt 0) { Invoke-FosRestGenerate -ConfigPath $ConfigOutputPath -ModulesRoot $ModulesRoot -SkipManifestRefresh:$SkipManifestRefresh } else { @() }
    return [PSCustomObject]@{ Configs = $configs; Failures = $failures; Generated = $generated }
}
