function Invoke-FosRestJsonRpcBulkGenerate {
    <#
    .SYNOPSIS
        Drafts and generates cmdlets for every top-level, CRUD-capable resource in a single
        FortiManager-style JSON-RPC Swagger spec file - the JSON-RPC counterpart of
        Invoke-FosRestSwaggerBulkGenerate.
    .DESCRIPTION
        One spec FILE at a time - call this once per file, into the same -Module, to build up a
        product's module across its many spec files (same additive-per-file philosophy as the
        REST side).

        Does NOT generate a Connect-<Prefix><Engine> cmdlet - unlike CRUD resource cmdlets, a real
        login flow is exactly the kind of thing that outgrows a generated template the moment a
        vendor does something unusual (multi-step exchanges, cookies, MFA), so it isn't FosRest's
        job to hardcode one. Register the real login as a FosRest.Engine auth plugin instead (see
        Register-FosRestAuthPlugin) and hand-write a small Connect-<Prefix><Engine> cmdlet that
        calls it - the generated CRUD cmdlets already only call Get-FosRestSessionAccessToken and
        don't care how the token got there. See ModuleExtensions/ at the repo root for FortiShell's
        own FortiManager example of this pattern.

        Unlike the REST side's Invoke-FosRestSwaggerBulkGenerate (which writes a config file and
        hands it to the shared Invoke-FosRestGenerate), this drives cmdlet-text generation
        directly from the in-memory drafted config - JSON-RPC configs carry nested per-scope
        objects (itemPathTemplates/listPathTemplates) that the REST-shaped Invoke-FosRestGenerate
        doesn't know how to consume. -ConfigOutputPath is still written for inspection/archival.
    .PARAMETER SwaggerPath
        Local path to a JSON-RPC-style Swagger 2.0 JSON file (see Get-FosRestSwaggerDocument;
        detect JSON-RPC specs via their 'x-service-type: json-rpc' document-root field).
    .PARAMETER DialectConfigPath
        Path to a JSON-RPC dialect config JSON file (see Get-FosRestJsonRpcDialectConfig) - all of
        this vendor's scope/method/envelope/response conventions, kept out of FosRest itself. See
        ModuleExtensions/PS.FortiManager/jsonrpc-dialect.json for a complete real example.
    .PARAMETER ModulesRoot
        Root folder containing the target module's versioned folder.
    .PARAMETER Module
        Target module name, e.g. 'PS.FortiManager'.
    .PARAMETER Engine
        Target engine name, e.g. 'FortiManager'.
    .PARAMETER Prefix
        Cmdlet prefix. Defaults to 'PS'.
    .PARAMETER SkipExisting
        Skip any candidate whose Get-<Prefix><Noun>.ps1 already exists in the target module - for
        layering another spec file's resources into an already-generated module without
        duplicating what's there. Matters more here than on the REST side: FortiManager resource
        names can collide WITHIN a single file too (e.g. firewall.json has three different
        sub-namespaces - schedule/service/wildcard-fqdn - that each produce a 'Group' noun), not
        just across files.
    .PARAMETER ConfigOutputPath
        Where to write the consolidated ResourceConfig JSON, for inspection/archival. Required.
    .PARAMETER SkipManifestRefresh
        Skip the Update-FosRestModuleManifest call this pass would otherwise make. That call
        rescans the target module's ENTIRE Public/ folder from scratch every time (Get-ChildItem
        -Recurse + Get-Content on every file) - fine as a one-off, but a caller that invokes this
        function once per spec file for the same module (e.g. PS.Forti/build.ps1's FortiManager
        loop, 206 files into one module) turns that into a full rescan of an ever-growing folder
        on every file - confirmed live to be the dominant cost of that build, not the per-file
        generation work itself. Pass this switch and call Update-FosRestModuleManifest yourself
        exactly once, after the whole per-file loop for a module is done.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]
        [ValidateScript({ Test-Path $_ })]
        [string]$SwaggerPath,

        [Parameter(Mandatory)]
        [ValidateScript({ Test-Path $_ })]
        [string]$DialectConfigPath,

        [Parameter(Mandatory)]
        [ValidateScript({ Test-Path $_ })]
        [string]$ModulesRoot,

        [Parameter(Mandatory)]
        [string]$Module,

        [Parameter(Mandatory)]
        [string]$Engine,

        [string]$Prefix = 'PS',

        [switch]$SkipExisting,

        [Parameter(Mandatory)]
        [string]$ConfigOutputPath,

        [switch]$SkipManifestRefresh
    )

    $dialectConfig = Get-FosRestJsonRpcDialectConfig -Path $DialectConfigPath
    $doc = Get-FosRestSwaggerDocument -SwaggerPath $SwaggerPath
    $candidates = Get-FosRestJsonRpcCandidates -Document $doc -DialectConfig $dialectConfig
    $actionCandidates = Get-FosRestJsonRpcActionCandidates -Document $doc -DialectConfig $dialectConfig

    Write-Host "Found $($candidates.Count) top-level candidate(s), $($actionCandidates.Count) action candidate(s)." -ForegroundColor Cyan

    $moduleVersionDir = Get-ChildItem -Path (Join-Path $ModulesRoot $Module) -Directory -ErrorAction SilentlyContinue |
        Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
    if (-not $moduleVersionDir) {
        $newModuleDir = New-FosRestModule -ModulesRoot $ModulesRoot -ModuleName $Module -Description "Generated by FosRest (JSON-RPC)."
        $moduleVersionDir = Get-Item $newModuleDir
    }

    # Same per-engine escape hatch the REST side gets from Invoke-FosRestGenerate (see
    # New-FosRestInvokeRequestCmdletText) - written unconditionally on every spec-file pass so it
    # exists regardless of which file happens to have candidates (content is deterministic, so
    # rewriting it every pass is harmless). Deliberately NOT a raw Invoke-FosRestRequest
    # passthrough like the REST version - JSON-RPC needs real envelope/session/status-code
    # handling that a generic splat can't provide.
    $invokeRequestFuncName = "Invoke-$Prefix${Engine}Request"
    $invokeRequestText = New-FosRestJsonRpcInvokeRequestCmdletText -Engine $Engine -Prefix $Prefix -DialectConfig $dialectConfig
    $invokeRequestDestPath = Join-Path $moduleVersionDir.FullName "Public\$invokeRequestFuncName.ps1"
    Set-Content -Path $invokeRequestDestPath -Value $invokeRequestText -Encoding utf8NoBOM -NoNewline

    $verbGenerators = @{
        'Get'    = 'New-FosRestJsonRpcGetCmdletText'
        'New'    = 'New-FosRestJsonRpcNewCmdletText'
        'Set'    = 'New-FosRestJsonRpcSetCmdletText'
        'Remove' = 'New-FosRestJsonRpcRemoveCmdletText'
    }

    $configs = [System.Collections.Generic.List[PSCustomObject]]::new()
    $failures = [System.Collections.Generic.List[PSCustomObject]]::new()
    $generated = [System.Collections.Generic.List[PSCustomObject]]::new()
    $skipped = 0
    $seenNouns = [System.Collections.Generic.HashSet[string]]::new()

    foreach ($c in $candidates) {
        try {
            $resourceName = ($c.ListPath -split '/')[-1]
            $singular = ConvertTo-FosRestSingularNoun -Plural $resourceName
            $noun = "$Engine$(ConvertTo-FosRestPascalCase -Value $singular)"
            $area = "API/$(ConvertTo-FosRestPascalCase -Value $singular)"

            if (-not $seenNouns.Add($noun)) { continue }

            if ($SkipExisting) {
                $existingFile = Join-Path $moduleVersionDir.FullName "Public\$area\Get-$Prefix$noun.ps1"
                if (Test-Path $existingFile) {
                    $skipped++
                    continue
                }
            }

            $draftResult = New-FosRestJsonRpcConfigDraft -Document $doc -Candidate $c -DialectConfig $dialectConfig -Module $Module -Engine $Engine -Area $area -Noun $noun
            $draft = $draftResult.Draft
            $draft | Add-Member -NotePropertyName 'prefix' -NotePropertyValue $Prefix -Force
            $configs.Add($draft)

            $destDir = Join-Path $moduleVersionDir.FullName "Public\$area"
            New-Item -ItemType Directory -Force -Path $destDir | Out-Null

            foreach ($verb in $draft.verbs) {
                $text = & $verbGenerators[$verb] -Config $draft
                $funcName = "$verb-$Prefix$noun"
                $destPath = Join-Path $destDir "$funcName.ps1"
                Set-Content -Path $destPath -Value $text -Encoding utf8NoBOM -NoNewline
                $generated.Add([PSCustomObject]@{ Function = $funcName; Path = $destPath })
            }
        }
        catch {
            $failures.Add([PSCustomObject]@{ BasePath = $c.BasePath; Error = $_.Exception.Message })
        }
    }

    # Action/"exec"-style candidates - a separate family from the CRUD loop above (see
    # New-FosRestJsonRpcActionCmdletText's own notes on why). Shares $seenNouns with the CRUD loop
    # so an action noun colliding with an already-generated CRUD resource is skipped, not silently
    # overwritten, same protection the CRUD loop already has against duplicates within itself.
    foreach ($ac in $actionCandidates) {
        try {
            # Action paths are deep and their last segment alone collides easily across daemons
            # (many different '.../user (exec)' endpoints) - join every real segment (skipping
            # any '{placeholder}' tokens), unlike CRUD's single-last-segment noun convention.
            $segments = @($ac.Trailing.Trim('/') -split '/' | Where-Object { $_ -and $_ -notmatch '^\{.*\}$' })
            $actionName = ($segments | ForEach-Object { ConvertTo-FosRestPascalCase -Value $_ }) -join ''
            $noun = "$Engine$actionName"
            $area = "API/$actionName"

            if (-not $seenNouns.Add($noun)) { continue }

            if ($SkipExisting) {
                $existingFile = Join-Path $moduleVersionDir.FullName "Public\$area\Invoke-$Prefix$noun.ps1"
                if (Test-Path $existingFile) {
                    $skipped++
                    continue
                }
            }

            $draftResult = New-FosRestJsonRpcActionConfigDraft -Document $doc -Candidate $ac -DialectConfig $dialectConfig -Module $Module -Engine $Engine -Area $area -Noun $noun
            $draft = $draftResult.Draft
            $draft | Add-Member -NotePropertyName 'prefix' -NotePropertyValue $Prefix -Force
            $configs.Add($draft)

            $destDir = Join-Path $moduleVersionDir.FullName "Public\$area"
            New-Item -ItemType Directory -Force -Path $destDir | Out-Null

            $text = New-FosRestJsonRpcActionCmdletText -Config $draft
            $funcName = "Invoke-$Prefix$noun"
            $destPath = Join-Path $destDir "$funcName.ps1"
            Set-Content -Path $destPath -Value $text -Encoding utf8NoBOM -NoNewline
            $generated.Add([PSCustomObject]@{ Function = $funcName; Path = $destPath })
        }
        catch {
            $failures.Add([PSCustomObject]@{ BasePath = $ac.Trailing; Error = $_.Exception.Message })
        }
    }

    if ($SkipExisting -and $skipped -gt 0) {
        Write-Host "Skipped $skipped candidate(s) already present in '$Module'." -ForegroundColor Cyan
    }
    Write-Host "Generated $($generated.Count) cmdlet file(s) across $($configs.Count) resource(s); $($failures.Count) failure(s)." -ForegroundColor Cyan
    if ($failures.Count -gt 0) {
        Write-Host "Failures:" -ForegroundColor Yellow
        $failures | ForEach-Object { Write-Host "  $($_.BasePath): $($_.Error)" -ForegroundColor Yellow }
    }

    $configs | ConvertTo-Json -Depth 8 | Set-Content -Path $ConfigOutputPath -Encoding utf8NoBOM
    Write-Host "Wrote consolidated config: $ConfigOutputPath" -ForegroundColor Green

    if (-not $SkipManifestRefresh) {
        Update-FosRestModuleManifest -ModulePath $moduleVersionDir.FullName | Out-Null
    }

    return [PSCustomObject]@{ Configs = $configs; Failures = $failures; Generated = $generated }
}
