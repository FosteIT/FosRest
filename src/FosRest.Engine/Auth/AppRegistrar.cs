using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FosRest.Engine;

/// <summary>
/// An app registration FosRest finds or makes in the signed-in tenant, so a Microsoft API's engine needs no client ID
/// from its users: Business Central's <c>user_impersonation</c> from a public client (device code sign-in) with
/// tenant-wide consent. See <see cref="EngineConfig.AppRegistration"/>.
/// </summary>
public sealed record AppRegistrationConfig
{
    /// <summary>The app registration's display name, looked up first so every connect reuses the same app.</summary>
    public required string DisplayName { get; init; }
    /// <summary>The API's own app ID, e.g. Business Central's <c>996def3d-b36c-4153-8607-a6fd3c01b89f</c>.</summary>
    public required string ResourceAppId { get; init; }
    /// <summary>The API's delegated scope the app gets, e.g. <c>user_impersonation</c>.</summary>
    public string Scope { get; init; } = "user_impersonation";
}

/// <summary>
/// Finds or makes an <see cref="AppRegistrationConfig"/> app through Microsoft Graph - signed in (browser or device code) as
/// Microsoft Graph Command Line Tools (Connect-MgGraph's app), with Application.ReadWrite.All and
/// DelegatedPermissionGrant.ReadWrite.All, so an administrator the first time - and remembers its client ID per tenant
/// in <see cref="FosRestContextOptions.AppRegistrationCache"/>, so later connects skip Graph.
/// </summary>
internal sealed class AppRegistrar(FosRestContext context)
{
    /// <summary>Microsoft Graph Command Line Tools: Microsoft's public client every tenant has, the one Connect-MgGraph signs in as.</summary>
    internal const string GraphClientId = BuiltInEngines.GraphCommandLineTools;
    private const string Graph = "https://graph.microsoft.com/v1.0";
    private const string GraphScopes = "https://graph.microsoft.com/Application.ReadWrite.All https://graph.microsoft.com/DelegatedPermissionGrant.ReadWrite.All";
    /// <summary>The browser sign-in's redirect: Entra accepts any port for it.</summary>
    internal const string LoopbackRedirect = "http://localhost";

    /// <param name="TenantId">The tenant's ID, from the Graph sign-in or the cache.</param>
    /// <param name="Created">The app was made just now: Entra may take a little while to know it.</param>
    internal sealed record Registration(string TenantId, string ClientId, bool Created);

    /// <summary>
    /// The app's client ID in <paramref name="tenant"/> (an ID or domain; null: the one remembered, else whichever the
    /// Graph sign-in is in). <paramref name="refresh"/> skips the remembered one - it no longer works.
    /// </summary>
    /// <param name="signIn">Signs a person in to (token URL, client ID, scope): the browser, else a device code.</param>
    public async Task<Registration> ResolveAsync(AppRegistrationConfig app, string tokenUrlTemplate, string? tenant, bool refresh, HttpClient http,
        Func<string, string, string, Task<TokenResult>> signIn, IFosRestHost host, CancellationToken ct)
    {
        if (!refresh && Remembered(app, tenant) is { } known) return known;
        if (!context.Options.Interactive)
            throw new FosRestAuthException($"No client ID given, and finding or making the app registration '{app.DisplayName}' needs a person to sign in to Microsoft Graph. Give a client ID.");

        host.WriteInformation($"Finding or making the app registration '{app.DisplayName}' in your tenant: sign in to Microsoft Graph first " +
            "(the first time as an administrator, who consents for everyone). Later connects remember it.");
        var tokenUrl = tokenUrlTemplate.Replace("{TenantId}", string.IsNullOrEmpty(tenant) ? "organizations" : tenant, StringComparison.OrdinalIgnoreCase);
        var token = await signIn(tokenUrl, GraphClientId, GraphScopes).ConfigureAwait(false);
        var tenantId = TenantOf(token.AccessToken) ?? tenant
            ?? throw new FosRestAuthException("The Microsoft Graph sign-in didn't say which tenant it is in; give the tenant ID.");

        var (clientId, created) = await FindOrMakeAsync(app, http, token.AccessToken, host, ct).ConfigureAwait(false);
        var registration = new Registration(tenantId, clientId, created);
        Remember(app, tenant, registration);
        return registration;
    }

