using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using FosRest.Generator.Azure;
using FosRest.Generator.Specs;

namespace FosRest.Generator.Products;

/// <summary>One spec file a product reads: where it is, where it came from, the API version it describes, its content's hash.</summary>
/// <param name="File">Relative to the product file (<c>api-docs/v1.0.yaml</c>), or for the Azure catalog the repository path.</param>
/// <param name="Url">Where it is downloaded from, for a URL spec.</param>
/// <param name="Version">The spec's <c>info.version</c> (the Azure catalog: its version folder).</param>
/// <param name="Hash"><c>sha256:</c> of the file, or <c>git-blob:</c> of an Azure catalog file.</param>
public sealed record LockedSpec(string File, string? Url, string? Version, string Hash);

/// <summary>A spec added, removed or changed between two locks; <see cref="From"/> and <see cref="To"/> are the versions.</summary>
public sealed record SpecChange(string File, string Kind, string? From, string? To)
{
    public override string ToString() => Kind switch
    {
        "added" => $"added   {File}{(To is null ? "" : $" ({To})")}",
        "removed" => $"removed {File}{(From is null ? "" : $" ({From})")}",
        _ => $"changed {File}{(From == To ? (To is null ? "" : $" ({To})") : $" ({From ?? "?"} -> {To ?? "?"})")}",
    };
}

/// <summary>
/// <c>api-lock.json</c> beside a product file: every spec file the product reads, as it was when the lock was written. A
/// product's update job compares the specs it fetches with it, so it builds and opens a pull request only when an API
/// changed, and its release notes can say which API went from which version to which.
/// </summary>
public sealed partial class SpecLock
{
    public const string FileName = "api-lock.json";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>The Azure catalog's azure-rest-api-specs commit, for a product with an AzureCatalog source.</summary>
    public string? AzureSpecsCommit { get; set; }

    public List<LockedSpec> Specs { get; set; } = [];

    public static SpecLock? Load(string path) =>
        File.Exists(path) ? JsonSerializer.Deserialize<SpecLock>(File.ReadAllText(path), Json) : null;

