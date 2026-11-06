using System.Diagnostics;
using FosRest.Generator.Drafting;
using FosRest.Generator.Model;
using FosRest.Generator.Products;

namespace FosRest.Generator.Cli;

internal static class Program
{
    private const string Usage = """
        fosrest - generates .NET client libraries and binary PowerShell modules from REST API specs.

        Usage:
          fosrest build <product.json> [options]     draft, generate and compile every module
          fosrest draft <product.json> [options]     draft resource configs only (out/ResourceConfig)

        Options:
          --out <dir>          output folder (default: out/ beside the product file)
          --service <a,b,...>  Azure catalog: only these services (wildcards allowed)
          --only <a,b,...>     only these modules
          --update             download specs again
          --duplicate-nouns <LatestApiVersion|First>   which spec file wins when several define a noun
          --clean              delete the output folder's generated content first
          --verbose            more output
        """;

    public static async Task<int> Main(string[] args)
    {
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
                default:
                    Console.Error.WriteLine($"Unknown command '{args[0]}'.\n\n{Usage}");
                    return 1;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or InvalidOperationException or System.Text.Json.JsonException or HttpRequestException)
        {
            Console.Error.WriteLine($"fosrest: {ex.Message}");
            return 2;
        }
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
            Log = log,
        });

        var configDir = Path.Combine(outDir, "ResourceConfig");
        if (options.Clean && Directory.Exists(configDir)) Directory.Delete(configDir, recursive: true);
        foreach (var (module, configs) in result.Modules)
        {
            if (options.Only is not null && !options.Only.Contains(module, StringComparer.OrdinalIgnoreCase)) continue;
            ResourceConfig.Save(Path.Combine(configDir, module + ".json"), configs);
        }

        Console.WriteLine($"Drafted {result.Modules.Values.Sum(m => m.Count)} resource(s) in {result.Modules.Count} module(s) from {result.CandidateCount} candidate(s) " +
            $"in {watch.Elapsed.TotalSeconds:0.0}s: {result.DiscoveryFailures.Count} discovery failure(s), {result.DraftFailures.Count} draft failure(s), " +
            $"{result.Collisions.Count} noun collision(s) resolved.");
        foreach (var f in result.DiscoveryFailures.Concat(result.DraftFailures))
            Console.Error.WriteLine($"  failed: {f.Module} {f.Noun} {f.Path}: {f.Error}");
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
                case "--clean": o.Clean = true; break;
                case "--verbose": o.Verbose = true; break;
                case "--duplicate-nouns": o.DuplicateNouns = Enum.Parse<DuplicateNounRule>(Next("--duplicate-nouns"), ignoreCase: true); break;
                default: throw new ArgumentException($"Unknown option '{e.Current}'.");
            }
        }
        return o;
    }
}
