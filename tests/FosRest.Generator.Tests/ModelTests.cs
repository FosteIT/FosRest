using FosRest.Engine;
using FosRest.Generator.Drafting;
using FosRest.Generator.Emit;
using FosRest.Generator.Model;
using FosRest.Generator.Products;

namespace FosRest.Generator.Tests;

public class ModelTests
{
    private const string Tickets = """
        openapi: 3.0.0
        servers: [ { url: "https://x.test/api" } ]
        components:
          schemas:
            Base: { type: object, properties: { id: { type: string }, created: { type: string, format: date-time } } }
            Ticket:
              description: A ticket.
              allOf:
                - $ref: "#/components/schemas/Base"
                - type: object
                  properties:
                    number: { type: integer, format: int32 }
                    count: { type: integer }
                    score: { type: number }
                    open: { type: boolean }
                    caller: { type: object, properties: { name: { type: string } } }
                    tags: { type: array, items: { type: string } }
                    labels: { type: object, additionalProperties: { type: string } }
                    extra: { type: object }
                    either: { oneOf: [ { type: string }, { type: integer } ] }
                    ticket: { type: string, description: The ticket's own name. }
                    Open: { type: string }
                    person: { $ref: "#/components/schemas/Person" }
                    status: { $ref: "#/components/schemas/Status" }
                    parent: { $ref: "#/components/schemas/Ticket" }
            Person: { type: object, properties: { id: { type: string }, name: { type: string } } }
            Status: { type: object, properties: { id: { type: string } } }
        paths:
          /tickets:
            get: { responses: { "200": { content: { application/json: { schema: { type: object, properties: { results: { type: array, items: { $ref: "#/components/schemas/Ticket" } } } } } } } } }
          /tickets/id/{id}:
            get: { responses: { "200": { content: { application/json: { schema: { $ref: "#/components/schemas/Ticket" } } } } } }
          /tickets/id/{id}/watchers:
            get: { responses: { "200": { content: { application/json: { schema: { type: array, items: { $ref: "#/components/schemas/Person" } } } } } } }
          /tickets/id/{id}/archive:
            post: { responses: { "200": { content: { application/json: { schema: { $ref: "#/components/schemas/Status" } } } } } }
          /counts:
            get: { responses: { "200": { content: { application/json: { schema: { type: integer } } } } } }
        """;

    private const string Changes = """
        openapi: 3.0.0
        servers: [ { url: "https://x.test/api" } ]
        components:
          schemas:
            Person: { type: object, properties: { id: { type: string }, name: { type: string } } }
            Status: { type: object, properties: { id: { type: string }, label: { type: string } } }
            Change: { type: object, properties: { id: { type: string }, status: { $ref: "#/components/schemas/Status" }, owner: { $ref: "#/components/schemas/Person" } } }
        paths:
          /changes:
            get: { responses: { "200": { content: { application/json: { schema: { type: array, items: { $ref: "#/components/schemas/Change" } } } } } } }
          /changes/id/{id}:
            get: { responses: { "200": { content: { application/json: { schema: { $ref: "#/components/schemas/Change" } } } } } }
        """;

