using System.Xml.Linq;
using FosRest.Generator.Emit;
using FosRest.Generator.Help;

namespace FosRest.Generator.Tests;

public class HelpTests
{
    private static readonly XNamespace Command = "http://schemas.microsoft.com/maml/dev/command/2004/10";
    private static readonly XNamespace Maml = "http://schemas.microsoft.com/maml/2004/10";

    /// <summary>FosRest.Engine.PowerShell as built alongside these tests (same configuration).</summary>
    private static string EngineAssembly()
    {
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "src", "FosRest.Engine.PowerShell", "bin", configuration, "net10.0", "FosRest.Engine.PowerShell.dll");
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException("FosRest.Engine.PowerShell.dll not built.");
    }

    private static string RepoRoot() => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(EngineAssembly())!, "..", "..", "..", "..", ".."));

    [Fact]
    public void Writes_maml_from_cmdlet_attributes_and_doc_comments()
    {
        var dir = Directory.CreateTempSubdirectory("fosrest-help-").FullName;
        try
        {
            var (path, count) = MamlHelpWriter.Write(EngineAssembly(), dir);
            Assert.Equal(12, count);
            var commands = XDocument.Load(path).Descendants(Command + "command").ToDictionary(c => c.Element(Command + "details")!.Element(Command + "name")!.Value);

            var invoke = commands["Invoke-FosRestRequest"];
            Assert.Contains("following every page", invoke.Element(Command + "details")!.Element(Maml + "description")!.Value);
            Assert.Equal(5, invoke.Descendants(Command + "syntaxItem").Count()); // GET, POST, PATCH, PUT, DELETE
            var resource = invoke.Element(Command + "parameters")!.Elements(Command + "parameter").Single(p => p.Element(Maml + "name")!.Value == "Resource");
            Assert.Equal("0", resource.Attribute("position")!.Value);
            Assert.Equal("True (ByValue)", resource.Attribute("pipelineInput")!.Value);

            // <inheritdoc cref="EngineConfig.NextLinkPath"/> resolves to the engine's own description.
            var register = commands["Register-FosRestEngine"];
            var nextLink = register.Element(Command + "parameters")!.Elements(Command + "parameter").Single(p => p.Element(Maml + "name")!.Value == "NextLinkPath");
            Assert.Contains("next-page URL", nextLink.Element(Maml + "description")!.Value);
            // An enum parameter lists its values.
            Assert.Contains(register.Descendants(Command + "parameterValueGroup"), g => g.Value.Contains("PathSegment"));

            Assert.NotEmpty(commands["Connect-FosRestSession"].Descendants(Command + "example"));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void The_engines_committed_help_is_up_to_date()
    {
        var dir = Directory.CreateTempSubdirectory("fosrest-help-").FullName;
        try
        {
            var (fresh, _) = MamlHelpWriter.Write(EngineAssembly(), dir);
            var committed = Path.Combine(RepoRoot(), "src", "FosRest.Engine.PowerShell", "en-US", "FosRest.Engine.PowerShell.dll-Help.xml");
            Assert.True(File.Exists(committed), $"Missing {committed}: run tools/Update-EngineHelp.ps1.");
            Assert.True(XNode.DeepEquals(XDocument.Load(committed), XDocument.Load(fresh)),
                "The FosRest.Engine help file is out of date with its cmdlets: run tools/Update-EngineHelp.ps1.");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Markdown_tables_links_and_emphasis_become_plain_paragraphs()
    {
        var plain = Markdown.ToPlain("""
            Returns a list of **incidents**.

            | Permission | Remarks |
            | ---------- | --------|
            | Operator | With read permission |
            | Person | No access |

            See [Tutorial](https://example.com/t) and `query`.
            """);
        Assert.Equal(
            ["Returns a list of incidents.", "Permission / Remarks:", "Operator: With read permission", "Person: No access", "See Tutorial (https://example.com/t) and query."],
            plain.Split("\n").Select(l => l.Trim()).Where(l => l.Length > 0));
    }

    [Fact]
    public void Html_becomes_paragraphs_and_only_short_code_samples_stay()
    {
        var paragraphs = Markdown.Paragraphs("""
            Get a list of changes. Use the <b>fields</b> parameter.<br>
            <pre>/tas/api/operatorChanges?fields=id&amp;query=phase==rfc</pre>
            ```json
            {
              "id": "1"
            }
            ```
            <ul><li>One</li><li>Two, see <a href="https://example.com/x">the docs</a></li></ul>
            """).ToList();
        Assert.Equal(
            ["Get a list of changes. Use the fields parameter.", "/tas/api/operatorChanges?fields=id&query=phase==rfc", "- One", "- Two, see the docs (https://example.com/x)"],
            paragraphs);
        Assert.Equal("A b. C.", Markdown.OneLine("A <i>b</i>.\n\nC."));
    }

    [Fact]
    public void One_line_descriptions_read_lists_as_commas_and_drop_relative_links()
    {
        Assert.Equal("The fields are: id, name, simple_field See the tutorial (https://example.com/t). This is a filter parameter",
            Markdown.OneLine("""
                The fields are:
                - id
                - name
                - simple_field

                See the [tutorial](https://example.com/t). _This is a filter parameter_
                """));
        Assert.Equal("See the tutorial.", Markdown.OneLine("See the [tutorial](../tutorial.html#query)."));
    }

    [Fact]
    public void A_dropped_sample_the_text_introduces_points_to_the_online_docs()
    {
        var paragraphs = Markdown.Paragraphs("The response looks like below:\n```json\n{\n  \"id\": 1\n}\n```\nDone.").ToList();
        Assert.Equal(["The response looks like below:", "(The example is in the online documentation.)", "Done."], paragraphs);
    }

    [Theory]
    [InlineData("operatorChanges", "operator changes")]
    [InlineData("call_types", "call types")]
    [InlineData("card-types", "card types")]
    [InlineData("OperatorChange", "operator change")]
    [InlineData("SLAServices", "SLA services")]
    public void Names_read_as_words(string name, string expected) => Assert.Equal(expected, CmdletEmitter.Words(name));

    [Theory]
    [InlineData("TOPdesk incident action", "TOPdesk incident actions")]
    [InlineData("TOPdesk category", "TOPdesk categories")]
    [InlineData("TOPdesk status", "TOPdesk statuses")]
    [InlineData("TOPdesk operational series", "TOPdesk operational series")]
    [InlineData("TOPdesk SLA", "TOPdesk SLAs")]
    [InlineData("TOPdesk key", "TOPdesk keys")]
    public void Plurals(string single, string expected) => Assert.Equal(expected, CmdletEmitter.Plural(single));
}
