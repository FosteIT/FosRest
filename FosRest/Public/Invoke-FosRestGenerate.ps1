function Invoke-FosRestGenerate {
    <#
    .SYNOPSIS
        Generates thin wrapper cmdlets for one or more resources from a hand-curated
        ResourceConfig file, writing them directly into the target module's Public/<Area>/
        folder as normal, checked-in, hand-editable source.
    .DESCRIPTION
        This is FosRest's entry point. It does NOT crawl Microsoft's OpenAPI spec automatically
        — resource definitions (path templates, property lists, required-vs-optional, which
        properties a Set cmdlet should never touch) are hand-authored in the config file. This
        keeps the tool's output predictable and matches the project's "curated, not full-surface"
        scope decision. Consulting the real Graph/Azure/etc. API docs while authoring a config
        entry (to decide the default -APIVersion, property names, etc.) is a manual step.

        Each generated Get cmdlet supports dual List/Get mode exactly like the hand-written
        thin wrappers (e.g. Get-FosGraphUser). Each generated New/Set/Remove cmdlet matches the
        hand-written PropMap-and-JSON-body convention (e.g. New-FosEntraUser/Set-FosEntraUser/
        Remove-FosEntraGroup). A resource's -APIVersion default is whichever version its config
        entry names — for Graph resources that only exist in Beta, set "apiVersion": "beta" in
        the config; the parameter stays caller-overridable either way. This is the deliberate
        replacement for the real Microsoft.Graph SDK's parallel *-MgBeta cmdlet/module
        duplication: these wrappers return untyped PSCustomObjects, so there's no compiled
        per-API-version type to duplicate, and no reason a resource needs two cmdlets just to
        cover both API versions.

        Each resource entry's cmdlet noun prefix and engine-call function names are config-driven
        (`prefix`, `requestFunction`, `uriFunction`), defaulting to `Fos`/`Invoke-FosRequest`/
        `New-FosUri` for backward compatibility with existing configs. Point a config at the new
        generic FosRest.Engine family instead by setting `"prefix": "PS"`,
        `"requestFunction": "Invoke-FosRestRequest"`, `"uriFunction": "New-FosRestUri"`.

        The target module's folder/manifest/loader is auto-scaffolded via New-FosRestModule if it
        doesn't exist yet (set `"moduleDescription"` in the config to control the manifest's
        Description field), and every module actually touched by this run has its manifest's
        FunctionsToExport refreshed via Update-FosRestModuleManifest afterward — the whole
        folder-to-manifest lifecycle is automatic, not a manual follow-up step.

        Also writes a Connect-<Prefix><Engine> cmdlet (e.g. Connect-PSAzure) per distinct engine
        touched by this run — a thin wrapper around FosRest.Engine's Connect-FosRestSession with
        -Engine hardcoded (see New-FosRestConnectCmdletText) — plus, for any engine that isn't
        one of FosRest.Engine's 5 pre-seeded built-ins, a Private/EngineConfig.ps1 containing a
        literal Register-FosRestEngine call (see New-FosRestEngineConfigText) that runs
        automatically on Import-Module. Together this means a freshly-imported generated module
        needs no manual Register-FosRestEngine call before its cmdlets work — just
        Connect-<Prefix><Engine> with credentials.

        Also writes a Disconnect-<Prefix><Engine> cmdlet alongside Connect-<Prefix><Engine> (see
        New-FosRestDisconnectCmdletText) — a thin wrapper around FosRest.Engine's
        Disconnect-FosRestSession, the previously-missing counterpart: every generated module had
        a way to sign in but none to sign back out (or force a real re-authentication) without
        reaching into FosRest.Engine directly.

        Also writes an Invoke-<Prefix><Engine>Request cmdlet alongside Connect-<Prefix><Engine>
        (see New-FosRestInvokeRequestCmdletText) — a thin, engine-scoped escape hatch around
        Invoke-FosRestRequest, mirroring Invoke-AzRestMethod/Invoke-MgGraphRequest, for anything
        the generated per-resource cmdlets don't cover yet or for debugging one that isn't
        behaving as expected.

    .PARAMETER ConfigPath
        Path to a ResourceConfig JSON file. May contain a single resource object or an array.

    .PARAMETER ModulesRoot
        The root folder (e.g. a FosRest.Modules family's out/) containing the target
        module's versioned folder that generated files are written under.

    .PARAMETER WhatIf
        Preview what would be generated without writing any files.
    .PARAMETER SingleFile
        Skip the one-file-per-cmdlet convention entirely — every generated function for a module
        is appended into one `Public/Public.ps1` instead, no per-resource `Public/<Area>/*.ps1`
        files at all. For cases where you don't want (or can't afford) thousands of individual
        files just to get a module that imports fast — see Get-FosRestModulePsm1Content, whose
        loader already just dot-sources whatever's in Public/, however many files that is; no
        loader changes needed for this. Update-FosRestModuleManifest already matches every
        `function X {` occurrence per file, not just one per file, so FunctionsToExport still
        comes out correct.
    .PARAMETER SkipManifestRefresh
        Skip the automatic Update-FosRestModuleManifest pass this run would otherwise do for every
        touched module. Update-FosRestModuleManifest rescans a module's ENTIRE Public/ folder from
        scratch every time it's called (Get-ChildItem -Recurse + Get-Content on every file, to
        rebuild FunctionsToExport) - fine as a one-off, but a caller that invokes this function
        once per SPEC FILE for the same module (e.g. PS.Forti/build.ps1, looping FortiManager's
        206 files into one module) turns that into a full rescan of an ever-growing folder on
        every file - confirmed live to be the dominant cost of that build, not the per-file
        generation work itself. Pass this switch to skip the refresh here and call
        Update-FosRestModuleManifest yourself exactly once, after the whole per-file loop for a
        module is done.

    .EXAMPLE
        Invoke-FosRestGenerate -ConfigPath .\ResourceConfig\azure-resourcegroups-crud.json -ModulesRoot ..\out
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)]
        [ValidateScript({ Test-Path $_ })]
        [string]$ConfigPath,

        [Parameter(Mandatory)]
        [ValidateScript({ Test-Path $_ })]
        [string]$ModulesRoot,

        [switch]$SingleFile,
        [switch]$SkipManifestRefresh
    )

    $raw = Get-Content -Path $ConfigPath -Raw | ConvertFrom-Json
    $configs = if ($raw -is [System.Collections.IEnumerable] -and $raw -isnot [string]) { @($raw) } else { @($raw) }

    $generated = [System.Collections.Generic.List[PSCustomObject]]::new()
    $touchedModuleDirs = [System.Collections.Generic.HashSet[string]]::new()
    $moduleTexts = @{}
    $moduleEngineInfo = @{}
    # FosRest.Engine's 5 pre-seeded engines (see Get-FosRestEngineRegistry.ps1) skip
    # Private/EngineConfig.ps1 generation entirely, so modules built against them keep tracking
    # that shared built-in definition automatically instead of freezing a generation-time
    # snapshot of it.
    $builtInEngines = @('Graph', 'Azure', 'PartnerCenter', 'Defender', 'PowerBI')

    foreach ($cfg in $configs) {
        if (-not $cfg.Verbs -or $cfg.Verbs.Count -eq 0) {
            Write-Warning "Resource '$($cfg.Noun)' has no Verbs specified — skipping."
            continue
        }

        $moduleVersionDir = Get-ChildItem -Path (Join-Path $ModulesRoot $cfg.Module) -Directory -ErrorAction SilentlyContinue |
            Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
        if (-not $moduleVersionDir) {
            $description = if ($cfg.PSObject.Properties['moduleDescription'] -and $cfg.moduleDescription) {
                $cfg.moduleDescription
            } else {
                "Generated by FosRest."
            }
            $newModuleDir = New-FosRestModule -ModulesRoot $ModulesRoot -ModuleName $cfg.Module -Description $description
            $moduleVersionDir = Get-Item $newModuleDir
        }
        $touchedModuleDirs.Add($moduleVersionDir.FullName) | Out-Null
        $destDir = Join-Path $moduleVersionDir.FullName "Public\$($cfg.Area)"

        # Resolve prefix/engine-call defaults once, here, so the 4 template generators can just
        # read $Config.Prefix/$Config.RequestFunction/$Config.UriFunction unconditionally.
        $prefix = if ($cfg.PSObject.Properties['prefix'] -and $cfg.prefix) { $cfg.prefix } else { 'Fos' }
        $requestFunction = if ($cfg.PSObject.Properties['requestFunction'] -and $cfg.requestFunction) { $cfg.requestFunction } else { 'Invoke-FosRequest' }
        $uriFunction = if ($cfg.PSObject.Properties['uriFunction'] -and $cfg.uriFunction) { $cfg.uriFunction } else { 'New-FosUri' }
        $cfg | Add-Member -NotePropertyName 'Prefix' -NotePropertyValue $prefix -Force
        $cfg | Add-Member -NotePropertyName 'RequestFunction' -NotePropertyValue $requestFunction -Force
        $cfg | Add-Member -NotePropertyName 'UriFunction' -NotePropertyValue $uriFunction -Force

        if (-not $moduleEngineInfo.ContainsKey($moduleVersionDir.FullName)) {
            $moduleEngineInfo[$moduleVersionDir.FullName] = @{}
        }
        $moduleEngineInfo[$moduleVersionDir.FullName][$cfg.Engine] = $prefix

        foreach ($verb in $cfg.Verbs) {
            $text = switch ($verb) {
                'Get'    { New-FosRestGetCmdletText -Config $cfg }
                'New'    { New-FosRestNewCmdletText -Config $cfg }
                'Set'    { New-FosRestSetCmdletText -Config $cfg }
                'Remove' { New-FosRestRemoveCmdletText -Config $cfg }
                default  { throw "Unknown verb '$verb' for resource '$($cfg.Noun)'. Valid: Get, New, Set, Remove." }
            }
            $funcName = "$verb-$prefix$($cfg.Noun)"

            if ($SingleFile) {
                $publicFilePath = Join-Path $moduleVersionDir.FullName 'Public\Public.ps1'
                if (-not $moduleTexts.ContainsKey($moduleVersionDir.FullName)) {
                    $moduleTexts[$moduleVersionDir.FullName] = [System.Text.StringBuilder]::new()
                }
                [void]$moduleTexts[$moduleVersionDir.FullName].AppendLine($text)
                [void]$moduleTexts[$moduleVersionDir.FullName].AppendLine()
                $generated.Add([PSCustomObject]@{ Function = $funcName; Path = $publicFilePath })
            }
            else {
                $destPath = Join-Path $destDir "$funcName.ps1"
                if ($PSCmdlet.ShouldProcess($destPath, "Write generated cmdlet")) {
                    New-Item -ItemType Directory -Force -Path $destDir | Out-Null
                    Set-Content -Path $destPath -Value $text -Encoding utf8NoBOM -NoNewline
                }
                $generated.Add([PSCustomObject]@{ Function = $funcName; Path = $destPath })
            }
        }
    }

    foreach ($moduleDir in $moduleEngineInfo.Keys) {
        foreach ($engineName in $moduleEngineInfo[$moduleDir].Keys) {
            $enginePrefix = $moduleEngineInfo[$moduleDir][$engineName]

            # Built-in engines (Graph/Azure/PartnerCenter/Defender/PowerBI) are already
            # auto-registered globally the moment FosRest.Engine is imported (see
            # Get-FosRestEngineRegistry) -- persisting a generation-time snapshot of their config
            # would just go stale. Only custom engines need their config captured here. Every
            # engine still gets its Connect-<Prefix><Engine> wrapper, built-in or not -- that
            # ergonomic win doesn't depend on whether the config itself needed persisting.
            if ($builtInEngines -notcontains $engineName) {
                $engineConfig = $null
                try {
                    $engineConfig = Get-FosRestEngineConfig -Engine $engineName
                }
                catch {
                    Write-Warning "Engine '$engineName' is not registered -- skipping Private/EngineConfig.ps1 for '$moduleDir'. Register it with Register-FosRestEngine before generating, or callers will need to register it by hand before this module's cmdlets work."
                    $engineConfig = $null
                }

                if ($engineConfig) {
                    $engineConfigDestPath = Join-Path $moduleDir 'Private\EngineConfig.ps1'
                    if ($PSCmdlet.ShouldProcess($engineConfigDestPath, "Write generated engine config")) {
                        New-Item -ItemType Directory -Force -Path (Join-Path $moduleDir 'Private') | Out-Null
                        $engineConfigText = New-FosRestEngineConfigText -Engine $engineName -Config $engineConfig
                        Set-Content -Path $engineConfigDestPath -Value $engineConfigText -Encoding utf8NoBOM -NoNewline
                    }
                }
            }

            $connectFuncName = "Connect-$enginePrefix$engineName"
            $connectText = New-FosRestConnectCmdletText -Engine $engineName -Prefix $enginePrefix

            # Missing counterpart to Connect - same per-engine thin-wrapper treatment.
            $disconnectFuncName = "Disconnect-$enginePrefix$engineName"
            $disconnectText = New-FosRestDisconnectCmdletText -Engine $engineName -Prefix $enginePrefix

            # Also write an Invoke-<Prefix><Engine>Request escape hatch alongside Connect - same
            # per-engine thin-wrapper treatment (see New-FosRestInvokeRequestCmdletText), so a
            # freshly-generated module always has a discoverable, engine-scoped way to make a raw
            # call without reaching into FosRest.Engine's own Invoke-FosRestRequest directly.
            $invokeRequestFuncName = "Invoke-$enginePrefix${engineName}Request"
            $invokeRequestText = New-FosRestInvokeRequestCmdletText -Engine $engineName -Prefix $enginePrefix

            if ($SingleFile) {
                if (-not $moduleTexts.ContainsKey($moduleDir)) {
                    $moduleTexts[$moduleDir] = [System.Text.StringBuilder]::new()
                }
                [void]$moduleTexts[$moduleDir].AppendLine($connectText)
                [void]$moduleTexts[$moduleDir].AppendLine()
                $generated.Add([PSCustomObject]@{ Function = $connectFuncName; Path = (Join-Path $moduleDir 'Public\Public.ps1') })

                [void]$moduleTexts[$moduleDir].AppendLine($disconnectText)
                [void]$moduleTexts[$moduleDir].AppendLine()
                $generated.Add([PSCustomObject]@{ Function = $disconnectFuncName; Path = (Join-Path $moduleDir 'Public\Public.ps1') })

                [void]$moduleTexts[$moduleDir].AppendLine($invokeRequestText)
                [void]$moduleTexts[$moduleDir].AppendLine()
                $generated.Add([PSCustomObject]@{ Function = $invokeRequestFuncName; Path = (Join-Path $moduleDir 'Public\Public.ps1') })
            }
            else {
                $connectDestPath = Join-Path $moduleDir "Public\$connectFuncName.ps1"
                if ($PSCmdlet.ShouldProcess($connectDestPath, "Write generated Connect cmdlet")) {
                    New-Item -ItemType Directory -Force -Path (Join-Path $moduleDir 'Public') | Out-Null
                    Set-Content -Path $connectDestPath -Value $connectText -Encoding utf8NoBOM -NoNewline
                }
                $generated.Add([PSCustomObject]@{ Function = $connectFuncName; Path = $connectDestPath })

                $disconnectDestPath = Join-Path $moduleDir "Public\$disconnectFuncName.ps1"
                if ($PSCmdlet.ShouldProcess($disconnectDestPath, "Write generated Disconnect cmdlet")) {
                    New-Item -ItemType Directory -Force -Path (Join-Path $moduleDir 'Public') | Out-Null
                    Set-Content -Path $disconnectDestPath -Value $disconnectText -Encoding utf8NoBOM -NoNewline
                }
                $generated.Add([PSCustomObject]@{ Function = $disconnectFuncName; Path = $disconnectDestPath })

                $invokeRequestDestPath = Join-Path $moduleDir "Public\$invokeRequestFuncName.ps1"
                if ($PSCmdlet.ShouldProcess($invokeRequestDestPath, "Write generated Invoke-Request cmdlet")) {
                    New-Item -ItemType Directory -Force -Path (Join-Path $moduleDir 'Public') | Out-Null
                    Set-Content -Path $invokeRequestDestPath -Value $invokeRequestText -Encoding utf8NoBOM -NoNewline
                }
                $generated.Add([PSCustomObject]@{ Function = $invokeRequestFuncName; Path = $invokeRequestDestPath })
            }
        }
    }

    if ($SingleFile) {
        foreach ($moduleDir in $moduleTexts.Keys) {
            $publicDir = Join-Path $moduleDir 'Public'
            $publicFilePath = Join-Path $publicDir 'Public.ps1'
            if ($PSCmdlet.ShouldProcess($publicFilePath, "Write combined Public.ps1")) {
                New-Item -ItemType Directory -Force -Path $publicDir | Out-Null
                [System.IO.File]::WriteAllText($publicFilePath, $moduleTexts[$moduleDir].ToString())
            }
        }
    }

    if (-not $SkipManifestRefresh -and $PSCmdlet.ShouldProcess(($touchedModuleDirs -join ', '), "Refresh FunctionsToExport")) {
        foreach ($dir in $touchedModuleDirs) {
            Update-FosRestModuleManifest -ModulePath $dir | Out-Null
        }
    }

    return $generated
}
