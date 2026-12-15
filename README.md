# FosRest

Generates PowerShell modules from REST API specs, and the engine those modules run on.

- **FosRest** — the generator, run by a developer, never by an app. OpenAPI 3.x, Swagger 2.0 or a live OData v4
  `$metadata` in; a module with `Get`/`New`/`Set`/`Remove` cmdlets per resource out.
- **FosRest.Engine** — what every generated module calls at runtime: sessions and tokens (API key, Basic, OAuth2
  client credentials, refresh token, device code), paging, errors. Not tied to any one API: an engine (base URL,
  paging and error shape, auth scheme) is registered at runtime.

The modules generated with it — Microsoft Graph, Azure, Fortinet, UniFi, Meraki, Cloudflare — are
[FosRest.Modules](https://github.com/FosteIT/FosRest.Modules), whose builds use a clone of this repository beside
theirs (`../FosRest`).

```powershell
Import-Module ./FosRest.Engine/FosRest.Engine.psd1
Import-Module ./FosRest/FosRest.psd1
Invoke-FosRestFromSpec -Spec <file-or-url> -ModulesRoot <path> -Module PS.X -Engine X -AuthScheme ApiKey
```

## C# rebuild (in progress)

FosRest is being rebuilt in C# so the same spec produces both a NuGet client library and a PowerShell module. The
PowerShell implementation above stays until the C# one reaches parity.

| Project | Becomes | Status |
|---|---|---|
| `src/FosRest.Engine` | NuGet package `FosRest.Engine`: engines, sessions and auth, paging, errors | done |
| `src/FosRest.Engine.PowerShell` | the `FosRest.Engine` PowerShell module (binary), and the base every generated module's cmdlets build on | done |
| `src/FosRest.Generator`, `src/FosRest.Generator.Cli` | the `fosrest` dotnet tool: spec in, a client library and a binary module per API out, driven by a product JSON | Graph and Azure (OpenAPI top-level, Swagger, Azure catalog) done and compared against the PowerShell generator, see [docs/comparison.md](docs/comparison.md); JSON-RPC (FortiManager, FortiAnalyzer) done; OData `$metadata` (Business Central) done; every spec-driven FosRest.Modules family is built by it |

Generated products are named `Fos.{Vendor}` in every language: the PowerShell module `Fos.TOPdesk` (cmdlets
`Get-FosTOPdeskIncident`, assembly `Fos.TOPdesk.PowerShell.dll`), the NuGet package and namespace `Fos.TOPdesk`. FosRest
is the generator and runtime (`FosRest.Engine`); `Fos.*` is what it produces. The old generator's `PS.*` names and `PS`
cmdlet prefix are gone, except in `tools/compare-products/`, which keeps them to compare against its output.

Needs the .NET 10 SDK to build. Everything targets `net10.0` - .NET 8 left support in November 2026 - so the modules
run on PowerShell 7.6 and later, which runs on .NET 10 (7.4 and 7.5, and Windows PowerShell 5.1, can't load them).

```powershell
dotnet build                  # lays out artifacts/modules/FosRest.Engine/
dotnet test                   # engine unit tests, and the module run in-process against a local server
dotnet pack -c Release        # artifacts/packages/*.nupkg
Import-Module ./artifacts/modules/FosRest.Engine
```

Releasing: push a tag `v<version>` (`v0.3.0-preview.1`). `.github/workflows/release.yml` builds and tests at that version,
packs FosRest.Engine, FosRest.Engine.PowerShell (with the laid-out module in its `module/` folder),
FosRest.Extensions.DependencyInjection and FosRest.Tool, pushes them to nuget.org (by trusted publishing, in the `release` environment) and makes
a GitHub release. A version on nuget.org can be unlisted but not deleted. The packages are MIT-licensed (`LICENSE`).
Module repositories pin FosRest.Tool in `.config/dotnet-tools.json`; built against packages, `fosrest` copies the engine
module out of FosRest.Engine.PowerShell's package.

Changes from the PowerShell engine:

- Engines, sessions and auth plugins are process-wide, so they are shared by every runspace (`ForEach-Object -Parallel`
  no longer has to register engines again).
- `Get-FosRestEngineConfig` returns an `EngineConfig` object, not a hashtable. With no `-Engine` it lists every engine.
- A list response with an empty items array returns nothing. The PowerShell engine returned the envelope object.
- Throttling (429) and gateway timeouts (504) are retried at most 10 times rather than forever.
- An engine with auth scheme `None` works without `Connect-FosRestSession`.
- An error response with no configured message path reports its raw body.
- `Connect-FosRestSession` also takes `-Credential` for Basic auth, and `-PassThru`.
- Every cmdlet that changes something takes `-WhatIf` and `-Confirm`: generated New, Set and Remove, operation cmdlets,
  and `Invoke-FosRestRequest`/`Invoke-<Engine>Request` for anything but a GET. Remove (and any DELETE) asks first;
  `-Confirm:$false` or `$ConfirmPreference = 'None'` skips that.
- Operation cmdlets: with `"operationCmdlets": true` on a Swagger source, every write the resources' New/Set/Remove
  don't send gets a cmdlet too - actions (`/incidents/id/{id}/archive` → `Invoke-FosTOPdeskIncidentArchive -Id`, `/reject`
  → `Deny-...`, `/copy` → `Copy-...`), uploads, links, a PATCH beside a PUT (`Update-...`). On the client:
  `client.Operations.InvokeIncidentArchiveAsync(...)`. `"Operations"` in a source's `verbs` switches them like a verb.
- `fosrest test <out>` calls every cmdlet of a build's modules against a fake API on localhost and checks each request
  (method, path, credential, body); `fosrest install <out/modules>` installs built modules into your PowerShell module
  folder. Both are PowerShell scripts that ship with the tool (`src/FosRest.Generator.Cli/scripts`), run with `pwsh`, so
  a module repository needs no copy of its own. `tools/build-all.ps1` builds every `Fos.*` family beside the checkout.
- `fosrest build --verbs <Get,New,Set,Remove,Operations|*>` overrides every source's verbs, so a product kept read-only
  can still be built with its writes into another folder.
- File uploads: a request body can be a `FosRestMultipartBody` of fields and `FosRestFile`s (bytes, a stream, or a path read
  when sent); generated upload cmdlets take file paths.
- Typed models: with `"models": true` on a Swagger source, the .NET client returns classes drafted from the answers'
  schemas - `client.Incident.GetAsync(id)` is an `Incident`, `ListAsync()` streams them - with `GetJsonAsync`/`ListJsonAsync`
  beside them for the JSON as sent. `$ref`'d schemas are named after their definitions, inline ones after where they sit,
  `allOf` is flattened and `oneOf` stays JSON; every property is nullable, and what the spec doesn't describe lands in
  `AdditionalProperties`. Reading is lenient where APIs are: numbers as strings, dates with `+0000` offsets, a number where
  a string was promised. An answer that still doesn't fit is a `FosRestException` naming the model and the JSON path.
  The models are a reviewable file of their own (`ResourceConfig/Models/<Module>.json`); serialization is source-generated,
  so trimmed and AOT apps work. Cmdlets are unaffected - they show the JSON as PowerShell objects.
- Output types: with `"outputTypes": true` on the product (and models), each cmdlet's `[OutputType]` names its model as a
  PowerShell type - `Fos.TOPdesk.Incident`, in the module's `Types.ps1xml` - whose members are the JSON's own property
  names, each declaring its type. Tab completion then works before anything runs:
  `(Get-FosTOPdeskIncident | Select -First 1).operator.<Tab>` offers `id`, `name`, `status`; `.callDate.<Tab>` a
  DateTime's members. The objects are untouched - no type name on them - and `Get-Help` shows the type. TOPdesk's 2,300
  properties add about 40 ms to `Import-Module`; the cost grows with the number of models (Cloudflare's 6,000: 0.8 s).
- PascalCase names: with `"propertyNames": "PascalCase"` on the product (and models), the cmdlets' objects take the
  models' names - `created_on` is `CreatedOn`, `source-ip` `SourceIp` - and each model is an internal class of the module
  (`Fos.Cloudflare.Objects.ZonesZone`) that `[OutputType]` names, so completion works with nothing loaded on import (no
  `Types.ps1xml`). The objects stay PSCustomObjects built from the JSON, so nothing fails on an answer the spec gets
  wrong; a property the spec doesn't describe keeps the API's name. Objects a cmdlet wrote go back under the API's names
  (`-Body`, hashtable parameters), and so does a hashtable given to a New or Set parameter whose property the resource's
  model types (`-Plan @{ LegacyId = 'pro' }` sends `legacy_id`); `ConvertTo-FosRestJson` writes the API's JSON, where
  `ConvertTo-Json` keeps the class's names. Filters and other query values still take the API's names.
- Unions: an answer that is one of several object shapes (`oneOf`/`anyOf`, like Cloudflare's DNS record of each record
  type) is one model with the properties of them all - a property the alternatives type differently is JSON.
- A module's `Connect-Fos<Engine>` takes only what its engine's sign-in needs: `Connect-FosMeraki -ApiKey`,
  `Connect-FosTOPdesk -BaseUrl -Credential`. `-BaseUrl` is there (and mandatory) when the host is a placeholder, with
  `-SkipCertificateCheck` for a device's own certificate. An engine's `"otherAuthSchemes"` are parameter sets beside its
  `authScheme`: `Connect-FosFortiManager` takes `-Credential`, `-ApiKey`, or `-Credential -ClientId` for FortiManager
  Cloud. `-Credential` replaces `-Username`/`-Password`. `Connect-FosRestSession -Engine` still takes everything.
- ASP.NET Core and other hosts: `FosRest.Extensions.DependencyInjection` gives every generated client named connections -
  one host and account each, so one app can serve one TOPdesk or a TOPdesk per customer:

  ```csharp
  // One: inject TOPdeskClient.
  builder.Services.AddFosRest().AddClient<TOPdeskClient>(builder.Configuration.GetSection("TOPdesk"));
  // One per customer ("TOPdesk:Customers:acme:BaseUrl", ":Username", ":Password"): inject IFosRestClientFactory<TOPdeskClient>.
  builder.Services.AddFosRest().AddClient<TOPdeskClient>().AddConnections(builder.Configuration.GetSection("TOPdesk:Customers"));
  var incident = await topdesk.For("acme").Incident.GetAsync(id);
  ```

  Each connection has a `FosRestContext` of its own, so sessions never cross; all share `IHttpClientFactory`'s
  connections and log to `ILogger` tagged with the connection. Credentials are read when a connection is first used,
  again after a configuration reload, and from a source of your own (`IFosRestConnectionSource`, e.g. a customer
  database; `factory.Reset("acme")` after a change). A name no source knows fails - there is no fallback to another
  connection. Server defaults: 100 s timeout, 3 retries with short waits, no person's sign-in (nobody is there to
  enter a code or open a browser), and no remembered sign-ins or app registrations on disk. Which customers a user may reach is the app's to check before `For(...)`.
- A family whose APIs live in different places: a source can name an `engine` of its own (UniFi's cloud Site Manager
  beside the Network API every console serves - `Connect-FosUniFi` and `Connect-FosUniFiConsole` in one module), a
  `server` from its spec's list (the one whose path fits every host), and a `service` for `{Service}` in its nouns.
- Envelopes and paging: an engine's `resultPath` (Cloudflare's `result`) unwraps a get's, create's or update's answer,
  and the typed models are drafted from what's inside. Cursor paging (`pageValuePath`, UniFi's `nextToken`) starts
  without a cursor; a list with an offset parameter and a `totalCountPath` pages by raising the offset (UniFi Network).
