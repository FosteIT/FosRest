using FosRest.Compare;

// fosrest-compare configs --old <file|dir>... --new <file|dir>... [--title T] [--report out.md] [--details out.tsv]
var command = args.FirstOrDefault();
var options = Args.Parse(args.Skip(1));

switch (command)
{
    case "configs":
    {
        var oldConfigs = ConfigComparer.LoadAll(options.All("old"));
        var newConfigs = ConfigComparer.LoadAll(options.All("new"));
        var (diffs, matched) = ConfigComparer.Compare(oldConfigs, newConfigs);
        var report = ConfigComparer.Report(options.One("title") ?? "Resource configs", oldConfigs.Count, newConfigs.Count, matched, diffs);
        Console.WriteLine(report);
        if (options.One("report") is { } reportPath) File.WriteAllText(reportPath, report);
        if (options.One("details") is { } detailsPath)
            File.WriteAllLines(detailsPath, diffs.Select(d => $"{d.Category}\t{d.Subject}\t{d.Detail}"));
        return 0;
    }
    default:
        Console.Error.WriteLine("Usage: fosrest-compare configs --old <path>... --new <path>... [--title T] [--report file] [--details file]");
        return 1;
}

internal sealed class Args
{
    private readonly Dictionary<string, List<string>> _values = new(StringComparer.OrdinalIgnoreCase);

    public static Args Parse(IEnumerable<string> args)
    {
        var a = new Args();
        string? current = null;
        foreach (var arg in args)
        {
            if (arg.StartsWith("--", StringComparison.Ordinal)) { current = arg[2..]; a._values.TryAdd(current, []); }
            else if (current is not null) a._values[current].Add(arg);
        }
        return a;
    }

    public IReadOnlyList<string> All(string name) => _values.TryGetValue(name, out var v) ? v : [];
    public string? One(string name) => All(name).FirstOrDefault();
    public bool Has(string name) => _values.ContainsKey(name);
}
