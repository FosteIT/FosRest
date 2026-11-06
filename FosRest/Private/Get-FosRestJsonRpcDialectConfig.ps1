function Get-FosRestJsonRpcDialectConfig {
    <#
    .SYNOPSIS
        Internal: loads and validates a JSON-RPC "dialect config" file - the vendor-specific
        knowledge (scope names/prefixes, the path/method-suffix convention, method-to-verb
        mapping, the identifying body field, the request envelope's field names, and the
        response's status/data field layout) that Get-FosRestJsonRpcCandidates,
        New-FosRestJsonRpcConfigDraft, and the New-FosRestJsonRpc*CmdletText generators need.
        Kept as external data instead of hardcoded in FosRest - FosRest itself has no idea what
        "FortiManager" is.
    .DESCRIPTION
        Every field is required - there is no baked-in default dialect (Fortinet or otherwise).
        See New-FosRestJsonRpcDialectConfigDraft to scaffold a starting file, and
        ModuleExtensions/PS.FortiManager/jsonrpc-dialect.json (repo root) for a complete real
        example.

        Two structural assumptions are NOT configurable, on the theory that they're closer to
        "what makes this a member of the FortiManager-style JSON-RPC-via-Swagger family" than a
        per-vendor naming choice - a dialect that doesn't fit them needs a different family, not a
        config tweak: the request's method suffix is embedded in the Swagger `paths` key text
        (parsed via -pathMethodPattern, but the fact that it's THERE at all isn't configurable),
        and the response wraps its result in a one-element array (`result[0]`, or whatever
        -ResponsePath.resultPath names) rather than a flat top-level object.

        Shape (see ModuleExtensions/PS.FortiManager/jsonrpc-dialect.json for real values):
        {
          "resource": "jsonrpc",
          "pathMethodPattern": "^(.*?)\\s*\\(([a-zA-Z_-]+)\\)\\s*$",
          "methodVerbMap": { "get": "Get", "add": "New", "set": "Set", "delete": "Remove" },
          "identifyingBodyField": "name",
          "scopes": [
            { "name": "Global", "pathPrefix": "^/pm/config/global/" },
            { "name": "Adom", "pathPrefix": "^/pm/config/adom/\\{adom\\}/", "urlToken": "adom", "placeholderParam": "Adom" }
          ],
          "envelope": { "methodField": "method", "sessionField": "session", "urlField": "url", "dataField": "data", "idField": "id" },
          "response": { "resultPath": "result", "statusCodePath": "status.code", "statusMessagePath": "status.message", "dataPath": "data", "successCode": 0 },
          "schemaDataPath": "properties.params.items.properties.data"
        }

        'methodVerbMap' must contain exactly one entry whose value is 'Get' - candidate discovery
        requires every real resource to have a retrieval method, and that method's raw name is how
        Get-FosRestJsonRpcCandidates recognizes one. 'scopes' entries without 'urlToken'/
        'placeholderParam' are scopes with no URL placeholder of their own (e.g. 'Global') - only
        set those two when the scope's path template carries an extra token beyond the resource's
        own id.
    .PARAMETER Path
        Path to the dialect config JSON file.
    #>
    [CmdletBinding()]
    [OutputType([PSCustomObject])]
    param(
        [Parameter(Mandatory)]
        [ValidateScript({ Test-Path $_ })]
        [string]$Path
    )

    $config = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json

    $requiredTop = @('resource', 'pathMethodPattern', 'methodVerbMap', 'identifyingBodyField', 'scopes', 'envelope', 'response', 'schemaDataPath')
    foreach ($field in $requiredTop) {
        if (-not $config.PSObject.Properties[$field]) { throw "JSON-RPC dialect config '$Path' is missing required field '$field'." }
    }

    $requiredEnvelope = @('methodField', 'sessionField', 'urlField', 'dataField', 'idField')
    foreach ($field in $requiredEnvelope) {
        if (-not $config.envelope.PSObject.Properties[$field]) { throw "JSON-RPC dialect config '$Path': envelope is missing required field '$field'." }
    }

    $requiredResponse = @('resultPath', 'statusCodePath', 'statusMessagePath', 'dataPath', 'successCode')
    foreach ($field in $requiredResponse) {
        if (-not $config.response.PSObject.Properties[$field]) { throw "JSON-RPC dialect config '$Path': response is missing required field '$field'." }
    }

    if (-not $config.scopes -or @($config.scopes).Count -eq 0) {
        throw "JSON-RPC dialect config '$Path': 'scopes' must have at least one entry."
    }
    foreach ($scope in $config.scopes) {
        if (-not $scope.name -or -not $scope.pathPrefix) {
            throw "JSON-RPC dialect config '$Path': every entry in 'scopes' needs 'name' and 'pathPrefix'."
        }
    }

    $getMethods = @($config.methodVerbMap.PSObject.Properties | Where-Object { $_.Value -eq 'Get' })
    if ($getMethods.Count -ne 1) {
        throw "JSON-RPC dialect config '$Path': 'methodVerbMap' must map exactly one raw method name to 'Get' (found $($getMethods.Count))."
    }

    return $config
}
