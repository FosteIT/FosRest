<#
.SYNOPSIS
    Tests every cmdlet of a generated module against a fake API on this machine - never a real one.
.DESCRIPTION
    Starts a small HTTP server on localhost that answers every request with a made-up item and records what it got,
    connects each of the module's engines to it (Connect-Fos<Engine> -BaseUrl http://localhost:<port>, with a made-up
    API key or credential), and calls:

    - every Get cmdlet: the list, and the item by id, with each path parameter given;
    - every write - New, Set, Remove and the operation cmdlets (Invoke-..., Restart-..., uploads, ...) - once with
      -WhatIf, which must send nothing, then for real.

    Each request is checked against the drafted config (ResourceConfig/<Module>.json in the build): the method, the path
    with every placeholder filled, the engine's credential header, and for a write the body - the JSON property given,
    -Body, or the uploaded file and form field. Mandatory parameters the path doesn't fill get a made-up value.

    A JSON-RPC engine (FortiManager) signs in with a made-up credential and is answered in envelopes; its requests are
    checked the same way inside them: the JSON-RPC method, the url, the session, and the data. A resource whose path
    prefix is optional (-Adom) is also listed without it, from the path it stands for.

    There is no -BaseUrl: the server is the script's own, so nothing reaches a real API.
.PARAMETER Path
    The build: the out folder of a family (modules/ and ResourceConfig/ in it), e.g. ./Fos.Meraki/out.
.PARAMETER Module
    The module to test, e.g. Fos.Meraki.
.PARAMETER Name
    Only cmdlets matching these wildcards, e.g. *Organization*.
.PARAMETER Verb
    Get: only the Get cmdlets. Write: only the writes. All (default): both.
.PARAMETER PassThru
    Also return each call's result (cmdlet, status, request, problems). Without it, only the failures and a summary are
    written, and the exit code is 1 when a call failed.
.NOTES
    Ships with the fosrest tool: `fosrest test <out> [--module ...] [--name ...] [--verb ...]` runs it for every module of
    a build.
.EXAMPLE
    fosrest test ./out
.EXAMPLE
    ./Test-FosRestModule.ps1 -Path ./Fos.UniFi/out -Module Fos.UniFi -Name *Protect* -Verbose
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string]$Path,
    [Parameter(Mandatory)] [string]$Module,
    [string[]]$Name = @('*'),
    [ValidateSet('All', 'Get', 'Write')] [string]$Verb = 'All',
    [switch]$PassThru
)

$ErrorActionPreference = 'Stop'
$Path = (Resolve-Path $Path).Path
# From pwsh -File (fosrest test --name a,b), one string: the wildcards in it.
$Name = @($Name | ForEach-Object { $_ -split ',' } | Where-Object { $_ })
$configFile = Join-Path $Path 'ResourceConfig' "$Module.json"
if (-not (Test-Path $configFile)) { throw "No drafted config at '$configFile' - build the family first." }
$configs = Get-Content $configFile -Raw | ConvertFrom-Json

# The fake API: a free port on localhost, a listener on a runspace of its own, every request recorded.
$probe = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
$probe.Start(); $port = $probe.LocalEndpoint.Port; $probe.Stop()
$listener = [System.Net.HttpListener]::new()
$listener.Prefixes.Add("http://localhost:$port/")
$listener.Start()
$requests = [System.Collections.Concurrent.ConcurrentQueue[object]]::new()
$server = [powershell]::Create()
$null = $server.AddScript({
    param($Listener, $Requests)
    while ($Listener.IsListening) {
        try { $context = $Listener.GetContext() } catch { break }
        $request = $context.Request
        $body = [System.IO.StreamReader]::new($request.InputStream, [System.Text.Encoding]::UTF8).ReadToEnd()
        $headers = @{}
        foreach ($key in $request.Headers.AllKeys) { $headers[$key] = $request.Headers[$key] }
        # A JSON-RPC envelope: { method, params: [ { url, data, ... } ], session }.
        $rpc = $null
        if ($request.Url.AbsolutePath -eq '/jsonrpc') { try { $rpc = $body | ConvertFrom-Json -AsHashtable } catch { } }
        $Requests.Enqueue([pscustomobject]@{
            Method = $request.HttpMethod; Path = $request.Url.AbsolutePath; Query = $request.Url.Query
            ContentType = $request.ContentType; Body = $body; Headers = $headers; Rpc = $rpc
        })
        # The token endpoint for engines that sign in with OAuth2 (a password, or client credentials); a JSON-RPC sign-in or call, its
        # envelope; everything else, a resource.
        $answer = if ($request.Url.AbsolutePath -eq '/fosrest-token') { '{"access_token":"fosrest-oauth-token","expires_in":3600}' }
        elseif ($rpc) {
            $url = $rpc.params[0].url
            $result = @{ status = @{ code = 0; message = 'OK' }; url = $url }
            if ($url -ne '/sys/login/user' -and $url -ne '/sys/logout') { $result.data = @{ id = 'x1'; name = 'one' } }
            $reply = @{ id = $rpc.id; result = @($result) }
            if ($url -eq '/sys/login/user') { $reply.session = 'fosrest-session' }
            $reply | ConvertTo-Json -Depth 10 -Compress
        }
        else { '{"id":"x1","number":"N1","name":"one"}' }
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($answer)
        $context.Response.ContentType = 'application/json'
        $context.Response.OutputStream.Write($bytes, 0, $bytes.Length)
        $context.Response.Close()
    }
}).AddArgument($listener).AddArgument($requests)
$null = $server.BeginInvoke()

