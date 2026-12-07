using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Web;

namespace FosRest.Engine;

/// <summary>
/// The OAuth2 authorization code grant with PKCE, through the browser: a listener on a free loopback port, the browser
/// sent to the authorization endpoint with <c>http://localhost:&lt;port&gt;</c> as the redirect, and the code it brings
/// back traded for tokens - what Connect-MgGraph and Connect-AzAccount do (RFC 8252). The app registration needs
/// <c>http://localhost</c> as a public client redirect URI; Microsoft accepts any port for it.
/// </summary>
internal static class BrowserSignIn
{
    /// <summary>How long to wait for the browser to come back.</summary>
    internal static readonly TimeSpan Timeout = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Signs in in the browser, or returns null when no browser could be opened (nothing was sent: the caller falls back
    /// to a device code).
    /// </summary>
    public static async Task<TokenResult?> SignInAsync(HttpClient http, string authorizeUrl, string tokenUrl, string clientId, string? clientSecret,
        string? scope, IFosRestHost host, Func<Uri, bool> openBrowser, TimeProvider time, CancellationToken ct)
    {
        // Both loopback addresses on one port: browsers may resolve localhost to either.
        var v4 = new TcpListener(IPAddress.Loopback, 0);
        v4.Start();
        var port = ((IPEndPoint)v4.LocalEndpoint).Port;
        TcpListener? v6 = null;
        if (Socket.OSSupportsIPv6)
        {
            try { v6 = new TcpListener(IPAddress.IPv6Loopback, port); v6.Start(); }
            catch (SocketException) { v6 = null; }
        }
        try
        {
            var redirect = $"http://localhost:{port}/";
            var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
            var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            var state = Base64Url(RandomNumberGenerator.GetBytes(16));
            var query = new Dictionary<string, string?>
            {
                ["client_id"] = clientId,
                ["response_type"] = "code",
                ["redirect_uri"] = redirect,
                ["response_mode"] = "query",
                ["scope"] = scope,
                ["state"] = state,
                ["code_challenge"] = challenge,
                ["code_challenge_method"] = "S256",
            };
            var url = new Uri(authorizeUrl + (authorizeUrl.Contains('?') ? "&" : "?")
                + string.Join("&", query.Where(q => !string.IsNullOrEmpty(q.Value)).Select(q => $"{q.Key}={Uri.EscapeDataString(q.Value!)}")));

            if (!openBrowser(url)) return null;
            host.WriteInformation("Sign in in the browser window that just opened. (No browser here? Connect with -UseDeviceCode.)");
            host.WriteVerbose($"Sign-in page: {url}");

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(Timeout);
            Dictionary<string, string> answer;
            try
            {
                answer = await ReceiveAsync(v6 is null ? [v4] : [v4, v6], timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new FosRestAuthException(
                    $"The browser sign-in didn't come back within {Timeout.TotalMinutes:0} minutes. If the browser showed an error, the app may not allow " +
                    "http://localhost as a redirect URI; connect with -UseDeviceCode instead.", "timeout");
            }

            if (answer.TryGetValue("error", out var error))
                throw new FosRestAuthException($"Browser sign-in failed: {error}" + (answer.TryGetValue("error_description", out var d) ? $" - {d}" : ""), error);
            if (!answer.TryGetValue("state", out var returned) || returned != state)
                throw new FosRestAuthException("The browser sign-in came back with the wrong state; it wasn't the sign-in this connect started.", "state_mismatch");
            if (!answer.TryGetValue("code", out var code))
                throw new FosRestAuthException("The browser sign-in came back without a code.");

            var form = new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["client_id"] = clientId,
                ["code"] = code,
                ["redirect_uri"] = redirect,
                ["code_verifier"] = verifier,
            };
            if (!string.IsNullOrEmpty(scope)) form["scope"] = scope;
            if (!string.IsNullOrEmpty(clientSecret)) form["client_secret"] = clientSecret;
            return await OAuth2.ExchangeAsync(http, tokenUrl, form, time, ct).ConfigureAwait(false);
        }
        finally
        {
            v4.Stop();
            v6?.Stop();
        }
    }

    /// <summary>
    /// The query of the first request to the listeners that carries a code or an error; others (a favicon) get a 404.
    /// Each connection is read on its own, so one a browser opened and never used (Chrome's preconnect) holds up nothing.
    /// </summary>
    private static async Task<Dictionary<string, string>> ReceiveAsync(TcpListener[] listeners, CancellationToken ct)
    {
        var result = new TaskCompletionSource<Dictionary<string, string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel = ct.Register(() => result.TrySetCanceled(ct));

        async Task AcceptAsync(TcpListener listener)
        {
            while (!result.Task.IsCompleted)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
                catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException) { return; }
                _ = HandleAsync(client);
            }
        }

