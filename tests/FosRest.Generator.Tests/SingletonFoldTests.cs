using System.Text.Json.Nodes;
using FosRest.Engine;
using FosRest.Generator.Drafting;
using FosRest.Generator.Model;
using FosRest.Generator.Products;
using FosRest.Generator.Specs;

namespace FosRest.Generator.Tests;

/// <summary>Graph's singletons beside the collection they are one of: <c>/me/calendar</c> beside <c>/me/calendars/{calendar-id}</c>.</summary>
public class SingletonFoldTests
{
    private static string Singular(string name) => Naming.Singular(name, english: true);

    [Fact]
    public void A_singleton_pairs_with_the_item_of_its_collection_outer_first()
    {
        string[] paths =
        [
            "/me/calendar", "/me/calendar/events", "/me/calendars", "/me/calendars/{calendar-id}", "/me/calendars/{calendar-id}/events",
            "/sites/{site-id}/termStore", "/sites/{site-id}/termStores/{store-id}", "/sites/{site-id}/termStore/sets",
            // Not a singleton of a collection: no /me/drives/{id} beside /me/drive, and calendarView is no calendar.
            "/me/drive", "/me/calendarView", "/me/microsoft.graph.calendar",
            "/users/{user-id}/calendars/{calendar-id}/calendar", "/users/{user-id}/calendars/{calendar-id}/calendars/{calendar-id1}",
        ];

        Assert.Equal(
            [
                ("/me/calendars/{calendar-id}", "/me/calendar"),
                ("/sites/{site-id}/termStores/{store-id}", "/sites/{site-id}/termStore"),
                ("/users/{user-id}/calendars/{calendar-id}/calendars/{calendar-id1}", "/users/{user-id}/calendars/{calendar-id}/calendar"),
            ],
            SingletonFold.Pairs(paths, Singular));
    }

    [Fact]
    public void A_path_below_the_singleton_with_a_twin_folds_into_it_and_the_singleton_is_the_default_one()
    {
        var document = JsonNode.Parse("""
            { "paths": {
                "/me/calendar": { "get": {}, "patch": {} },
                "/me/calendar/events": { "get": {}, "post": {} },
                "/me/calendar/getSchedule": { "post": {} },
                "/me/calendar/events/{event-id}": { "get": {}, "delete": {} },
                "/me/calendars/{calendar-id}": { "get": {} },
                "/me/calendars/{calendar-id}/events": { "get": {}, "post": {} },
                "/me/calendars/{calendar-id}/events/{event-id}": { "get": {}, "delete": {} }
            } }
            """)!.AsObject();

        SingletonFold.Fold(document, Singular);

        var paths = document["paths"]!.AsObject();
        Assert.Equal(["/me/calendar", "/me/calendar/getSchedule", "/me/calendars/{calendar-id}", "/me/calendars/{calendar-id}/events",
            "/me/calendars/{calendar-id}/events/{event-id}"], paths.Select(p => p.Key));
        // The twin's placeholder is optional: left out, the request goes to the singleton's path.
        var optional = paths["/me/calendars/{calendar-id}/events"]!["post"]![JsonRpcSpec.OptionalPrefixExtension]!;
        Assert.Equal("/me/calendars/{calendar-id}", optional["prefix"]!.GetValue<string>());
        Assert.Equal("/me/calendar", optional["without"]!.GetValue<string>());
        // A path with no twin stays as it is, and so does the item itself.
        Assert.Null(paths["/me/calendars/{calendar-id}"]!["get"]![JsonRpcSpec.OptionalPrefixExtension]);
        Assert.Equal("DefaultCalendar", paths["/me/calendar"]!["get"]![ODataSpec.SingularExtension]!.GetValue<string>());

        var folded = document[SingletonFold.FoldedExtension]!["/me/calendar/events"]!;
        Assert.Equal("/me/calendars/{calendar-id}/events", folded["twin"]!.GetValue<string>());
        Assert.Equal("calendar-id", folded["param"]!.GetValue<string>());
        Assert.Equal(["get", "post"], folded["methods"]!.AsArray().Select(m => m!.GetValue<string>()));
    }

