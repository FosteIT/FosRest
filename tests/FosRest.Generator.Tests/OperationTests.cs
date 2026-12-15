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

    // Files both ways: answers that aren't JSON (one the spec says, one only the product knows), and bodies that aren't.
    private const string FilesSpec = """
        openapi: 3.0.0
        servers: [ { url: "https://x.test/tas/api" } ]
        paths:
          /widgets:
            get: {}
          /widgets/id/{id}:
            get: {}
          /widgets/id/{id}/images:
            get: { responses: { "200": { content: { "*/*": { schema: { type: array, items: { type: object } } } } } } }
          /widgets/id/{id}/images/{fileName}:
            get: { responses: { "200": { content: { "*/*": {} } } } }
          /widgets/id/{id}/snapshot:
            get: { responses: { "200": { content: { image/jpeg: { schema: { type: string, format: binary } } } } } }
          /widgets/query:
            post: { requestBody: { required: true, content: { text/plain: { schema: { type: string } } } } }
          /widgets/id/{id}/content:
            put: { requestBody: { content: { application/octet-stream: { schema: { type: string, format: binary } } } } }
          /uploads:
            post: { requestBody: { content: { multipart/form-data: {} } } }
        """;

    // Coverage's judgement of paths left out, and names for actions that have none.
    private const string CoverageSpec = """
        openapi: 3.0.0
        servers: [ { url: "https://x.test/tas/api" } ]
        paths:
          /top/ases:
            get: { parameters: [ { name: os, in: query, schema: { type: string } } ] }
          /top/ases/os/{os}:
            get: {}
          /top/tlds:
            get: {}
          /top/tlds/spam/{spam}:
            get: {}
          /stacks:
            get: {}
          /stacks/{id}:
            get: {}
            delete: {}
          /stacks/{id}/remove:
            post: {}
          /v1/verify:
            post: {}
        """;

    private static async Task<(DraftResult Result, ProductDefinition Product)> Draft(List<string>? verbs, IReadOnlyList<string>? overrideVerbs = null,
        string spec = Spec, List<string>? fileAnswers = null)
    {
        var dir = Directory.CreateTempSubdirectory("fosrest-test-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "specs"));
            await File.WriteAllTextAsync(Path.Combine(dir, "specs", "widgets.yaml"), spec);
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
                        Verbs = verbs, Exclude = ["/secret/**"], FileAnswers = fileAnswers ?? [],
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
            // A PDF answer: a file, written to -OutFile.
            ["New-TOPdeskWidgetPrint"] = ("POST", "/tas/api/widgets/id/{WidgetId}/print", OperationBodies.None),
            // Left out: the resource's own New/Set/Remove, a URL-encoded body, an excluded path.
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
        Assert.True(configs["New-TOPdeskWidgetPrint"].Operation!.AnswersFile);
        Assert.False(update.Operation.AnswersFile);
        Assert.Equal(9, result.OperationCount);
    }

    [Fact]
    public async Task Operations_are_a_verb_a_read_only_source_leaves_out_and_the_override_puts_back()
    {
        var (readOnly, _) = await Draft(verbs: ["Get"]);
        Assert.Equal(0, readOnly.OperationCount);
        Assert.All(readOnly.Modules["Fos.TOPdesk"], c => Assert.Equal(["Get"], c.Verbs));

        var (all, _) = await Draft(verbs: ["Get"], overrideVerbs: ["*"]);
        Assert.Equal(9, all.OperationCount);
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

    [Fact]
    public async Task Files_are_read_to_OutFile_and_sent_as_text_bytes_or_an_unnamed_part()
    {
        var (result, product) = await Draft(verbs: null, spec: FilesSpec, fileAnswers: ["/**/images/*"]);
        var configs = result.Modules["Fos.TOPdesk"].Where(c => c.Operation is not null).ToDictionary(c => $"{c.Operation!.Verb}-{c.Noun}");
        Assert.Equal(["Get-TOPdeskWidgetImageFile", "Get-TOPdeskWidgetSnapshot", "New-TOPdeskUpload", "New-TOPdeskWidgetQuery", "Set-TOPdeskWidgetContent"], configs.Keys.Order());

        // The spec's image/jpeg, and */* the product says is a file - its name apart from the JSON list's Get-TOPdeskWidgetImage.
        Assert.True(configs["Get-TOPdeskWidgetSnapshot"].Operation!.AnswersFile);
        Assert.True(configs["Get-TOPdeskWidgetImageFile"].Operation!.AnswersFile);
        Assert.Contains(result.Modules["Fos.TOPdesk"], c => c.Noun == "TOPdeskWidgetImage" && c.Operation is null);
        var query = configs["New-TOPdeskWidgetQuery"].Operation!;
        Assert.Equal((OperationBodies.Text, "text/plain", true), (query.Body, query.ContentType, query.BodyRequired));
        var content = configs["Set-TOPdeskWidgetContent"].Operation!;
        Assert.Equal((OperationBodies.Binary, "application/octet-stream"), (content.Body, content.ContentType));
        Assert.Equal([("file", true)], configs["New-TOPdeskUpload"].Operation!.FormFields.Select(f => (f.Name, f.File)));
        Assert.All(result.Coverage, c => Assert.NotEqual(CoverageStatus.Missing, c.Status));

        var m = ModuleModel.Create(product, "Fos.TOPdesk", result.Modules["Fos.TOPdesk"]);
        Assert.Empty(m.Warnings);
        string Cmdlet(string name) => CmdletEmitter.Operation(m, m.Operations.Single(o => o.CmdletName == name));
        var snapshot = Cmdlet("Get-FosTOPdeskWidgetSnapshot");
        Assert.Contains("[Cmdlet(\"Get\", \"FosTOPdeskWidgetSnapshot\")]", snapshot);
        Assert.DoesNotContain("ShouldProcess", snapshot);
        Assert.Contains("public string? OutFile { get; set; }", snapshot);
        Assert.Contains("[OutputType(typeof(FosRestDownload), typeof(global::System.IO.FileInfo))]", snapshot);
        Assert.Contains("return base.WriteDownloadAsync(", snapshot);
        Assert.Contains("public string? Body { get; set; }", Cmdlet("New-FosTOPdeskWidgetQuery"));
        var upload = Cmdlet("Set-FosTOPdeskWidgetContent");
        Assert.Contains("public string? InFile { get; set; }", upload);
        Assert.Contains("File.ReadAllBytes(base.ResolvePath(inFile))", upload);
        Assert.Contains("base.ShouldProcess(", upload);

        string Client(string name) => ClientEmitter.Operation(m, m.Operations.Single(o => o.CmdletName == name));
        Assert.Contains("public Task<FosRestDownload?> GetWidgetSnapshotAsync(string widgetId,", Client("Get-FosTOPdeskWidgetSnapshot"));
        Assert.Contains("_client.Context.Client.DownloadAsync(request,", Client("Get-FosTOPdeskWidgetSnapshot"));
        Assert.Contains("string body,", Client("New-FosTOPdeskWidgetQuery"));
        Assert.Contains("contentType: \"text/plain\"", Client("New-FosTOPdeskWidgetQuery"));
        Assert.Contains("Stream? body = null,", Client("Set-FosTOPdeskWidgetContent"));
    }

    [Fact]
    public async Task Coverage_tells_a_twin_from_a_path_left_out_and_actions_get_names()
    {
        var (result, _) = await Draft(verbs: null, spec: CoverageSpec);
        OperationCoverage Of(string method, string path) => result.Coverage.Single(c => c.Method == method && c.Path == path);

        // The plain list filters by os: the path by os is reached through it. Not so spam.
        Assert.Equal((CoverageStatus.SameByAnotherKey, "Get-FosTOPdeskTopAse"), (Of("GET", "/top/ases/os/{os}").Status, Of("GET", "/top/ases/os/{os}").Cmdlet));
        var spam = Of("GET", "/top/tlds/spam/{spam}");
        Assert.Equal(CoverageStatus.Missing, spam.Status);
        Assert.Contains("can't take spam", spam.Reason);

        // /remove beside the stack's own Remove; /v1/verify, nothing but the action to name it.
        Assert.Equal("Invoke-FosTOPdeskStackRemove", Of("POST", "/stacks/{id}/remove").Cmdlet);
        Assert.Equal("Invoke-FosTOPdeskVerify", Of("POST", "/v1/verify").Cmdlet);
    }
}
