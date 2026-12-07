using System.Text.Json;
using System.Text.Json.Nodes;

namespace FosRest.Engine;

internal sealed record TokenResult(string AccessToken, DateTimeOffset? ExpiresOn, string? RefreshToken);

/// <summary>OAuth2 token endpoint calls: client credentials, refresh token, and the RFC 8628 device code grant.</summary>
internal static class OAuth2
{
    public static Dictionary<string, string> GrantForm(
        AuthScheme scheme, string clientId, string? clientSecret, string? scope, string? refreshToken, string? username = null, string? password = null)
    {
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = scheme switch
            {
                AuthScheme.OAuth2ClientCredentials => "client_credentials",
                AuthScheme.OAuth2RefreshToken => "refresh_token",
                AuthScheme.OAuth2Password => "password",
                _ => throw new ArgumentOutOfRangeException(nameof(scheme), scheme, "Not an OAuth2 token grant."),
            },
            ["client_id"] = clientId,
        };
        if (!string.IsNullOrEmpty(clientSecret)) form["client_secret"] = clientSecret;
        if (scheme == AuthScheme.OAuth2RefreshToken)
        {
            if (string.IsNullOrEmpty(refreshToken)) throw new ArgumentException("A refresh token is required for the refresh_token grant.", nameof(refreshToken));
            form["refresh_token"] = refreshToken;
        }
        if (scheme == AuthScheme.OAuth2Password)
        {
            if (string.IsNullOrEmpty(username) || password is null) throw new ArgumentException("A username and password are required for the password grant.");
            form["username"] = username;
            form["password"] = password;
        }
        if (!string.IsNullOrEmpty(scope)) form["scope"] = scope;
        return form;
    }

    /// <param name="json">Send the fields as a JSON object rather than a form (<see cref="EngineConfig.TokenRequestJson"/>).</param>
    public static async Task<TokenResult> ExchangeAsync(
        HttpClient http, string tokenUrl, Dictionary<string, string> form, TimeProvider time, CancellationToken ct, bool json = false)
    {
        var (ok, body, raw) = await PostFormAsync(http, tokenUrl, form, ct, json).ConfigureAwait(false);
        var error = JsonPaths.ToScalarString(body?["error"]);
        if (!ok || !string.IsNullOrEmpty(error))
            throw new FosRestAuthException(
                $"Token request to '{tokenUrl}' failed: {Describe(error, body, raw)}", error);
        return ToTokenResult(body!, tokenUrl, time);
    }

    /// <summary>
    /// Whether the authorization server knows <paramref name="clientId"/>: asks for a device code it never uses. Null when
    /// it does, else its error (Microsoft's AADSTS700016 for an app the tenant doesn't have, or doesn't have yet).
    /// </summary>
    public static async Task<string?> ProbeClientAsync(HttpClient http, string deviceCodeUrl, string clientId, string? scope, CancellationToken ct)
    {
        var form = new Dictionary<string, string> { ["client_id"] = clientId };
        if (!string.IsNullOrEmpty(scope)) form["scope"] = scope;
        var (ok, body, raw) = await PostFormAsync(http, deviceCodeUrl, form, ct).ConfigureAwait(false);
        return ok ? null : Describe(JsonPaths.ToScalarString(body?["error"]), body, raw);
    }

    public static async Task<TokenResult> DeviceCodeAsync(
        HttpClient http, string deviceCodeUrl, string tokenUrl, string clientId, string? clientSecret, string? scope,
        IFosRestHost host, TimeProvider time, CancellationToken ct)
    {
        var deviceForm = new Dictionary<string, string> { ["client_id"] = clientId };
        if (!string.IsNullOrEmpty(scope)) deviceForm["scope"] = scope;
        if (!string.IsNullOrEmpty(clientSecret)) deviceForm["client_secret"] = clientSecret;

        var (ok, device, raw) = await PostFormAsync(http, deviceCodeUrl, deviceForm, ct).ConfigureAwait(false);
        if (!ok || device is null)
            throw new FosRestAuthException(
                $"Device code request to '{deviceCodeUrl}' failed: {Describe(JsonPaths.ToScalarString(device?["error"]), device, raw)}");

        var deviceCode = JsonPaths.ToScalarString(device["device_code"])
            ?? throw new FosRestAuthException($"Device code response from '{deviceCodeUrl}' had no device_code.");
        host.WriteInformation(JsonPaths.ToScalarString(device["message"])
            ?? $"To sign in, go to {JsonPaths.ToScalarString(device["verification_uri"])} and enter the code {JsonPaths.ToScalarString(device["user_code"])}");

        var interval = TimeSpan.FromSeconds(JsonPaths.TryGetInt64(device["interval"], out var i) ? i : 5);
        var expiresAt = time.GetUtcNow().AddSeconds(JsonPaths.TryGetInt64(device["expires_in"], out var e) ? e : 900);

        var pollForm = new Dictionary<string, string>
        {
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
            ["device_code"] = deviceCode,
            ["client_id"] = clientId,
        };
        if (!string.IsNullOrEmpty(clientSecret)) pollForm["client_secret"] = clientSecret;

        while (time.GetUtcNow() < expiresAt)
        {
            await Task.Delay(interval, time, ct).ConfigureAwait(false);
            var (pollOk, poll, pollRaw) = await PostFormAsync(http, tokenUrl, pollForm, ct).ConfigureAwait(false);
            var error = JsonPaths.ToScalarString(poll?["error"]);
            if (pollOk && string.IsNullOrEmpty(error)) return ToTokenResult(poll!, tokenUrl, time);

            switch (error)
            {
                case "authorization_pending":
                    continue;
                case "slow_down":
                    interval += TimeSpan.FromSeconds(5);
                    continue;
            }

            var description = JsonPaths.ToScalarString(poll?["error_description"]);
            if (description?.Contains("AADSTS7000218", StringComparison.Ordinal) == true)
                throw new FosRestAuthException(
                    $"Device code sign-in failed: {error} - {description}\n\nThis app registration doesn't have 'Allow public client flows' enabled, " +
                    "so Entra ID treats it as confidential and demands a secret on every token request. Fix: Entra portal -> the app -> " +
                    "Authentication -> Advanced settings -> 'Allow public client flows' -> Yes. Or, if it really is a confidential client, pass a client secret.",
                    error);
            throw new FosRestAuthException($"Device code sign-in failed: {Describe(error, poll, pollRaw)}", error);
        }

        throw new FosRestAuthException("Device code sign-in timed out waiting for the user to complete authentication.", "expired_token");
    }

    private static async Task<(bool Ok, JsonObject? Body, string Raw)> PostFormAsync(
        HttpClient http, string url, Dictionary<string, string> form, CancellationToken ct, bool json = false)
    {
        using HttpContent content = json
            ? new StringContent(new JsonObject(form.Select(f => KeyValuePair.Create(f.Key, (JsonNode?)f.Value))).ToJsonString(), System.Text.Encoding.UTF8, "application/json")
            : new FormUrlEncodedContent(form);
        HttpResponseMessage response;
        try
        {
            response = await http.PostAsync(url, content, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new FosRestAuthException($"Request to '{url}' failed: {ex.Message}", inner: ex);
        }

        using (response)
        {
            var raw = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            JsonObject? body = null;
            try { body = JsonNode.Parse(raw) as JsonObject; }
            catch (JsonException) { }
            return (response.IsSuccessStatusCode, body, raw);
        }
    }

    private static TokenResult ToTokenResult(JsonObject body, string tokenUrl, TimeProvider time)
    {
        var accessToken = JsonPaths.ToScalarString(body["access_token"]);
        if (string.IsNullOrEmpty(accessToken))
            throw new FosRestAuthException($"Token response from '{tokenUrl}' had no access_token.");
        DateTimeOffset? expiresOn = JsonPaths.TryGetInt64(body["expires_in"], out var seconds) ? time.GetUtcNow().AddSeconds(seconds) : null;
        return new TokenResult(accessToken, expiresOn, JsonPaths.ToScalarString(body["refresh_token"]));
    }

    private static string Describe(string? error, JsonObject? body, string raw)
    {
        var description = JsonPaths.ToScalarString(body?["error_description"]);
        if (error is not null || description is not null) return string.Join(" - ", new[] { error, description }.Where(s => s is not null));
        return raw.Length > 500 ? raw[..500] + "..." : raw;
    }
}
