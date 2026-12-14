using System.Collections.ObjectModel;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FosRest.Engine.PowerShell.Tests;

/// <summary>A local API with the shapes the tests need: body next-link paging, an error, an echo and an auth mirror.</summary>
public sealed class ApiFixture : IAsyncLifetime
{
    private WebApplication? _app;

    public string BaseUrl { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        _app = builder.Build();

        _app.MapGet("/items", (HttpContext c) => c.Request.Query["page"] == "2"
            ? Results.Json(new { value = new[] { new { id = 2 } } })
            : Results.Json(new Dictionary<string, object>
            {
                ["value"] = new object[] { new { id = 1, created = "2024-01-02T03:04:05Z", tags = new[] { "a" } } },
                ["@odata.nextLink"] = $"{BaseUrl}/items?page=2",
            }));
        _app.MapGet("/fail", () => Results.Json(new { error = new { code = "Bad", message = "Nope" } }, statusCode: 400));
        _app.MapPost("/fail", () => Results.Json(new { error = new { code = "Bad", message = "Nope" } }, statusCode: 400));
        _app.MapPost("/echo", async (HttpContext c) =>
        {
            using var body = await JsonDocument.ParseAsync(c.Request.Body);
            return Results.Json(new { received = body.RootElement.Clone(), contentType = c.Request.ContentType });
        });
        _app.MapGet("/whoami", (HttpContext c) => Results.Json(new
        {
            auth = c.Request.Headers.Authorization.ToString(),
            key = c.Request.Query["access_token"].ToString(),
        }));

        await _app.StartAsync();
        BaseUrl = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
    }

    public async Task DisposeAsync()
    {
        if (_app is not null) await _app.DisposeAsync();
    }
}

public class ModuleTests(ApiFixture api) : IClassFixture<ApiFixture>
{
    private static readonly string ModulePath = FindModule();