    [Fact]
    public void A_pair_whose_twin_lacks_a_method_is_not_folded()
    {
        var document = JsonNode.Parse("""
            { "paths": {
                "/me/calendar": { "get": {} },
                "/me/calendar/events": { "get": {} },
                "/me/calendar/events/{event-id}": { "get": {}, "delete": {} },
                "/me/calendars/{calendar-id}": { "get": {} },
                "/me/calendars/{calendar-id}/events": { "get": {} },
                "/me/calendars/{calendar-id}/events/{event-id}": { "get": {} }
            } }
            """)!.AsObject();

        SingletonFold.Fold(document, Singular);

        // Folding the rest would leave the DELETE's path beside the twins, taking their noun: nothing folds.
        Assert.Equal(6, document["paths"]!.AsObject().Count);
        Assert.Null(document[SingletonFold.FoldedExtension]);
        Assert.DoesNotContain(document["paths"]!.AsObject(), p => p.Value!["get"]![JsonRpcSpec.OptionalPrefixExtension] is not null);
    }

    private const string Spec = """
        openapi: 3.0.0
        servers: [ { url: "https://x.test/v1.0" } ]
        paths:
          /me/calendar:
            get: {}
            patch: {}
          /me/calendar/events:
            get: {}
            post: {}
          /me/calendar/events/{event-id}:
            get: {}
            delete: {}
          /me/calendars:
            get: {}
          /me/calendars/{calendar-id}:
            get: {}
          /me/calendars/{calendar-id}/events:
            get: {}
            post: {}
          /me/calendars/{calendar-id}/events/{event-id}:
            get: {}
            delete: {}
          /sites/{site-id}/termStore:
            get: {}
          /sites/{site-id}/termStore/sets/{set-id}:
            get: {}
          /sites/{site-id}/termStores/{store-id}:
            get: {}
          /sites/{site-id}/termStores/{store-id}/sets/{set-id}:
            get: {}
        """;

