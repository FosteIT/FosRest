function New-FosRestConfigDraft {
    <#
    .SYNOPSIS
        Reads a resource's real definition out of a Microsoft OpenAPI spec (Graph, or any other
        spec with the same YAML shape) and drafts a ResourceConfig entry for it — the authoring
        aid FosRest actually provides, since it does not crawl/generate from the spec fully
        automatically (see Invoke-FosRestGenerate's help for why).

    .DESCRIPTION
        This is a DRAFT, not a finished config: it correctly extracts property names/types from
        the request-body schema and which HTTP verbs the item path supports, but it deliberately
        leaves every property's RequiredForNew/ExcludeFromSet as $false and includes array/object
        properties as-is (type 'hashtable') for you to review — the schema's own `required:`
        list is usually just internal discriminator fields, not reliable business-required-ness,
        and "should Set silently omit this field" (like accountEnabled on users) is always a
        judgment call, not something derivable from the spec.

        Review externalDocs.url in the raw path/schema output (-ShowRaw) against the real Learn
        docs before treating a draft as ready to feed into Invoke-FosRestGenerate.

    .PARAMETER SpecPath
        Path to the OpenAPI YAML file.
    .PARAMETER ItemPath
        The single-resource path key, e.g. '/directory/administrativeUnits/{administrativeUnit-id}'.
    .PARAMETER ListPath
        The collection path key, e.g. '/directory/administrativeUnits'. Used to detect whether
        New (POST) is supported and to build the Get cmdlet's List-mode resource path.
    .PARAMETER Module
        Target module name, e.g. 'PS.Graph'.
    .PARAMETER Engine
        Target engine name for Invoke-FosRequest, e.g. 'Graph'.
    .PARAMETER Area
        Target subfolder under the module's Public/ folder, e.g. 'API/AdministrativeUnits'.
    .PARAMETER Noun
        Cmdlet noun suffix, e.g. 'GraphAdministrativeUnit' (-> Get-FosGraphAdministrativeUnit).
    .PARAMETER IdParam
        Name of the id path parameter as it appears in the path template, e.g.
        'administrativeUnit-id'. FosRest path-param placeholders are PascalCase PowerShell
        identifiers, so this gets normalized automatically (administrativeUnit-id -> Id, or pass
        -IdParamOverride to name it explicitly).
    .PARAMETER ShowRaw
        Also return the raw extracted path/schema YAML blocks alongside the draft, so you can
        check externalDocs links and anything the parser might have missed.
    #>
    [CmdletBinding()]
    [OutputType([PSCustomObject])]
    param(
        [Parameter(Mandatory)]
        [ValidateScript({ Test-Path $_ })]
        [string]$SpecPath,

        [Parameter(Mandatory)]
        [string]$ItemPath,

        [Parameter()]
        [string]$ListPath,

        [Parameter(Mandatory)]
        [string]$Module,

        [Parameter(Mandatory)]
        [string]$Engine,

        [Parameter(Mandatory)]
        [string]$Area,

        [Parameter(Mandatory)]
        [string]$Noun,

        [Parameter(Mandatory)]
        [string]$IdParam,

        [Parameter()]
        [string]$IdParamOverride,

        [switch]$ShowRaw
    )

    $itemBlock = Get-FosRestOpenApiPathBlock -SpecPath $SpecPath -Path $ItemPath
    $listBlock = if ($ListPath) { Get-FosRestOpenApiPathBlock -SpecPath $SpecPath -Path $ListPath } else { $null }

    $verbs = [System.Collections.Generic.List[string]]::new()
    $verbs.Add('Get')
    if ($listBlock -match '(?m)^\s{4}post:\s*$') { $verbs.Add('New') }
    if ($itemBlock -match '(?m)^\s{4}patch:\s*$') { $verbs.Add('Set') }
    if ($itemBlock -match '(?m)^\s{4}delete:\s*$') { $verbs.Add('Remove') }

    # Find the requestBody schema $ref — prefer the patch operation's (Set body is usually a
    # subset-shaped view of the same type), falling back to the list block's post operation.
    $schemaName = $null
    foreach ($candidate in @($itemBlock, $listBlock)) {
        if (-not $candidate) { continue }
        if ($candidate -match "requestBody:[\s\S]*?\`$ref: '#/components/schemas/([\w\.]+)'") {
            $schemaName = $Matches[1]
            break
        }
    }

    $properties = @()
    if ($schemaName) {
        $schemaBlock = Get-FosRestOpenApiSchemaBlock -SpecPath $SpecPath -SchemaName $schemaName
        $rawProps = ConvertFrom-FosRestOpenApiSchemaBlock -SchemaBlock $schemaBlock
        $properties = $rawProps | Where-Object { $_.Name -ne '@odata.type' } | ForEach-Object {
            $psType = switch ($_.Type) {
                'boolean' { 'bool' }
                'array'   { 'hashtable' }
                'object'  { 'hashtable' }
                default   { 'string' }
            }
            $paramName = ConvertTo-FosRestPascalCase -Value $_.Name
            [PSCustomObject][ordered]@{
                jsonName       = $_.Name
                param          = $paramName
                type           = $psType
                requiredForNew = $false
                excludeFromSet = $false
                _description   = $_.Description
            }
        }
    }
    else {
        Write-Warning "No requestBody schema `$ref found for '$ItemPath' — New/Set property list left empty; fill in manually."
    }

    $idParamName = if ($IdParamOverride) { $IdParamOverride } else {
        ($IdParam -replace '-id$', '' -replace '^[a-z]', { $_.Value.ToUpper() }) + 'Id'
    }
    $resourcePathTemplate = $ItemPath -replace [regex]::Escape("{$IdParam}"), "{$idParamName}"
    $listPathTemplate = if ($ListPath) { $ListPath } else { $resourcePathTemplate -replace "/\{$idParamName\}$", '' }

    $draft = [ordered]@{
        module               = $Module
        engine               = $Engine
        area                 = $Area
        noun                 = $Noun
        resourcePathTemplate = $resourcePathTemplate
        listPathTemplate     = $listPathTemplate
        idParam              = $idParamName
        apiVersion           = 'v1.0'
        verbs                = @($verbs)
        createVerb           = 'Post'
        updateVerb            = 'Patch'
        properties           = @($properties)
    }

    $result = [PSCustomObject]@{ Draft = [PSCustomObject]$draft; SchemaName = $schemaName }
    if ($ShowRaw) {
        $result | Add-Member -NotePropertyName ItemPathBlock -NotePropertyValue $itemBlock
        $result | Add-Member -NotePropertyName ListPathBlock -NotePropertyValue $listBlock
    }
    return $result
}
