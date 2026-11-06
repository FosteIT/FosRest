function Update-FosRestModuleManifest {
    <#
    .SYNOPSIS
        Refreshes a module's FunctionsToExport from its actual Public/**/*.ps1 contents, using
        the built-in Update-ModuleManifest cmdlet (preserves every other manifest field/comment
        untouched — no hand-rolled re-serialization).
    .DESCRIPTION
        Replaces the "manually rebuild the export list after every generation run" step used
        earlier this session — call this once after writing any new cmdlet files and the
        manifest is guaranteed to match what's actually on disk, not what was true last time
        someone remembered to update it by hand. Matches every `function X {` occurrence per
        file, not just the first — needed because a module can have several functions bundled
        into one physical file (e.g. Invoke-FosRestGenerate -SingleFile), not just the usual
        one-function-per-file convention.
    .PARAMETER ModulePath
        Path to the module's versioned folder (the one directly containing its .psd1/.psm1 and
        Public/Private folders).
    #>
    [CmdletBinding()]
    [OutputType([string[]])]
    param(
        [Parameter(Mandatory)]
        [ValidateScript({ Test-Path $_ })]
        [string]$ModulePath
    )

    $psd1 = Get-ChildItem -Path $ModulePath -Filter '*.psd1' | Select-Object -First 1
    if (-not $psd1) { throw "No .psd1 found in '$ModulePath'." }

    $publicDir = Join-Path $ModulePath 'Public'
    $funcs = @()
    if (Test-Path $publicDir) {
        $funcs = @(Get-ChildItem -Path $publicDir -Recurse -Filter '*.ps1' | ForEach-Object {
            [regex]::Matches((Get-Content $_.FullName -Raw), 'function\s+([A-Za-z0-9\-]+)\s*\{') | ForEach-Object { $_.Groups[1].Value }
        } | Sort-Object -Unique)
    }

    # Update-ModuleManifest requires at least one entry, or an explicit @() — both are valid, but
    # passing an empty array via -FunctionsToExport still works fine (module simply exports nothing yet).
    Update-ModuleManifest -Path $psd1.FullName -FunctionsToExport $funcs

    Write-Host "Refreshed $($psd1.Name): $($funcs.Count) function(s) exported." -ForegroundColor Green
    return $funcs
}
