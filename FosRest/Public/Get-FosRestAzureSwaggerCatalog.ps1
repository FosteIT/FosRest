function Get-FosRestAzureSwaggerCatalog {
    <#
    .SYNOPSIS
        Lists every Azure resource-manager Swagger 2.0 spec file in Azure/azure-rest-api-specs,
        collapsed to the latest stable (or preview, if no stable exists) version per resource
        area — a browsable answer to "where's the spec for X" without hand-navigating GitHub.
    .DESCRIPTION
        Backed by a local, blobless, depth-1 clone (see Get-FosRestAzureSpecsRepoPath) — ~10 MB
        and a couple seconds, vs. a full clone (~600+ MB) or GitHub's tree API (which truncates on
        a repo this large: confirmed the API only returned 39k of 315k+ files under
        specification/). No spec file content is downloaded by this cmdlet — only the file tree.
        Feed a row's -RawUrl into Resolve-FosRestSpecSource / New-FosRestSwaggerConfigDraft to
        actually fetch and use one.

        "Resource area" = one spec file's directory with its stable/preview/<version> segment
        removed, so e.g. Microsoft.Resources' resources.json, deployments.json, links.json etc.
        are each their own row, and only the newest version of each is returned (preferring stable
        over preview) — the same "pick one pinned version, not everything" approach
        azure-powershell itself uses per module.
    .PARAMETER Service
        Filter to service folder name(s), e.g. 'resources', 'compute', 'storage' — wildcards
        allowed. Matches the first path segment under specification/.
    .PARAMETER Refresh
        Re-fetch the latest commit of azure-rest-api-specs even if already cloned locally.
    .EXAMPLE
        Get-FosRestAzureSwaggerCatalog -Service resources | Format-Table
    .EXAMPLE
        Get-FosRestAzureSwaggerCatalog -Service compute | Where-Object File -like '*Compute.json' |
            New-FosRestSwaggerConfigDraft -ItemPath '...' -Module PS.Azure.Compute -Engine Azure -Area API/X -Noun AzureX -IdParam x
    #>
    [CmdletBinding()]
    [OutputType([PSCustomObject])]
    param(
        [string[]]$Service,
        [switch]$Refresh
    )

    $repoPath = Get-FosRestAzureSpecsRepoPath -Refresh:$Refresh
    $allPaths = git -C $repoPath ls-tree -r --name-only HEAD -- specification

    $specFiles = $allPaths | Where-Object {
        $_ -match '^specification/.+/resource-manager/.+/(stable|preview)/[^/]+/[^/]+\.json$' -and
        $_ -notmatch '/examples/'
    }

    $parsed = foreach ($p in $specFiles) {
        if ($p -match '^specification/(?<service>[^/]+)/resource-manager/(?<namespace>[^/]+)/(?:.+/)?(?<stability>stable|preview)/(?<version>[^/]+)/(?<file>[^/]+)$') {
            if ($Service -and ($Service | Where-Object { $Matches.service -like $_ }).Count -eq 0) { continue }
            [PSCustomObject]@{
                Service   = $Matches.service
                Namespace = $Matches.namespace
                Stability = $Matches.stability
                Version   = $Matches.version
                File      = $Matches.file
                Path      = $p
                RawUrl    = "https://raw.githubusercontent.com/Azure/azure-rest-api-specs/main/$p"
                GroupKey  = ($p -replace '/(stable|preview)/[^/]+/', '/')
            }
        }
    }

    $parsed | Group-Object GroupKey | ForEach-Object {
        $g = $_.Group
        $stableOnes = $g | Where-Object Stability -eq 'stable'
        $pick = if ($stableOnes) { $stableOnes | Sort-Object Version -Descending | Select-Object -First 1 }
        else { $g | Sort-Object Version -Descending | Select-Object -First 1 }
        $pick.PSObject.Properties.Remove('GroupKey')
        $pick
    } | Sort-Object Service, Namespace, File
}
