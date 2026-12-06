using FosRest.Engine;
using FosRest.Generator.Drafting;
using FosRest.Generator.Emit;
using FosRest.Generator.Model;
using FosRest.Generator.Products;

namespace FosRest.Generator.Tests;

public class OperationTests
{
    private const string Spec = """
        openapi: 3.0.0
        servers: [ { url: "https://x.test/tas/api" } ]
        components:
          schemas:
            Widget: { type: object, properties: { name: { type: string }, size: { type: integer } } }
        paths:
          /widgets:
            get: {}
            post: { requestBody: { content: { application/json: { schema: { $ref: "#/components/schemas/Widget" } } } } }
          /widgets/id/{id}:
            get: {}
            put: { requestBody: { content: { application/json: { schema: { $ref: "#/components/schemas/Widget" } } } } }
            patch: { requestBody: { content: { "application/merge-patch+json": { schema: { $ref: "#/components/schemas/Widget" } } } } }
            delete: {}
          /widgets/number/{number}:
            get: {}
            patch: { requestBody: { content: { application/json: { schema: { $ref: "#/components/schemas/Widget" } } } } }
          /widgets/id/{id}/archive:
            put: { summary: Archive a widget, requestBody: { content: { application/json: { schema: { type: object, properties: { reason: { type: string } } } } } } }
          /widgets/id/{id}/copy: { post: {} }
          /widgets/id/{id}/reject: { post: {} }
          /widgets/id/{id}/attachments:
            get: {}
            post:
              requestBody:
                content:
                  multipart/form-data:
                    schema: { type: object, required: [file], properties: { file: { type: string, format: binary }, hidden: { type: boolean }, note: { type: string } } }
          /widgets/id/{id}/tags:
            post: { requestBody: { required: true, content: { application/json: { schema: { type: array, items: { type: string } } } } } }
            delete: { requestBody: { content: { application/json: { schema: { type: array, items: { type: string } } } } } }
          /widgets/filter:
            post: { operationId: getWidgetsAdvanced, requestBody: { content: { application/json: { schema: { type: object } } } } }
          /widgets/id/{id}/print:
            post: { responses: { "200": { content: { application/pdf: {} } } } }
          /token:
            post: { requestBody: { content: { application/x-www-form-urlencoded: { schema: { type: object } } } } }
          /secret/rotate: { post: {} }
        """;

