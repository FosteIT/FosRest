using System.Diagnostics;
using System.Text.RegularExpressions;

namespace FosRest.Generator.Azure;

/// <summary>One Azure Resource Manager Swagger file, at the version the catalog picked.</summary>
public sealed record AzureSpecFile(string Service, string Namespace, string Stability, string Version, string File, string Path)
{
    /// <summary>The file's git blob id in the clone: its content's hash, known without fetching it.</summary>
    public string? Blob { get; init; }
    public string RawUrl => $"https://raw.githubusercontent.com/Azure/azure-rest-api-specs/main/{Path}";
    /// <summary>The file name a downloaded copy is cached under: its repository path with slashes as <c>__</c>.</summary>
    public string CacheFileName => Path.Replace("/", "__");
}

/// <summary>
/// Every resource-manager Swagger file in Azure/azure-rest-api-specs, collapsed to its latest stable version (or latest
/// preview when there is no stable one). Reads the file tree of a blobless, depth-1 clone - no spec content is fetched.
/// </summary>
public static partial class AzureSpecCatalog
{
    public const string RepositoryUrl = "https://github.com/Azure/azure-rest-api-specs.git";

    /// <summary>Clones the repository's file tree into <paramref name="cacheDir"/> if missing, or refreshes it.</summary>
    public static string EnsureRepository(string cacheDir, bool refresh, Action<string>? log = null)
    {
        var repo = System.IO.Path.Combine(cacheDir, "azure-rest-api-specs");
        if (!Directory.Exists(System.IO.Path.Combine(repo, ".git")))
        {
            Directory.CreateDirectory(cacheDir);
            log?.Invoke("Cloning Azure/azure-rest-api-specs (blobless, depth 1 - file tree only)...");
            Git(cacheDir, "clone", "--depth", "1", "--filter=blob:none", "--no-checkout", RepositoryUrl, repo);
        }
        else if (refresh)
        {
            log?.Invoke("Refreshing Azure/azure-rest-api-specs...");
            Git(repo, "fetch", "--depth", "1", "origin", "main");
            Git(repo, "reset", "--soft", "origin/main");
        }
        return repo;
    }

    /// <summary>The commit the clone has checked out.</summary>
    public static string Head(string repositoryPath) => Git(repositoryPath, "rev-parse", "HEAD").Trim();

    /// <param name="services">Service folder names to keep; wildcards (<c>*</c>, <c>?</c>) allowed, case-insensitive. Null keeps every one.</param>
    public static IReadOnlyList<AzureSpecFile> List(string repositoryPath, IReadOnlyList<string>? services = null)
    {
        var filters = services?.Select(WildcardRegex).ToList();
        var comparer = StringComparer.InvariantCultureIgnoreCase;

        var parsed = new List<(AzureSpecFile File, string GroupKey)>();
        // <mode> blob <id>\t<path>
        foreach (var line in Git(repositoryPath, "ls-tree", "-r", "HEAD", "--", "specification").Split('\n'))
        {
            var tab = line.IndexOf('\t');
            if (tab < 0) continue;
            var p = line[(tab + 1)..].Trim();
            var blob = line[..tab].Split(' ')[^1];
            if (!CandidateRegex().IsMatch(p) || p.Contains("/examples/", StringComparison.Ordinal)) continue;
            var m = PartsRegex().Match(p);
            if (!m.Success) continue;
            var service = m.Groups["service"].Value;
            if (filters is not null && !filters.Any(f => f.IsMatch(service))) continue;
            parsed.Add((new AzureSpecFile(service, m.Groups["namespace"].Value, m.Groups["stability"].Value, m.Groups["version"].Value, m.Groups["file"].Value, p) { Blob = blob },
                StabilityRegex().Replace(p, "/")));
        }

        return parsed
            .GroupBy(x => x.GroupKey, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var stable = g.Where(x => x.File.Stability == "stable").ToList();
                var pool = stable.Count > 0 ? stable : g.ToList();
                return pool.OrderByDescending(x => x.File.Version, comparer).First().File;
            })
            .OrderBy(f => f.Service, comparer).ThenBy(f => f.Namespace, comparer).ThenBy(f => f.File, comparer)
            .ToList();
    }

    private static Regex WildcardRegex(string pattern) =>
        new("^" + Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string Git(string workingDirectory, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = workingDirectory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start git.");
        var stderr = process.StandardError.ReadToEndAsync();
        var stdout = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {stderr.Result}");
        return stdout;
    }

    [GeneratedRegex(@"^specification/.+/resource-manager/.+/(stable|preview)/[^/]+/[^/]+\.json$")]
    private static partial Regex CandidateRegex();

    [GeneratedRegex(@"^specification/(?<service>[^/]+)/resource-manager/(?<namespace>[^/]+)/(?:.+/)?(?<stability>stable|preview)/(?<version>[^/]+)/(?<file>[^/]+)$")]
    private static partial Regex PartsRegex();

    [GeneratedRegex(@"/(stable|preview)/[^/]+/")]
    private static partial Regex StabilityRegex();
}
