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
            var path = Path.Combine(dir.FullName, "src", "FosRest.Engine.PowerShell", "bin", configuration, "net8.0", "FosRest.Engine.PowerShell.dll");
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
            Assert.Equal(11, count);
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
}
