function Invoke-FosRestODataBulkGenerate {
    <#
    .SYNOPSIS
        Drafts ResourceConfig entries for every entity set in a parsed OData v4 $metadata
        document in one pass, writes the consolidated config to disk, and (unless -DraftOnly)
        runs Invoke-FosRestGenerate against it. The OData counterpart of
        Invoke-FosRestBulkGenerate, for APIs (like Business Central) that expose OData
        $metadata instead of an OpenAPI spec.
    .DESCRIPTION
        Unlike the OpenAPI path (which re-scans the spec file per candidate via
        New-FosRestConfigDraft), $metadata is parsed once up front (ConvertFrom-FosRestODataMetadata)
        into an in-memory EntityTypes/EntitySets structure, so every entity set's config is built
        directly from that structure here — no per-resource re-parsing step is needed.

        Verbs are derived from each EntitySet's Insertable/Updatable/Deletable capabilities (from
        Org.OData.Capabilities.V1 annotations, defaulting to all-true per the OData v4 convention
        — see ConvertFrom-FosRestODataMetadata). The item path's key literal is quoted or bare
        depending on the key property's declared Edm type (Edm.String etc. -> quoted
        'companies(\'{Id}\')'; Edm.Guid/numeric -> bare 'companies({Id})'), decided once here at
        draft time rather than needing a runtime key-literal-formatting helper.

        Any property literally named `displayName` is marked RequiredForNew, same heuristic as
        the OpenAPI path. Every other property defaults to optional/settable.
    .PARAMETER Metadata
        Parsed $metadata (see ConvertFrom-FosRestODataMetadata / Resolve-FosRestODataMetadata).
    .PARAMETER ModulesRoot
        Root folder containing the target module's versioned folder (passed through to
        Invoke-FosRestGenerate).
    .PARAMETER Module
        Target module name, e.g. 'PS.BusinessCentral'.
    .PARAMETER Engine
        Target engine name for Invoke-FosRestRequest. Also used as the noun prefix segment.
    .PARAMETER Prefix
        Cmdlet prefix. Defaults to 'PS'.
    .PARAMETER RequestFunction
        Engine request function name. Defaults to 'Invoke-FosRestRequest'.
    .PARAMETER UriFunction
        Engine URI-builder function name. Defaults to 'New-FosRestUri'.
    .PARAMETER ApiVersion
        Default API version for generated cmdlets (only meaningful if the engine's
        ApiVersionMode isn't 'None' — Business Central-style APIs usually bake the version into
        the registered BaseUrl instead).
    .PARAMETER RequireInsertable
        Only include entity sets that support POST (i.e. skip read-only ones) — no New cmdlet
        would be generated for them anyway.
    .PARAMETER ConfigOutputPath
        Where to write the consolidated ResourceConfig JSON. Required.
    .PARAMETER DraftOnly
        Write the consolidated config but don't call Invoke-FosRestGenerate — inspect/edit the
        JSON by hand first, then call Invoke-FosRestGenerate separately.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]
        [PSCustomObject]$Metadata,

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

        [switch]$RequireInsertable,

        [Parameter(Mandatory)]
        [string]$ConfigOutputPath,

        [switch]$DraftOnly
    )

    $candidates = $Metadata.EntitySets | Where-Object { -not $RequireInsertable -or $_.Insertable }

    Write-Host "Found $($Metadata.EntitySets.Count) entity sets; $($candidates.Count) candidates after filtering." -ForegroundColor Cyan

    $configs = [System.Collections.Generic.List[PSCustomObject]]::new()
    $failures = [System.Collections.Generic.List[PSCustomObject]]::new()

    foreach ($set in $candidates) {
        try {
            $entityType = $Metadata.EntityTypes[$set.EntityTypeName]
            if (-not $entityType) { throw "No matching EntityType '$($set.EntityTypeName)' found for EntitySet '$($set.Name)'." }
            if (-not $entityType.KeyProperty) { throw "EntityType '$($set.EntityTypeName)' has no <Key> — cannot derive an item path." }

            $keyProp = $entityType.Properties | Where-Object { $_.Name -eq $entityType.KeyProperty } | Select-Object -First 1
            $idParamName = ConvertTo-FosRestPascalCase -Value $entityType.KeyProperty
            $keyIsQuoted = $keyProp -and $keyProp.Type -and $keyProp.Type -notmatch '^Edm\.(Guid|Int16|Int32|Int64|Byte|SByte|Decimal|Double|Single|Boolean)$'
            $keyLiteral = if ($keyIsQuoted) { "'{$idParamName}'" } else { "{$idParamName}" }

            $singular = ConvertTo-FosRestSingularNoun -Plural $set.Name
            $noun = "$Engine$(ConvertTo-FosRestPascalCase -Value $singular)"
            $area = "API/$(ConvertTo-FosRestPascalCase -Value $singular)"

            $properties = $entityType.Properties | Where-Object { $_.Name -ne $entityType.KeyProperty } | ForEach-Object {
                $psType = if ($_.Type -match '^Edm\.Boolean$') { 'bool' }
                elseif ($_.Type -match '^Edm\.(Int16|Int32|Int64|Byte|SByte)$') { 'int' }
                elseif ($_.Type -match '^Edm\.(Decimal|Double|Single)$') { 'decimal' }
                elseif ($_.Type -match '^Edm\.') { 'string' }
                else { 'hashtable' }

                $paramName = ConvertTo-FosRestPascalCase -Value $_.Name
                [PSCustomObject][ordered]@{
                    jsonName       = $_.Name
                    param          = $paramName
                    type           = $psType
                    requiredForNew = ($_.Name -eq 'displayName')
                    excludeFromSet = $false
                }
            }
            # Drop any property whose derived param name collides with the path's own IdParam.
            $properties = @($properties | Where-Object { $_.param -ne $idParamName })

            $verbs = [System.Collections.Generic.List[string]]::new()
            $verbs.Add('Get')
            if ($set.Insertable) { $verbs.Add('New') }
            if ($set.Updatable) { $verbs.Add('Set') }
            if ($set.Deletable) { $verbs.Add('Remove') }

            $draft = [ordered]@{
                module               = $Module
                engine               = $Engine
                area                 = $area
                noun                 = $noun
                resourcePathTemplate = "$($set.Name)($keyLiteral)"
                listPathTemplate     = $set.Name
                idParam              = $idParamName
                apiVersion           = $ApiVersion
                verbs                = @($verbs)
                createVerb           = 'Post'
                updateVerb           = 'Patch'
                properties           = @($properties)
                prefix               = $Prefix
                requestFunction      = $RequestFunction
                uriFunction          = $UriFunction
            }

            $configs.Add([PSCustomObject]$draft)
        }
        catch {
            $failures.Add([PSCustomObject]@{ EntitySet = $set.Name; Error = $_.Exception.Message })
        }
    }

    Write-Host "Drafted $($configs.Count) resource configs; $($failures.Count) failures." -ForegroundColor Cyan
    if ($failures.Count -gt 0) {
        Write-Host "Failures:" -ForegroundColor Yellow
        $failures | ForEach-Object { Write-Host "  $($_.EntitySet): $($_.Error)" -ForegroundColor Yellow }
    }

    $configs | ConvertTo-Json -Depth 6 | Set-Content -Path $ConfigOutputPath -Encoding utf8NoBOM
    Write-Host "Wrote consolidated config: $ConfigOutputPath" -ForegroundColor Green

    if ($DraftOnly) {
        return [PSCustomObject]@{ Configs = $configs; Failures = $failures }
    }

    $generated = Invoke-FosRestGenerate -ConfigPath $ConfigOutputPath -ModulesRoot $ModulesRoot
    return [PSCustomObject]@{ Configs = $configs; Failures = $failures; Generated = $generated }
}
