using System.Diagnostics;
using FosRest.Generator.Products;
using FosRest.Generator.Reference;

namespace FosRest.Generator.Cli;

/// <summary><c>fosrest docs</c> and <c>fosrest diff</c>: a product's reference docs from its build, and what changed for callers.</summary>
internal static class ReferenceCommands
{
    public const string Usage = """
          fosrest docs <product.json> [--out <dir>] [--only <a,b>]
                                                     write reference/ beside the product from its build: each module's cmdlets
                                                     (.md, and .json for diff), the coverage report, and the README's
                                                     <!-- fosrest:reference --> part
          fosrest diff <product.json> [--since <git rev>] [--changelog] [--set-version] [--markdown <file>] [--github-output] [--verbose]
                                                     what changed for callers since a commit (default HEAD): reference/*.json
                                                     and api-lock.json then and now; the version bump that makes, and with
                                                     --changelog / --set-version, CHANGELOG.md's entry and product.json's version;
                                                     --markdown, a pull request's body; --github-output, title, bump and
                                                     versions for a GitHub workflow's next steps
          fosrest diff <old reference dir> <new reference dir>   the same for two folders of reference/*.json
        """;

    public static int Docs(string productPath, CliOptions options)
    {
        var productDir = Path.GetDirectoryName(productPath)!;
        var outDir = Path.GetFullPath(options.Out ?? Path.Combine(productDir, "out"));
        var referenceDir = Path.Combine(productDir, "reference");
        var coverage = Path.Combine(outDir, "ResourceConfig", "coverage.md");

        var modules = ReferenceWriter.ReadBuild(outDir, options.Only);
        ReferenceWriter.Write(referenceDir, modules, coverage, complete: options.Only is null);
        // The README's table: every module in reference/, not only the ones just built.
        var all = Directory.GetFiles(referenceDir, "*.json").Order(StringComparer.OrdinalIgnoreCase)
            .Select(f => ModuleSurface.Load(f)).Select(s => (s.Module, s.Cmdlets.Count)).ToList();
        var readme = ReferenceWriter.UpdateReadme(Path.Combine(productDir, "README.md"), all, "reference", coverage, SpecLock.Load(Path.Combine(productDir, SpecLock.FileName)));
        Console.WriteLine($"Reference for {modules.Count} module(s), {modules.Sum(m => m.Cmdlets.Count)} cmdlet(s): {referenceDir}{(readme ? "; README.md updated" : "")}");
        return 0;
    }