function Get-Requests { $all = @(); $item = $null; while ($requests.TryDequeue([ref]$item)) { $all += $item }; $all }

# A value of each property type, as the configs name them.
function Get-TestValue([string]$Type) {
    switch ($Type) {
        'bool' { $true } 'int' { 7 } 'long' { 7 } 'decimal' { 1.5 }
        'hashtable' { @{ id = 'h1' } } 'array' { , @('a1') }
        default { 'fosrest-test' }
    }
}

# A value for a mandatory parameter the test doesn't otherwise fill, by its .NET type.
function Get-ParameterValue([System.Management.Automation.ParameterMetadata]$Parameter) {
    $type = $Parameter.ParameterType
    if ($type -eq [switch]) { return [switch]$true }
    if ($type.IsEnum) { return [enum]::GetValues($type)[0] }
    if ($type -eq [string]) { return 'fosrest-test' }
    if ($type -in [int], [long], [double], [decimal]) { return 7 }
    if ($type -eq [bool]) { return $true }
    if ($type -eq [datetime] -or $type -eq [datetimeoffset]) { return [datetime]'2026-01-01' }
    if ($type -eq [hashtable] -or $type -eq [System.Collections.IDictionary]) { return @{ fosrestTest = 'value' } }
    if ($type.IsArray) { return , @('fosrest-test') }
    'fosrest-test'
}

# Mandatory parameters of the parameter set the given arguments pick, that they don't give.
function Add-MandatoryArguments($Command, [hashtable]$Arguments) {
    $sets = @($Command.ParameterSets | Where-Object {
            $names = $_.Parameters.Name + $_.Parameters.Aliases
            -not @($Arguments.Keys | Where-Object { $_ -notin $names }).Count
        })
    $set = $sets | Where-Object IsDefault | Select-Object -First 1
    if (-not $set) { $set = $sets | Sort-Object { @($_.Parameters | Where-Object IsMandatory).Count } | Select-Object -First 1 }
    if (-not $set) { return }
    # Given by name or by alias (a path parameter that isn't an identifier, like -8021X for -_8021X).
    foreach ($p in $set.Parameters | Where-Object { $_.IsMandatory -and -not @(@($_.Name) + $_.Aliases | Where-Object { $Arguments.ContainsKey($_) }).Count }) {
        $Arguments[$p.Name] = Get-ParameterValue $Command.Parameters[$p.Name]
    }
}

$upload = Join-Path ([System.IO.Path]::GetTempPath()) "fosrest-upload-$PID.txt"
Set-Content -Path $upload -Value 'fosrest upload test' -NoNewline

