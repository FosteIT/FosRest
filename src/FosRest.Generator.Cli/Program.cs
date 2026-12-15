using System.Diagnostics;
using System.Reflection;
using FosRest.Generator.Drafting;
using FosRest.Generator.Model;
using FosRest.Generator.Products;
using Help = FosRest.Generator.Help;

namespace FosRest.Generator.Cli;

internal static class Program
{
    private const string Usage = """
        fosrest - generates .NET client libraries and binary PowerShell modules from REST API specs.

        Usage:
          fosrest build <product.json> [options]     draft, generate and compile every module
          fosrest draft <product.json> [options]     draft resource configs only (out/ResourceConfig)
          fosrest generate <product.json> [options]  generate and compile from out/ResourceConfig as it is (hand-edited configs)
          fosrest help-file <module.dll> [--out <dir>]  write Get-Help text (MAML) for a binary module's cmdlets (default: en-US/ beside it)
        """ + "\n" + ScriptCommands.Usage + "\n" + """

        Output (under --out): ResourceConfig/ drafted configs, src/ generated projects, modules/ importable PowerShell
        modules (with FosRest.Engine), packages/ client NuGet packages (with --pack).

        Options:
          --out <dir>          output folder (default: out/ beside the product file)
          --service <a,b,...>  Azure catalog: only these services (wildcards allowed)
          --only <a,b,...>     only these modules
          --update             download specs again
          --duplicate-nouns <LatestApiVersion|First>   which spec file wins when several define a noun
          --verbs <a,b,...>    only these verbs (Get, New, Set, Remove, Operations) in place of each source's own; * for all
          --clean              delete the output folder's generated content first
          --pack               also write the client libraries' NuGet packages
          --no-compile         write the projects but don't build them
          --fosrest-src <dir>  reference FosRest.Engine from this src folder (default: the checkout this tool runs from)
          --engine-package     reference FosRest.Engine from NuGet packages instead
          --spec-cache <dir>   where downloaded specs are cached (default: api-docs/ beside the product file)
          --azure-repo-cache <dir>  where the azure-rest-api-specs clone lives (default: .cache/ beside the product file)
          --verbose            more output
        """;