    public static int Diff(IReadOnlyList<string> args, CliOptions options)
    {
        // Two folders: compare them, nothing else.
        if (args.Count >= 2 && Directory.Exists(args[0]) && Directory.Exists(args[1]))
        {
            var changes = SurfaceDiff.Compare(Folder(args[0]), Folder(args[1]));
            Report([], changes, options.Verbose);
            Console.WriteLine($"Bump: {SurfaceDiff.BumpOf(changes, []).ToString().ToLowerInvariant()}");
            return 0;
        }

        var productPath = Path.GetFullPath(args[0]);
        var productDir = Path.GetDirectoryName(productPath)!;
        var product = ProductDefinition.Load(productPath);
        var since = options.Since ?? "HEAD";

        var old = new Dictionary<string, ModuleSurface>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Git(productDir, "ls-tree", "--name-only", since, "reference/")?.Split('\n', StringSplitOptions.RemoveEmptyEntries) ?? [])
        {
            if (!file.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
            var surface = ModuleSurface.Parse(Git(productDir, "show", $"{since}:./{file}") ?? "{}");
            old[surface.Module] = surface;
        }
        var now = Folder(Path.Combine(productDir, "reference"));
        var oldLock = Git(productDir, "show", $"{since}:./{SpecLock.FileName}") is { } lockJson ? SpecLock.Parse(lockJson) : null;
        var newLock = SpecLock.Load(Path.Combine(productDir, SpecLock.FileName));
        var specs = newLock is null || oldLock is null ? [] : SpecLock.Compare(oldLock, newLock);

        var surfaceChanges = SurfaceDiff.Compare(old, now);
        Report(specs, surfaceChanges, options.Verbose);
        var bump = SurfaceDiff.BumpOf(surfaceChanges, specs);
        var next = SurfaceDiff.NextVersion(product.Version, bump);
        var zero = product.Version.StartsWith("0.", StringComparison.Ordinal) && bump != Bump.None;
        Console.WriteLine($"Bump: {bump.ToString().ToLowerInvariant()}{(zero ? " (a 0.x version takes breaking changes as minor and the rest as patch)" : "")}");
        Console.WriteLine($"Version: {product.Version}{(next == product.Version ? "" : $" -> {next}")}");

        var title = UpdateReport.Title(product.Name, specs, bump, next);
        if (options.Markdown is { } markdown)
        {
            // Models are compared once both sides recorded them; a first reference has nothing to compare with anyway.
            var modelsCompared = old.Count == 0 || !now.Values.Any(m => m.Models is not null) || old.Values.Any(m => m.Models is not null);
            var before = UpdateReport.ParseCoverage(Git(productDir, "show", $"{since}:./reference/coverage.md"));
            var coverageFile = Path.Combine(productDir, "reference", "coverage.md");
            var after = UpdateReport.ParseCoverage(File.Exists(coverageFile) ? File.ReadAllText(coverageFile) : null);
            File.WriteAllText(markdown, UpdateReport.Body(product.Name, product.Version, next, bump, specs, surfaceChanges, before, after, modelsCompared));
            Console.WriteLine($"Wrote {Path.GetFullPath(markdown)}");
        }
        if (options.GitHubOutput)
        {
            var outputs = Environment.GetEnvironmentVariable("GITHUB_OUTPUT");
            if (string.IsNullOrEmpty(outputs)) Console.Error.WriteLine("--github-output: GITHUB_OUTPUT isn't set (not in a GitHub workflow?); nothing written.");
            else File.AppendAllText(outputs, string.Join("\n",
                $"bump={bump.ToString().ToLowerInvariant()}", $"previous-version={product.Version}", $"version={next}",
                $"breaking={surfaceChanges.Count(c => c.Bump == Bump.Major)}", $"title={title}") + "\n");
        }
        if (bump == Bump.None) return 0;

        if (options.Changelog)
        {
            var changelog = Path.Combine(productDir, "CHANGELOG.md");
            SurfaceDiff.Prepend(changelog, SurfaceDiff.Entry(next, DateOnly.FromDateTime(DateTime.Now), specs, surfaceChanges));
            Console.WriteLine($"Wrote {changelog}");
        }
        if (options.SetVersion)
        {
            File.WriteAllText(productPath, SurfaceDiff.SetVersion(File.ReadAllText(productPath), next));
            Console.WriteLine($"Set version {next} in {productPath}");
        }
        return 0;
    }

    private static Dictionary<string, ModuleSurface> Folder(string dir) =>
        (Directory.Exists(dir) ? Directory.GetFiles(dir, "*.json") : [])
            .Select(ModuleSurface.Load).ToDictionary(s => s.Module, StringComparer.OrdinalIgnoreCase);

    private static void Report(IReadOnlyList<SpecChange> specs, IReadOnlyList<SurfaceChange> changes, bool verbose)
    {
        if (specs.Count > 0) Console.WriteLine($"Specs: {specs.Count} changed");
        foreach (var s in verbose ? specs : specs.Take(20)) Console.WriteLine("  " + s);
        if (!verbose && specs.Count > 20) Console.WriteLine($"  ... and {specs.Count - 20} more (--verbose)");
        var cmdlets = changes.Where(c => c.Model is null).ToList();
        var models = changes.Where(c => c.Model is not null).ToList();
        Console.WriteLine($"Cmdlets: {cmdlets.Count(c => c.Bump == Bump.Major)} breaking, {cmdlets.Count(c => c.Bump == Bump.Minor)} new, {cmdlets.Count(c => c.Bump == Bump.Patch)} other change(s)");
        if (models.Count > 0) Console.WriteLine($"Models: {models.Count(c => c.Bump == Bump.Major)} breaking, {models.Count(c => c.Bump == Bump.Minor)} new");
        var ordered = changes.OrderByDescending(c => c.Bump).ToList();
        foreach (var c in verbose ? ordered : ordered.Take(50)) Console.WriteLine($"  {c.Bump.ToString().ToLowerInvariant(),-5} {c.Text}");
        if (!verbose && ordered.Count > 50) Console.WriteLine($"  ... and {ordered.Count - 50} more (--verbose)");
    }

    /// <summary>git's output, or null when it fails (a file the commit doesn't have).</summary>
    private static string? Git(string directory, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) start.ArgumentList.Add(a);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start git.");
        var stderr = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        _ = stderr.Result;
        return process.ExitCode == 0 ? output : null;
    }
}