    private static async Task<(DraftResult Result, ProductDefinition Product)> Draft(bool models = true, bool outputTypes = false, PropertyNameStyle propertyNames = PropertyNameStyle.Api)
    {
        var dir = Directory.CreateTempSubdirectory("fosrest-test-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "specs"));
            await File.WriteAllTextAsync(Path.Combine(dir, "specs", "tickets.yaml"), Tickets);
            await File.WriteAllTextAsync(Path.Combine(dir, "specs", "changes.yaml"), Changes);
            var product = new ProductDefinition
            {
                Name = "TOPdesk",
                OutputTypes = outputTypes,
                PropertyNames = propertyNames,
                Engine = new EngineReference("TOPdesk", new EngineConfig { Name = "TOPdesk", BaseUrl = "https://x.test", ItemsPaths = ["results"] }),
                Sources =
                [
                    new SourceDefinition
                    {
                        Kind = SourceKind.SwaggerTopLevel, Spec = "specs/*", Convention = CrudConvention.Rest, ScopeTokens = [], ItemPathPatterns = ["{list}/id/{id}"],
                        ServerUrl = ServerUrlMode.PathOnly, NestedResources = true, OperationCmdlets = true, Models = models,
                        Module = "Fos.TOPdesk", Noun = "TOPdesk{Parent}{Singular}",
                    },
                ],
            };
            var result = await ProductDrafter.DraftAsync(product, new DraftOptions { ProductDirectory = dir, Log = new CollectingDraftLog() });
            return (result, product);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public async Task Answers_become_models_named_after_their_definitions()
    {
        var (result, _) = await Draft();
        var models = result.Models["Fos.TOPdesk"].ToDictionary(m => m.Name);

        // Person is the same in both files: one model. Status differs: each takes its service's name.
        Assert.Equal(["Change", "ChangesStatus", "Person", "Ticket", "TicketCaller", "TicketsStatus"], models.Keys.Order(StringComparer.Ordinal));

        var ticket = models["Ticket"];
        Assert.Equal("A ticket.", ticket.Description);
        Assert.Equal(
            [
                ("id", "Id", "string"), ("created", "Created", "datetime"), // allOf: the base's first
                ("number", "Number", "int"), ("count", "Count", "long"), ("score", "Score", "double"), ("open", "Open", "bool"),
                ("caller", "Caller", "model:TicketCaller"), ("tags", "Tags", "list:string"), ("labels", "Labels", "map:string"),
                ("extra", "Extra", "object"), ("either", "Either", "json"),
                ("ticket", "TicketValue", "string"), // never the class's own name
                // "Open" differs from "open" only in case: left to AdditionalProperties.
                ("person", "Person", "model:Person"), ("status", "Status", "model:TicketsStatus"), ("parent", "Parent", "model:Ticket"),
            ],
            ticket.Properties.Select(p => (p.JsonName, p.Name, p.Type)));
        Assert.Equal("The ticket's own name.", ticket.Properties.Single(p => p.JsonName == "ticket").Description);
        Assert.Equal("model:ChangesStatus", models["Change"].Properties.Single(p => p.JsonName == "status").Type);
    }

    [Fact]
    public async Task Each_method_knows_its_model()
    {
        var (result, _) = await Draft();
        var configs = result.Modules["Fos.TOPdesk"].ToDictionary(c => c.Operation is null ? c.Noun : c.Operation.Verb + "-" + c.Noun);

        // A list's item: in the engine's envelope (results), or the array's.
        Assert.Equal(new Dictionary<string, string> { ["List"] = "model:Ticket", ["Get"] = "model:Ticket" }, configs["TOPdeskTicket"].Models);
        Assert.Equal(new Dictionary<string, string> { ["List"] = "model:Person" }, configs["TOPdeskTicketWatcher"].Models);
        Assert.Equal(new Dictionary<string, string> { ["List"] = "model:Change", ["Get"] = "model:Change" }, configs["TOPdeskChange"].Models);
        Assert.Equal(new Dictionary<string, string> { ["Operation"] = "model:TicketsStatus" }, configs["Invoke-TOPdeskTicketArchive"].Models);
        // A number is no model.
        Assert.Null(configs["TOPdeskCount"].Models);
    }

    [Fact]
    public async Task Models_are_opt_in()
    {
        var (result, _) = await Draft(models: false);
        Assert.Empty(result.Models);
        Assert.All(result.Modules["Fos.TOPdesk"], c => Assert.Null(c.Models));
    }

    [Fact]
    public async Task The_client_returns_models_and_keeps_the_json_beside_them_for_the_cmdlets()
    {
        var (result, product) = await Draft();
        var m = ModuleModel.Create(product, "Fos.TOPdesk", result.Modules["Fos.TOPdesk"], result.Models["Fos.TOPdesk"]);
        Assert.Empty(m.Warnings);
        var ticket = m.Resources.Single(r => r.Config.Noun == "TOPdeskTicket");

        // Dependency injection makes one per connection.
        Assert.Contains("public sealed partial class TOPdeskClient : IFosRestClient<TOPdeskClient>", ClientEmitter.Client(m));
        Assert.Contains("public static TOPdeskClient Create(FosRestContext context, IFosRestHost? host = null)", ClientEmitter.Client(m));
        var client = ClientEmitter.Resource(m, ticket);
        Assert.Contains("public IAsyncEnumerable<global::Fos.TOPdesk.Models.Ticket> ListAsync(", client);
        Assert.Contains("FosRestModels.ToModels(ListJsonAsync(apiVersion, cancellationToken), global::Fos.TOPdesk.Models.TOPdeskJsonContext.Default.TicketModel, cancellationToken)", client);
        Assert.Contains("public IAsyncEnumerable<JsonNode?> ListJsonAsync(", client);
        Assert.Contains("public Task<global::Fos.TOPdesk.Models.Ticket?> GetAsync(string id, ", client);
        Assert.Contains("public Task<JsonNode?> GetJsonAsync(string id, ", client);
        // The cmdlets show the JSON as the API sent it.
        var cmdlets = CmdletEmitter.Resource(m, ticket);
        Assert.Contains(".GetJsonAsync(", cmdlets);
        Assert.Contains(".ListJsonAsync(", cmdlets);
        Assert.DoesNotContain(".GetAsync(", cmdlets);

        var close = m.Operations.Single(o => o.CmdletName == "Invoke-FosTOPdeskTicketArchive");
        Assert.Contains("public Task<global::Fos.TOPdesk.Models.TicketsStatus?> InvokeTicketArchiveAsync(string id, string? apiVersion = null, CancellationToken cancellationToken = default) => FosRestModels.ToModelAsync(InvokeTicketArchiveJsonAsync(id, apiVersion, cancellationToken)",
            ClientEmitter.Operation(m, close));
        Assert.Contains(".Operations.InvokeTicketArchiveJsonAsync(", CmdletEmitter.Operation(m, close));

        var model = ModelEmitter.Model(m, result.Models["Fos.TOPdesk"].Single(x => x.Name == "Ticket"));
        Assert.Contains("namespace Fos.TOPdesk.Models;", model);
        Assert.Contains("[global::System.Text.Json.Serialization.JsonPropertyName(\"ticket\")]\n    public string? TicketValue { get; set; }", model.ReplaceLineEndings("\n"));
        Assert.Contains("public global::System.Collections.Generic.Dictionary<string, string?>? Labels { get; set; }", model);
        Assert.Contains("public global::System.Collections.Generic.List<string?>? Tags { get; set; }", model);
        Assert.Contains("public global::System.DateTimeOffset? Created { get; set; }", model);
        Assert.Contains("public global::Fos.TOPdesk.Models.Ticket? Parent { get; set; }", model);
        Assert.Contains("[global::System.Text.Json.Serialization.JsonExtensionData]", model);

        var context = ModelEmitter.Context(m);
        Assert.Contains("public sealed partial class TOPdeskJsonContext : global::System.Text.Json.Serialization.JsonSerializerContext", context);
        Assert.Contains("[global::System.Text.Json.Serialization.JsonSerializable(typeof(Ticket), TypeInfoPropertyName = \"TicketModel\")]", context);
        Assert.Contains("typeof(global::FosRest.Engine.FosRestDateTimeOffsetConverter)", context);
    }

    [Fact]
    public async Task Configs_without_their_model_fall_back_to_json_with_a_warning()
    {
        var (result, product) = await Draft();
        var m = ModuleModel.Create(product, "Fos.TOPdesk", result.Modules["Fos.TOPdesk"], result.Models["Fos.TOPdesk"].Where(x => x.Name != "Ticket").ToList());
        Assert.Contains(m.Warnings, w => w.Contains("model 'Ticket'"));
        var client = ClientEmitter.Resource(m, m.Resources.Single(r => r.Config.Noun == "TOPdeskTicket"));
        Assert.Contains("public Task<JsonNode?> GetAsync(", client);
        Assert.DoesNotContain("GetJsonAsync", client);
    }

    [Fact]
    public async Task Cmdlets_declare_the_models_they_write_as_powershell_types_of_json_names()
    {
        var (result, product) = await Draft(outputTypes: true);
        var m = ModuleModel.Create(product, "Fos.TOPdesk", result.Modules["Fos.TOPdesk"], result.Models["Fos.TOPdesk"]);
        Assert.True(m.HasOutputTypes);
        string Cmdlets(string noun) => CmdletEmitter.Resource(m, m.Resources.Single(r => r.Config.Noun == noun));

        // List and get write the same model: one attribute.
        var ticket = Cmdlets("TOPdeskTicket");
        Assert.Contains("[OutputType(\"Fos.TOPdesk.Ticket\")]", ticket);
        Assert.DoesNotContain("typeof(PSObject)", ticket);
        Assert.Contains("[OutputType(\"Fos.TOPdesk.Person\")]", Cmdlets("TOPdeskTicketWatcher"));
        Assert.Contains("[OutputType(\"Fos.TOPdesk.TicketsStatus\")]", CmdletEmitter.Operation(m, m.Operations.Single(o => o.CmdletName == "Invoke-FosTOPdeskTicketArchive")));
        // A number has no model.
        Assert.Contains("[OutputType(typeof(PSObject))]", Cmdlets("TOPdeskCount"));
        Assert.Contains("TypesToProcess       = @('Fos.TOPdesk.Types.ps1xml')", ProjectEmitter.Manifest(m, "0.3.1"));

        var types = System.Xml.Linq.XDocument.Parse(TypesEmitter.Types(m)).Root!.Elements("Type")
            .ToDictionary(t => (string)t.Element("Name")!, t => t.Element("Members")!.Elements("ScriptProperty").ToDictionary(p => (string)p.Element("Name")!, p => (string)p.Element("GetScriptBlock")!));
        var t = types["Fos.TOPdesk.Ticket"];
        // The JSON's names, not the C# ones (ticket, not TicketValue); "Open" was dropped beside "open" as on the model.
        Assert.Equal(["id", "created", "number", "count", "score", "open", "caller", "tags", "labels", "extra", "either", "ticket", "person", "status", "parent"], t.Keys);
        Assert.Equal("[OutputType([string])] param()", t["id"]);
        Assert.Equal("[OutputType([datetime])] param()", t["created"]);
        Assert.Equal("[OutputType([long])] param()", t["number"]);
        Assert.Equal("[OutputType([double])] param()", t["score"]);
        Assert.Equal("[OutputType([bool])] param()", t["open"]);
        Assert.Equal("[OutputType('Fos.TOPdesk.TicketCaller')] param()", t["caller"]);
        Assert.Equal("[OutputType([string])] param()", t["tags"]); // a list completes as its items
        Assert.Equal("param()", t["labels"]);
        Assert.Equal("param()", t["either"]);
        Assert.Equal("[OutputType('Fos.TOPdesk.Ticket')] param()", t["parent"]);
        Assert.Equal(["name"], types["Fos.TOPdesk.TicketCaller"].Keys);
    }

    [Fact]
    public async Task Output_types_are_opt_in_and_never_name_a_client_class()
    {
        var (result, product) = await Draft();
        var m = ModuleModel.Create(product, "Fos.TOPdesk", result.Modules["Fos.TOPdesk"], result.Models["Fos.TOPdesk"]);
        Assert.False(m.HasOutputTypes);
        Assert.DoesNotContain("OutputType(\"", CmdletEmitter.Resource(m, m.Resources.Single(r => r.Config.Noun == "TOPdeskTicket")));
        Assert.DoesNotContain("TypesToProcess", ProjectEmitter.Manifest(m, "0.3.1"));

        // Fos.TOPdesk.TOPdeskTicketOperations is a client class: PowerShell would complete its members, not the JSON's.
        Assert.Equal("Fos.TOPdesk.TOPdeskTicketOperations#Json", m.OutputTypeName("TOPdeskTicketOperations"));
        Assert.Equal("Fos.TOPdesk.Ticket", m.OutputTypeName("Ticket"));
    }

    [Fact]
    public async Task PascalCase_cmdlets_write_the_models_names_and_declare_their_classes()
    {
        var (result, product) = await Draft(outputTypes: true, propertyNames: PropertyNameStyle.PascalCase);
        var m = ModuleModel.Create(product, "Fos.TOPdesk", result.Modules["Fos.TOPdesk"], result.Models["Fos.TOPdesk"]);
        Assert.True(m.PascalCase);
        // The classes take the place of type data.
        Assert.False(m.HasOutputTypes);
        Assert.DoesNotContain("TypesToProcess", ProjectEmitter.Manifest(m, "0.3.1"));

        var ticket = CmdletEmitter.Resource(m, m.Resources.Single(r => r.Config.Noun == "TOPdeskTicket"));
        Assert.Contains("[OutputType(typeof(global::Fos.TOPdesk.Objects.Ticket))]", ticket);
        Assert.Matches(@"base\.WriteGetAsync\(operations\.GetJsonAsync\(this\.Id, [^\n]*base\.CancellationToken\), typeof\(global::Fos\.TOPdesk\.Objects\.Ticket\)\)", ticket);
        Assert.Matches(@"base\.WriteListAsync\(operations\.ListJsonAsync\([^\n]*base\.CancellationToken\), typeof\(global::Fos\.TOPdesk\.Objects\.Ticket\)\)", ticket);
        var archive = CmdletEmitter.Operation(m, m.Operations.Single(o => o.CmdletName == "Invoke-FosTOPdeskTicketArchive"));
        Assert.Contains("[OutputType(typeof(global::Fos.TOPdesk.Objects.TicketsStatus))]", archive);
        Assert.Contains("base.CancellationToken), typeof(global::Fos.TOPdesk.Objects.TicketsStatus))", archive);
        // A number has no class, and is written as it is.
        var count = CmdletEmitter.Resource(m, m.Resources.Single(r => r.Config.Noun == "TOPdeskCount"));
        Assert.Contains("[OutputType(typeof(PSObject))]", count);
        Assert.DoesNotContain("typeof(global::", count);

        // A hashtable parameter stands for the class of the resource's property of its name: its names go back to the API's.
        var ticketConfig = m.Resources.Single(r => r.Config.Noun == "TOPdeskTicket").Config;
        Assert.Equal(", typeof(global::Fos.TOPdesk.Objects.TicketCaller)", m.BodyShapeArgument(ticketConfig, "caller"));
        Assert.Equal(", typeof(global::Fos.TOPdesk.Objects.Ticket)", m.BodyShapeArgument(ticketConfig, "Parent"));
        Assert.Equal("", m.BodyShapeArgument(ticketConfig, "labels")); // a map of text: nothing to rename
        Assert.Equal("", m.BodyShapeArgument(ticketConfig, "unknown"));

        var objects = ModelEmitter.Objects(m).ReplaceLineEndings("\n");
        Assert.Contains("namespace Fos.TOPdesk.Objects;", objects);
        var t = objects[objects.IndexOf("internal sealed class Ticket\n", StringComparison.Ordinal)..];
        t = t[..t.IndexOf("\n}", StringComparison.Ordinal)];
        // What the objects hold: Int64, DateTime, arrays (completion steps through those, not lists), PSObject.
        Assert.Contains("[global::FosRest.Engine.PowerShell.FosRestJson(\"id\")] public string Id { get; set; }", t);
        Assert.Contains("[global::FosRest.Engine.PowerShell.FosRestJson(\"created\")] public global::System.DateTime Created { get; set; }", t);
        Assert.Contains("public long Number { get; set; }", t);
        Assert.Contains("public double Score { get; set; }", t);
        Assert.Contains("public bool Open { get; set; }", t);
        Assert.Contains("public global::Fos.TOPdesk.Objects.TicketCaller Caller { get; set; }", t);
        Assert.Contains("public string[] Tags { get; set; }", t);
        Assert.Contains("public global::System.Management.Automation.PSObject Labels { get; set; }", t);
        Assert.Contains("public object Either { get; set; }", t);
        Assert.Contains("[global::FosRest.Engine.PowerShell.FosRestJson(\"ticket\")] public string TicketValue { get; set; }", t);
        Assert.Contains("public global::Fos.TOPdesk.Objects.Ticket Parent { get; set; }", t);
    }

    [Fact]
    public void Objects_of_several_shapes_are_one_class_of_them_all()
    {
        // Cloudflare's DNS record: allOf [anyOf [one record type, another], what every record has].
        var document = System.Text.Json.Nodes.JsonNode.Parse("""
            {"components": {"schemas": {
              "Record": {"type": "object", "allOf": [
                {"anyOf": [{"$ref": "#/components/schemas/A"}, {"$ref": "#/components/schemas/Mx"}]},
                {"properties": {"id": {"type": "string"}, "created_on": {"type": "string", "format": "date-time"}}}]},
              "A": {"properties": {"name": {"type": "string"}, "type": {"type": "string"}, "ttl": {"type": "integer"}, "data": {"type": "object", "properties": {"ip": {"type": "string"}}}}},
              "Mx": {"properties": {"name": {"type": "string"}, "type": {"type": "string", "enum": ["MX"]}, "priority": {"type": "integer"}, "ttl": {"type": "string"},
                                    "data": {"type": "object", "properties": {"target": {"type": "string"}, "port": {"type": "integer"}}}}},
              "Answer": {"oneOf": [{"$ref": "#/components/schemas/A"}, {"$ref": "#/components/schemas/Mx"}, {"type": "null"}]},
              "Mixed": {"oneOf": [{"type": "string"}, {"$ref": "#/components/schemas/A"}]}
            }}}
            """)!.AsObject();
        static System.Text.Json.Nodes.JsonNode Answering(string schema) =>
            System.Text.Json.Nodes.JsonNode.Parse("""{"responses": {"200": {"content": {"application/json": {"schema": """ + schema + "} } } } }")!;

        var builder = new ModelBuilder([]);
        var record = builder.ResponseType(document, "dns", "Dns", Answering("""{"$ref": "#/components/schemas/Record"}"""), "Record");
        var holder = builder.ResponseType(document, "dns", "Dns", Answering("""
            {"type": "object", "properties": {"answer": {"$ref": "#/components/schemas/Answer"}, "mixed": {"$ref": "#/components/schemas/Mixed"}}}
            """), "Holder");
        Assert.NotNull(record);
        Assert.NotNull(holder);
        var models = builder.Finish([]).Models.ToDictionary(m => m.Name);

        // Every alternative's properties, then the shared ones; ttl is a number in one and text in the other: JSON.
        Assert.Equal(
            [("name", "string"), ("type", "string"), ("ttl", "json"), ("data", "model:RecordData"), ("priority", "long"), ("id", "string"), ("created_on", "datetime")],
            models["Record"].Properties.Select(p => (p.JsonName, p.Type)));
        // An object in each alternative: one class of both.
        Assert.Equal(["ip", "target", "port"], models["RecordData"].Properties.Select(p => p.JsonName));
        // A union of objects alone is a class too; one with anything else in it stays JSON.
        Assert.Equal(["answer", "mixed"], models["Holder"].Properties.Select(p => p.JsonName));
        Assert.Equal("model:Answer", models["Holder"].Properties[0].Type);
        Assert.Equal("json", models["Holder"].Properties[1].Type);
        Assert.Equal(["name", "type", "ttl", "data", "priority"], models["Answer"].Properties.Select(p => p.JsonName));
    }

    [Fact]
    public void An_object_in_every_alternative_is_one_class_however_many_there_are()
    {
        // Cloudflare's DNS records: thirteen record types, each with data of its own.
        var alternatives = string.Join(",", Enumerable.Range(1, 12).Select(i => "{\"properties\": {\"data\": {\"type\": \"object\", \"properties\": {\"p" + i + "\": {\"type\": \"string\"} } } } }"));
        var document = System.Text.Json.Nodes.JsonNode.Parse("{\"components\": {\"schemas\": {\"Record\": {\"oneOf\": [" + alternatives + "] } } } }")!.AsObject();
        var operation = System.Text.Json.Nodes.JsonNode.Parse("""{"responses": {"200": {"content": {"application/json": {"schema": {"$ref": "#/components/schemas/Record"} } } } } }""");
        var builder = new ModelBuilder([]);
        Assert.Equal("model:#0", builder.ResponseType(document, "dns", "Dns", operation, "Record"));
        var models = builder.Finish([]).Models.ToDictionary(m => m.Name);
        Assert.Equal("model:RecordData", models["Record"].Properties.Single().Type);
        Assert.Equal(Enumerable.Range(1, 12).Select(i => $"p{i}"), models["RecordData"].Properties.Select(p => p.JsonName));
    }

    [Fact]
    public void Models_save_and_load_beside_the_resource_configs()
    {
        var dir = Directory.CreateTempSubdirectory("fosrest-test-").FullName;
        try
        {
            var path = ModelConfig.PathFor(Path.Combine(dir, "ResourceConfig"), "Fos.TOPdesk");
            Assert.EndsWith(Path.Combine("ResourceConfig", "Models", "Fos.TOPdesk.json"), path);
            ModelConfig.Save(path, [new ModelConfig { Name = "Ticket", Properties = [new ModelPropertyConfig { JsonName = "id", Name = "Id", Type = ModelTypes.String }] }]);
            var loaded = ModelConfig.Load(path).Single();
            Assert.Equal(("Ticket", "id", "Id", "string"), (loaded.Name, loaded.Properties[0].JsonName, loaded.Properties[0].Name, loaded.Properties[0].Type));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Theory]
    [InlineData("incident_response", "IncidentResponse")]
    [InlineData("Page«Asset»", "PageAsset")]
    [InlineData("2fa", "Model2fa")]
    [InlineData("assetDto", "AssetDto")]
    public void Definition_names_become_class_names(string definition, string expected) => Assert.Equal(expected, ModelBuilder.ModelName(definition));
}