- `Connect-...  -SkipCertificateCheck` skips TLS validation for that session only - a device on a self-signed certificate,
  while other sessions of the engine keep validating.
- OData `$metadata`: a source's spec may be a CSDL document (Business Central's API v2.0 and Automation API), read as
  the REST API it amounts to. Entity sets become resources, or, when another set's entity type contains them, resources
  below it (`/companies({companyId})/customers`). A document's own collections are below it (`salesOrders({id})/salesOrderLines`);
  ones shared by many entity types stay at their set, and single-valued links are left to `$expand`. The Capabilities
  annotations decide which writes exist. Bound actions are cmdlets (`Invoke-FosD365BCSalesInvoicePost` →
  `.../salesInvoices({id})/Microsoft.NAV.post`). Keys are written OData's way, a string one quoted
  (`features('{FeatureId}')`, a `'` in the value doubled), and an entity type's own name is the resource's singular
  (`countriesRegions` is `CountryRegion`). A source's `basePath` puts the service below the engine's base URL
  (`/v2.0`, `/microsoft/automation/v2.0`). An entity whose key has several properties gets a list only, for now.
- Engines whose base URL depends on who signs in: `{TenantId}` and `{Environment}` in an engine's `baseUrl` are filled by
  `Connect-... -TenantId -Environment` (Business Central's `https://api.businesscentral.dynamics.com/v2.0/{TenantId}/{Environment}/api`).
- A person's sign-in (`OAuth2Interactive`, the default when an engine wants a refresh token and none is given): the
  browser, redirected to a listener on `http://localhost:<port>` with PKCE, like `Connect-MgGraph` and
  `Connect-AzAccount`. It falls back to a device code over SSH or with no display; `-UseDeviceCode` asks for one.
  Without `-TenantId`, Microsoft's `organizations` endpoint signs in and the token's tenant fills `{TenantId}`.
  Sign-ins ask for `offline_access` and are remembered: the refresh token goes in
  `%LOCALAPPDATA%/FosRest/sign-ins.dat` (DPAPI-encrypted on Windows, owner-only elsewhere), so a new process
  connects without anyone signing in until a disconnect. Servers (the DI factory) remember nothing.
- Microsoft engines (Entra token URL) get a Connect with parameter sets: the browser (default), `-UseDeviceCode`,
  `-TenantId -ClientId -ClientSecret` (the app itself), or `-RefreshToken`. With no `-ClientId`, a person signs in as
  the engine's `defaultClientId` (Graph: Microsoft Graph Command Line Tools; Azure: Azure PowerShell) or its
  `appRegistration`: the app is found or made in the tenant through Microsoft Graph (public client, `http://localhost`
  redirect, the API's delegated scope, tenant-wide consent), and its client ID is remembered per tenant in
  `%LOCALAPPDATA%/FosRest/app-registrations.json`. A just-made app Entra doesn't know yet is waited for; a remembered
  one since deleted is found or made again.
  An engine's `ifMatch` goes with every PATCH, PUT and DELETE that sends none of its own (Business Central's `*`).
- `"nounFromOperationId": true` (Meraki) names writes with no resource of their own after their operationId, verb and all:
  `rebootDevice` → `Restart-FosMerakiDevice`, `checkinNetworkSmDevices` → `Invoke-FosMerakiNetworkSmDevicesCheckin`.
- `Get-Help` works for every cmdlet through a MAML help file (`en-US/<assembly>.dll-Help.xml`), written from the cmdlets' attributes and doc comments by `fosrest help-file`: for generated modules on every build, for FosRest.Engine by `tools/Update-EngineHelp.ps1` (a test fails while it is out of date).

## How it works
Two pieces, released together:

- **`FosRest/`** — a dev-time codegen tool, never imported by any running app. `Invoke-FosRestFromSpec -Spec <file-or-url> -ModulesRoot <path> -Module PS.X -Engine X -AuthScheme ...` is the one-shot entry point: it downloads/caches the spec if given a URL, auto-detects the API's base URL from the spec's `servers:` section, registers the engine (auth scheme + paging/error shape) with FosRest.Engine, enumerates every top-level CRUD-capable resource, and generates a complete `Get`/`New`/`Set`/`Remove` cmdlet set per resource — scaffolding the target module's folder/`.psd1`/`.psm1` from scratch if it doesn't exist yet (`New-FosRestModule`) and refreshing `FunctionsToExport` from disk afterward (`Update-FosRestModuleManifest`, via the built-in `Update-ModuleManifest` cmdlet). `Invoke-FosRestBulkGenerate`/`New-FosRestConfigDraft`/`Invoke-FosRestGenerate` are the lower-level building blocks it's composed from, for hand-curating or reviewing individual resources instead of the full bulk pass.
- **APIs with no OpenAPI spec (e.g. Business Central):** `Invoke-FosRestFromODataMetadata -MetadataUrl <live $metadata endpoint> -ModulesRoot <path> -Module PS.X -Engine X -AuthScheme ...` is the OData v4 counterpart — for services that only expose a live, authenticated `$metadata` (CSDL/XML) document instead of a downloadable OpenAPI file. It fetches `$metadata` (via `Resolve-FosRestODataMetadata`, resolving a token from a `Connect-FosRestSession` session for `-Engine` unless `-AccessToken` is given), parses entity types/sets (`ConvertFrom-FosRestODataMetadata`, using `local-name()` XPath so any CSDL namespace works), and drafts+generates one resource per `EntitySet` (`Invoke-FosRestODataBulkGenerate`) — same downstream templates and module scaffolding as the OpenAPI path. Per-EntitySet `Get`/`New`/`Set`/`Remove` verb support is read from `Org.OData.Capabilities.V1` annotations (`InsertRestrictions`/`UpdateRestrictions`/`DeleteRestrictions`), defaulting to all-true per the OData v4 convention; the item path's key literal is quoted or bare depending on the key property's Edm type (`Edm.String` → `People('{UserName}')`, `Edm.Guid`/numeric → `Photos({Id})`), decided once at draft time. Not Business-Central-specific — verified end-to-end against the public OData v4 TripPin reference service.
- **Azure (Swagger 2.0, not OpenAPI 3.x):** `azure-rest-api-specs` specs are Swagger 2.0 JSON, and unlike Graph there's no single "all of Azure" file — every service has its own spec, versioned independently per api-version folder (e.g. `specification/resources/resource-manager/Microsoft.Resources/resources/stable/2025-04-01/resources.json`), mirroring how `azure-powershell` itself builds one `Az.<Service>` module per service via AutoRest, each pinned to explicit `input-file` versions in that module's own `README.md`. `New-FosRestSwaggerConfigDraft` is the Swagger counterpart of `New-FosRestConfigDraft` — reads the body schema off the item path's PUT operation (`Get-FosRestSwaggerDocument` for native JSON parsing, `Resolve-FosRestSwaggerRef` for in-file `#/definitions/...` pointers). Azure's create convention is PUT to the item path (caller supplies the name), not POST to the collection, so this always sets `createVerb: 'Put'`. Known, deliberate gaps (same "draft, not finished config, review before use" philosophy as the OpenAPI path): read-only properties are auto-excluded, but ARM's nested `properties: {...}` envelope (where most of a resource's real settable fields live) and its external-file `allOf` base type (`id`/`name`/`type`/`location`/`tags`, from ARM's shared common-types) are both skipped rather than resolved — e.g. `New-PSAzureResourceGroup` is missing `-Location`, which ARM actually requires.
- **`tools/baseline-builds/PS.Azure/build.ps1` (FosRest.Modules' Azure build before `fosrest` took over) generates one `PS.Azure.<Service>` module per service across the entire catalog** (`Get-FosRestSwaggerTopLevelPaths` auto-discovers ARM's CRUD-capable top-level resources per spec file — item path ending in `{id}` whose collection path also supports GET, with only ARM's standard `subscriptionId`/`resourceGroupName` scoping tokens as other placeholders, excluding true nested/child resources). Three-phase, not a single pass: (1) discovery — fetch/parse every spec file, compute each candidate's default noun (`Engine` + singularized resource type), no generation yet; (2) **global noun-collision resolution** — any default noun produced by more than one distinct service (e.g. `AzureAccount` independently exists in 14 services) gets the service name folded in (`AzureCognitiveservicesAccount`), mirroring Azure PowerShell's own documented policy of prefixing generic nouns with a product-specific qualifier (their `cmdlet-best-practices.md`: "prefix generic nouns... with a shortened version of the product name") — enforced there by PR review + a CI signature-conflict check, mechanized here instead. A second resolution round re-checks the *qualified* noun set itself, since qualifying one collision can coincidentally land on a noun a different, never-flagged service already uses unqualified. (3) generation — one `Invoke-FosRestGenerate` call per module. Verified across a full run: 2907 cmdlets across 266 modules, zero cross-module name collisions, zero parse errors.
- **Finding which Azure spec file to use:** `azure-rest-api-specs` is huge (315k+ files under `specification/`) and every service versions independently, so `Get-FosRestAzureSwaggerCatalog [-Service <name>]` lists every resource-manager Swagger file collapsed to its latest stable (or preview) version, with a ready-to-use `-RawUrl` per row. It's backed by a local blobless, depth-1 clone (`Get-FosRestAzureSpecsRepoPath`, cached under `FosRest/.cache/azure-rest-api-specs/`) — deliberately not a full clone (~600+ MB) and not GitHub's tree API (confirmed it silently truncates on a repo this large: only 39k of 315k+ files came back from one recursive-tree call). No spec content is downloaded by the catalog itself, only the file tree (~10 MB, seconds not minutes) — pipe a row's `-RawUrl` into `Resolve-FosRestSpecSource`/`New-FosRestSwaggerConfigDraft` to actually fetch and use one.
- **`FosRest.Engine/`** — the generic runtime REST engine every generated module depends on: `Invoke-FosRestRequest`, `Get-FosRestAccessToken`, `New-FosRestUri`, `Register-FosRestEngine`, `Connect-FosRestSession`/`Disconnect-FosRestSession`/`Get-FosRestSession`. Not Microsoft- or Fostry-specific — engines (base URL, pagination/error shape, auth scheme) are added at runtime via `Register-FosRestEngine` into a module-scoped registry, not hardcoded; `Get-FosRestAccessToken` supports API-key, Basic, and both OAuth2 grants (client-credentials and refresh-token) against any token endpoint.
- **Three pagination models, all engine-config-driven, no per-engine code in `Invoke-FosRestRequest` itself:** (1) **body next-link** (`-NextLinkPath`, e.g. Graph's `@odata.nextLink`) — a ready-to-use next-page URL sitting in the response body, the original/default model. (2) **header next-link** (`-NextLinkHeaderName`, e.g. Cisco Meraki's RFC 5988 `Link` response header, `rel="next"`) — same "ready URL" idea, just delivered via an HTTP header instead of a body field (`Get-FosRestLinkHeaderNextUrl` parses it); checked only when a body-field one isn't found, otherwise identical downstream handling. (3) **computed pagination** (`-PageParamName`, e.g. Cloudflare's `?page=`) — for APIs that never hand back a ready URL at all: the engine bumps `-PageParamName`'s value itself each request (`Set-FosRestUriQueryParam`, a dependency-free query-string upsert), starting explicitly from `-PageStartValue` (default 1) on even the first request; stops once accumulated items reach `-TotalCountPath` (e.g. Cloudflare's `result_info.total_count`) if given, else as soon as a page comes back empty. `-PageValuePath` switches the per-request increment to cursor-style instead (the next value is read from the previous response, e.g. a returned `nextCursor` field) for APIs that need that. All three verified end-to-end against a local `HttpListener` test server simulating each real shape (not just unit-level) — genuinely can't be verified against Cloudflare/Meraki's live APIs without real credentials, so treat that as code-reviewed-not-live-tested. Building models (2) and (3) also surfaced and fixed two real, previously-undiscovered bugs in the *existing* body-nextLink model, both blast-radius-wide (every engine, not just the new ones): `Get-FosRestPropertyByPath`'s plain `return $current` silently collapsed a genuinely single-item array/page into a bare scalar (ordinary PowerShell function-output pipeline behavior, not a logic bug) — would crash `$ResponseList.AddRange(...)` the moment ANY engine's list call happened to return exactly one item, paginated or not; and the existing next-link-found branch had no bare-array fallback for an API with no wrapper envelope (only the no-next-link branch had one) — silently contributed zero items per page for any header-paginated bare-array API.
- **`-ErrorMessagePath`/`-ErrorCodePath` tolerate an error response shaped as an ARRAY, not just Graph's single nested object** (`Get-FosRestErrorDetail`, used only for these two paths — deliberately separate from `Get-FosRestPropertyByPath`, which must never collapse an array since `ItemsPaths` needs the opposite guarantee). Real APIs commonly report several errors at once as a JSON array: Cloudflare's `{ errors: [{code, message}, ...] }` (array of objects — the remaining path segment is applied to every element, not attempted once against the array itself) and Cisco Meraki's `{ errors: ["msg", ...] }` (bare array of strings — the path ends at the array). Multiple resolved values are `'; '`-joined into one displayable string; a path that never encounters an array behaves identically to a plain property walk (Graph's shape, unchanged).
- **`-ClientSecret` is a `SecureString` everywhere** (`Connect-FosRestSession`, `Get-FosRestAccessToken`, and the session registry itself) — decrypted to plaintext only for the single moment it's embedded in a token request body (`ConvertFrom-FosRestSecureStringToPlainText`, the BSTR-then-`ZeroFreeBSTR` pattern), never stored as plaintext. Deliberately breaking — a plain `[string]` doesn't auto-convert to `SecureString` on parameter binding (verified: PowerShell throws a clear type-transformation error, it does not silently coerce), so every caller needs `ConvertTo-SecureString $plain -AsPlainText -Force` (or a real secrets-vault SecureString). `-Password` (Basic auth) is still a plain string — same gap, not yet addressed.
- **Sessions, not per-call tokens:** `Connect-FosRestSession -Engine <name> ...` resolves a credential the same way `Get-FosRestAccessToken` does and stores it in a registry keyed by engine name (unlike a single-service module's one session var, `FosRest.Engine` expects several engines connected at once — e.g. Graph + Azure + a custom API). Generated `Get`/`New`/`Set`/`Remove` cmdlets have **no `-AccessToken` parameter at all** — `Invoke-FosRestRequest` resolves it from the connected session for `-Engine` when the caller omits it, silently re-authenticating OAuth2 sessions within 60 seconds of expiry (client-credentials re-request, or refresh-token grant, using what was supplied to `Connect-FosRestSession`). Passing `-AccessToken` explicitly to `Invoke-FosRestRequest` still works and bypasses sessions entirely — the escape hatch for one-off/CI calls.
- **Bootstrapping the first refresh token — `AuthScheme OAuth2DeviceCode`:** a refresh token has to come from somewhere, and `OAuth2RefreshToken` alone can't produce one — it's normally handed back as part of an interactive sign-in, not something the caller starts with. `Connect-FosRestSession -Engine <name> -AuthScheme OAuth2DeviceCode -ClientId <id>` performs the OAuth2 Device Authorization Grant (RFC 8628) via `Invoke-FosRestDeviceCodeFlow`: prints the verification URL/code, polls the token endpoint until the user completes sign-in, then stores the resulting session as a normal `OAuth2RefreshToken` one from then on (every silent refresh afterward uses the exact same refresh_token grant a caller who already had one would use — see `Get-FosRestSessionToken`). `-ClientSecret` is optional throughout `OAuth2RefreshToken`/`OAuth2DeviceCode` (only `OAuth2ClientCredentials` genuinely requires one) — device-code app registrations are almost always public/native clients that don't have a secret at all; requiring one unconditionally was a real bug, not a design choice. Verified live against the real Microsoft identity platform device code endpoint (well-known Azure CLI public client ID): both the initial device-code request and a manual poll (`authorization_pending`) round-trip correctly. **Default behavior:** if `-AuthScheme` resolves to `OAuth2RefreshToken` from the *engine's* registered default (e.g. Graph/Azure both still default to it, for backward compatibility) and no `-RefreshToken` was supplied, `Connect-FosRestSession` silently falls back to `OAuth2DeviceCode` instead of throwing — matching `Connect-AzAccount`/`Connect-MgGraph`'s own default-to-interactive behavior. Passing `-AuthScheme OAuth2RefreshToken` explicitly still fails fast with no `-RefreshToken` — the fallback only kicks in when the scheme wasn't a deliberate ask, so a script that specifically requested the refresh-token path and forgot the token doesn't silently hang on an interactive prompt instead.

**Naming convention for generated modules:** dotted module names (`PS.Graph`, `PS.Azure`, ...) with a bare `PS`-family cmdlet prefix — the engine name is already baked into each generated noun (engine `Graph` + resource `users` → noun `GraphUser` → cmdlet `Get-PSGraphUser`), so the prefix itself stays a plain `PS`, not `PSGraph`. Generated modules are consumed by PSMud apps exactly like any other module — `Import-MudModule <Name> -ModulesPath <path>` — no special-casing needed.

- **Generated modules self-register their engine and ship a `Connect-<Prefix><Engine>` cmdlet** (e.g. `Connect-PSAzure`) — `Invoke-FosRestGenerate` writes a literal `Register-FosRestEngine ...` call (reconstructed from `Get-FosRestEngineConfig`) to `Private/EngineConfig.ps1` as a top-level statement, which the module's self-healing bundle loader dot-sources automatically on `Import-Module` — no manual `Register-FosRestEngine` call needed before a cmdlet works, matching a `Connect-AzAccount`-style "import, then connect" experience. Only routing/shape metadata is ever written there (`BaseUrl`, paging paths, `AuthScheme`, `TokenUrl`, `DefaultScope`) — never `ClientId`/`ClientSecret`/tokens, which stay session-only via the generated `Connect-<Prefix><Engine>` cmdlet (a thin `Connect-FosRestSession -Engine '<name>' @PSBoundParameters` wrapper — see `New-FosRestConnectCmdletText`). `Disconnect-<Prefix><Engine>` is generated alongside it (`New-FosRestDisconnectCmdletText`) — a thin, no-parameter `Disconnect-FosRestSession -Engine '<name>'` wrapper; this was a real, previously-missing gap (every generated module had a way to sign in but none to sign back out) across every product already built before it was added, so any of them need a re-`Invoke-FosRestGenerate` pass (their own `build.ps1 -Clean`) to actually pick it up — it isn't retrofitted onto already-generated output automatically. FosRest.Engine's 5 pre-seeded built-in engines (`Graph`/`Azure`/`PartnerCenter`/`Defender`/`PowerBI`, see `Get-FosRestEngineRegistry`) skip `Private/EngineConfig.ps1` generation entirely — they're already auto-registered globally the moment `FosRest.Engine` is imported, so persisting a generation-time snapshot would just go stale — but they still get a `Connect-<Prefix><Engine>` wrapper. `Get-FosRestEngineConfig` had to be promoted from `Private/` to `Public/` in `FosRest.Engine` for this (the codegen tool, a separate module, couldn't otherwise see it — the same "private function not accessible externally" bug class hit repeatedly elsewhere in this codebase). A manifest-level `RequiredModules = @('FosRest.Engine')` was tried and reverted: `Update-ModuleManifest` rejects `RequiredModules` entries it can't resolve via `$env:PSModulePath`, which every module in this custom-path ecosystem fails by design — a missing/mis-ordered import instead fails at the first unrecognized-command error inside `Private/EngineConfig.ps1`'s dot-sourcing, which is still loud and immediate, just without the nicer manifest-level message.

---

