function Invoke-FosRestBulkGenerate {
    <#
    .SYNOPSIS
        Drafts ResourceConfig entries for every top-level, CRUD-capable resource in an OpenAPI
        spec in one pass, writes the consolidated config to disk, and (unless -DraftOnly) runs
        Invoke-FosRestGenerate against it.

    .DESCRIPTION
        Built for the "generate broad coverage, hand-review only a sample" approach — this
        trades per-resource human review (the normal New-FosRestConfigDraft workflow) for
        volume. Two heuristics fill the gap that per-resource review would normally cover:

        - Noun/Area are derived mechanically from the OpenAPI path segment (crude
          singularization via ConvertTo-FosRestSingularNoun — reviewed against all real
          candidates in the Graph v1.0 spec, but still a heuristic, not a dictionary).
        - Any property literally named `displayName` is marked RequiredForNew — true for the
          overwhelming majority of Graph entity creation calls, and unlike guessing any other
          property required, a wrong guess here just makes a real creation call fail loudly
          with a clear 400 from the API, not a silent correctness bug.
        Every other property defaults to optional/settable (RequiredForNew/ExcludeFromSet both
        false) — the safe default, since false-optional never breaks a real call, it just means
        the generated New/Set cmdlets are more permissive than a hand-reviewed config would be.

        The consolidated config is written to disk before generation — same "config is the
        source of truth, not a build artifact" principle as every other FosRest output — so the
        bulk run is inspectable and re-runnable without re-deriving anything.

        Only considers TOP-LEVEL (single path-segment) resources, e.g. '/users', '/groups' —
        not the thousands of deeply-nested sub-resources (e.g. '/users/{id}/messages'). This
        keeps the run tractable and targets the resources most likely to be independently
        useful, at the cost of not covering navigation/relationship endpoints at all.

    .PARAMETER SpecPath
        Path to the OpenAPI YAML file.
    .PARAMETER ModulesRoot
        Root folder containing the target module's versioned folder (passed through to
        Invoke-FosRestGenerate).
    .PARAMETER Module
        Target module name, e.g. 'PS.Graph'.
    .PARAMETER Engine
        Target engine name for Invoke-FosRestRequest, e.g. 'Graph'. Also used as the noun prefix
        segment (e.g. Noun 'GraphUser' for engine 'Graph').
    .PARAMETER Prefix
        Cmdlet prefix. Defaults to 'PS'.
    .PARAMETER RequestFunction
        Engine request function name. Defaults to 'Invoke-FosRestRequest'.
    .PARAMETER UriFunction
        Engine URI-builder function name. Defaults to 'New-FosRestUri'.
    .PARAMETER ApiVersion
        Default API version for generated cmdlets. Defaults to 'v1.0'.
    .PARAMETER RequirePost
        Only include candidates whose collection path supports POST (i.e. skip read-only/
        item-lookup-only resources — no New cmdlet would be generated for them anyway).
    .PARAMETER ConfigOutputPath
        Where to write the consolidated ResourceConfig JSON. Required.
    .PARAMETER DraftOnly
        Write the consolidated config but don't call Invoke-FosRestGenerate — inspect/edit the
        JSON by hand first, then call Invoke-FosRestGenerate separately.
    .PARAMETER SkipExisting
        Skip any candidate whose Get-<Prefix><Noun>.ps1 already exists in the target module (any
        existing version folder) — for layering a second spec's resources on top of an already-
        generated module without duplicating or overwriting what's there. Used to gap-fill a
        beta-only resource set on top of a v1.0-generated module, for example.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]
        [ValidateScript({ Test-Path $_ })]
        [string]$SpecPath,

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
        [string]$ApiVersion = 'v1.0',

        [switch]$RequirePost,

        [Parameter(Mandatory)]
        [string]$ConfigOutputPath,

        [switch]$DraftOnly,
        [switch]$SkipExisting
    )

    $allPaths = Get-FosRestOpenApiTopLevelPaths -SpecPath $SpecPath
    $candidates = $allPaths | Where-Object { $_.HasItemPath -and (-not $RequirePost -or $_.HasPost) }

    Write-Host "Found $($allPaths.Count) top-level paths; $($candidates.Count) candidates after filtering." -ForegroundColor Cyan

    $existingModuleVersionDir = Get-ChildItem -Path (Join-Path $ModulesRoot $Module) -Directory -ErrorAction SilentlyContinue |
        Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1

    $configs = [System.Collections.Generic.List[PSCustomObject]]::new()
    $failures = [System.Collections.Generic.List[PSCustomObject]]::new()
    $skipped = 0

    foreach ($c in $candidates) {
        try {
            $resourceName = $c.Path.TrimStart('/')
            $singular = ConvertTo-FosRestSingularNoun -Plural $resourceName
            $noun = "$Engine$(ConvertTo-FosRestPascalCase -Value $singular)"
            $area = "API/$(ConvertTo-FosRestPascalCase -Value $resourceName)"
            $itemPath = "$($c.Path)/{$($c.ItemIdParam)}"

            if ($SkipExisting -and $existingModuleVersionDir) {
                $existingFile = Join-Path $existingModuleVersionDir.FullName "Public\$area\Get-$Prefix$noun.ps1"
                if (Test-Path $existingFile) {
                    $skipped++
                    continue
                }
            }

            $draftResult = New-FosRestConfigDraft `
                -SpecPath $SpecPath `
                -ItemPath $itemPath `
                -ListPath $c.Path `
                -Module $Module `
                -Engine $Engine `
                -Area $area `
                -Noun $noun `
                -IdParam $c.ItemIdParam

            $draft = $draftResult.Draft
            $draft.apiVersion = $ApiVersion
            $draft | Add-Member -NotePropertyName 'prefix' -NotePropertyValue $Prefix -Force
            $draft | Add-Member -NotePropertyName 'requestFunction' -NotePropertyValue $RequestFunction -Force
            $draft | Add-Member -NotePropertyName 'uriFunction' -NotePropertyValue $UriFunction -Force

            # Drop any property whose derived param name collides with the path's own IdParam
            # (e.g. Device entities have their own 'deviceId' property distinct from the
            # path-level id — generating both produces a "duplicate parameter" syntax error).
            # The path param already covers identity; a body property with the same name adds
            # nothing a caller could set differently anyway.
            $draft.properties = @($draft.properties | Where-Object { $_.param -ne $draft.idParam })

            foreach ($p in $draft.properties) {
                if ($p.jsonName -eq 'displayName') { $p.requiredForNew = $true }
            }

            $configs.Add($draft)
        }
        catch {
            $failures.Add([PSCustomObject]@{ Path = $c.Path; Error = $_.Exception.Message })
        }
    }

    if ($SkipExisting -and $skipped -gt 0) {
        Write-Host "Skipped $skipped candidate(s) already present in '$Module'." -ForegroundColor Cyan
    }
    Write-Host "Drafted $($configs.Count) resource configs; $($failures.Count) failures." -ForegroundColor Cyan
    if ($failures.Count -gt 0) {
        Write-Host "Failures:" -ForegroundColor Yellow
        $failures | ForEach-Object { Write-Host "  $($_.Path): $($_.Error)" -ForegroundColor Yellow }
    }

    $configs | ConvertTo-Json -Depth 6 | Set-Content -Path $ConfigOutputPath -Encoding utf8NoBOM
    Write-Host "Wrote consolidated config: $ConfigOutputPath" -ForegroundColor Green

    if ($DraftOnly) {
        return [PSCustomObject]@{ Configs = $configs; Failures = $failures }
    }

    $generated = Invoke-FosRestGenerate -ConfigPath $ConfigOutputPath -ModulesRoot $ModulesRoot
    return [PSCustomObject]@{ Configs = $configs; Failures = $failures; Generated = $generated }
}
