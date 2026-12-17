using FosRest.Generator.Emit;
using FosRest.Generator.Model;
using FosRest.Generator.Products;

namespace FosRest.Generator.Tests;

public class EmitTests
{
    private static readonly ProductDefinition Product = new()
    {
        Name = "Test", Engine = new EngineReference("Graph", null), Sources = [],
    };

    private static ResourceConfig Config(string noun = "GraphUser", string engine = "Graph") => new()
    {
        Module = "PS.Graph", Engine = engine, Noun = noun, ResourcePathTemplate = "/users/{UserId}", ListPathTemplate = "/users", IdParam = "UserId",
        ApiVersion = "v1.0", Verbs = ["Get", "New", "Set", "Remove"], CreateVerb = "Post", UpdateVerb = "Patch",
        Properties =
        [
            new() { JsonName = "displayName", Param = "DisplayName", RequiredForNew = true },
            new() { JsonName = "verbose", Param = "Verbose" },
            new() { JsonName = "userId", Param = "UserId" },
            new() { JsonName = "toJson", Param = "ToJson" },
            new() { JsonName = "secret", Param = "Secret", ExcludeFromSet = true },
        ],
    };

    [Fact]
    public void Path_expressions_escape_placeholders_and_keep_other_braces_literal() =>
        Assert.Equal("$\"/a/{Uri.EscapeDataString(x)}/b/{{not-a-word}}\"", CodeWriter.PathExpression("/a/{X}/b/{not-a-word}", _ => "x"));

    [Fact]
    public void Module_names_derive_from_the_module()
    {
        var c = Config("TOPdeskIncident", "TOPdesk");
        c.Prefix = "Fos";
        var m = ModuleModel.Create(Product, "Fos.TOPdesk", [c]);
        Assert.Equal("Fos.TOPdesk", m.ClientProject);
        Assert.Equal("Fos.TOPdesk", m.ClientNamespace);
        // The module shares the client's name, so its own assembly can't.
        Assert.Equal("Fos.TOPdesk.PowerShell", m.PowerShellAssembly);
        Assert.Equal("TOPdeskClient", m.ClientClass);
        Assert.Equal("Incident", m.Resources[0].OperationsProperty);
        Assert.Equal(["Connect-FosTOPdesk", "Disconnect-FosTOPdesk", "Get-FosTOPdeskIncident", "Invoke-FosTOPdeskRequest", "New-FosTOPdeskIncident", "Remove-FosTOPdeskIncident", "Set-FosTOPdeskIncident"], m.CmdletNames);
    }

    [Fact]
    public void Manifests_require_at_least_the_engine_they_were_built_against()
    {
        var m = ModuleModel.Create(Product, "Fos.Graph", [Config()]);
        Assert.Contains("RequiredModules      = @(@{ ModuleName = 'FosRest.Engine'; ModuleVersion = '0.3.1' })", ProjectEmitter.Manifest(m, "0.3.1-beta.2"));
    }

    [Fact]
    public void A_prerelease_product_s_manifest_splits_its_version_as_the_gallery_wants()
    {
        var product = new ProductDefinition
        {
            Name = "My API", Version = "0.2.0-preview.1", Engine = new EngineReference("Graph", null), Sources = [],
            ProjectUri = "https://example.com/fos", LicenseUri = "https://example.com/license",
            ReleaseNotes = "https://example.com/releases/v{version}", Tags = ["Service Desk", "rest"],
        };
        var manifest = ProjectEmitter.Manifest(ModuleModel.Create(product, "Fos.Graph", [Config()]), "0.3.1");

        Assert.Contains("ModuleVersion        = '0.2.0'", manifest);
        Assert.Contains("            Tags         = @('FosRest', 'REST', 'API', 'PSEdition_Core', 'MyAPI', 'ServiceDesk')\n", manifest);
        Assert.Contains("            ProjectUri   = 'https://example.com/fos'\n", manifest);
        Assert.Contains("            LicenseUri   = 'https://example.com/license'\n", manifest);
        Assert.Contains("            ReleaseNotes = 'https://example.com/releases/v0.2.0-preview.1'\n", manifest);
        Assert.Contains("            Prerelease   = 'preview1'\n", manifest);
    }