        async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    using var read = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    read.CancelAfter(TimeSpan.FromSeconds(30));
                    var stream = client.GetStream();
                    var target = await ReadRequestTargetAsync(stream, read.Token).ConfigureAwait(false);
                    var query = target is null ? null : HttpUtility.ParseQueryString(target.Contains('?') ? target[(target.IndexOf('?') + 1)..] : "");
                    if (query is null || (query["code"] is null && query["error"] is null))
                    {
                        await RespondAsync(stream, "404 Not Found", "", read.Token).ConfigureAwait(false);
                        return;
                    }
                    var ok = query["error"] is null;
                    await RespondAsync(stream, "200 OK", ok
                        ? "<h3>Signed in.</h3><p>You can close this tab and return to PowerShell.</p>"
                        : $"<h3>Sign-in failed.</h3><p>{WebUtility.HtmlEncode(query["error_description"] ?? query["error"])}</p>", read.Token).ConfigureAwait(false);
                    result.TrySetResult(query.AllKeys.Where(k => k is not null).ToDictionary(k => k!, k => query[k]!));
                }
                // A connection that dropped or never spoke: the sign-in goes on waiting for the one that does.
                catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException or ObjectDisposedException) { }
            }
        }

        foreach (var listener in listeners) _ = AcceptAsync(listener);
        return await result.Task.ConfigureAwait(false);
    }

    /// <summary>The target of a request's first line (<c>GET /?code=... HTTP/1.1</c>), reading up to the end of the headers.</summary>
    private static async Task<string?> ReadRequestTargetAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[8192];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), ct).ConfigureAwait(false);
            if (read == 0) break;
            length += read;
            if (Encoding.ASCII.GetString(buffer, 0, length).Contains("\r\n\r\n", StringComparison.Ordinal)) break;
        }
        var firstLine = Encoding.ASCII.GetString(buffer, 0, length).Split("\r\n")[0].Split(' ');
        return firstLine.Length >= 2 && firstLine[0] == "GET" ? firstLine[1] : null;
    }

    private static async Task RespondAsync(NetworkStream stream, string status, string body, CancellationToken ct)
    {
        var html = $"<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>FosRest</title></head><body style=\"font-family:sans-serif\">{body}</body></html>";
        var bytes = Encoding.UTF8.GetBytes(html);
        var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(head, ct).ConfigureAwait(false);
        await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>
    /// Opens <paramref name="url"/> in the user's browser, when there is one to see: not over SSH, nor on Linux without a
    /// display. False when it can't.
    /// </summary>
    public static bool OpenSystemBrowser(Uri url)
    {
        if (!Environment.UserInteractive) return false;
        // Over SSH a browser would open on someone else's screen, if anywhere.
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SSH_CONNECTION"))) return false;
        try
        {
            ProcessStartInfo start;
            if (OperatingSystem.IsWindows()) start = new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true };
            else if (OperatingSystem.IsMacOS()) start = new ProcessStartInfo("open", [url.AbsoluteUri]);
            else if (OperatingSystem.IsLinux() && (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"))))
                start = new ProcessStartInfo("xdg-open", [url.AbsoluteUri]);
            else return false;
            using var process = Process.Start(start);
            return process is not null || OperatingSystem.IsWindows();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            return false;
        }
    }
}
