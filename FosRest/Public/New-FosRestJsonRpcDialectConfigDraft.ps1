function New-FosRestJsonRpcDialectConfigDraft {
    <#
    .SYNOPSIS
        Inspects a JSON-RPC-via-Swagger spec and drafts a starting dialect config JSON (see
        Get-FosRestJsonRpcDialectConfig) - most of it via real structural detection against the
        spec's own request/response schemas, not guessing. Same "draft, review before use"
        philosophy as New-FosRestSwaggerConfigDraft/New-FosRestJsonRpcConfigDraft.
    .DESCRIPTION
        What's detected automatically, and how:
        - resource: the document's own 'basePath' field (e.g. '/jsonrpc' -> 'jsonrpc').
        - pathMethodPattern: a fixed default ('trailing (word)' suffix, FortiManager's own
          convention) - checked against every 'paths' key and reported as a match ratio; edit it
          if your vendor encodes the method differently.
        - methodVerbMap: every distinct method-suffix token found is matched against a small
          synonym table (get/list/read/fetch -> Get; add/create/insert/post -> New; set/put ->
          Set; delete/remove/destroy -> Remove). Tokens that don't match anything (e.g.
          FortiManager's own 'clone'/'move'/'unset'/'update') are left OUT of the map entirely and
          reported separately - deliberately not guessed, since a wrong verb assignment silently
          generates the wrong cmdlet. 'update' is deliberately NOT a Set synonym even though it
          sounds like one: APIs that have both 'set' and 'update' methods on the same resource
          (FortiManager included) usually mean different things by them (full replace vs. partial
          merge) - auto-mapping 'update' to Set would silently collide with 'set' whenever a
          resource has both, picking whichever happens to iterate last. Add it back to the
          synonym table yourself only after confirming your vendor doesn't have that split.
        - envelope + schemaDataPath: reads one sampled operation's actual request-body schema
          (preferring whichever method mapped to Set, then New) and its 200 response schema.
          methodField is identified by finding the top-level body property whose 'example' equals
          the sampled method token itself (not a name guess); idField is the integer-typed
          sibling; the array-typed sibling with its own nested object is treated as the
          params-wrapper, inside which the string property with a '/'-prefixed example is urlField
          and the remaining ($ref/array/object-shaped) property is dataField. schemaDataPath is
          reconstructed from the actual discovered names (e.g. 'properties.params.items.
          properties.data'), not hardcoded to FortiManager's own naming. The response side is
          detected the same way: the array-typed top-level response property is resultPath; within
          it, the $ref-typed property is resolved (see Resolve-FosRestSwaggerRef) and searched for
          a code-like/message-like sub-property to build statusCodePath/statusMessagePath.
        - identifyingBodyField: 'name' if the sampled data schema has a 'name' property, else
          left $null.
        - successCode: always defaults to 0 (a very common convention) - not detectable from the
          spec itself; verify against real vendor documentation.

        What's NOT auto-filled, on purpose: 'scopes'. Reliably inferring which path-prefix
        clusters represent "the same resource under different scopes" (vs. genuinely different
        resources that happen to share a prefix) needs domain judgment a generic heuristic can't
        safely provide - guessing wrong here would silently generate broken or duplicated cmdlets.
        Instead, the most frequent path-prefix candidates are printed via Write-Host for you to
        review, and the draft ships with one placeholder scope entry to replace by hand.
    .PARAMETER SwaggerPath
        Local path to a JSON-RPC-style Swagger 2.0 JSON file (see Get-FosRestSwaggerDocument).
    .PARAMETER OutputPath
        If given, writes the draft as formatted JSON here (see Get-FosRestJsonRpcDialectConfig for
        the shape it's validated against). Always returned as a PSCustomObject either way.
    #>
    [CmdletBinding()]
    [OutputType([PSCustomObject])]
    param(
        [Parameter(Mandatory)]
        [ValidateScript({ Test-Path $_ })]
        [string]$SwaggerPath,

        [string]$OutputPath
    )

    $doc = Get-FosRestSwaggerDocument -SwaggerPath $SwaggerPath

    $resource = if ($doc.basePath) { $doc.basePath.TrimStart('/') } else { $null }
    if (-not $resource) { Write-Warning "Could not detect 'resource' - the document has no 'basePath'. Fill it in by hand." }

    $pathMethodPattern = '^(.*?)\s*\(([a-zA-Z_-]+)\)\s*$'
    $pathKeys = @($doc.paths.PSObject.Properties.Name)
    $matchedKeys = @($pathKeys | Where-Object { $_ -match $pathMethodPattern })
    if ($pathKeys.Count -eq 0) {
        throw "'$SwaggerPath' has no 'paths' - nothing to draft a dialect config from."
    }
    Write-Host "pathMethodPattern matched $($matchedKeys.Count) of $($pathKeys.Count) path key(s)." -ForegroundColor Cyan
    if ($matchedKeys.Count -eq 0) {
        Write-Warning "The default pathMethodPattern matched nothing - this vendor likely encodes its JSON-RPC method a different way. Every other detection step below depends on it and will be skipped."
    }

    # --- method tokens -> verbs ---
    $methodTokens = [System.Collections.Generic.List[string]]::new()
    $seenTokens = [System.Collections.Generic.HashSet[string]]::new()
    foreach ($key in $matchedKeys) {
        $token = ([regex]::Match($key, $pathMethodPattern)).Groups[2].Value
        if ($seenTokens.Add($token)) { $methodTokens.Add($token) }
    }

    $verbSynonyms = [ordered]@{
        'Get'    = @('get', 'list', 'read', 'fetch')
        'New'    = @('add', 'create', 'insert', 'post')
        'Set'    = @('set', 'put')
        'Remove' = @('delete', 'remove', 'destroy')
    }
    $methodVerbMap = [ordered]@{}
    $unmappedTokens = [System.Collections.Generic.List[string]]::new()
    foreach ($token in $methodTokens) {
        $matchedVerb = $null
        foreach ($verb in $verbSynonyms.Keys) {
            if ($token -in $verbSynonyms[$verb]) { $matchedVerb = $verb; break }
        }
        if ($matchedVerb) { $methodVerbMap[$token] = $matchedVerb }
        else { $unmappedTokens.Add($token) }
    }
    $getMatches = @($methodVerbMap.GetEnumerator() | Where-Object { $_.Value -eq 'Get' })
    if ($getMatches.Count -ne 1) {
        Write-Warning "Found $($getMatches.Count) method token(s) mapping to 'Get' (need exactly 1: $($getMatches.Key -join ', ')). Resolve this by hand before using the draft - Get-FosRestJsonRpcDialectConfig requires exactly one."
    }
    if ($unmappedTokens.Count -gt 0) {
        Write-Host "Method token(s) found but not confidently mapped to a verb (left out of methodVerbMap): $($unmappedTokens -join ', ')" -ForegroundColor Yellow
    }

    # --- envelope + schemaDataPath, from one sampled operation's request body schema ---
    $methodField = $null; $sessionField = $null; $urlField = $null; $dataField = $null; $idField = $null
    $schemaDataPath = $null; $identifyingBodyField = $null
    $resultPath = 'result'; $statusCodePath = $null; $statusMessagePath = $null; $dataPath = $null

    $sampleToken = $null
    foreach ($preferredVerb in @('Set', 'New')) {
        $t = ($methodVerbMap.GetEnumerator() | Where-Object { $_.Value -eq $preferredVerb } | Select-Object -First 1).Key
        if ($t) { $sampleToken = $t; break }
    }
    if (-not $sampleToken -and $methodTokens.Count -gt 0) { $sampleToken = $methodTokens[0] }

    $sampleOp = $null
    if ($sampleToken) {
        $sampleKey = $matchedKeys | Where-Object { ([regex]::Match($_, $pathMethodPattern)).Groups[2].Value -eq $sampleToken } | Select-Object -First 1
        if ($sampleKey) { $sampleOp = $doc.paths.$sampleKey.post }
    }

    if (-not $sampleOp) {
        Write-Warning "Couldn't find a sample operation to introspect - envelope/response/schemaDataPath/identifyingBodyField left as placeholders."
    }
    else {
        $bodyParam = $sampleOp.parameters | Where-Object { $_.in -eq 'body' } | Select-Object -First 1
        if ($bodyParam -and $bodyParam.schema.properties) {
            $topProps = @($bodyParam.schema.properties.PSObject.Properties)
            $methodField = ($topProps | Where-Object { $_.Value.example -eq $sampleToken } | Select-Object -First 1).Name
            $idField = ($topProps | Where-Object { $_.Value.type -eq 'integer' } | Select-Object -First 1).Name
            $paramsFieldProp = $topProps | Where-Object { $_.Value.type -eq 'array' -and $_.Value.items.properties } | Select-Object -First 1
            $paramsField = $paramsFieldProp.Name
            $sessionField = ($topProps | Where-Object { $_.Name -ne $methodField -and $_.Name -ne $idField -and $_.Name -ne $paramsField -and $_.Value.type -eq 'string' } | Select-Object -First 1).Name

            if ($paramsFieldProp -and $paramsFieldProp.Value.items.properties) {
                $itemProps = @($paramsFieldProp.Value.items.properties.PSObject.Properties)
                $urlField = ($itemProps | Where-Object { $_.Value.type -eq 'string' -and $_.Value.example -like '/*' } | Select-Object -First 1).Name
                $dataFieldProp = $itemProps | Where-Object { $_.Name -ne $urlField -and ($_.Value.'$ref' -or $_.Value.items.'$ref' -or $_.Value.type -eq 'object') } | Select-Object -First 1
                if (-not $dataFieldProp) { $dataFieldProp = $itemProps | Where-Object { $_.Name -ne $urlField } | Select-Object -First 1 }
                if ($dataFieldProp) {
                    $dataField = $dataFieldProp.Name
                    $schemaDataPath = "properties.$paramsField.items.properties.$dataField"

                    $dataSchema = $dataFieldProp.Value
                    if ($dataSchema.type -eq 'array' -and $dataSchema.items) { $dataSchema = $dataSchema.items }
                    $resolvedDataSchema = if ($dataSchema.'$ref') { Resolve-FosRestSwaggerRef -Document $doc -Ref $dataSchema.'$ref' } else { $dataSchema }
                    if ($resolvedDataSchema.properties -and ($resolvedDataSchema.properties.PSObject.Properties.Name -contains 'name')) {
                        $identifyingBodyField = 'name'
                    }
                }
            }
        }

        $responseSchema = $sampleOp.responses.'200'.schema
        if (-not $responseSchema) { $responseSchema = $sampleOp.responses.'default'.schema }
        if ($responseSchema.properties) {
            $responseTopProps = @($responseSchema.properties.PSObject.Properties)
            $resultFieldProp = $responseTopProps | Where-Object { $_.Value.type -eq 'array' -and $_.Value.items.properties } | Select-Object -First 1
            if ($resultFieldProp) {
                $resultPath = $resultFieldProp.Name
                $resultItemProps = @($resultFieldProp.Value.items.properties.PSObject.Properties)
                $statusFieldProp = $resultItemProps | Where-Object { $_.Value.'$ref' } | Select-Object -First 1
                if ($statusFieldProp) {
                    $resolvedStatus = Resolve-FosRestSwaggerRef -Document $doc -Ref $statusFieldProp.Value.'$ref'
                    $statusProps = @($resolvedStatus.properties.PSObject.Properties.Name)
                    $codeSubfield = $statusProps | Where-Object { $_ -in @('code', 'status_code', 'statusCode') } | Select-Object -First 1
                    $messageSubfield = $statusProps | Where-Object { $_ -in @('message', 'msg', 'description') } | Select-Object -First 1
                    if ($codeSubfield) { $statusCodePath = "$($statusFieldProp.Name).$codeSubfield" }
                    if ($messageSubfield) { $statusMessagePath = "$($statusFieldProp.Name).$messageSubfield" }
                }
                $dataFieldPropResp = $resultItemProps | Where-Object { $_.Name -ne $statusFieldProp.Name -and ($_.Value.'$ref' -or $_.Value.items.'$ref' -or $_.Value.type -eq 'object') } | Select-Object -First 1
                if ($dataFieldPropResp) { $dataPath = $dataFieldPropResp.Name }
            }
        }
    }

    foreach ($pair in @{ methodField = $methodField; sessionField = $sessionField; urlField = $urlField; dataField = $dataField; idField = $idField; schemaDataPath = $schemaDataPath; statusCodePath = $statusCodePath; statusMessagePath = $statusMessagePath; dataPath = $dataPath }.GetEnumerator()) {
        if (-not $pair.Value) { Write-Warning "Could not detect '$($pair.Key)' - fill it in by hand." }
    }
    if (-not $identifyingBodyField) {
        Write-Host "Could not confirm 'identifyingBodyField' (no 'name' property found on the sampled resource schema) - defaulting to 'name' anyway; verify or replace." -ForegroundColor Yellow
        $identifyingBodyField = 'name'
    }

    # --- scope suggestions (printed, not auto-filled - see .DESCRIPTION) ---
    $prefixCounts = @{}
    foreach ($key in $matchedKeys) {
        $basePath = ([regex]::Match($key, $pathMethodPattern)).Groups[1].Value
        $segments = @($basePath.Trim('/') -split '/')
        for ($n = 1; $n -le [Math]::Min(4, $segments.Count); $n++) {
            $prefix = '/' + (($segments[0..($n - 1)]) -join '/') + '/'
            $prefixCounts[$prefix] = 1 + ($(if ($prefixCounts.ContainsKey($prefix)) { $prefixCounts[$prefix] } else { 0 }))
        }
    }
    $topPrefixes = $prefixCounts.GetEnumerator() | Sort-Object Value -Descending | Select-Object -First 10
    Write-Host "Most common path-prefix candidates (for 'scopes' - review, don't trust blindly):" -ForegroundColor Cyan
    foreach ($p in $topPrefixes) { Write-Host "  $($p.Value) path(s): $($p.Name)" }

    $draft = [ordered]@{
        resource             = $resource
        pathMethodPattern    = $pathMethodPattern
        methodVerbMap        = $methodVerbMap
        identifyingBodyField = $identifyingBodyField
        scopes               = @([ordered]@{ name = 'REPLACE_ME'; pathPrefix = '^/REPLACE/ME/' })
        envelope             = [ordered]@{
            methodField  = $methodField
            sessionField = $sessionField
            urlField     = $urlField
            dataField    = $dataField
            idField      = $idField
        }
        response             = [ordered]@{
            resultPath        = $resultPath
            statusCodePath    = $statusCodePath
            statusMessagePath = $statusMessagePath
            dataPath          = $dataPath
            successCode       = 0
        }
        schemaDataPath       = $schemaDataPath
    }
    $result = [PSCustomObject]$draft

    if ($OutputPath) {
        $draft | ConvertTo-Json -Depth 10 | Set-Content -Path $OutputPath -Encoding utf8NoBOM
        Write-Host "Wrote draft dialect config: $OutputPath - review every field (especially 'scopes') before use." -ForegroundColor Green
    }

    return $result
}