    public static SpecLock Parse(string json) => JsonSerializer.Deserialize<SpecLock>(json, Json) ?? new SpecLock();

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, Json) + "\n");

    /// <summary>What changed from <paramref name="old"/> (none: every spec is added) to <paramref name="now"/>, by file.</summary>
    public static List<SpecChange> Compare(SpecLock? old, SpecLock now)
    {
        var before = (old?.Specs ?? []).ToDictionary(s => s.File, StringComparer.Ordinal);
        var after = now.Specs.ToDictionary(s => s.File, StringComparer.Ordinal);
        var changes = new List<SpecChange>();
        foreach (var (file, spec) in after)
        {
            if (!before.TryGetValue(file, out var was)) changes.Add(new SpecChange(file, "added", null, spec.Version));
            else if (was.Hash != spec.Hash) changes.Add(new SpecChange(file, "changed", was.Version, spec.Version));
        }
        changes.AddRange(before.Where(b => !after.ContainsKey(b.Key)).Select(b => new SpecChange(b.Key, "removed", b.Value.Version, null)));
        return [.. changes.OrderBy(c => c.File, StringComparer.Ordinal)];
    }

    /// <summary>
    /// The lock of the specs <paramref name="product"/> reads, found as drafting finds them: a URL spec downloaded if it
    /// isn't cached (or again, with <see cref="DraftOptions.Update"/>), a folder's files, the Azure catalog's files from
    /// its clone (refreshed with Update) without fetching them.
    /// </summary>
    public static async Task<SpecLock> ComputeAsync(ProductDefinition product, DraftOptions options, CancellationToken ct = default)
    {
        var productDir = options.ProductDirectory;
        var cacheDir = options.SpecCacheDirectory ?? Path.Combine(productDir, "api-docs");
        var result = new SpecLock();
        string Relative(string path) => Path.GetRelativePath(productDir, path).Replace(Path.DirectorySeparatorChar, '/');

        foreach (var source in product.Sources)
        {
            if (source.Kind == SourceKind.AzureCatalog)
            {
                var repo = AzureSpecCatalog.EnsureRepository(options.AzureRepositoryCache ?? Path.Combine(productDir, ".cache"), options.Update, options.Log.Info);
                result.AzureSpecsCommit = AzureSpecCatalog.Head(repo);
                foreach (var file in AzureSpecCatalog.List(repo, options.Services ?? source.Services))
                    result.Specs.Add(new LockedSpec(file.Path, null, file.Version, "git-blob:" + file.Blob));
                continue;
            }

            var spec = source.Spec ?? throw new InvalidDataException($"Source of kind {source.Kind} needs a spec.");
            if (SpecSource.IsUrl(spec))
            {
                var local = await SpecSource.ResolveAsync(spec, cacheDir, source.CacheFile, options.Update, options.Log.Info, ct);
                result.Specs.Add(await LockAsync(local, Relative(local), spec, ct));
                continue;
            }
            spec = Path.GetFullPath(spec, productDir);
            var files = spec.Contains('*') || spec.Contains('?') ? ProductDrafter.SpecFolderFiles(spec) : [spec];
            foreach (var file in files.Where(File.Exists))
                result.Specs.Add(await LockAsync(file, Relative(file), null, ct));
        }
        result.Specs = [.. result.Specs.DistinctBy(s => s.File).OrderBy(s => s.File, StringComparer.Ordinal)];
        return result;
    }

    private static async Task<LockedSpec> LockAsync(string path, string file, string? url, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct));
        return new LockedSpec(file, url, InfoVersion(path), "sha256:" + hash);
    }

    /// <summary>
    /// A spec's <c>info.version</c>, read from the start of the file without parsing it all (Graph's is 30 MB of YAML):
    /// <c>"info": { ... "version": "1.2" }</c>, <c>info:</c> with an indented <c>version: 1.2</c>, or <c>info: { version: 1.2 }</c>.
    /// </summary>
    internal static string? InfoVersion(string path)
    {
        string head;
        using (var reader = new StreamReader(path))
        {
            var buffer = new char[256 * 1024];
            head = new string(buffer, 0, reader.ReadBlock(buffer, 0, buffer.Length));
        }

        var json = JsonInfoRegex().Match(head);
        if (json.Success)
        {
            var version = JsonVersionRegex().Match(head, json.Index + json.Length);
            return version.Success ? version.Groups[1].Value : null;
        }

        var inInfo = false;
        foreach (var line in head.Split('\n'))
        {
            var text = line.TrimEnd('\r');
            if (!inInfo)
            {
                if (YamlInlineInfoRegex().Match(text) is { Success: true } inline)
                    return YamlInlineVersionRegex().Match(inline.Groups[1].Value) is { Success: true } v ? Clean(v.Groups[1].Value) : null;
                inInfo = YamlInfoRegex().IsMatch(text);
                continue;
            }
            if (text.Length > 0 && !char.IsWhiteSpace(text[0])) break;
            if (YamlVersionRegex().Match(text) is { Success: true } m) return Clean(m.Groups[1].Value);
        }
        return null;

        static string Clean(string value) => value.Trim().Trim('\'', '"');
    }

    [GeneratedRegex("\"info\"\\s*:\\s*\\{")]
    private static partial Regex JsonInfoRegex();

    [GeneratedRegex("\"version\"\\s*:\\s*\"([^\"]*)\"")]
    private static partial Regex JsonVersionRegex();

    [GeneratedRegex(@"^info:\s*$")]
    private static partial Regex YamlInfoRegex();

    [GeneratedRegex(@"^info:\s*\{(.*)\}\s*$")]
    private static partial Regex YamlInlineInfoRegex();

    [GeneratedRegex(@"(?:^|,)\s*version:\s*([^,}]+)")]
    private static partial Regex YamlInlineVersionRegex();

    [GeneratedRegex(@"^\s{1,4}version:\s*(.+?)\s*(#.*)?$")]
    private static partial Regex YamlVersionRegex();
}