    private async Task<(string ClientId, bool Created)> FindOrMakeAsync(AppRegistrationConfig app, HttpClient http, string token, IFosRestHost host, CancellationToken ct)
    {
        async Task<JsonObject?> Call(HttpMethod method, string path, JsonObject? body = null)
        {
            using var request = new HttpRequestMessage(method, Graph + path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (body is not null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            JsonObject? json = null;
            try { json = string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text) as JsonObject; } catch (JsonException) { }
            if (!response.IsSuccessStatusCode)
                throw new FosRestAuthException($"Microsoft Graph {method.Method} {path} failed ({(int)response.StatusCode}): " +
                    $"{JsonPaths.ToScalarString(json?["error"]?["message"]) ?? text}");
            return json;
        }
        static string Filter(string filter) => Uri.EscapeDataString(filter);
        static JsonObject? First(JsonObject? list) => list?["value"] is JsonArray { Count: > 0 } values ? values[0] as JsonObject : null;
        static string Str(JsonNode? node, string name) => JsonPaths.ToScalarString(node?[name]) ?? throw new FosRestAuthException($"Microsoft Graph's answer had no {name}.");

        // The API's own service principal, and its delegated scope.
        var resource = First(await Call(HttpMethod.Get, $"/servicePrincipals?$filter={Filter($"appId eq '{app.ResourceAppId}'")}&$select=id,appId,displayName,oauth2PermissionScopes").ConfigureAwait(false))
            ?? throw new FosRestAuthException($"The API's service principal (app ID {app.ResourceAppId}) isn't in this tenant: has it been used here yet?");
        var scopeId = (resource["oauth2PermissionScopes"] as JsonArray ?? [])
            .FirstOrDefault(s => JsonPaths.ToScalarString(s?["value"]) == app.Scope && s?["isEnabled"]?.GetValueKind() != JsonValueKind.False)?["id"] is { } id
            ? JsonPaths.ToScalarString(id)! : throw new FosRestAuthException($"'{Str(resource, "displayName")}' has no delegated scope '{app.Scope}'.");
        var access = new JsonObject { ["resourceAppId"] = app.ResourceAppId, ["resourceAccess"] = new JsonArray(new JsonObject { ["id"] = scopeId, ["type"] = "Scope" }) };

        // The app: a public client (browser sign-in to localhost, or device code) asking for the scope.
        var created = false;
        var application = First(await Call(HttpMethod.Get, $"/applications?$filter={Filter($"displayName eq '{app.DisplayName.Replace("'", "''", StringComparison.Ordinal)}'")}&$select=id,appId,displayName,requiredResourceAccess,isFallbackPublicClient,publicClient").ConfigureAwait(false));
        if (application is null)
        {
            host.WriteInformation($"Making the app registration '{app.DisplayName}'.");
            application = await Call(HttpMethod.Post, "/applications", new JsonObject
            {
                ["displayName"] = app.DisplayName,
                ["signInAudience"] = "AzureADMyOrg",
                ["isFallbackPublicClient"] = true,
                ["publicClient"] = new JsonObject { ["redirectUris"] = new JsonArray(LoopbackRedirect) },
                ["requiredResourceAccess"] = new JsonArray(access),
            }).ConfigureAwait(false);
            created = true;
        }
        else
        {
            var required = application["requiredResourceAccess"] as JsonArray ?? [];
            var entry = required.FirstOrDefault(r => JsonPaths.ToScalarString(r?["resourceAppId"]) == app.ResourceAppId) as JsonObject;
            var patch = application["isFallbackPublicClient"]?.GetValueKind() != JsonValueKind.True;
            if (entry is null) { required.Add(access.DeepClone()); patch = true; }
            else if (!(entry["resourceAccess"] as JsonArray ?? []).Any(a => JsonPaths.ToScalarString(a?["id"]) == scopeId && JsonPaths.ToScalarString(a?["type"]) == "Scope"))
            {
                if (entry["resourceAccess"] is not JsonArray list) entry["resourceAccess"] = list = [];
                list.Add(new JsonObject { ["id"] = scopeId, ["type"] = "Scope" });
                patch = true;
            }
            var redirects = application["publicClient"]?["redirectUris"] as JsonArray ?? [];
            var addRedirect = !redirects.Any(u => JsonPaths.ToScalarString(u) == LoopbackRedirect);
            if (patch || addRedirect)
            {
                var change = new JsonObject { ["isFallbackPublicClient"] = true, ["requiredResourceAccess"] = required.DeepClone() };
                if (addRedirect)
                    change["publicClient"] = new JsonObject { ["redirectUris"] = new JsonArray([.. redirects.Select(u => u?.DeepClone()), JsonValue.Create(LoopbackRedirect)]) };
                await Call(HttpMethod.Patch, $"/applications/{Str(application, "id")}", change).ConfigureAwait(false);
            }
        }
        var clientId = Str(application, "appId");

        // Its service principal, and consent for everyone in the tenant.
        var principal = First(await Call(HttpMethod.Get, $"/servicePrincipals?$filter={Filter($"appId eq '{clientId}'")}&$select=id,appId").ConfigureAwait(false))
            ?? await Call(HttpMethod.Post, "/servicePrincipals", new JsonObject { ["appId"] = clientId }).ConfigureAwait(false);
        var principalId = Str(principal, "id");
        var resourceId = Str(resource, "id");
        var grant = First(await Call(HttpMethod.Get, $"/oauth2PermissionGrants?$filter={Filter($"clientId eq '{principalId}' and resourceId eq '{resourceId}' and consentType eq 'AllPrincipals'")}&$select=id,scope").ConfigureAwait(false));
        if (grant is null)
        {
            await Call(HttpMethod.Post, "/oauth2PermissionGrants", new JsonObject
            {
                ["clientId"] = principalId, ["consentType"] = "AllPrincipals", ["resourceId"] = resourceId, ["scope"] = app.Scope,
            }).ConfigureAwait(false);
        }
        else
        {
            var scopes = (JsonPaths.ToScalarString(grant["scope"]) ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (!scopes.Contains(app.Scope))
                await Call(HttpMethod.Patch, $"/oauth2PermissionGrants/{Str(grant, "id")}", new JsonObject { ["scope"] = string.Join(' ', scopes.Append(app.Scope).Distinct()) }).ConfigureAwait(false);
        }
        return (clientId, created);
    }

    /// <summary>The <c>tid</c> claim of a Microsoft access token.</summary>
    internal static string? TenantOf(string accessToken)
    {
        var parts = accessToken.Split('.');
        if (parts.Length < 2) return null;
        try
        {
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
            return JsonPaths.ToScalarString(JsonNode.Parse(Convert.FromBase64String(payload))?["tid"]);
        }
        catch (Exception ex) when (ex is FormatException or JsonException) { return null; }
    }

    // --- Remembered client IDs: { "<tenant as given, or its ID>|<display name>": { "tenantId": ..., "clientId": ..., "loopback": true } }.
    // "loopback": the app was checked for the localhost redirect; entries without it are looked up again.

    private Registration? Remembered(AppRegistrationConfig app, string? tenant)
    {
        var cache = Load();
        if (!string.IsNullOrEmpty(tenant))
            return cache[Key(tenant, app)] is JsonObject entry ? FromEntry(entry) : null;
        // No tenant given: the one this app was registered in, if there is only one.
        var tenants = cache.Where(e => e.Key.EndsWith("|" + app.DisplayName.ToLowerInvariant(), StringComparison.Ordinal))
            .Select(e => FromEntry(e.Value)).OfType<Registration>().DistinctBy(r => r.TenantId).ToList();
        return tenants is [var only] ? only : null;
    }

    private void Remember(AppRegistrationConfig app, string? tenant, Registration registration)
    {
        if (context.Options.AppRegistrationCache is not { } path) return;
        var cache = Load();
        var entry = new JsonObject { ["tenantId"] = registration.TenantId, ["clientId"] = registration.ClientId, ["loopback"] = true };
        cache[Key(registration.TenantId, app)] = entry;
        if (!string.IsNullOrEmpty(tenant)) cache[Key(tenant, app)] = entry.DeepClone();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, cache.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private JsonObject Load()
    {
        if (context.Options.AppRegistrationCache is not { } path || !File.Exists(path)) return [];
        try { return JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? []; }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return []; }
    }

    private static string Key(string tenant, AppRegistrationConfig app) => $"{tenant.ToLowerInvariant()}|{app.DisplayName.ToLowerInvariant()}";

    private static Registration? FromEntry(JsonNode? entry) =>
        JsonPaths.ToScalarString(entry?["tenantId"]) is { } t && JsonPaths.ToScalarString(entry?["clientId"]) is { } c && entry?["loopback"]?.GetValueKind() == JsonValueKind.True
            ? new Registration(t, c, false) : null;
}