    [Theory]
    [InlineData("resource", "resourceValue")]
    [InlineData("query", "queryValue")]
    [InlineData("userId", "userId")]
    [InlineData("class", "@class")]
    public void A_path_parameter_never_takes_a_name_the_client_method_uses(string name, string expected) =>
        Assert.Equal(expected, ClientEmitter.Param(name));

    [Fact]
    public void A_product_s_notices_go_in_every_client_package_and_module()
    {
        var dir = Directory.CreateTempSubdirectory("fosrest-notices").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "THIRD-PARTY-NOTICES.txt"), "Spec: MIT, Copyright (c) Them\r\n");
            File.WriteAllText(Path.Combine(dir, "product.json"), """
                { "name": "X", "notices": "THIRD-PARTY-NOTICES.txt", "engine": { "name": "Graph", "baseUrl": "https://example.com" }, "sources": [] }
                """);
            var product = ProductDefinition.Load(Path.Combine(dir, "product.json"));
            Assert.Equal(Path.Combine(dir, "THIRD-PARTY-NOTICES.txt"), product.Notices);

            var client = ProjectEmitter.ClientProject(ModuleModel.Create(product, "Fos.Graph", [Config()]));
            Assert.Contains("""<None Include="..\..\THIRD-PARTY-NOTICES.txt" Pack="true" PackagePath="" Visible="false" />""", client);
            Assert.DoesNotContain("THIRD-PARTY", ProjectEmitter.ClientProject(ModuleModel.Create(Product, "Fos.Graph", [Config()])));

            var generated = ModuleGenerator.Generate(product, new Dictionary<string, List<ResourceConfig>> { ["Fos.Graph"] = [Config()] }, Path.Combine(dir, "out"), EngineReferenceMode.FromPackages("0.3.1"));
            Assert.Equal("Spec: MIT, Copyright (c) Them\n", File.ReadAllText(Path.Combine(dir, "out", "src", "THIRD-PARTY-NOTICES.txt")));
            Assert.Equal(Path.Combine(dir, "out", "src", "THIRD-PARTY-NOTICES.txt"), generated.NoticesFile);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void A_licensed_product_s_client_package_says_so()
    {
        var product = new ProductDefinition
        {
            Name = "X", Engine = new EngineReference("Graph", null), Sources = [], License = "MIT",
            ProjectUri = "https://example.com/fos", Tags = ["Service Desk"],
        };
        var props = ProjectEmitter.DirectoryBuildProps(product, EngineReferenceMode.FromPackages("0.3.1"));
        var client = ProjectEmitter.ClientProject(ModuleModel.Create(product, "Fos.Graph", [Config()]));

        Assert.Contains("<Copyright>Copyright (c) Foste IT ApS</Copyright>", props);
        Assert.Contains("<PackageLicenseExpression>MIT</PackageLicenseExpression>", props);
        Assert.Contains("<PackageProjectUrl>https://example.com/fos</PackageProjectUrl>", props);
        Assert.Contains("<PackageTags>fosrest;rest;api;client;ServiceDesk</PackageTags>", client);
        Assert.DoesNotContain("All rights reserved", props + ProjectEmitter.Manifest(ModuleModel.Create(product, "Fos.Graph", [Config()]), "0.3.1"));
        Assert.DoesNotContain("PackageLicenseExpression", ProjectEmitter.DirectoryBuildProps(Product, EngineReferenceMode.FromPackages("0.3.1")));
    }

    [Fact]
    public void A_release_s_manifest_has_no_prerelease_and_only_the_links_it_was_given()
    {
        var manifest = ProjectEmitter.Manifest(ModuleModel.Create(Product, "Fos.Graph", [Config()]), "0.3.1");

        Assert.Contains("ModuleVersion        = '0.1.0'", manifest);
        Assert.DoesNotContain("Prerelease", manifest);
        Assert.DoesNotContain("ProjectUri", manifest);
        Assert.Equal("", ProjectEmitter.ModulePrerelease("1.0.0+build.5"));
        Assert.Equal("rc2", ProjectEmitter.ModulePrerelease("1.0.0-rc.2+build.5"));
    }

    [Fact]
    public void Microsoft_engines_connect_with_the_entra_parameter_sets()
    {
        var graph = ModuleModel.Create(Product, "Fos.Graph", [Config()]);
        var code = CmdletEmitter.Engines(graph);
        Assert.Contains("DefaultParameterSetName = \"Interactive\"", code);
        Assert.Contains(": EntraConnectCmdletBase", code);
        Assert.Contains("-UseDeviceCode", code);

        var topdesk = ModuleModel.Create(Product, "Fos.TOPdesk", [Config("TOPdeskIncident", "TOPdesk")]);
        Assert.Contains(": ConnectSessionCmdletBase", CmdletEmitter.Engines(topdesk));

        Assert.True(CmdletEmitter.IsEntra(FosRest.Engine.BuiltInEngines.All.Single(e => e.Name == "Azure")));
        Assert.False(CmdletEmitter.IsEntra(new FosRest.Engine.EngineConfig { Name = "Forti", BaseUrl = "https://x", AuthScheme = FosRest.Engine.AuthScheme.OAuth2Password, TokenUrl = "https://customerapiauth.fortinet.com/api/v1/oauth/token/" }));
    }

    private static string ConnectOf(FosRest.Engine.EngineConfig engine)
    {
        var product = new ProductDefinition { Name = "Test", Engine = new EngineReference(engine.Name, engine), Sources = [] };
        var code = CmdletEmitter.Engines(ModuleModel.Create(product, $"Fos.{engine.Name}", [Config($"{engine.Name}Thing", engine.Name)]));
        // From its help (the examples) to the Disconnect.
        var start = code.LastIndexOf("/// <summary>", code.IndexOf("[Cmdlet(VerbsCommunications.Connect", StringComparison.Ordinal), StringComparison.Ordinal);
        return code[start..code.IndexOf("[Cmdlet(VerbsCommunications.Disconnect", start, StringComparison.Ordinal)].ReplaceLineEndings("\n");
    }

    [Fact]
    public void Connect_takes_only_what_the_engines_sign_in_needs()
    {
        var meraki = ConnectOf(new FosRest.Engine.EngineConfig { Name = "Meraki", BaseUrl = "https://api.meraki.com", AuthScheme = FosRest.Engine.AuthScheme.ApiKey });
        Assert.Contains(": ConnectCmdletBase", meraki);
        Assert.Contains("[Parameter(Mandatory = true)]\n    public string? ApiKey", meraki);
        Assert.Contains("AuthScheme = global::FosRest.Engine.AuthScheme.ApiKey,", meraki);
        foreach (var absent in new[] { "SkipCertificateCheck {", "Credential {", "ClientId {", "DefaultParameterSetName" })
            Assert.DoesNotContain(absent, meraki);
        // A fixed host can still be another: a region's (api.meraki.cn), when asked for.
        Assert.Contains("[Parameter]\n    public string? BaseUrl", meraki);
        Assert.Contains("BaseUrl = BaseUrl", meraki);

        // A host of its own: -BaseUrl, which it needs, and -SkipCertificateCheck. A credential rather than a name and password.
        var topdesk = ConnectOf(new FosRest.Engine.EngineConfig { Name = "TOPdesk", BaseUrl = "https://{topdesk_host}", AuthScheme = FosRest.Engine.AuthScheme.Basic });
        Assert.Contains("public string? BaseUrl", topdesk);
        Assert.Contains("[Credential]", topdesk);
        Assert.Contains("public SwitchParameter SkipCertificateCheck", topdesk);
        Assert.Contains("Username = Credential?.UserName, Password = Credential?.GetNetworkCredential().Password", topdesk);
        Assert.DoesNotContain("Username {", topdesk);
        Assert.DoesNotContain("ApiKey {", topdesk);
    }

    [Fact]
    public void Connect_has_a_parameter_set_for_each_sign_in_method()
    {
        var fmg = ConnectOf(new FosRest.Engine.EngineConfig
        {
            Name = "FortiManager", BaseUrl = "https://{fortimanager}", AuthScheme = FosRest.Engine.AuthScheme.JsonRpcLogin,
            OtherAuthSchemes = [FosRest.Engine.AuthScheme.ApiKey, FosRest.Engine.AuthScheme.OAuth2Password],
        });
        Assert.Contains("DefaultParameterSetName = \"JsonRpcLogin\"", fmg);
        Assert.Contains("[Parameter(Mandatory = true, ParameterSetName = \"ApiKey\")]", fmg);
        Assert.Contains("[Parameter(Mandatory = true, ParameterSetName = \"JsonRpcLogin\")]", fmg);
        Assert.Contains("[Parameter(Mandatory = true, ParameterSetName = \"OAuth2Password\")]", fmg);
        Assert.Contains("ParameterSetName switch { \"ApiKey\" => global::FosRest.Engine.AuthScheme.ApiKey, \"OAuth2Password\" => global::FosRest.Engine.AuthScheme.OAuth2Password, _ => global::FosRest.Engine.AuthScheme.JsonRpcLogin }", fmg);
        Assert.Contains("-ApiKey $env:API_KEY", fmg);
        // In every set, needed by every one: one attribute.
        Assert.Contains("[Parameter(Mandatory = true)]\n    public string? BaseUrl", fmg);

        // Two methods taking the same parameters couldn't be told apart.
        Assert.Throws<InvalidOperationException>(() => ConnectOf(new FosRest.Engine.EngineConfig
        {
            Name = "X", BaseUrl = "https://x", AuthScheme = FosRest.Engine.AuthScheme.Basic, OtherAuthSchemes = [FosRest.Engine.AuthScheme.JsonRpcLogin],
        }));
        // A plugin's sign-in takes what the plugin wants: every parameter.
        Assert.Contains(": ConnectSessionCmdletBase", ConnectOf(new FosRest.Engine.EngineConfig { Name = "X", BaseUrl = "https://x", AuthScheme = FosRest.Engine.AuthScheme.Custom }));
    }

    [Fact]
    public void Built_against_packages_the_engine_module_comes_from_the_restored_package()
    {
        var root = Directory.CreateTempSubdirectory("fosrest-assets-").FullName;
        try
        {
            // A restore's assets file: the package folders, and each library's path under them.
            var packages = Path.Combine(root, "packages") + Path.DirectorySeparatorChar;
            var module = Path.Combine(packages, "fosrest.engine.powershell", "0.3.0-preview.1", "module");
            Directory.CreateDirectory(module);
            File.WriteAllText(Path.Combine(module, "FosRest.Engine.psd1"), "@{}");
            var assets = Path.Combine(root, "project.assets.json");
            File.WriteAllText(assets, new System.Text.Json.Nodes.JsonObject
            {
                ["libraries"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["FosRest.Engine/0.3.0-preview.1"] = new System.Text.Json.Nodes.JsonObject { ["path"] = "fosrest.engine/0.3.0-preview.1" },
                    ["FosRest.Engine.PowerShell/0.3.0-preview.1"] = new System.Text.Json.Nodes.JsonObject { ["path"] = "fosrest.engine.powershell/0.3.0-preview.1" },
                },
                ["packageFolders"] = new System.Text.Json.Nodes.JsonObject { [packages] = new System.Text.Json.Nodes.JsonObject() },
            }.ToJsonString());

            Assert.Equal(Path.GetFullPath(module), Path.GetFullPath(ModuleGenerator.EnginePackageModule(assets)!));
            Assert.Null(ModuleGenerator.EnginePackageModule(Path.Combine(root, "missing.json")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Legacy_PS_module_names_still_map_to_a_client()
    {
        var m = ModuleModel.Create(Product, "PS.Azure.Compute", [Config("AzureDisk", "Azure")]);
        Assert.Equal("Fos.Azure.Compute", m.ClientProject);
        Assert.Equal("AzureComputeClient", m.ClientClass);
        Assert.Equal("Disk", m.Resources[0].OperationsProperty);
    }

    [Fact]
    public void Parameters_that_would_break_a_cmdlet_are_left_out_with_a_warning()
    {
        var m = ModuleModel.Create(Product, "PS.Graph", [Config()]);
        var r = m.Resources[0];
        // -Verbose is a common parameter; -UserId is the item path's id on Set (but fine on New, which posts to the collection).
        Assert.Equal(["DisplayName", "UserId", "ToJson", "Secret"], r.NewProperties.Select(p => p.Config.Param));
        Assert.Equal(["DisplayName", "ToJson"], r.SetProperties.Select(p => p.Config.Param));
        Assert.Contains(m.Warnings, w => w.Contains("-Verbose"));
        // The body class renames a property that clashes with its own members.
        Assert.Equal("ToJsonValue", r.BodyProperties.Single(p => p.Config.Param == "ToJson").CSharpName);
    }

    [Fact]
    public void A_parameter_named_Task_does_not_hide_the_type()
    {
        // Cloudflare's feedback has a "task" property: -Task on the cmdlet, which an unqualified Task would then mean.
        var c = Config();
        c.Properties.Add(new() { JsonName = "task", Param = "Task" });
        var m = ModuleModel.Create(Product, "PS.Graph", [c]);
        var code = string.Concat(CmdletEmitter.Resource(m, m.Resources[0]));
        Assert.Contains("public string? Task { get; set; }", code);
        Assert.DoesNotContain("override Task ", code);
        Assert.DoesNotContain("return Task.", code);
    }

    [Fact]
    public void An_optional_path_prefix_goes_to_the_path_it_stands_for_when_its_parameter_is_left_out()
    {
        // FortiManager: -Adom names the ADOM; without it, the global database.
        var optional = new OptionalPrefixConfig { Param = "Adom", Prefix = "/pm/config/adom/{Adom}", Without = "/pm/config/global" };
        var address = new ResourceConfig
        {
            Module = "Fos.FortiManager", Engine = "FortiManager", Noun = "FortiManagerFirewallAddress", Prefix = "Fos",
            ListPathTemplate = "/pm/config/adom/{Adom}/obj/firewall/address", ResourcePathTemplate = "/pm/config/adom/{Adom}/obj/firewall/address/{Address}",
            IdParam = "Address", Verbs = ["Get", "Remove"], OptionalPrefix = optional, QueryStyle = QueryStyles.Spec,
            ListQueryParameters = [new() { Name = "fields", Param = "Fields", Type = PropertyTypes.Json }],
            FixedParameters = new System.Text.Json.Nodes.JsonObject { ["apiver"] = 3 },
        };
        var copy = new ResourceConfig
        {
            Module = "Fos.FortiManager", Engine = "FortiManager", Noun = "FortiManagerFirewallAddress", Prefix = "Fos", OptionalPrefix = optional,
            Operation = new OperationConfig { Verb = "Copy", Method = "POST", PathTemplate = "/pm/config/adom/{Adom}/obj/firewall/address/{Address}", RpcMethod = "clone" },
            FixedParameters = new System.Text.Json.Nodes.JsonObject { ["apiver"] = 3 },
        };
        var m = ModuleModel.Create(Product, "Fos.FortiManager", [address, copy]);

        var client = ClientEmitter.Resource(m, m.Resources[0]);
        Assert.Contains("ListAsync(string? adom, ", client);
        Assert.Contains("""(string.IsNullOrEmpty(adom) ? $"/pm/config/global/obj/firewall/address" : $"/pm/config/adom/{Uri.EscapeDataString(adom)}/obj/firewall/address")""", client);
        var cmdlets = string.Concat(CmdletEmitter.Resource(m, m.Resources[0]));
        Assert.Contains("public string? Adom { get; set; }", cmdlets);
        Assert.Contains("/pm/config/global", cmdlets);
        // A JSON query parameter takes any object and sends it as JSON.
        Assert.Contains("public object? Fields { get; set; }", cmdlets);

        // Parameters every call sends (FortiAnalyzer's apiver): on the list, get and delete, and on the operation.
        const string Fixed = """fixedParameters: (JsonObject)JsonNode.Parse("{\"apiver\":3}")!""";
        Assert.Equal(3, client.Split(Fixed).Length - 1);
        var operation = m.Operations.Single();
        Assert.Contains("rpcMethod: \"clone\"", ClientEmitter.Operation(m, operation));
        Assert.Contains(Fixed, ClientEmitter.Operation(m, operation));
        Assert.Contains("""(string.IsNullOrEmpty(this.Adom) ? $"/pm/config/global/obj/firewall/address/{Uri.EscapeDataString(this.Address)}" : """, CmdletEmitter.Operation(m, operation));
    }

    [Fact]
    public void Duplicate_nouns_keep_the_last()
    {
        var first = Config();
        var second = Config();
        second.ApiVersion = "beta";
        var m = ModuleModel.Create(Product, "PS.Graph", [first, second]);
        Assert.Equal("beta", Assert.Single(m.Resources).Config.ApiVersion);
    }
}

