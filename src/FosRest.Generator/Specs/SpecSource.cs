using System.Security.Cryptography;
using System.Text;

namespace FosRest.Generator.Specs;

/// <summary>Turns a spec reference - a local path or an http(s) URL - into a local file, downloading and caching URLs.</summary>
public static class SpecSource
{
    private static readonly Lazy<HttpClient> Http = new(() =>
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("FosRest-Generator");
        return client;
    });

    /// <param name="spec">A file path, or a URL to download.</param>
    /// <param name="cacheDir">Where a downloaded spec is kept.</param>
    /// <param name="fileName">The cached file's name; defaults to a hash of the URL plus its file name.</param>
    /// <param name="force">Download again even when cached.</param>
    public static async Task<string> ResolveAsync(string spec, string cacheDir, string? fileName = null, bool force = false, Action<string>? log = null, CancellationToken ct = default)
    {
        if (!IsUrl(spec))
        {
            var full = Path.GetFullPath(spec);
            return File.Exists(full) ? full : throw new FileNotFoundException($"Spec file not found: '{spec}'.", full);
        }

        Directory.CreateDirectory(cacheDir);
        if (string.IsNullOrEmpty(fileName))
        {
            var bare = Path.GetFileName(new Uri(spec).LocalPath);
            if (string.IsNullOrWhiteSpace(bare)) bare = "spec.yaml";
            var hash = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(spec)))[..8];
            fileName = $"{hash}-{bare}";
        }

        var cached = Path.Combine(cacheDir, fileName);
        if (File.Exists(cached) && !force) return cached;

        log?.Invoke($"Downloading {spec}");
        var temp = cached + ".download";
        using (var response = await Http.Value.GetAsync(spec, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            response.EnsureSuccessStatusCode();
            await using var file = File.Create(temp);
            await response.Content.CopyToAsync(file, ct);
        }
        File.Move(temp, cached, overwrite: true);
        return cached;
    }

    public static bool IsUrl(string spec) =>
        spec.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || spec.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
}
