using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FosRest.Engine;

/// <summary>
/// Remembered sign-ins: the refresh token of each interactive (browser or device code) sign-in, so a new process
/// connects without signing in again, as Connect-MgGraph and Connect-AzAccount do. Keyed by engine, client, tenant and
/// scope. On Windows the file is encrypted for the current user (DPAPI); elsewhere it is readable by the owner only.
/// Disconnecting forgets the engine's sign-in. See <see cref="FosRestContextOptions.TokenCache"/>.
/// </summary>
internal sealed class TokenCache(FosRestContext context)
{
    private static readonly Lock Gate = new();
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("FosRest token cache");

    /// <summary>A remembered sign-in: its refresh token, and the tenant it was in (Microsoft's <c>tid</c>), if known.</summary>
    internal sealed record Entry(string RefreshToken, string? TenantId);

    internal static string Key(string engine, string clientId, string? tenant, string? scope) =>
        string.Join('|', engine, clientId, tenant ?? "", scope ?? "").ToLowerInvariant();

    public Entry? Get(string key)
    {
        var entry = Load()[key];
        return JsonPaths.ToScalarString(entry?["refreshToken"]) is { } token ? new Entry(token, JsonPaths.ToScalarString(entry?["tenantId"])) : null;
    }

    public void Set(string key, Entry entry) => Update(cache => cache[key] = new JsonObject
    {
        ["refreshToken"] = entry.RefreshToken,
        ["tenantId"] = entry.TenantId,
        ["savedOn"] = context.Time.GetUtcNow().ToString("O"),
    });

    public void Remove(string key) => Update(cache => cache.Remove(key));

    /// <summary>Forgets every sign-in to <paramref name="engine"/>.</summary>
    public void RemoveEngine(string engine)
    {
        var prefix = engine.ToLowerInvariant() + "|";
        if (Load().Any(e => e.Key.StartsWith(prefix, StringComparison.Ordinal)))
            Update(cache => { foreach (var key in cache.Select(e => e.Key).Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList()) cache.Remove(key); });
    }

    private void Update(Action<JsonObject> change)
    {
        if (context.Options.TokenCache is not { } path) return;
        lock (Gate)
        {
            var cache = Load();
            change(cache);
            try
            {
                var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
                Directory.CreateDirectory(dir);
                var bytes = Encoding.UTF8.GetBytes(cache.ToJsonString());
                if (OperatingSystem.IsWindows()) bytes = Dpapi.Protect(bytes);
                File.WriteAllBytes(path, bytes);
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicFailure)
            {
                context.Host.WriteVerbose($"Couldn't save the remembered sign-ins in '{path}': {ex.Message}");
            }
        }
    }

    private JsonObject Load()
    {
        if (context.Options.TokenCache is not { } path || !File.Exists(path)) return [];
        lock (Gate)
        {
            try
            {
                var bytes = File.ReadAllBytes(path);
                if (OperatingSystem.IsWindows()) bytes = Dpapi.Unprotect(bytes);
                return JsonNode.Parse(bytes) as JsonObject ?? [];
            }
            // Unreadable (another user's, or damaged): start again.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or CryptographicFailure) { return []; }
        }
    }

    private sealed class CryptographicFailure(string message) : Exception(message);

    /// <summary>Windows' data protection for the current user: CryptProtectData and CryptUnprotectData.</summary>
    private static class Dpapi
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Blob { public int Size; public IntPtr Data; }

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptProtectData(ref Blob dataIn, string? description, ref Blob entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob dataOut);

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptUnprotectData(ref Blob dataIn, IntPtr description, ref Blob entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob dataOut);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr memory);

        private const int UiForbidden = 0x1;

        public static byte[] Protect(byte[] data) => Run(data, protect: true);
        public static byte[] Unprotect(byte[] data) => Run(data, protect: false);

        private static byte[] Run(byte[] data, bool protect)
        {
            var input = GCHandle.Alloc(data, GCHandleType.Pinned);
            var salt = GCHandle.Alloc(Entropy, GCHandleType.Pinned);
            try
            {
                var dataIn = new Blob { Size = data.Length, Data = input.AddrOfPinnedObject() };
                var entropy = new Blob { Size = Entropy.Length, Data = salt.AddrOfPinnedObject() };
                var ok = protect
                    ? CryptProtectData(ref dataIn, "FosRest", ref entropy, IntPtr.Zero, IntPtr.Zero, UiForbidden, out var dataOut)
                    : CryptUnprotectData(ref dataIn, IntPtr.Zero, ref entropy, IntPtr.Zero, IntPtr.Zero, UiForbidden, out dataOut);
                if (!ok) throw new CryptographicFailure($"Windows data protection failed ({Marshal.GetLastWin32Error()}).");
                try
                {
                    var result = new byte[dataOut.Size];
                    Marshal.Copy(dataOut.Data, result, 0, dataOut.Size);
                    return result;
                }
                finally { LocalFree(dataOut.Data); }
            }
            finally
            {
                input.Free();
                salt.Free();
            }
        }
    }
}