    public static async Task<int> Main(string[] args)
    {
        if (args.Length >= 2 && args[0] == "help-file")
        {
            // fosrest help-file <module assembly.dll> [--out <dir>]: Get-Help text for a binary module built some other way.
            var assembly = Path.GetFullPath(args[1]);
            var outIndex = Array.IndexOf(args, "--out");
            var outDir = outIndex > 0 && outIndex + 1 < args.Length ? args[outIndex + 1] : Path.Combine(Path.GetDirectoryName(assembly)!, "en-US");
            var (file, cmdlets) = Help.MamlHelpWriter.Write(assembly, outDir);
            Console.WriteLine($"Help for {cmdlets} cmdlet(s): {file}");
            return 0;
        }

        if (args.Length >= 2 && args[0] is "test" or "install")
        {
            try
            {
                return args[0] == "test" ? ScriptCommands.Test(args[1..]) : ScriptCommands.Install(args[1..]);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException)
            {
                Console.Error.WriteLine($"fosrest: {ex.Message}");
                return 2;
            }
        }

        if (args.Length < 2 || args[0] is "-h" or "--help" or "help")
        {
            Console.WriteLine(Usage);
            return args.Length == 0 ? 1 : 0;
        }

        try
        {
            var options = CliOptions.Parse(args.Skip(2));
            var productPath = Path.GetFullPath(args[1]);
            var product = ProductDefinition.Load(productPath);
            var productDir = Path.GetDirectoryName(productPath)!;
            var outDir = Path.GetFullPath(options.Out ?? Path.Combine(productDir, "out"));
            var log = new ConsoleDraftLog { Verbose = options.Verbose };

            switch (args[0])
            {
                case "draft":
                    await DraftAsync(product, productDir, outDir, options, log);
                    return 0;
                case "build":
                {
                    var drafted = await DraftAsync(product, productDir, outDir, options, log);
                    return GenerateAndBuild(product, Filter(drafted.Modules, options), drafted.Models, outDir, options);
                }
                case "generate":
                {
                    var configDir = Path.Combine(outDir, "ResourceConfig");
                    var modules = Directory.GetFiles(configDir, "*.json")
                        .SelectMany(ResourceConfig.Load)
                        .GroupBy(c => c.Module, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
                    // Models/{Module}.json beside the configs, where drafting saved them (the *.json above doesn't reach in).
                    var models = modules.Keys.Where(m => File.Exists(ModelConfig.PathFor(configDir, m)))
                        .ToDictionary(m => m, m => ModelConfig.Load(ModelConfig.PathFor(configDir, m)), StringComparer.OrdinalIgnoreCase);
                    return GenerateAndBuild(product, Filter(modules, options), models, outDir, options);
                }
                default:
                    Console.Error.WriteLine($"Unknown command '{args[0]}'.\n\n{Usage}");
                    return 1;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or InvalidOperationException or System.Text.Json.JsonException or HttpRequestException)
        {
            Console.Error.WriteLine(args.Contains("--verbose") ? $"fosrest: {ex}" : $"fosrest: {ex.Message}");
            return 2;
        }
    }

    private static IReadOnlyDictionary<string, List<ResourceConfig>> Filter(IDictionary<string, List<ResourceConfig>> modules, CliOptions options) =>
        new SortedDictionary<string, List<ResourceConfig>>(
            modules.Where(kv => options.Only is null || options.Only.Contains(kv.Key, StringComparer.OrdinalIgnoreCase)).ToDictionary(kv => kv.Key, kv => kv.Value),
            StringComparer.OrdinalIgnoreCase);

    private static int GenerateAndBuild(ProductDefinition product, IReadOnlyDictionary<string, List<ResourceConfig>> modules, IReadOnlyDictionary<string, List<ModelConfig>> models, string outDir, CliOptions options)
    {
        var engine = EngineReference(options);
        Console.WriteLine(engine.SourceDirectory is null
            ? $"FosRest.Engine: NuGet packages {engine.Version}"
            : $"FosRest.Engine: project references into {engine.SourceDirectory}");

        var watch = Stopwatch.StartNew();
        var generated = Emit.ModuleGenerator.Generate(product, modules, outDir, engine, models);
        foreach (var warning in generated.Warnings) Console.Error.WriteLine("WARNING: " + warning);
        var cmdlets = generated.Modules.Sum(m => m.CmdletNames.Count());
        Console.WriteLine($"Generated {generated.Modules.Count} module(s), {cmdlets} cmdlet(s), {generated.FilesWritten} file(s) changed, in {watch.Elapsed.TotalSeconds:0.0}s: {generated.SolutionPath}");
        if (options.NoCompile) return 0;

        watch.Restart();
        var code = Emit.ModuleGenerator.Build(generated, outDir, engine, options.Pack, line => Console.WriteLine("  " + line));
        Console.WriteLine(code == 0
            ? $"Built in {watch.Elapsed.TotalSeconds:0.0}s: modules in {Path.Combine(outDir, "modules")}{(options.Pack ? $", packages in {Path.Combine(outDir, "packages")}" : "")}"
            : $"Build failed (exit code {code}).");
        return code == 0 ? 0 : 3;
    }

    /// <summary>Project references into the FosRest checkout this tool runs from (or --fosrest-src), else NuGet packages of the tool's version.</summary>
    private static Emit.EngineReferenceMode EngineReference(CliOptions options)
    {
        // The package version (0.3.0-preview.1), not the assembly's (0.3.0.0): a prerelease's packages have no plain 0.3.0.
        var version = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
            ?? typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0.3.0";
        if (options.EnginePackage) return Emit.EngineReferenceMode.FromPackages(version);
        if (options.FosRestSource is { } src) return Emit.EngineReferenceMode.FromSource(src, version);
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "FosRest.Engine", "FosRest.Engine.csproj")))
                return Emit.EngineReferenceMode.FromSource(Path.Combine(dir.FullName, "src"), version);
        }
        return Emit.EngineReferenceMode.FromPackages(version);
    }

    /// <summary>
    /// How many of the specs' operations have a cmdlet, on the console, and every operation with its cmdlet (or why it has
    /// none) in <paramref name="file"/>.
    /// </summary>
    private static void ReportCoverage(IReadOnlyList<OperationCoverage> coverage, string file, bool verbose)
    {
        if (coverage.Count == 0) return;
        int Count(CoverageStatus s) => coverage.Count(c => c.Status == s);
        var sent = Count(CoverageStatus.Covered) + Count(CoverageStatus.SameByAnotherKey) + Count(CoverageStatus.OtherSpecFile);
        var missing = coverage.Where(c => c.Status == CoverageStatus.Missing).ToList();
        Console.WriteLine($"Operations: {sent} of {coverage.Count} have a cmdlet ({Count(CoverageStatus.SameByAnotherKey) + Count(CoverageStatus.OtherSpecFile)} through a twin)" +
            $", {Count(CoverageStatus.Excluded)} excluded, {Count(CoverageStatus.VerbNotWanted)} not among the verbs asked for, {missing.Count} missing: {file}");
        foreach (var m in verbose ? missing : missing.Take(10))
            Console.Error.WriteLine($"  missing: {m.Method} {m.Path}: {m.Reason}");
        if (!verbose && missing.Count > 10) Console.Error.WriteLine($"  ... and {missing.Count - 10} more (--verbose, or the file)");

        static string Cell(string? s) => (s ?? "").Replace("|", "\\|");
        var w = new System.Text.StringBuilder();
        w.AppendLine("# Operations and their cmdlets").AppendLine();
        w.AppendLine($"{sent} of {coverage.Count} operations have a cmdlet. Statuses: Covered (a cmdlet sends it), SameByAnotherKey and OtherSpecFile (a cmdlet sends its twin), " +
            "Excluded (include/exclude), VerbNotWanted (the source's verbs), Missing (no cmdlet).").AppendLine();
        foreach (var status in Enum.GetValues<CoverageStatus>())
            w.AppendLine($"- {status}: {Count(status)}");
        foreach (var spec in coverage.GroupBy(c => c.Spec).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            w.AppendLine().AppendLine($"## {Cell(Path.GetFileName(spec.Key.TrimEnd('/', '\\')))}").AppendLine();
            w.AppendLine("| Method | Path | Status | Cmdlet | Why |").AppendLine("|---|---|---|---|---|");
            foreach (var c in spec.OrderBy(c => c.Path, StringComparer.Ordinal).ThenBy(c => c.Method, StringComparer.Ordinal))
                w.AppendLine($"| {c.Method} | `{Cell(c.Path)}` | {c.Status} | {Cell(c.Cmdlet)} | {Cell(c.Reason)} |");
        }
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, w.ToString());
    }

    internal static async Task<DraftResult> DraftAsync(ProductDefinition product, string productDir, string outDir, CliOptions options, IDraftLog log)
    {
        var watch = Stopwatch.StartNew();
        var result = await ProductDrafter.DraftAsync(product, new DraftOptions
        {
            ProductDirectory = productDir,
            Update = options.Update,
            Services = options.Services,
            DuplicateNouns = options.DuplicateNouns,
            KeepDuplicates = options.KeepDuplicates,
            Verbs = options.Verbs,
            SpecCacheDirectory = options.SpecCache is null ? null : Path.GetFullPath(options.SpecCache),
            AzureRepositoryCache = options.AzureRepoCache is null ? null : Path.GetFullPath(options.AzureRepoCache),
            Log = log,
        });

        var configDir = Path.Combine(outDir, "ResourceConfig");
        if (options.Clean && Directory.Exists(configDir)) Directory.Delete(configDir, recursive: true);
        foreach (var (module, configs) in result.Modules)
        {
            if (options.Only is not null && !options.Only.Contains(module, StringComparer.OrdinalIgnoreCase)) continue;
            ResourceConfig.Save(Path.Combine(configDir, module + ".json"), configs);
            var modelsPath = ModelConfig.PathFor(configDir, module);
            if (result.Models.TryGetValue(module, out var models)) ModelConfig.Save(modelsPath, models);
            else if (File.Exists(modelsPath)) File.Delete(modelsPath);
        }

        Console.WriteLine($"Drafted {result.Modules.Values.Sum(m => m.Count) - result.OperationCount} resource(s){(result.OperationCount > 0 ? $" and {result.OperationCount} operation(s)" : "")} in {result.Modules.Count} module(s) from {result.CandidateCount} candidate(s) " +
            $"in {watch.Elapsed.TotalSeconds:0.0}s: {result.DiscoveryFailures.Count} discovery failure(s), {result.DraftFailures.Count} draft failure(s), " +
            $"{result.Collisions.Count} noun collision(s) resolved{(result.SameNounLosses.Count > 0 ? $", {result.SameNounLosses.Count} resource(s) left out for a noun another path has" : "")}" +
            $"{(result.Models.Count > 0 ? $", {result.Models.Values.Sum(m => m.Count)} model(s)" : "")}.");
        foreach (var f in result.DiscoveryFailures.Concat(result.DraftFailures))
            Console.Error.WriteLine($"  failed: {f.Module} {f.Noun} {f.Path}: {f.Error}");
        ReportCoverage(result.Coverage, Path.Combine(configDir, "coverage.md"), options.Verbose);
        return result;
    }
}

