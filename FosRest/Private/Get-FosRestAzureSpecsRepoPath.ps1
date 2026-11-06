function Get-FosRestAzureSpecsRepoPath {
    <#
    .SYNOPSIS
        Internal: ensures a local, blobless, depth-1 clone of Azure/azure-rest-api-specs exists
        and returns its path.
    .DESCRIPTION
        Used to enumerate the complete file tree cheaply (~10 MB, no blob content downloaded at
        all) instead of either a full clone (~600+ MB packed) or GitHub's tree API — which
        truncates its response on a repo this large (confirmed: the API's recursive tree call
        silently cut off at 39k of 315k+ files under specification/ alone, so it can't be trusted
        for a complete listing here). `git clone --filter=blob:none --depth 1` gets the real,
        untruncated tree structure of the tip commit without fetching any file content; actual
        file content is still fetched per-file via Resolve-FosRestSpecSource/raw URLs afterward.
    .PARAMETER Refresh
        git fetch + hard-reset to the latest commit even if a clone already exists.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [switch]$Refresh
    )

    $cacheDir = Join-Path (Split-Path -Parent $PSScriptRoot) '.cache'
    New-Item -ItemType Directory -Force -Path $cacheDir | Out-Null
    $repoPath = Join-Path $cacheDir 'azure-rest-api-specs'

    if (-not (Test-Path (Join-Path $repoPath '.git'))) {
        Write-Host "Cloning Azure/azure-rest-api-specs (blobless, depth 1 — file tree only, no content)..." -ForegroundColor Cyan
        git clone --depth 1 --filter=blob:none --no-checkout 'https://github.com/Azure/azure-rest-api-specs.git' $repoPath 2>&1 | Out-Null
        if (-not (Test-Path (Join-Path $repoPath '.git'))) {
            throw "Failed to clone Azure/azure-rest-api-specs into '$repoPath'."
        }
    }
    elseif ($Refresh) {
        Write-Host "Refreshing Azure/azure-rest-api-specs clone..." -ForegroundColor Cyan
        git -C $repoPath fetch --depth 1 origin main 2>&1 | Out-Null
        git -C $repoPath reset --hard origin/main 2>&1 | Out-Null
    }

    return $repoPath
}
