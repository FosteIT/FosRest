function New-FosRestSwaggerConfigDraft {
    <#
    .SYNOPSIS
        Reads a resource's real definition out of a Swagger 2.0 spec (Azure's REST API spec
        format — see azure-rest-api-specs) and drafts a ResourceConfig entry for it. The Swagger
        counterpart of New-FosRestConfigDraft.
    .DESCRIPTION
        This is a DRAFT, not a finished config — same caveats as New-FosRestConfigDraft: review
        before feeding into Invoke-FosRestGenerate. Two things this parser resolves automatically
        that the OpenAPI path leaves to manual review:

        - Read-only properties (Swagger's explicit `readOnly: true`) are excluded automatically —
          a reliable, machine-checkable signal Swagger provides that OpenAPI's spec doesn't (its
          `required:` list isn't a reliable required-ness signal either way, per
          ConvertFrom-FosRestOpenApiSchemaBlock's own notes).
        - A body property that is itself a nested object reference (e.g. ARM's own
          `properties: { $ref: '#/definitions/<Resource>Properties' }` envelope, which is where
          most of a real Azure resource's actually-settable fields live) is skipped with a
          warning, not silently dropped — FosRest's flat JSON-body templates
          (New-FosRestNewCmdletText/New-FosRestSetCmdletText) don't support nested property paths
          yet, so a resource with meaningful nested properties will need those added by hand
          after generation, or the templates extended first. Base-type fields reached only via an
          external-file `allOf` (ARM's common-types TrackedResource: id/name/type/location/tags)
          are skipped the same way OpenAPI's allOf-inherited base schemas are — not resolved
          automatically (see Resolve-FosRestSwaggerRef).

        Azure's create convention is PUT to the item path (caller supplies the resource name), not
        POST to the collection — -Convention 'Arm' (the default) always sets createVerb 'Put',
        matching New-FosRestNewCmdletText's existing Azure-shaped branch. -Convention 'Rest'
        covers ordinary REST APIs that create via POST to the collection and update via PUT to
        the item instead (e.g. Fortinet's FortiOS CMDB docs) - see -Convention below.
    .PARAMETER SwaggerPath
        Local path to a Swagger 2.0 JSON file (see Resolve-FosRestSpecSource to download one).
        Required unless -Document is given instead.
    .PARAMETER Document
        An already-parsed spec (see Get-FosRestSwaggerDocument), to skip re-parsing -SwaggerPath
        from disk. Matters a lot for a single-file, whole-API-surface spec (Cloudflare's ~24MB
        openapi.json, Meraki's own spec) called once per RESOURCE across a build - confirmed live:
        each parse of Cloudflare's spec takes ~3 seconds, and a full build calls this once per
        candidate (514 of them) - re-parsing from -SwaggerPath every time cost ~25 CPU-minutes of
        pure, redundant JSON parsing (spread across parallel workers, but still real wall-clock
        time and a large chunk of the peak memory a full build was observed using - many
        independent full-document object graphs alive across worker threads at once, not one
        shared reference). ForEach-Object -Parallel workers in the SAME process share the exact
        object underneath a `$using:` capture (confirmed live via reference-equality, not a deep
        clone) - so a caller that already parsed the spec once (e.g. its own build.ps1's Phase 1)
        can pass that same object into every parallel Phase-3 worker via -Document $using:doc
        instead of -SwaggerPath, cutting N parses down to 1 for the whole build.
    .PARAMETER ItemPath
        The single-resource path key exactly as it appears in the spec's `paths`, e.g.
        '/subscriptions/{subscriptionId}/resourcegroups/{resourceGroupName}'. Omit for a
        "list-only" resource that has no item-level GET-by-id at all (confirmed real: FortiZTP's
        reconstructed 'GET /accounts', see Get-FosRestSwaggerTopLevelPaths) - -ListPath becomes
        required instead, and the draft comes back Get-only (no New/Set/Remove, no id, no body
        schema - there's no item path to target them at).
    .PARAMETER ListPath
        The collection path key, e.g. '/subscriptions/{subscriptionId}/resourcegroups'. Required
        when -ItemPath is omitted (list-only mode).
    .PARAMETER Module
        Target module name, e.g. 'PS.Azure.Resources'.
    .PARAMETER Engine
        Target engine name for Invoke-FosRestRequest, e.g. 'Azure'.
    .PARAMETER Area
        Target subfolder under the module's Public/ folder, e.g. 'API/ResourceGroups'.
    .PARAMETER Noun
        Cmdlet noun suffix, e.g. 'AzureResourceGroup' (-> Get-PSAzureResourceGroup).
    .PARAMETER IdParam
        Name of the id path parameter as it appears in the path template, e.g.
        'resourceGroupName'. Every other '{token}' in the path (e.g. 'subscriptionId') becomes its
        own required, PascalCased path parameter automatically.
    .PARAMETER IdParamOverride
        Explicit PascalCase name for the id parameter, if the mechanical PascalCasing of -IdParam
        isn't what you want.
    .PARAMETER ApiVersion
        Default -APIVersion baked into the generated cmdlets, e.g. '2025-04-01' — the actual
        stable api-version folder this spec came from. The 'Azure' engine requires -APIVersion on
        every call (ApiVersionRequired, no engine-level default), so set this to whatever this
        spec's api-version is.
    .PARAMETER ShowRaw
        Also return the raw item/list path operation objects alongside the draft.
    .PARAMETER ServerVariableParams
        Names of OpenAPI 3.x `servers[0].variables` entries that should NOT be baked into the
        resolved base path using their spec-declared `default` — instead left as a literal
        '{name}' token, which flows through into resourcePathTemplate/listPathTemplate below and
        gets picked up by the existing generic "every {token} becomes its own required,
        PascalCased cmdlet parameter" handling (same mechanism a real path placeholder like
        {siteId} already goes through). Use this for a server variable that is actually a
        per-deployment identifier the caller must supply (e.g. UniFi's '{consoleId}' — the spec's
        'default' is just a documentation example, not a genuine constant), as opposed to a
        variable that really is the same for every caller (e.g. Meraki's '{basePath}' -> 'api/v1'
        — the default substitution below is correct and desired for that case, which is why this
        isn't the default behavior for every variable).
    .PARAMETER Convention
        'Arm' (default): Azure's convention - create via PUT to the item path (New verb requires
        itemOps.put; caller-supplied id), update via PATCH to the item path (Set verb requires
        itemOps.patch). Preserves this function's original behavior exactly.
        'Rest': ordinary REST - create via POST to the collection path (New verb requires
        listOps.post; server-assigned id, -ListPath must be supplied), update via PUT to the item
        path (Set verb requires itemOps.put). Matches FortiOS's CMDB API and most non-ARM Swagger
        2.0 APIs. Either way, the request-body schema is resolved from whichever of PUT/POST/PATCH
        actually has one (see Get-FosRestSwaggerBodySchema) - both '$ref' and inline schemas are
        supported regardless of -Convention.
    #>
    [CmdletBinding()]
    [OutputType([PSCustomObject])]
    param(
        [Parameter()]
        [string]$SwaggerPath,

        [Parameter()]
        [PSCustomObject]$Document,

        [Parameter()]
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

        [Parameter()]
        [string]$IdParam,

        [Parameter()]
        [string]$IdParamOverride,

        [Parameter()]
        [string]$ApiVersion,

        [ValidateSet('Arm', 'Rest')]
        [string]$Convention = 'Arm',

        [string[]]$ServerVariableParams = @(),

        [switch]$ShowRaw
    )

    if (-not $Document -and -not $SwaggerPath) { throw "Either -SwaggerPath or -Document must be given." }
    $doc = if ($Document) { $Document } else { Get-FosRestSwaggerDocument -SwaggerPath $SwaggerPath }
    $specLabel = if ($SwaggerPath) { $SwaggerPath } else { '<pre-parsed -Document>' }

    # Swagger 2.0's 'basePath' / OpenAPI 3.x's 'servers[0].url' (e.g. FortiOS's '/api/v2/cmdb',
    # FortiZTP's '/public/api/v2') is otherwise never read anywhere downstream of here - every
    # resourcePathTemplate/listPathTemplate this function produces needs it prepended, or the
    # generated cmdlets build a request path the real API doesn't recognize at all.
    $basePath = if ($doc.basePath) { $doc.basePath.TrimEnd('/') }
                elseif ($doc.servers -and $doc.servers[0].url) {
                    $serverUrl = $doc.servers[0].url
                    # OpenAPI 3.x allows a templated servers[0].url with '{variable}' placeholders
                    # and a sibling 'variables' map of defaults (confirmed real, not hypothetical -
                    # Meraki's own spec declares 'https://api.meraki.com/{basePath}' with
                    # variables.basePath.default = 'api/v1'). Left unresolved, the literal
                    # '{basePath}' token flows straight through into resourcePathTemplate/
                    # listPathTemplate below and gets picked up by the generic "every {token} in the
                    # path becomes its own required cmdlet parameter" handling further down - a
                    # bogus mandatory -BasePath parameter with no documented value a caller could
                    # ever know to pass. Substituting each variable's declared default here (same
                    # value Register-FosRestEngine's -BaseUrl is expected to be manually set to for
                    # this kind of API) avoids that entirely.
                    if ($doc.servers[0].variables) {
                        foreach ($varProp in $doc.servers[0].variables.PSObject.Properties) {
                            # -ServerVariableParams opts a variable OUT of default-substitution —
                            # it's actually a per-deployment identifier (e.g. UniFi's consoleId),
                            # not a genuine constant like Meraki's basePath. Left as a literal
                            # '{name}' token here, it's picked up by the same generic per-token
                            # parameterization every real path placeholder already goes through,
                            # further down this function.
                            if ($varProp.Name -in $ServerVariableParams) { continue }

                            $varDefault = $varProp.Value.default
                            if ($null -ne $varDefault) {
                                $serverUrl = $serverUrl -replace [regex]::Escape("{$($varProp.Name)}"), $varDefault
                            }
                        }
                    }
                    $serverUrl.TrimEnd('/')
                }
                else { '' }

    if (-not $ItemPath) {
        # List-only resource: no item path to target New/Set/Remove or an id at, so there's
        # nothing more to draft than "call GET on this collection". See Get-FosRestSwaggerTopLevelPaths
        # for how these candidates get discovered.
        if (-not $ListPath) { throw "Either -ItemPath or -ListPath is required." }
        $listOnlyOps = $doc.paths.$ListPath
        if (-not $listOnlyOps) { throw "Path '$ListPath' not found in '$specLabel'." }

        $draft = [ordered]@{
            module               = $Module
            engine               = $Engine
            area                 = $Area
            noun                 = $Noun
            resourcePathTemplate = $null
            listPathTemplate     = "$basePath$ListPath"
            idParam              = $null
            apiVersion           = $ApiVersion
            verbs                = @('Get')
            createVerb           = $null
            updateVerb           = $null
            properties           = @()
        }

        $listOnlyResult = [PSCustomObject]@{ Draft = [PSCustomObject]$draft; SchemaName = $null }
        if ($ShowRaw) {
            $listOnlyResult | Add-Member -NotePropertyName ItemPathOperations -NotePropertyValue $null
            $listOnlyResult | Add-Member -NotePropertyName ListPathOperations -NotePropertyValue $listOnlyOps
        }
        return $listOnlyResult
    }

    if (-not $IdParam) { throw "-IdParam is required when -ItemPath is given." }

    $itemOps = $doc.paths.$ItemPath
    if (-not $itemOps) { throw "Path '$ItemPath' not found in '$specLabel'." }
    $listOps = if ($ListPath) { $doc.paths.$ListPath } else { $null }

    $verbs = [System.Collections.Generic.List[string]]::new()
    $verbs.Add('Get')

    if ($Convention -eq 'Rest') {
        if ($listOps.post) { $verbs.Add('New') }
        elseif ($ListPath) { Write-Verbose "'$ListPath' has no POST - no New cmdlet for '$ItemPath'." }
        else { Write-Warning "-Convention Rest needs -ListPath to detect a create operation (POST) - no New cmdlet will be generated for '$ItemPath'." }

        # Prefer PUT when present (FortiOS's real shape, what -Convention Rest was originally
        # written for), but fall back to PATCH when it's the only update verb the item path has -
        # confirmed real and common (e.g. Cloudflare's REST API updates almost everything via
        # PATCH, never PUT). Without this fallback, an item path with PATCH but no PUT silently
        # got NO Set cmdlet at all under this convention.
        if ($itemOps.put) {
            $verbs.Add('Set')
            $updateVerb = 'Put'
        }
        elseif ($itemOps.patch) {
            $verbs.Add('Set')
            $updateVerb = 'Patch'
        }
        else {
            $updateVerb = 'Put'
        }
        $createVerb = 'Post'
        $bodyCandidates = @($itemOps.put, $listOps.post, $itemOps.patch)
    }
    else {
        if ($itemOps.put) { $verbs.Add('New') }
        if ($itemOps.patch) { $verbs.Add('Set') }
        $createVerb = 'Put'
        $updateVerb = 'Patch'
        $bodyCandidates = @($itemOps.put, $itemOps.patch, $listOps.post)
    }
    if ($itemOps.delete) { $verbs.Add('Remove') }

    $bodySchemaResult = Get-FosRestSwaggerBodySchema -Document $doc -Operations $bodyCandidates
    $schemaName = $bodySchemaResult.RefName

    $properties = @()
    if ($bodySchemaResult) {
        $resolvedSchema = $bodySchemaResult.Schema

        # Shared with New-FosRestJsonRpcConfigDraft - see Get-FosRestSwaggerProperties for the
        # read-only/nested-$ref filtering and case-insensitive collision handling.
        $reservedParamNames = @('APIVersion', 'Select', 'Expand', 'Filter', 'PageSize', 'OrderBy')
        $properties = @(Get-FosRestSwaggerProperties -ResolvedSchema $resolvedSchema -SchemaName $schemaName -ReservedParamNames $reservedParamNames -Document $doc)

        if ($resolvedSchema.allOf) {
            Write-Verbose "'$schemaName' also inherits via allOf from an external base schema (ARM common-types) — base fields like id/name/type/location/tags aren't included; add them by hand if this resource needs them settable."
        }
    }
    else {
        Write-Warning "No resolvable body schema found for '$ItemPath' (checked PUT/POST/PATCH per -Convention $Convention) — New/Set property list left empty; fill in manually."
    }

    $idParamName = if ($IdParamOverride) { $IdParamOverride } else {
        ConvertTo-FosRestPascalCase -Value $IdParam
    }
    $resourcePathTemplate = "$basePath$($ItemPath -replace [regex]::Escape("{$IdParam}"), "{$idParamName}")"
    $listPathTemplate = if ($ListPath) { "$basePath$ListPath" } else { $resourcePathTemplate -replace "/\{$idParamName\}$", '' }

    # Every other {token} in the path (e.g. {subscriptionId}) becomes its own required,
    # PascalCased path param — Get-FosRestPathParams/ConvertTo-FosRestInterpolatedPath work purely
    # off the path string's {token} placeholders, regardless of how (or whether) the Swagger
    # operation itself declares them in its parameters array.
    foreach ($token in (Get-FosRestPathParams -Template $resourcePathTemplate)) {
        if ($token -eq $idParamName) { continue }
        $pascal = ConvertTo-FosRestPascalCase -Value $token
        if ($pascal -cne $token) {
            $resourcePathTemplate = $resourcePathTemplate -replace [regex]::Escape("{$token}"), "{$pascal}"
            $listPathTemplate = $listPathTemplate -replace [regex]::Escape("{$token}"), "{$pascal}"
        }
    }

    # Drop any body property whose derived param name collides with one of the item path's own
    # params (e.g. a resource that has its own 'subscriptionId' body property, distinct from the
    # path-level scoping token, or the id itself once it's a URL param) — generating both
    # produces a "duplicate parameter" syntax error. This is the correct property list for Set
    # (and for New under -Convention Arm, which also targets the item path).
    $allPathParams = Get-FosRestPathParams -Template $resourcePathTemplate
    $allProperties = $properties
    $properties = @($allProperties | Where-Object { $_.param -notin $allPathParams })

    # Under -Convention Rest, New targets the *list* path instead, which (unlike the item path)
    # doesn't have the id in the URL at all - so unlike Set, New needs the id back as a required
    # body property (FortiOS et al. require the new object's name/key in the POST body; the
    # server doesn't assign it). excludeFromSet=$true keeps it out of Set's body (which already
    # gets the id via its own mandatory path param instead - including it there too would be a
    # duplicate-parameter error). Only re-added if it doesn't ALSO collide with a genuine
    # list-path param (e.g. an ARM-style scope token present on both item and list paths).
    if ($Convention -eq 'Rest') {
        $listPathParams = Get-FosRestPathParams -Template $listPathTemplate
        $idProperty = $allProperties | Where-Object { $_.param -eq $idParamName -and $_.param -notin $listPathParams } | Select-Object -First 1
        if ($idProperty) {
            $properties += [PSCustomObject][ordered]@{
                jsonName       = $idProperty.jsonName
                param          = $idProperty.param
                type           = $idProperty.type
                requiredForNew = $true
                excludeFromSet = $true
            }
        }
    }

    $draft = [ordered]@{
        module               = $Module
        engine               = $Engine
        area                 = $Area
        noun                 = $Noun
        resourcePathTemplate = $resourcePathTemplate
        listPathTemplate     = $listPathTemplate
        idParam              = $idParamName
        apiVersion           = $ApiVersion
        verbs                = @($verbs)
        createVerb           = $createVerb
        updateVerb           = $updateVerb
        properties           = @($properties)
    }

    $result = [PSCustomObject]@{ Draft = [PSCustomObject]$draft; SchemaName = $schemaName }
    if ($ShowRaw) {
        $result | Add-Member -NotePropertyName ItemPathOperations -NotePropertyValue $itemOps
        $result | Add-Member -NotePropertyName ListPathOperations -NotePropertyValue $listOps
    }
    return $result
}