    private static async Task<(DraftResult Result, ProductDefinition Product)> Draft(List<string>? verbs, IReadOnlyList<string>? overrideVerbs = null)
    {
        var dir = Directory.CreateTempSubdirectory("fosrest-test-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "specs"));
            await File.WriteAllTextAsync(Path.Combine(dir, "specs", "widgets.yaml"), Spec);
            var product = new ProductDefinition
            {
                Name = "TOPdesk",
                Engine = new EngineReference("TOPdesk", new EngineConfig { Name = "TOPdesk", BaseUrl = "https://{topdesk_host}" }),
                Sources =
                [
                    new SourceDefinition
                    {
                        Kind = SourceKind.SwaggerTopLevel, Spec = "specs/*", Convention = CrudConvention.Rest, ScopeTokens = [], ItemPathPatterns = ["{list}/id/{id}"],
                        ServerUrl = ServerUrlMode.PathOnly, NestedResources = true, OperationCmdlets = true, QueryParameters = QueryStyles.Spec,
                        Verbs = verbs, Exclude = ["/secret/**"],
                        Module = "Fos.TOPdesk", Noun = "TOPdesk{Parent}{Singular}", CollisionNoun = "TOPdesk{Service}{Parent}{Singular}",
                    },
                ],
            };
            var result = await ProductDrafter.DraftAsync(product, new DraftOptions { ProductDirectory = dir, Log = new CollectingDraftLog(), Verbs = overrideVerbs });
            return (result, product);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public async Task Every_write_the_resources_dont_send_becomes_an_operation_cmdlet_named_after_its_path()
    {
        var (result, _) = await Draft(verbs: null);
        var operations = result.Modules["Fos.TOPdesk"].Where(c => c.Operation is not null)
            .ToDictionary(c => $"{c.Operation!.Verb}-{c.Noun}", c => (c.Operation!.Method, c.Operation.PathTemplate, c.Operation.Body));

        Assert.Equal(new Dictionary<string, (string, string, string)>
        {
            // A PATCH beside the resource's PUT: Set is taken, so Update. The same PATCH by number is the same operation.
            ["Update-TOPdeskWidget"] = ("PATCH", "/tas/api/widgets/id/{Id}", OperationBodies.Properties),
            // Actions: an approved verb (or near one) as the verb, anything else after Invoke; the item keeps its -Id.
            ["Invoke-TOPdeskWidgetArchive"] = ("PUT", "/tas/api/widgets/id/{Id}/archive", OperationBodies.Properties),
            ["Copy-TOPdeskWidget"] = ("POST", "/tas/api/widgets/id/{Id}/copy", OperationBodies.None),
            ["Deny-TOPdeskWidget"] = ("POST", "/tas/api/widgets/id/{Id}/reject", OperationBodies.None),
            ["Search-TOPdeskWidget"] = ("POST", "/tas/api/widgets/filter", OperationBodies.Json),
            // Under an item: the nested resource's noun, the parent's key named after it.
            ["New-TOPdeskWidgetAttachment"] = ("POST", "/tas/api/widgets/id/{WidgetId}/attachments", OperationBodies.Multipart),
            ["New-TOPdeskWidgetTag"] = ("POST", "/tas/api/widgets/id/{WidgetId}/tags", OperationBodies.Json),
            ["Remove-TOPdeskWidgetTag"] = ("DELETE", "/tas/api/widgets/id/{WidgetId}/tags", OperationBodies.Json),
            // Left out: the resource's own New/Set/Remove, a PDF answer, a URL-encoded body, an excluded path.
        }, operations);

        var configs = result.Modules["Fos.TOPdesk"].Where(c => c.Operation is not null).ToDictionary(c => $"{c.Operation!.Verb}-{c.Noun}");
        var update = configs["Update-TOPdeskWidget"];
        Assert.Equal("application/merge-patch+json", update.Operation!.ContentType);
        Assert.Equal(["name", "size"], update.Properties.Select(p => p.JsonName));
        Assert.Equal("Archive a widget", configs["Invoke-TOPdeskWidgetArchive"].Docs!["Operation"]);

        var upload = configs["New-TOPdeskWidgetAttachment"].Operation!;
        Assert.Equal([("file", true, true, "string"), ("hidden", false, false, "bool"), ("note", false, false, "string")],
            upload.FormFields.Select(f => (f.Name, f.File, f.Required, f.Type)));
        Assert.True(configs["New-TOPdeskWidgetTag"].Operation!.BodyRequired);
        Assert.False(configs["Remove-TOPdeskWidgetTag"].Operation!.BodyRequired);
        Assert.Equal(8, result.OperationCount);
    }

    [Fact]
    public async Task Operations_are_a_verb_a_read_only_source_leaves_out_and_the_override_puts_back()
    {
        var (readOnly, _) = await Draft(verbs: ["Get"]);
        Assert.Equal(0, readOnly.OperationCount);
        Assert.All(readOnly.Modules["Fos.TOPdesk"], c => Assert.Equal(["Get"], c.Verbs));

        var (all, _) = await Draft(verbs: ["Get"], overrideVerbs: ["*"]);
        Assert.Equal(8, all.OperationCount);
        Assert.Contains(all.Modules["Fos.TOPdesk"], c => c.Verbs.Contains("Remove"));

        // Operations without New/Set/Remove: those become operations too, under the same names.
        var (operationsOnly, _) = await Draft(verbs: ["Get"], overrideVerbs: ["Get", "Operations"]);
        var names = operationsOnly.Modules["Fos.TOPdesk"].Where(c => c.Operation is not null).Select(c => $"{c.Operation!.Verb}-{c.Noun}").ToList();
        Assert.Contains("New-TOPdeskWidget", names);
        Assert.Contains("Set-TOPdeskWidget", names);
        Assert.Contains("Remove-TOPdeskWidget", names);
    }

    [Fact]
    public async Task Operation_cmdlets_confirm_and_upload_files_by_path()
    {
        var (result, product) = await Draft(verbs: null);
        var m = ModuleModel.Create(product, "Fos.TOPdesk", result.Modules["Fos.TOPdesk"]);
        Assert.Contains("Invoke-FosTOPdeskWidgetArchive", m.CmdletNames);
        Assert.Contains("Remove-FosTOPdeskWidget", m.CmdletNames);
        Assert.Empty(m.Warnings);

        string Cmdlet(string name) => CmdletEmitter.Operation(m, m.Operations.Single(o => o.CmdletName == name));
        Assert.Contains("ConfirmImpact = ConfirmImpact.High", Cmdlet("Remove-FosTOPdeskWidgetTag"));
        var archive = Cmdlet("Invoke-FosTOPdeskWidgetArchive");
        Assert.Contains("SupportsShouldProcess = true, ConfirmImpact = ConfirmImpact.Medium", archive);
        Assert.Contains("base.ShouldProcess(\"TOPdesk \" + $\"/tas/api/widgets/id/{Uri.EscapeDataString(this.Id)}/archive\", \"PUT\")", archive);

        var upload = Cmdlet("New-FosTOPdeskWidgetAttachment");
        Assert.Contains("body.Add(\"file\", FosRestFile.FromPath(base.ResolvePath(", upload);
        Assert.Contains("public SwitchParameter Hidden", upload);
        Assert.Contains("[Parameter(Mandatory = true)]\n    public string? File", upload);

        var client = ClientEmitter.Operation(m, m.Operations.Single(o => o.CmdletName == "Update-FosTOPdeskWidget"));
        Assert.Contains("public Task<JsonNode?> UpdateWidgetAsync(string id, UpdateTOPdeskWidgetBody? body = null,", client);
        Assert.Contains("contentType: \"application/merge-patch+json\"", client);
    }
}
