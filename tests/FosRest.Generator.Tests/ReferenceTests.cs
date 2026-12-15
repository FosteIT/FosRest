using FosRest.Generator.Help;
using FosRest.Generator.Products;
using FosRest.Generator.Reference;

namespace FosRest.Generator.Tests;

/// <summary><c>api-lock.json</c>, <c>fosrest diff</c>'s version bump and changelog, and <c>fosrest docs</c>' reference.</summary>
public class ReferenceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("fosrest-reference-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string File(string name, string content)
    {
        var path = Path.Combine(_dir, name);
        System.IO.File.WriteAllText(path, content);
        return path;
    }

    // --- api-lock.json ---

    [Theory]
    [InlineData("{\n  \"openapi\": \"3.0.1\",\n  \"info\": {\n    \"title\": \"X\",\n    \"version\": \"1.42.0\"\n  }\n}", "1.42.0")]
    [InlineData("openapi: 3.0.1\ninfo:\n  title: X\n  version: v1.91.3\npaths: {}\n", "v1.91.3")]
    [InlineData("openapi: 3.0.1\r\ninfo:\r\n  title: X\r\n  version: '2.0'\r\npaths: {}\r\n", "2.0")]
    [InlineData("openapi: 3.0.1\ninfo: { title: X, version: 4.0.0 }\npaths: {}\n", "4.0.0")]
    [InlineData("openapi: 3.0.1\ninfo:\n  title: X\npaths:\n  /a:\n    get:\n      version: 9\n", null)]
    [InlineData("<edmx:Edmx Version=\"4.0\"/>", null)]
    public void A_spec_s_info_version_is_read_from_its_start(string content, string? version) =>
        Assert.Equal(version, SpecLock.InfoVersion(File("spec.txt", content)));

    [Fact]
    public void Two_locks_differ_by_file_added_removed_or_changed()
    {
        var old = new SpecLock { Specs = [new("a.yaml", null, "1.0", "sha256:1"), new("b.yaml", null, "1.0", "sha256:2"), new("c.yaml", null, null, "sha256:3")] };
        var now = new SpecLock { Specs = [new("a.yaml", null, "1.1", "sha256:9"), new("c.yaml", null, null, "sha256:3"), new("d.yaml", null, "2.0", "sha256:4")] };

        var changes = SpecLock.Compare(old, now).Select(c => c.ToString()).ToList();

        Assert.Equal(
            new[] { "added   d.yaml (2.0)", "changed a.yaml (1.0 -> 1.1)", "removed b.yaml (1.0)" },
            changes.Order(StringComparer.Ordinal));
        Assert.Equal(3, SpecLock.Compare(null, now).Count(c => c.Kind == "added"));
        Assert.Empty(SpecLock.Compare(now, now));
    }

    [Fact]
    public void A_lock_round_trips()
    {
        var lockFile = new SpecLock { AzureSpecsCommit = "abc", Specs = [new("a.yaml", "https://x/a.yaml", "1.0", "sha256:1"), new("b.xml", null, null, "sha256:2")] };
        var path = Path.Combine(_dir, SpecLock.FileName);
        lockFile.Save(path);

        var read = SpecLock.Load(path)!;

        Assert.Equal("abc", read.AzureSpecsCommit);
        Assert.Equal(lockFile.Specs, read.Specs);
        Assert.DoesNotContain("null", System.IO.File.ReadAllText(path));
    }

    // --- fosrest diff ---

    private static SurfaceParameter P(string type, bool mandatory = false, string set = "*", params string[] values) =>
        new() { Type = type, Sets = new(StringComparer.Ordinal) { [set] = mandatory }, ValidValues = values.Length > 0 ? [.. values] : null };

    private static Dictionary<string, ModuleSurface> Surface(params (string Cmdlet, (string Name, SurfaceParameter P)[] Parameters)[] cmdlets)
    {
        var module = new ModuleSurface { Module = "Fos.X" };
        foreach (var (cmdlet, parameters) in cmdlets)
        {
            var c = new SurfaceCmdlet();
            foreach (var (name, p) in parameters) c.Parameters[name] = p;
            module.Cmdlets[cmdlet] = c;
        }
        return new() { ["Fos.X"] = module };
    }

    private static (Bump Bump, string Text) Only(Dictionary<string, ModuleSurface> old, Dictionary<string, ModuleSurface> now)
    {
        var change = Assert.Single(SurfaceDiff.Compare(old, now));
        return (change.Bump, change.Text);
    }

    [Fact]
    public void A_removed_or_retyped_parameter_breaks_and_a_new_optional_one_doesnt()
    {
        var old = Surface(("Get-X", [("Id", P("String")), ("Top", P("Int32"))]));

        Assert.Equal(Bump.Major, Only(old, Surface(("Get-X", [("Id", P("String"))]))).Bump);
        Assert.Equal((Bump.Major, "Get-X: -Top is now <Int64>, was <Int32>"), Only(old, Surface(("Get-X", [("Id", P("String")), ("Top", P("Int64"))]))));
        Assert.Equal((Bump.Minor, "Get-X: new parameter -Skip <Int32>"),
            Only(old, Surface(("Get-X", [("Id", P("String")), ("Top", P("Int32")), ("Skip", P("Int32"))]))));
        Assert.Equal(Bump.Major, Only(old, Surface(("Get-X", [("Id", P("String")), ("Top", P("Int32")), ("Body", P("Object", mandatory: true))]))).Bump);
    }

    [Fact]
    public void Mandatory_one_way_breaks_and_the_other_way_adds()
    {
        var optional = Surface(("Set-X", [("Id", P("String"))]));
        var mandatory = Surface(("Set-X", [("Id", P("String", mandatory: true))]));

        Assert.Equal(Bump.Major, Only(optional, mandatory).Bump);
        Assert.Equal(Bump.Minor, Only(mandatory, optional).Bump);
    }

    [Fact]
    public void Valid_values_gone_break_new_ones_add_and_no_list_at_all_takes_anything()
    {
        var ab = Surface(("Get-X", [("Kind", P("String", values: ["a", "b"]))]));

        Assert.Equal(Bump.Major, Only(ab, Surface(("Get-X", [("Kind", P("String", values: ["a"]))]))).Bump);
        Assert.Equal((Bump.Minor, "Get-X: -Kind also takes c"), Only(ab, Surface(("Get-X", [("Kind", P("String", values: ["a", "b", "c"]))]))));
        Assert.Empty(SurfaceDiff.Compare(ab, Surface(("Get-X", [("Kind", P("String"))]))));
    }

    [Fact]
    public void Cmdlets_and_modules_added_and_removed()
    {
        var one = Surface(("Get-X", []));
        var two = Surface(("Get-X", []), ("Get-Y", []));

        Assert.Equal((Bump.Minor, "New: Get-Y"), Only(one, two));
        Assert.Equal((Bump.Major, "Removed: Get-Y"), Only(two, one));
        Assert.Equal(Bump.Minor, Only([], one).Bump);
        Assert.Equal(Bump.Major, Only(one, []).Bump);
        Assert.Empty(SurfaceDiff.Compare(two, two));
    }

    [Fact]
    public void A_synopsis_or_a_spec_alone_is_a_patch()
    {
        var old = Surface(("Get-X", []));
        var now = Surface(("Get-X", []));
        now["Fos.X"].Cmdlets["Get-X"].Synopsis = "Gets an X.";

        Assert.Equal(Bump.Patch, Only(old, now).Bump);
        Assert.Equal(Bump.Patch, SurfaceDiff.BumpOf([], [new SpecChange("a.yaml", "changed", "1", "2")]));
        Assert.Equal(Bump.None, SurfaceDiff.BumpOf([], []));
    }

    [Theory]
    [InlineData("1.2.3", Bump.Major, "2.0.0")]
    [InlineData("1.2.3", Bump.Minor, "1.3.0")]
    [InlineData("1.2.3", Bump.Patch, "1.2.4")]
    [InlineData("1.2.3", Bump.None, "1.2.3")]
    [InlineData("0.1.0", Bump.Major, "0.2.0")]
    [InlineData("0.1.0", Bump.Minor, "0.1.1")]
    [InlineData("0.1.0", Bump.Patch, "0.1.1")]
    [InlineData("0.3.0-preview.1", Bump.Major, "0.3.0-preview.2")]
    [InlineData("1.0.0-beta", Bump.Patch, "1.0.0-beta.1")]
    public void The_next_version(string current, Bump bump, string next) =>
        Assert.Equal(next, SurfaceDiff.NextVersion(current, bump));

    [Fact]
    public void The_product_s_version_is_set_or_added_after_its_name()
    {
        const string with = "{\n  \"name\": \"Fos.X\",\n  \"version\": \"0.1.0\",\n  \"sources\": [ { \"version\": \"v1\" } ]\n}";
        Assert.Equal(with.Replace("0.1.0", "0.2.0"), SurfaceDiff.SetVersion(with, "0.2.0"));

        const string without = "{\r\n  // the product\r\n  \"name\": \"Fos.X\",\r\n  \"sources\": []\r\n}";
        Assert.Equal("{\r\n  // the product\r\n  \"name\": \"Fos.X\",\r\n  \"version\": \"0.1.1\",\r\n  \"sources\": []\r\n}", SurfaceDiff.SetVersion(without, "0.1.1"));
    }

    [Fact]
    public void A_changelog_entry_goes_on_top_under_the_title()
    {
        var changelog = Path.Combine(_dir, "CHANGELOG.md");
        IReadOnlyList<SurfaceChange> first = [new(Bump.Minor, "Fos.X", "Get-Y", "New: Get-Y"), new(Bump.Major, "Fos.X", "Get-Z", "Removed: Get-Z")];
        SurfaceDiff.Prepend(changelog, SurfaceDiff.Entry("0.2.0", new DateOnly(2026, 12, 1), [], first));
        SurfaceDiff.Prepend(changelog, SurfaceDiff.Entry("0.2.1", new DateOnly(2026, 12, 2), [new SpecChange("a.yaml", "changed", "1", "2")], []));

        var text = System.IO.File.ReadAllText(changelog);

        Assert.StartsWith("# Changelog\n\n## 0.2.1 - 2026-12-02\n\nAPI specs:\n\n- changed a.yaml (1 -> 2)\n", text);
        Assert.Contains("## 0.2.0 - 2026-12-01\n\nBreaking:\n\n- Removed: Get-Z\n\nNew:\n\n- New: Get-Y\n", text);
        Assert.True(text.IndexOf("0.2.1", StringComparison.Ordinal) < text.IndexOf("0.2.0", StringComparison.Ordinal));
    }

    // --- fosrest docs ---

    private static MamlHelpWriter.CmdletDoc Doc() => new(
        "Get-FosXWidget", "Gets widgets.", [], ["List", "Item"],
        [
            new("Id", "String", "The widget's id.", [], new Dictionary<string, bool> { ["Item"] = true }),
            new("Kind", "String", "A | B", ["a", "b"], new Dictionary<string, bool> { ["List"] = false }),
            new("All", "SwitchParameter", null, [], new Dictionary<string, bool> { ["List"] = false }),
        ],
        [], ShouldProcess: false);

    [Fact]
    public void The_reference_has_each_cmdlet_s_syntax_and_parameters()
    {
        var md = ReferenceWriter.Markdown(new ReferenceWriter.ModuleDocs("Fos.X", [Doc()]));

        Assert.Contains("## Get-FosXWidget", md);
        Assert.Contains("Get-FosXWidget [-Kind <String>] [-All] [<CommonParameters>]", md);
        Assert.Contains("Get-FosXWidget -Id <String> [<CommonParameters>]", md);
        Assert.Contains("| -Kind | String | A \\| B One of: a, b. |", md);
        Assert.DoesNotContain("\r", md);

        var surface = ModuleSurface.Parse(ModuleSurface.From("Fos.X", [Doc()]).ToJson());
        Assert.True(surface.Cmdlets["Get-FosXWidget"].Parameters["Id"].Sets["Item"]);
        Assert.Equal(["a", "b"], surface.Cmdlets["Get-FosXWidget"].Parameters["Kind"].ValidValues!);
    }

    [Fact]
    public void The_readme_changes_only_between_its_markers()
    {
        var readme = File("README.md", $"# X\r\n\r\nIntro.\r\n\r\n{ReferenceWriter.Begin}\r\nold\r\n{ReferenceWriter.End}\r\n\r\nMore.\r\n");
        var coverage = File("coverage.md", "1168 of 1200 operations have a cmdlet.");
        var specs = new SpecLock { Specs = [new("api-docs/x.yaml", null, "1.2", "sha256:1")] };

        Assert.True(ReferenceWriter.UpdateReadme(readme, [("Fos.X", 12)], "reference", coverage, specs));
        var text = System.IO.File.ReadAllText(readme);

        Assert.StartsWith("# X\r\n\r\nIntro.\r\n\r\n<!-- fosrest:reference -->\r\n| Module | Cmdlets |\r\n", text);
        Assert.Contains("| [Fos.X](reference/Fos.X.md) | 12 |", text);
        Assert.Contains("1,168 of 1,200 API operations have a cmdlet ([which](reference/coverage.md)). Built from x 1.2.", text);
        Assert.EndsWith($"{ReferenceWriter.End}\r\n\r\nMore.\r\n", text);
        Assert.False(ReferenceWriter.UpdateReadme(readme, [("Fos.X", 12)], "reference", coverage, specs));

        var plain = File("PLAIN.md", "# Y\n");
        Assert.False(ReferenceWriter.UpdateReadme(plain, [("Fos.X", 12)], "reference", null, null));
    }
}