    private static async Task<DraftResult> Draft(bool fold, string spec = Spec)
    {
        var dir = Directory.CreateTempSubdirectory("fosrest-test-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "specs"));
            await File.WriteAllTextAsync(Path.Combine(dir, "specs", "graph.yaml"), spec);
            var product = new ProductDefinition
            {
                Name = "Graph",
                Engine = new EngineReference("Graph", new EngineConfig { Name = "Graph", BaseUrl = "https://x.test" }),
                Sources =
                [
                    new SourceDefinition
                    {
                        Kind = SourceKind.SwaggerTopLevel, Spec = "specs/*", Convention = CrudConvention.Rest, ScopeTokens = [], ServerUrl = ServerUrlMode.PathOnly,
                        NestedResources = true, OperationCmdlets = true, QueryParameters = QueryStyles.Spec, FoldSingletons = fold,
                        Module = "Fos.Graph", Noun = "{Engine}{Parent}{Singular}", CollisionNoun = "{Engine}{Path}{Singular}",
                    },
                ],
            };
            return await ProductDrafter.DraftAsync(product, new DraftOptions { ProductDirectory = dir, Log = new CollectingDraftLog() });
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public async Task Folded_one_cmdlet_sends_both_and_the_singleton_is_named_the_default()
    {
        var result = await Draft(fold: true);
        var configs = result.Modules["Fos.Graph"];

        var events = Assert.Single(configs, c => c.ListPathTemplate == "/v1.0/me/calendars/{CalendarId}/events");
        Assert.Equal("GraphCalendarEvent", events.Noun);
        Assert.Equal("CalendarId", events.OptionalPrefix?.Param);
        Assert.Equal("/v1.0/me/calendar/events", events.OptionalPrefix?.PathWithout(events.ListPathTemplate!));
        // Several placeholders in the prefix: only the last is optional, the others keep their drafted names.
        var sets = Assert.Single(configs, c => c.Noun == "GraphTermStoreSet");
        Assert.Equal("StoreId", sets.OptionalPrefix?.Param);
        Assert.Equal("/v1.0/sites/{SiteId}/termStore", sets.OptionalPrefix?.Without);
        Assert.Contains(configs, c => c.Noun == "GraphSiteDefaultTermStore");
        Assert.Contains(configs, c => c.Noun == "GraphMeDefaultCalendar" && (c.ListPathTemplate ?? c.ResourcePathTemplate) == "/v1.0/me/calendar");

        // Every operation is sent; the folded ones by the twin's cmdlet without its placeholder.
        Assert.DoesNotContain(result.Coverage, c => c.Status == CoverageStatus.Missing);
        var row = Assert.Single(result.Coverage, c => c.Method.Equals("POST", StringComparison.OrdinalIgnoreCase) && c.Path == "/me/calendar/events");
        Assert.Equal(CoverageStatus.SameByAnotherKey, row.Status);
        Assert.Equal("New-FosGraphCalendarEvent", row.Cmdlet);
        Assert.Contains("calendar-id", row.Reason);
    }

    [Fact]
    public async Task Unfolded_the_singleton_and_the_collection_share_a_noun_and_one_loses()
    {
        var result = await Draft(fold: false);

        Assert.DoesNotContain(result.Modules["Fos.Graph"], c => c.OptionalPrefix is not null);
        Assert.Contains(result.Coverage, c => c.Status == CoverageStatus.Missing);
    }

    [Fact]
    public async Task Update_names_another_paths_operation_only_when_no_noun_is_free_for_Set()
    {
        const string spec = """
            openapi: 3.0.0
            servers: [ { url: "https://x.test/v1.0" } ]
            paths:
              /accounts/{account-id}/rulesets/{ruleset-id}/rules:
                post: {}
              /accounts/{account-id}/rulesets/{ruleset-id}/rules/{rule-id}:
                patch: {}
                delete: {}
              /zones/{zone-id}/rulesets/{ruleset-id}/rules:
                post: {}
              /zones/{zone-id}/rulesets/{ruleset-id}/rules/{rule-id}:
                patch: {}
                delete: {}
            """;
        var result = await Draft(fold: false, spec);
        var names = result.Modules["Fos.Graph"].Where(c => c.Operation is not null)
            .Select(c => $"{c.Operation!.Verb}-{c.Noun}").Order(StringComparer.Ordinal);
        // The zones' PATCH: Set under the noun its New and Remove have, not Update-GraphRulesetRule beside the accounts' Set.
        Assert.Equal(["New-GraphRulesetRule", "New-GraphZoneRulesetRule", "Remove-GraphRulesetRule", "Remove-GraphZoneRulesetRule",
            "Set-GraphRulesetRule", "Set-GraphZoneRulesetRule"], names);
    }

    [Fact]
    public async Task A_collection_of_its_own_kind_below_an_item_keeps_its_parent_in_the_noun()
    {
        const string spec = """
            openapi: 3.0.0
            servers: [ { url: "https://x.test/v1.0" } ]
            paths:
              /sets/{set-id}/children:
                get: {}
                post: {}
              /sets/{set-id}/children/{term-id}:
                get: {}
                delete: {}
              /sets/{set-id}/children/{term-id}/children:
                get: {}
                post: {}
              /sets/{set-id}/children/{term-id}/children/{term-id1}:
                get: {}
                delete: {}
              /builds/builds:
                get: {}
            """;
        var result = await Draft(fold: false, spec);

        // Not GraphChildren, nor the same list as the set's children by another key: each its own cmdlets. Without an
        // item between, the same name is said once: /builds/builds is GraphBuild.
        Assert.Equal(["GraphBuild", "GraphChildrenChildren", "GraphSetChildren"], result.Modules["Fos.Graph"].Where(c => c.Operation is null).Select(c => c.Noun).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(result.Coverage, c => c.Status != CoverageStatus.Covered);
    }
}