internal sealed class CliOptions
{
    public string? Out { get; private set; }
    public List<string>? Services { get; private set; }
    public List<string>? Only { get; private set; }
    public bool Update { get; private set; }
    public bool Clean { get; private set; }
    public bool Verbose { get; private set; }
    public DuplicateNounRule? DuplicateNouns { get; private set; }
    public bool KeepDuplicates { get; private set; }
    public List<string>? Verbs { get; private set; }
    public bool Pack { get; private set; }
    public bool NoCompile { get; private set; }
    public bool EnginePackage { get; private set; }
    public string? FosRestSource { get; private set; }
    public string? SpecCache { get; private set; }
    public string? AzureRepoCache { get; private set; }

    public static CliOptions Parse(IEnumerable<string> args)
    {
        var o = new CliOptions();
        using var e = args.GetEnumerator();
        string Next(string name) => e.MoveNext() ? e.Current : throw new ArgumentException($"{name} needs a value.");
        static List<string> Split(string value) => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        while (e.MoveNext())
        {
            switch (e.Current)
            {
                case "--out": o.Out = Next("--out"); break;
                case "--service": o.Services = Split(Next("--service")); break;
                case "--only": o.Only = Split(Next("--only")); break;
                case "--update": o.Update = true; break;
                case "--keep-duplicates": o.KeepDuplicates = true; break;
                case "--verbs": o.Verbs = Split(Next("--verbs")); break;
                case "--pack": o.Pack = true; break;
                case "--no-compile": o.NoCompile = true; break;
                case "--engine-package": o.EnginePackage = true; break;
                case "--fosrest-src": o.FosRestSource = Next("--fosrest-src"); break;
                case "--spec-cache": o.SpecCache = Next("--spec-cache"); break;
                case "--azure-repo-cache": o.AzureRepoCache = Next("--azure-repo-cache"); break;
                case "--clean": o.Clean = true; break;
                case "--verbose": o.Verbose = true; break;
                case "--duplicate-nouns": o.DuplicateNouns = Enum.Parse<DuplicateNounRule>(Next("--duplicate-nouns"), ignoreCase: true); break;
                default: throw new ArgumentException($"Unknown option '{e.Current}'.");
            }
        }
        return o;
    }
}
