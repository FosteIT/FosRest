function Update-FosRestModuleLoader {
    <#
    .SYNOPSIS
        Rewrites an existing module's .psm1 loader to the current template (see
        Get-FosRestModulePsm1Content / New-FosRestModule) without touching its Public/Private
        content — for retrofitting modules that were scaffolded before a loader change.
    .DESCRIPTION
        Only the .psm1 file is replaced; the module's manifest, Public/, and Private/ folders are
        left exactly as they are. Safe to run repeatedly.
    .PARAMETER ModulePath
        Path to the module's versioned folder, e.g. .../PS.Azure.Compute/0.1.0.
    .EXAMPLE
        Update-FosRestModuleLoader -ModulePath .\Modules\PS.Azure.Compute\0.1.0
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]
        [ValidateScript({ Test-Path $_ })]
        [string]$ModulePath
    )

    $moduleDir = Get-Item $ModulePath
    $moduleName = $moduleDir.Parent.Name
    $psm1Path = Join-Path $moduleDir.FullName "$moduleName.psm1"

    if (-not (Test-Path $psm1Path)) {
        throw "No '$moduleName.psm1' found under '$ModulePath' — is this a module's versioned folder?"
    }

    $content = Get-FosRestModulePsm1Content -ModuleName $moduleName
    Set-Content -Path $psm1Path -Value $content -Encoding utf8NoBOM
    Write-Host "Updated loader: $psm1Path" -ForegroundColor Green
}