$results = [System.Collections.Generic.List[object]]::new()
$engines = @{}
try {
    # The build's modules first, so a module's required ones (its family's Connect module) load from it.
    $env:PSModulePath = (Join-Path $Path 'modules') + [IO.Path]::PathSeparator + $env:PSModulePath
    Import-Module (Join-Path $Path 'modules' 'FosRest.Engine') -Force
    Import-Module (Join-Path $Path 'modules' $Module) -Force

    # Every engine the module calls, connected to the fake API with a made-up credential.
    foreach ($engineName in $configs.engine | Sort-Object -Unique) {
        $engine = Get-FosRestEngineConfig -Engine $engineName
        $connect = @{ BaseUrl = "http://localhost:$port" }
        if ($engine.AuthScheme -in 'Basic', 'JsonRpcLogin') {
            $connect.Credential = [pscredential]::new('fosrest-test', (ConvertTo-SecureString 'not-a-password' -AsPlainText -Force))
            $expected = 'Basic *'
        }
        elseif ($engine.AuthScheme -eq 'OAuth2Password') {
            $connect.Credential = [pscredential]::new('fosrest-test', (ConvertTo-SecureString 'not-a-password' -AsPlainText -Force))
            $connect.ClientId = 'fosrest-test-client'
            $connect.TokenUrl = "http://localhost:$port/fosrest-token"
            $expected = $engine.AuthHeaderValueTemplate -f 'fosrest-oauth-token'
        }
        elseif ($engine.AuthScheme -like 'OAuth2*') {
            # Any other OAuth2 sign-in (Microsoft's device code or refresh token): an app's client credentials, from the
            # fake token endpoint - no browser, no Microsoft.
            # Microsoft's Connect (parameter sets) takes -ClientSecret as the app's sign-in; the generic one is told.
            if ((Get-Command "Connect-Fos$engineName").ParameterSets.Name -contains 'ClientSecret') { $connect.TenantId = 'fosrest-test-tenant' }
            else { $connect.AuthScheme = 'OAuth2ClientCredentials' }
            $connect.ClientId = 'fosrest-test-client'
            $connect.ClientSecret = ConvertTo-SecureString 'not-a-secret' -AsPlainText -Force
            $connect.TokenUrl = "http://localhost:$port/fosrest-token"
            $expected = $engine.AuthHeaderValueTemplate -f 'fosrest-oauth-token'
        }
        else {
            $connect.ApiKey = 'fosrest-test-key'
            $expected = $engine.AuthHeaderValueTemplate -f 'fosrest-test-key'
        }
        # The module's Connect takes only what its sign-in needs: an engine with a host of its own (Meraki) or a token URL
        # (FortiCloud) is moved to the fake API by Connect-FosRestSession, which takes everything.
        $command = Get-Command "Connect-Fos$engineName"
        if (@($connect.Keys | Where-Object { -not $command.Parameters.ContainsKey($_) }).Count) { Connect-FosRestSession -Engine $engineName @connect }
        else { & $command @connect }
        $engines[$engineName] = [pscustomobject]@{ Header = $engine.AuthHeaderName; Value = $expected; JsonRpc = [bool]$engine.JsonRpc
            VersionMode = "$($engine.ApiVersionMode)"; Version = $engine.ApiVersionDefault }
    }
    $null = Get-Requests   # sign-ins aren't calls under test
    # -WhatIf calls go to a runspace without a host, so their "What if:" lines don't bury the results. The sessions are
    # the process's, so they are connected there too.
    $quiet = [powershell]::Create()
    $null = $quiet.AddCommand('Import-Module').AddParameter('Name', @((Join-Path $Path 'modules' 'FosRest.Engine'), (Join-Path $Path 'modules' $Module))).Invoke()

    # What to call, with the request each must send.
    $cases = foreach ($c in $configs) {
        if ($c.operation) {
            $o = $c.operation
            # A GET (of a file) reads; everything else writes.
            $writes = $o.method -ne 'GET'
            if (($Verb -eq 'Get' -and $writes) -or ($Verb -eq 'Write' -and -not $writes)) { continue }
            # A property sharing a query parameter's name is left out of the cmdlet (the query parameter keeps it).
            $query = @($o.queryParameters | ForEach-Object param)
            [pscustomobject]@{ Cmdlet = "$($o.verb)-Fos$($c.noun)"; Engine = $c.engine; Method = $o.method; Template = $o.pathTemplate; Body = $o.body
                Properties = @($c.properties | Where-Object param -notin $query); Fields = @($o.formFields); Required = @(); Write = $writes
                RpcMethod = $o.rpcMethod; Optional = $null; Fixed = $c.fixedParameters; ApiVersion = $c.apiVersion; File = $o.answer -eq 'File'; ContentType = $o.contentType }
            continue
        }
        foreach ($v in $c.verbs) {
            if ($v -eq 'Get') {
                if ($Verb -eq 'Write') { continue }
                foreach ($template in @($c.listPathTemplate, $c.resourcePathTemplate) | Where-Object { $_ }) {
                    [pscustomobject]@{ Cmdlet = "Get-Fos$($c.noun)"; Engine = $c.engine; Method = 'GET'; Template = $template; Body = 'None'
                        Properties = @(); Fields = @(); Required = @(); Write = $false; RpcMethod = $null; Optional = $null; Fixed = $c.fixedParameters; ApiVersion = $c.apiVersion }
                }
                # Without the optional prefix's parameter: the path it stands for (FortiManager's global database).
                if ($c.optionalPrefix -and $c.listPathTemplate) {
                    [pscustomobject]@{ Cmdlet = "Get-Fos$($c.noun)"; Engine = $c.engine; Method = 'GET'; Template = $c.listPathTemplate; Body = 'None'
                        Properties = @(); Fields = @(); Required = @(); Write = $false; RpcMethod = $null; Optional = $c.optionalPrefix; Fixed = $c.fixedParameters; ApiVersion = $c.apiVersion }
                }
                continue
            }
            if ($Verb -eq 'Get') { continue }
            $item = $c.resourcePathTemplate; $list = $c.listPathTemplate
            $case = switch ($v) {
                'New' { if ($c.createVerb -eq 'Put') { @('PUT', $item) } else { @('POST', $list) } }
                'Set' { @($c.updateVerb.ToUpperInvariant(), $item) }
                'Remove' { @('DELETE', $item) }
            }
            $props = @($c.properties | Where-Object { $v -eq 'New' -or ($v -eq 'Set' -and -not $_.excludeFromSet) })
            [pscustomobject]@{ Cmdlet = "$v-Fos$($c.noun)"; Engine = $c.engine; Method = $case[0]; Template = $case[1]
                Body = if ($v -eq 'Remove') { 'None' } else { 'Properties' }
                Properties = $props; Fields = @(); Required = @(if ($v -eq 'New') { $props | Where-Object requiredForNew }); Write = $true
                RpcMethod = $null; Optional = $null; Fixed = $c.fixedParameters; ApiVersion = $c.apiVersion }
        }
    }
    $cases = @($cases | Where-Object { $cmdlet = $_.Cmdlet; $Name | Where-Object { $cmdlet -like $_ } } | Sort-Object Cmdlet, Template)

    foreach ($case in $cases) {
        $command = Get-Command $case.Cmdlet -Module $Module -ErrorAction SilentlyContinue
        $problems = [System.Collections.Generic.List[string]]::new()
        if (-not $command) {
            $results.Add([pscustomobject]@{ Cmdlet = $case.Cmdlet; Status = 'Failed'; Request = "$($case.Method) $($case.Template)"; Problems = 'no such cmdlet' })
            Write-Host ("{0,-6} {1,-70} no such cmdlet" -f 'FAIL', $case.Cmdlet) -ForegroundColor Red
            continue
        }

        # Path parameters p1, p2, ...; the expected path is the template filled with them. Without the optional prefix's
        # parameter, the path it stands for.
        $arguments = @{}; $expected = $case.Template; $i = 0
        if ($case.Optional) { $expected = $case.Optional.without + $case.Template.Substring($case.Optional.prefix.Length) }
        foreach ($m in [regex]::Matches($expected, '\{(\w+)\}')) {
            $value = "p$((++$i))"
            $arguments[$m.Groups[1].Value] = $value
            $expected = $expected.Replace($m.Value, $value)
        }
        # The body: the required properties and one more, -Body, or every file and the first value field.
        $sent = @(); $value = $null
        switch ($case.Body) {
            'Properties' {
                $props = @($case.Required) + @($case.Properties | Where-Object { $command.Parameters.ContainsKey($_.param) } | Select-Object -First 1)
                foreach ($p in $props | Where-Object { $_ } | Sort-Object param -Unique) {
                    $arguments[$p.param] = Get-TestValue $p.type
                    $sent += $p.jsonName
                }
            }
            'Json' { $arguments['Body'] = @{ fosrestTest = 'value' }; $sent += 'fosrestTest' }
            'Text' { $arguments['Body'] = 'fosrest text body' }
            'Binary' { $arguments['InFile'] = $upload }
            'Multipart' {
                foreach ($f in $case.Fields | Where-Object file) { $arguments[$f.param] = if ($f.multiple) { , @($upload) } else { $upload } }
                $value = $case.Fields | Where-Object { -not $_.file } | Select-Object -First 1
                if ($value) { $arguments[$value.param] = if ($value.type -eq 'bool') { [switch]$true } elseif ($value.type -eq 'string') { 'fosrest-field' } else { 3 } }
            }
        }
        $given = @($arguments.Keys)
        Add-MandatoryArguments $command $arguments
        foreach ($p in $case.Properties | Where-Object { $_.param -in $arguments.Keys -and $_.param -notin $given }) { $sent += $p.jsonName }

        if ($case.Write) {
            # -WhatIf first: nothing may reach the server.
            $null = Get-Requests
            $quiet.Commands.Clear(); $quiet.Streams.ClearStreams()
            try { $null = $quiet.AddCommand($case.Cmdlet).AddParameters($arguments).AddParameter('WhatIf').Invoke() }
            catch { $problems.Add("-WhatIf threw: $($_.Exception.Message)") }
            if ($quiet.Streams.Error.Count) { $problems.Add("-WhatIf failed: $($quiet.Streams.Error[0])") }
            Start-Sleep -Milliseconds 20
            if (@(Get-Requests).Count -gt 0) { $problems.Add('-WhatIf sent a request') }
            $arguments['Confirm'] = $false
        }

        $output = $null
        try { $output = & $case.Cmdlet @arguments -WarningVariable warned 3>$null }
        catch { $problems.Add("threw: $($_.Exception.Message)") }
        $got = @(Get-Requests)
        if ($got.Count -ne 1) { $problems.Add("$($got.Count) requests, not 1") }
        $request = $got | Select-Object -First 1
        if ($request -and $engines[$case.Engine].JsonRpc) {
            # The envelope: the method the HTTP one stands for (or the operation's own), the url, the session, the data.
            $rpcMethod = if ($case.RpcMethod) { $case.RpcMethod } else { @{ GET = 'get'; POST = 'add'; PUT = 'set'; PATCH = 'update'; DELETE = 'delete' }[$case.Method] }
            $rpc = $request.Rpc
            if ($request.Method -ne 'POST' -or $request.Path -ne '/jsonrpc' -or -not $rpc) { $problems.Add("$($request.Method) $($request.Path), not an envelope POSTed to /jsonrpc") }
            else {
                $params = $rpc.params[0]
                if ($rpc.method -ne $rpcMethod) { $problems.Add("method $($rpc.method), not $rpcMethod") }
                if ($params.url -ne $expected) { $problems.Add("url $($params.url), not $expected") }
                if ($params.url -match '[{}]') { $problems.Add('a placeholder left in the url') }
                if ($rpc.session -ne 'fosrest-session') { $problems.Add("session '$($rpc.session)', not the signed-in one") }
                # Fixed parameters (FortiAnalyzer's apiver: 3) as params fields, as the spec typed them.
                foreach ($f in @(if ($case.Fixed) { $case.Fixed.PSObject.Properties })) {
                    if (-not $params.Contains($f.Name) -or "$($params[$f.Name])" -ne "$($f.Value)" -or $params[$f.Name].GetType() -ne $f.Value.GetType()) { $problems.Add("params field $($f.Name) not $($f.Value): $($request.Body)") }
                }
                if ($case.Body -eq 'None') { if ($null -ne $params.data) { $problems.Add('data where there should be none') } }
                else {
                    $data = $params.data
                    if ($data -is [System.Collections.IList] -and $data.Count -eq 1) { $data = $data[0] }
                    if ($data -isnot [System.Collections.IDictionary]) { $problems.Add("no data object: $($request.Body)") }
                    else { foreach ($property in $sent) { if (-not $data.Contains($property)) { $problems.Add("'$property' not in the data: $($request.Body)") } } }
                }
            }
            $request = $null
        }
        if ($request) {
            # The API version: the resource's own, else the engine's - a path segment (Graph's /v1.0) or api-version (Azure).
            $version = if ($case.ApiVersion) { $case.ApiVersion } else { $engines[$case.Engine].Version }
            if ($version -and $engines[$case.Engine].VersionMode -eq 'PathSegment') { $expected = "/$version$expected" }
            if ($version -and $engines[$case.Engine].VersionMode -eq 'QueryParam' -and $request.Query -notmatch "(^|[?&])api-version=$([regex]::Escape([uri]::EscapeDataString($version)))(&|$)") {
                $problems.Add("no api-version=$version in $($request.Query)")
            }
            if ($request.Method -ne $case.Method) { $problems.Add("method $($request.Method), not $($case.Method)") }
            if ($request.Path -ne $expected) { $problems.Add("path $($request.Path), not $expected") }
            if ($request.Path -match '[{}]') { $problems.Add('a placeholder left in the path') }
            foreach ($f in @(if ($case.Fixed) { $case.Fixed.PSObject.Properties })) {
                if ($request.Query -notmatch "(^|[?&])$([regex]::Escape($f.Name))=$([regex]::Escape([uri]::EscapeDataString("$($f.Value)")))(&|$)") { $problems.Add("query parameter $($f.Name) not $($f.Value)") }
            }
            $auth = $engines[$case.Engine]
            if ($request.Headers[$auth.Header] -notlike $auth.Value) { $problems.Add("no credential in $($auth.Header)") }
            switch ($case.Body) {
                'None' { if ($request.Body) { $problems.Add('a body where there should be none') } }
                'Text' {
                    if ($request.Body -ne 'fosrest text body') { $problems.Add("body '$($request.Body)', not the text given") }
                    if ($request.ContentType -notlike "$($case.ContentType)*") { $problems.Add("content type $($request.ContentType), not $($case.ContentType)") }
                }
                'Binary' {
                    if ($request.Body -ne 'fosrest upload test') { $problems.Add("body '$($request.Body)', not the file's bytes") }
                    if ($request.ContentType -notlike "$($case.ContentType)*") { $problems.Add("content type $($request.ContentType), not $($case.ContentType)") }
                }
                'Multipart' {
                    if ($request.ContentType -notlike 'multipart/form-data; boundary=*') { $problems.Add("content type $($request.ContentType)") }
                    foreach ($f in $case.Fields | Where-Object file) {
                        if ($request.Body -notmatch "name=`"?$([regex]::Escape($f.name))`"?; filename=`"?fosrest-upload") { $problems.Add("no file part '$($f.name)'") }
                    }
                    if (@($case.Fields | Where-Object file).Count -and $request.Body -notmatch 'fosrest upload test') { $problems.Add('the file content is missing') }
                    if ($value -and $request.Body -notmatch "name=`"?$([regex]::Escape($value.name))`"?") { $problems.Add("no field '$($value.name)'") }
                }
                default {
                    try {
                        $json = $request.Body | ConvertFrom-Json -AsHashtable
                        foreach ($property in $sent) { if (-not $json.ContainsKey($property)) { $problems.Add("'$property' not in the body: $($request.Body)") } }
                    }
                    catch { $problems.Add("the body isn't JSON: $($request.Body)") }
                }
            }
        }
        if ($output -is [bool] -and -not $output) { $problems.Add('wrote $false') }
        # A file answer is output as a download (the fake API's JSON, as bytes).
        if ($case.File -and ($output -isnot [FosRest.Engine.FosRestDownload] -or $output.Length -eq 0)) { $problems.Add("wrote $(if ($null -eq $output) { 'nothing' } else { $output.GetType().Name }), not a download") }

        $status = if ($problems.Count) { 'Failed' } else { 'Passed' }
        $line = "{0,-6} {1,-70} {2} {3}" -f $(if ($problems.Count) { 'FAIL' } else { 'ok' }), $case.Cmdlet, $case.Method, $expected
        if ($problems.Count) { Write-Host "$line`n       $($problems -join '; ')" -ForegroundColor Red } else { Write-Verbose $line }
        $results.Add([pscustomobject]@{ Cmdlet = $case.Cmdlet; Status = $status; Request = "$($case.Method) $expected"; Problems = $problems -join '; ' })
    }
}
finally {
    foreach ($engineName in $engines.Keys) { & "Disconnect-Fos$engineName" -ErrorAction SilentlyContinue }
    $listener.Stop(); $listener.Close()
    $server.Dispose()
    if ($quiet) { $quiet.Dispose() }
    Remove-Item $upload -ErrorAction SilentlyContinue
}

$failed = @($results | Where-Object Status -eq 'Failed')
Write-Host ("{0}: {1} call(s): {2} passed, {3} failed." -f $Module, $results.Count, ($results.Count - $failed.Count), $failed.Count) -ForegroundColor $(if ($failed.Count) { 'Red' } else { 'Green' })
if ($PassThru) { $results }
if ($failed.Count) { exit 1 }
