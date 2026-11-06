function Resolve-FosRestSpecSource {
    <#
    .SYNOPSIS
        Internal: resolves a spec source (local file path or http(s) URL) to a local file path,
        downloading and caching remote specs so repeated runs don't re-fetch.
    .PARAMETER Spec
        A local file path or an http(s) URL to an OpenAPI YAML/JSON document.
    .PARAMETER Force
        Re-download even if a cached copy already exists.
    .PARAMETER CacheDir
        Where to cache a downloaded spec. Defaults to FosRest's own shared, hash-named cache
        (FosRest/.cache/ in this repository) — a per-module build.ps1 can pass its own ./api-docs/
        folder instead, making the cached copy dual-purpose: a real cache (repeated debugging runs
        don't re-fetch unless -Force/-Update is passed) AND a plain, readable file sitting right
        next to the module for manual reference — one file serves both, not a separate copy step.
    .PARAMETER FileName
        The file name to cache under, inside -CacheDir. Only meaningful together with -CacheDir —
        without it, the default hash-prefixed name (needed to avoid collisions in the shared cache,
        where many different URLs can share the same bare file name — e.g. Azure's per-service
        specs are almost all literally named 'resources.json' at different paths) is used instead.
        A caller supplying its own -CacheDir usually already knows a naturally unique name to give.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)]
        [string]$Spec,

        [switch]$Force,

        [string]$CacheDir,
        [string]$FileName
    )

    if ($Spec -notmatch '^https?://') {
        if (-not (Test-Path $Spec)) { throw "Spec file not found: '$Spec'" }
        return (Resolve-Path $Spec).Path
    }

    if (-not $CacheDir) { $CacheDir = Join-Path (Split-Path -Parent $PSScriptRoot) '.cache' }
    New-Item -ItemType Directory -Force -Path $CacheDir | Out-Null

    if ($FileName) {
        $cachedPath = Join-Path $CacheDir $FileName
    }
    else {
        $uri = [System.Uri]$Spec
        $bareFileName = [System.IO.Path]::GetFileName($uri.LocalPath)
        if ([string]::IsNullOrWhiteSpace($bareFileName)) { $bareFileName = 'spec.yaml' }
        $hash = [System.BitConverter]::ToString(
            [System.Security.Cryptography.MD5]::Create().ComputeHash([System.Text.Encoding]::UTF8.GetBytes($Spec))
        ).Replace('-', '').Substring(0, 8)
        $cachedPath = Join-Path $CacheDir "$hash-$bareFileName"
    }

    if ((Test-Path $cachedPath) -and -not $Force) {
        Write-Verbose "Using cached spec: $cachedPath"
        return $cachedPath
    }

    Write-Host "Downloading spec from $Spec ..." -ForegroundColor Cyan
    Invoke-WebRequest -Uri $Spec -OutFile $cachedPath -ErrorAction Stop
    Write-Host "Cached at: $cachedPath" -ForegroundColor Green
    return $cachedPath
}