    private static string FindModule()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "artifacts", "modules", "FosRest.Engine", "FosRest.Engine.psd1");
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException("Build src/FosRest.Engine.PowerShell first: artifacts/modules/FosRest.Engine/FosRest.Engine.psd1 not found.");
    }

    private sealed record Result(Collection<PSObject> Output, List<string> Warnings, List<string> Information);

    /// <summary>Runs a script in a fresh runspace with the module imported; <c>$Base</c> is the test API's URL.</summary>
    private Result Run(string script)
    {
        var iss = InitialSessionState.CreateDefault2();
        if (OperatingSystem.IsWindows()) iss.ExecutionPolicy = Microsoft.PowerShell.ExecutionPolicy.Bypass;
        using var runspace = RunspaceFactory.CreateRunspace(iss);
        runspace.Open();
        using var ps = System.Management.Automation.PowerShell.Create(runspace);
        ps.AddScript($"$ErrorActionPreference = 'Stop'; Import-Module '{ModulePath}'; $Base = '{api.BaseUrl}'\n{script}");
        var output = ps.Invoke();
        if (ps.Streams.Error.Count > 0) throw new InvalidOperationException(ps.Streams.Error[0].ToString());
        return new Result(output,
            ps.Streams.Warning.Select(w => w.Message).ToList(),
            ps.Streams.Information.Select(i => i.MessageData?.ToString() ?? string.Empty).ToList());
    }

    private static string Unique(string prefix) => prefix + Guid.NewGuid().ToString("N")[..8];

    [Fact]
    public void Registers_and_reads_engines()
    {
        var name = Unique("Reg");
        var result = Run($$"""
            Register-FosRestEngine -Name {{name}} -BaseUrl $Base -NextLinkPath '@odata.nextLink' -AuthScheme ApiKey
            Test-FosRestEngineRegistered -Name {{name}}
            (Get-FosRestEngineConfig -Engine {{name}}).AuthScheme.ToString()
            Test-FosRestEngineRegistered -Name Graph
            """);
        Assert.Equal([true, "ApiKey", true], result.Output.Select(o => o.BaseObject));
    }

    [Fact]
    public void Get_pages_and_converts_like_Invoke_RestMethod()
    {
        var name = Unique("Page");
        var result = Run($$"""
            Register-FosRestEngine -Name {{name}} -BaseUrl $Base -NextLinkPath '@odata.nextLink' -AuthScheme ApiKey -AuthHeaderValueTemplate 'Key {0}'
            Connect-FosRestSession -Engine {{name}} -ApiKey 'k1'
            $items = Invoke-FosRestRequest -Engine {{name}} -Get -Resource 'items'
            $items.Count
            $items[0].id.GetType().Name
            $items[0].created.GetType().Name
            $items[0].created.Kind.ToString()
            $items[0].tags[0]
            $items[1].id
            (Invoke-FosRestRequest -Engine {{name}} -Get -Resource whoami).auth
            """);
        Assert.Equal([2, "Int64", "DateTime", "Utc", "a", 2L, "Key k1"], result.Output.Select(o => o.BaseObject));
    }

    [Fact]
    public void OData_annotations_stay_on_the_object_but_out_of_the_table()
    {
        var result = Run("""
            $o = [FosRest.Engine.PowerShell.PSJson]::ToPSObject([System.Text.Json.Nodes.JsonNode]::Parse('{"@odata.etag":"W/\"1\"","number":"10000","displayName":"Adatum"}'))
            ($o | Format-Table | Out-String) -match 'etag'
            ($o | Select-Object * | Format-Table | Out-String) -match 'etag'
            $o.'@odata.etag'
            """);
        Assert.Equal([false, true, "W/\"1\""], result.Output.Select(o => o.BaseObject));
    }

    [Fact]
    public void Object_classes_rename_both_ways_and_complete()
    {
        // As a module generated with "propertyNames": "PascalCase" has them: internal, never made, only read.
        var ns = Unique("Shapes");
        var result = Run($$"""
            Add-Type -ReferencedAssemblies ([FosRest.Engine.PowerShell.PSJson].Assembly.Location), ([psobject].Assembly.Location) -TypeDefinition @'
            using FosRest.Engine.PowerShell;
            namespace {{ns}} {
              internal sealed class Zone {
                [FosRestJson("zone_id")] public string ZoneId { get; set; }
                [FosRestJson("created_on")] public System.DateTime CreatedOn { get; set; }
                [FosRestJson("meta")] public Rule Meta { get; set; }
                [FosRestJson("rules")] public Rule[] Rules { get; set; }
                [FosRestJson("by_name", MapOf = typeof(Rule))] public System.Management.Automation.PSObject ByName { get; set; }
                [FosRestJson("tags")] public System.Management.Automation.PSObject Tags { get; set; }
              }
              internal sealed class Rule { [FosRestJson("source-ip")] public string SourceIp { get; set; } }
              public static class Types { public static System.Type Zone => typeof(Zone); }
              [System.Management.Automation.Cmdlet("Get", "{{ns}}")] [System.Management.Automation.OutputType(typeof(Zone))]
              public sealed class GetZoneCommand : System.Management.Automation.PSCmdlet { }
            }
            '@
            $zoneType = [{{ns}}.Types]::Zone
            $json = '{"zone_id":"z1","created_on":"2024-01-02T03:04:05Z","meta":{"source-ip":"1.1.1.1"},"rules":[{"source-ip":"2.2.2.2"}],"by_name":{"web_1":{"source-ip":"3.3.3.3"} },"tags":{"cost_center":"x"},"new_field":5,"ZONE_ID":"dropped"}'
            $zone = [FosRest.Engine.PowerShell.PSJson]::ToPSObject([System.Text.Json.Nodes.JsonNode]::Parse($json), $zoneType)
            $zone.PSObject.Properties.Name -join ','
            $zone.PSObject.TypeNames[0]
            $zone.CreatedOn.GetType().Name
            $zone.Meta.SourceIp
            $zone.Rules[0].SourceIp
            $zone.ByName.web_1.SourceIp
            $zone.Tags.cost_center
            $zone.new_field

            $back = [FosRest.Engine.PowerShell.PSJson]::ToJsonNode($zone)
            @($back.AsObject().GetEnumerator() | ForEach-Object Key) -join ','
            $back['meta'].ToJsonString()
            $back['rules'].ToJsonString()
            $back['by_name'].ToJsonString()
            [FosRest.Engine.PowerShell.PSJson]::ToJsonNode(($zone | Select-Object ZoneId)).ToJsonString()
            [FosRest.Engine.PowerShell.PSJson]::ToJsonNode(@{ ZoneId = 'z3' }).ToJsonString()
            # A hashtable a New or Set cmdlet knows the class of: its names in any case, the API's as they are, a map's keys as data.
            [FosRest.Engine.PowerShell.PSJson]::ToJsonNode([ordered]@{ ZoneId = 'z4'; meta = [ordered]@{ SourceIp = '4.4.4.4' }; Rules = @(@{ 'source-ip' = '5.5.5.5' }); ByName = @{ Web_2 = @{ SourceIp = '6.6.6.6' } }; other_key = 1 }, $zoneType).ToJsonString()
            $zone.Meta | ConvertTo-FosRestJson -Compress
            $zone.Meta, $zone.Rules[0] | ConvertTo-FosRestJson -Compress

            # Tab completion reads the class a cmdlet declares, internal as it is.
            Import-Module -Assembly $zoneType.Assembly
            foreach ($line in '(Get-{{ns}}).Cr', '(Get-{{ns}}).Meta.So', '(Get-{{ns}}).Rules.So', '(Get-{{ns}}).CreatedOn.AddD') {
                (TabExpansion2 -inputScript $line -cursorColumn $line.Length).CompletionMatches[0].CompletionText
            }
            """);
        Assert.Equal(
            [
                "ZoneId,CreatedOn,Meta,Rules,ByName,Tags,new_field", $"{ns}.Zone", "DateTime", "1.1.1.1", "2.2.2.2", "3.3.3.3", "x", 5L,
                "zone_id,created_on,meta,rules,by_name,tags,new_field", """{"source-ip":"1.1.1.1"}""", """[{"source-ip":"2.2.2.2"}]""",
                // Select-Object makes a new object, of no class (Selected.System.Management.Automation.PSCustomObject),
                // and a hashtable has none: both go with the names they have.
                """{"web_1":{"source-ip":"3.3.3.3"}}""", """{"ZoneId":"z1"}""", """{"ZoneId":"z3"}""",
                """{"zone_id":"z4","meta":{"source-ip":"4.4.4.4"},"rules":[{"source-ip":"5.5.5.5"}],"by_name":{"Web_2":{"source-ip":"6.6.6.6"}},"other_key":1}""",
                """{"source-ip":"1.1.1.1"}""", """[{"source-ip":"1.1.1.1"},{"source-ip":"2.2.2.2"}]""",
                "CreatedOn", "SourceIp", "SourceIp", "AddDays(",
            ],
            result.Output.Select(o => o.BaseObject));
    }

    [Fact]
    public void A_generated_connect_takes_only_its_sign_in_methods_parameters()
    {
        // As the generator writes one: an API key or a credential, a parameter set each.
        var name = Unique("Conn");
        var result = Run($$"""
            Register-FosRestEngine -Name {{name}} -BaseUrl $Base -AuthScheme ApiKey -AuthHeaderValueTemplate 'Key {0}'
            Add-Type -ReferencedAssemblies ([FosRest.Engine.PowerShell.PSJson].Assembly.Location), ([FosRest.Engine.EngineConfig].Assembly.Location), ([psobject].Assembly.Location), ([System.Net.NetworkCredential].Assembly.Location) -IgnoreWarnings -TypeDefinition @'
            using System.Management.Automation;
            using FosRest.Engine;
            using FosRest.Engine.PowerShell.Cmdlets;
            [Cmdlet(VerbsCommunications.Connect, "{{name}}", DefaultParameterSetName = "ApiKey")]
            public sealed class Connect{{name}}Command : ConnectCmdletBase
            {
                protected override string TargetEngine => "{{name}}";
                [Parameter(Mandatory = true, ParameterSetName = "ApiKey")] public string ApiKey { get; set; }
                [Parameter(Mandatory = true, ParameterSetName = "Basic")] [Credential] public PSCredential Credential { get; set; }
                [Parameter] public string BaseUrl { get; set; }
                protected override ConnectOptions Options() => new()
                {
                    AuthScheme = ParameterSetName switch { "Basic" => global::FosRest.Engine.AuthScheme.Basic, _ => global::FosRest.Engine.AuthScheme.ApiKey },
                    ApiKey = ApiKey,
                    Username = Credential?.UserName, Password = Credential?.GetNetworkCredential().Password,
                    BaseUrl = BaseUrl,
                };
            }
            '@ -PassThru | Select-Object -First 1 | ForEach-Object { Import-Module -Assembly $_.Assembly }
            $command = Get-Command Connect-{{name}}
            @($command.Parameters.Keys | Where-Object { $_ -notin [System.Management.Automation.PSCmdlet]::CommonParameters -and $_ -notin [System.Management.Automation.PSCmdlet]::OptionalCommonParameters }) -join ','
            @($command.ParameterSets.Name) -join ','
            (Connect-{{name}} -ApiKey 'k1' -PassThru).AuthScheme.ToString()
            (Invoke-FosRestRequest -Engine {{name}} -Get -Resource whoami).auth
            (Connect-{{name}} -Credential ([pscredential]::new('bob', (ConvertTo-SecureString 'pw' -AsPlainText -Force))) -PassThru).AuthScheme.ToString()
            (Invoke-FosRestRequest -Engine {{name}} -Get -Resource whoami).auth
            """);
        Assert.Equal(
            ["ApiKey,Credential,BaseUrl,PassThru", "ApiKey,Basic", "ApiKey", "Key k1", "Basic", "Key " + Convert.ToBase64String("bob:pw"u8.ToArray())],
            result.Output.Select(o => o.BaseObject));
    }

    [Fact]
    public void Failed_get_warns_and_failed_post_throws()
    {
        var name = Unique("Err");
        var result = Run($$"""
            Register-FosRestEngine -Name {{name}} -BaseUrl $Base -ErrorMessagePath error,message -ErrorCodePath error,code
            Invoke-FosRestRequest -Engine {{name}} -Get -Resource fail
            try { Invoke-FosRestRequest -Engine {{name}} -Post -Resource fail -Body '{}'; 'no throw' }
            catch { $_.FullyQualifiedErrorId; $_.CategoryInfo.Category.ToString() }
            """);
        Assert.Contains(result.Warnings, w => w.Contains("400") && w.Contains("Bad - Nope"));
        Assert.Equal(["FosRestInvalidRequest,FosRest.Engine.PowerShell.Cmdlets.InvokeFosRestRequestCommand", "InvalidArgument"], result.Output.Select(o => o.BaseObject));
    }

    [Fact]
    public void WhatIf_sends_nothing_but_a_get()
    {
        var name = Unique("WhatIf");
        var result = Run($$"""
            Register-FosRestEngine -Name {{name}} -BaseUrl $Base -ErrorMessagePath error,message
            # /fail answers 400, so a POST that went out would throw.
            Invoke-FosRestRequest -Engine {{name}} -Post -Resource fail -Body '{}' -WhatIf; 'not sent'
            Invoke-FosRestRequest -Engine {{name}} -Delete -Resource fail -WhatIf; 'not deleted'
            (Invoke-FosRestRequest -Engine {{name}} -Get -Resource whoami -WhatIf).auth -eq ''
            """);
        Assert.Equal(["not sent", "not deleted", true], result.Output.Select(o => o.BaseObject));
    }

    [Fact]
    public void Post_sends_objects_as_json()
    {
        var name = Unique("Post");
        var result = Run($$"""
            Register-FosRestEngine -Name {{name}} -BaseUrl $Base
            $r = Invoke-FosRestRequest -Engine {{name}} -Post -Resource echo -Body @{ name = 'A'; nested = [pscustomobject]@{ n = 1 }; list = @(1, 2) }
            $r.received.name; $r.received.nested.n; $r.received.list.Count; $r.contentType
            (Invoke-FosRestRequest -Engine {{name}} -Post -Resource echo -Body '{"raw":true}').received.raw
            """);
        Assert.Equal(["A", 1L, 2, "application/json", true], result.Output.Select(o => o.BaseObject));
    }

    [Fact]
    public void Script_block_plugin_logs_in_and_refreshes_from_inside_a_request()
    {
        var name = Unique("Plug");
        var result = Run($$"""
            Register-FosRestEngine -Name {{name}} -BaseUrl $Base -AuthScheme Custom -AuthPluginName '{{name}}.Test' -AuthLocation Query
            Register-FosRestAuthPlugin -Name '{{name}}.Test' -Login {
                param($Params)
                @{ AccessToken = "login-$($Params.User)"; ExpiresOn = (Get-Date).ToUniversalTime().AddSeconds(-5); State = 41 }
            } -Refresh {
                param($State)
                [pscustomobject]@{ AccessToken = "refreshed-$($State + 1)"; State = $State + 1 }
            } -Logout {
                param($State)
                $global:LoggedOutWith = $State
            }
            Connect-FosRestSession -Engine {{name}} -PluginParams @{ User = 'bob' }
            (Invoke-FosRestRequest -Engine {{name}} -Get -Resource whoami).key
            (Get-FosRestSession -Engine {{name}}).AuthPluginName
            Disconnect-FosRestSession -Engine {{name}}
            $global:LoggedOutWith
            $null -eq (Get-FosRestSession -Engine {{name}})
            """);
        Assert.Equal(["refreshed-42", $"{name}.Test", 42, true], result.Output.Select(o => o.BaseObject));
    }

    [Fact]
    public void Missing_session_is_a_terminating_error()
    {
        var name = Unique("NoSess");
        var ex = Assert.ThrowsAny<RuntimeException>(() => Run($"""
            Register-FosRestEngine -Name {name} -BaseUrl $Base -AuthScheme ApiKey
            Invoke-FosRestRequest -Engine {name} -Get -Resource items
            """));
        Assert.Contains("No active session", ex.Message);
    }

    [Fact]
    public void Get_help_finds_the_modules_help_file()
    {
        var result = Run("""
            $help = Get-Help Connect-FosRestSession -Full
            $help.Synopsis
            ($help.parameters.parameter | Where-Object name -eq 'BaseUrl').description.Text
            @($help.examples.example).Count
            """);
        Assert.StartsWith("Signs in to an engine", (string)result.Output[0].BaseObject);
        Assert.Contains("own host", (string)result.Output[1].BaseObject);
        Assert.True((int)result.Output[2].BaseObject >= 2);
    }

    [Fact]
    public void Builds_odata_uris() =>
        Assert.Equal("users?$select=id,mail&$top=5&$count=true",
            Run("New-FosRestUri -Resource users -Select id,mail -PageSize 5 -Count").Output.Single().BaseObject);
}
