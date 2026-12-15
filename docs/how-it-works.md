# How it works

```
product.json ──► specs ──► draft ──► ResourceConfig/*.json ──► generate ──► src/ (C#) ──► compile ──► modules/, packages/
                                       (and Models/*.json)
```

FosRest has three parts:

- **The generator** (`src/FosRest.Generator`, run as the `fosrest` tool from `src/FosRest.Generator.Cli`). It runs at build
  time only, and turns a product into C# projects.
- **The engine** (`src/FosRest.Engine`). Every generated client calls it at runtime: sessions, sign-in, paging, errors.
  It has no code for any one API.
- **The PowerShell engine module** (`src/FosRest.Engine.PowerShell`). It is the `FosRest.Engine` module, and has the base
  classes generated cmdlets derive from.

## Drafting

`fosrest draft` reads a product's sources and decides what the resources are.

1. **Specs.** Each source's spec is loaded and downloaded if it's a URL, into `api-docs/`. Every format is read as a
   Swagger/OpenAPI document. An OData `$metadata` and Fortinet's JSON-RPC descriptions are converted to one first (below).
   With `foldSingletons`, a singleton's paths fold into their twins below the collection's item (Graph's
   `/me/calendar/events` into `/me/calendars/{calendar-id}/events`, `-CalendarId` optional).
2. **Candidates.** The source's `kind` finds the resources: a collection path with a GET, and its item path.
   - `SwaggerTopLevel`: collections and items as the spec has them. `itemPathPatterns` covers APIs whose item path isn't
     `{list}/{id}`; an item keyed by several placeholders (`/{name}/{vdom}`, `/{type}.{number}`) belongs to the list above
     them. With `nestedResources`, resources below an item count too. With `operationCmdlets`, every other write - and
     every read of a file, an image or a PDF - becomes an operation. A list and its items in another letter case
     (Azure's `resourceGroups` and `resourcegroups`) are one resource. An OData action or function is named without
     its namespace or arguments (Graph's `microsoft.graph.permanentDelete` is `...PermanentDelete`).
   - `OpenApiTopLevel`: Microsoft Graph's shape, with one-segment collections.
   - `AzureCatalog`: every Resource Manager spec in azure-rest-api-specs, each service at its newest stable version (or
     newest preview), one module per service. A Resource Manager path is named after its last provider
     (`.../Microsoft.Compute/virtualMachines/{vm}/extensions`: `AzureVirtualMachineExtension`); an extension resource
     keeps the resource it extends (`.../Microsoft.Sql/servers/{s}/providers/Microsoft.DataMigration/databaseMigrations`:
     `AzureServerDatabaseMigration`). A path that is only an id (`/{resourceId}`) is named by its operationIds' group:
     `Get-FosAzureResourceById`.
3. **Configs.** Each candidate is drafted into a resource config: its noun from the source's templates, its verbs from
   the operations and the `convention`, its parameters from the path, the query, and the create and update bodies'
   schemas (read-only properties left out). With `models`, the answers' schemas become typed models.
4. **Collisions.** The same noun from more than one service or spec file gets the source's `collisionNoun`, and a second
   round checks the new nouns again. Several spec files with one noun keep one, by `duplicateNouns`. Azure's same
   resource at several scopes is named by scope, as Azure PowerShell does (`AzureLock` of a resource group,
   `AzureSubscriptionLock`, `AzureTenantDeployment`, `AzureResourceLock` of any resource), and the same at one scope
   from several providers by provider (`AzureAuthorizationOperation`). Operations too: the resource group's
   `New-FosAzureDeploymentWhatIf` beside `New-FosAzureSubscriptionDeploymentWhatIf`. Of one list from two spec files,
   the one with its items is kept. A resource on another path left out for a noun is warned about; `nouns` names it.
5. **Split.** With `modules`, each resource and operation moves to the module whose path globs take it, after naming,
   so a noun is one cmdlet across all of them (Fos.Graph's mail is `Fos.Graph.Mail`, its users `Fos.Graph.Users`).
6. **Coverage.** Every operation of every spec is accounted for: the cmdlet that sends it, the one that sends its twin
   (the same by another key, or by a key the twin takes as a query parameter), the `include`/`exclude` or `verbs` that
   left it out, or why nothing does. `fosrest draft` prints the count and the first missing operations, and writes
   them all to `ResourceConfig/coverage.md`.

The result is saved in `out/ResourceConfig/`.

### Resource configs

`ResourceConfig/<Module>.json` is the reviewable middle step: one entry per resource (or operation) with its module,
engine, noun, path templates, id parameter, verbs, body properties (JSON name, parameter name, type, mandatory on New),
query parameters and docs. `Models/<Module>.json` has the typed models.

`fosrest generate` builds from these files as they are, so you can change a resource by hand. A later `fosrest build`
drafts over them. Settle what you can in `product.json`, and keep hand edits for what it can't express.

## Generating

`fosrest generate` (and `build` after drafting) writes, per module:

- **A client library** (`Fos.X`): a client class with a property per resource, a body class per resource that sends
  only what was set, query classes, and with `models` the typed models with source-generated JSON serialization.
- **A PowerShell module** (`Fos.X.PowerShell`): a cmdlet class per verb and resource, deriving from
  `FosRest.Engine.PowerShell`'s bases, plus `Connect-`, `Disconnect-` and `Invoke-…Request` per engine, and an import hook
  that registers the module's engines. With `connectModule`, those three are in that module alone (`Fos.Azure`,
  `Fos.Graph`), and every other module of the engine requires it.

Both are compiled with `dotnet build`. Then:

- `Get-Help` text (MAML) is written from the cmdlets' attributes and doc comments.
- The modules are laid out in `out/modules/` with their manifests, and with `FosRest.Engine` beside them.
- With `--pack`, the clients' NuGet packages go in `out/packages/`.

Only changed files are rewritten, so an unchanged module compiles fast.

## Spec formats

- **OpenAPI 3 and Swagger 2.0**: read directly, JSON or YAML.
- **OData `$metadata`** (Business Central's API v2.0 and Automation API), recognised by its content. Give it as a file
  when fetching it needs a sign-in. It's read as the REST API it amounts to:
  - Entity sets become resources. A set another set's entity type contains goes below it:
    `/companies({companyId})/customers`.
  - A document's own collections go below it (`salesOrders({id})/salesOrderLines`). Ones many entity types share stay at
    their own set. Single-valued links are left to `$expand`.
  - The Capabilities annotations decide which writes exist.
  - Bound actions become cmdlets: `Invoke-FosD365BCSalesInvoicePost` posts `.../salesInvoices({id})/Microsoft.NAV.post`.
  - Keys are written OData's way, a string key quoted (`features('{FeatureId}')`).
  - An entity whose key has several properties gets a list only, for now.
- **Fortinet's JSON-RPC Swagger** (FortiManager, FortiAnalyzer; `x-service-type: json-rpc`): each path is a URL and a
  method. `get`, `add`, `set`, `update` and `delete` become GET, POST, PUT, PATCH and DELETE, and `exec` becomes an
  action. The engine sends the REST-shaped requests back as JSON-RPC envelopes.
- **The Azure catalog** reads the file tree of a blobless, depth-1 clone of azure-rest-api-specs (in `.cache/`), so no
  spec content is fetched until a service's file is drafted.

## The engine

`FosRest.Engine` knows an API only through its `EngineConfig`, the same object as a `product.json` engine. A
`FosRestContext` holds:

- the registered engines (`Engines`), with the built-in Microsoft ones (Graph, Azure, PartnerCenter, Defender, PowerBI)
  seeded;
- the auth plugins (`AuthPlugins`);
- the sessions (`Sessions`), one per engine;
- the HTTP client (`Client`).

`FosRestContext.Default` is the process-wide one that PowerShell modules and `new XClient()` share. Dependency injection
makes one per named connection.

A request goes through these steps:

1. **URL.** The base URL (the session's, if it named one), the path, and the API version as a path segment or as
   `api-version`.
2. **Credential.** From the session, refreshed shortly before it expires. It goes in a header or on the query string.
3. **Sending.** With retries: 429 waits for `Retry-After` (or a default), 504 waits a little, up to the context's
   `MaxRetries`.
4. **Errors.** The message and code are read from `errorMessagePath` and `errorCodePath`, walking arrays
   (`{ errors: [{ message }] }`), or the raw body is used. A 404 is an error or empty, by `notFoundBehavior`.
5. **Answers.** A single answer is unwrapped at `resultPath`. A list's items are read from the first of `itemsPaths` that
   is there, page after page:
   - **a next link in the body** (`nextLinkPath`, e.g. Graph's `@odata.nextLink`);
   - **a next link in a header** (`nextLinkHeaderName`: an RFC 5988 `Link` with `rel="next"`, or a bare URL);
   - **computed pages** (`pageParamName`, starting at `pageStartValue`), until `totalCountPath`'s total or an empty page;
   - **a cursor** (`pageValuePath`), read from each answer and sent in `pageParamName`, until there is none;
   - **an offset** raised for a list that has an offset parameter, with `totalCountPath`.
6. **JSON-RPC.** With `jsonRpc` set, the request goes out as an envelope to one endpoint. The session goes in the
   envelope, a status other than `successCode` is an error, and the answer is the result's data.

## Repository layout

| Path | |
|---|---|
| `src/FosRest.Engine` | The engine: `EngineConfig`, `FosRestContext`, `FosRestClient`, sessions and auth (`Auth/`), JSON-RPC, models |
| `src/FosRest.Engine.PowerShell` | The `FosRest.Engine` module: its cmdlets (`Cmdlets/`), the generated cmdlets' bases (`ResourceCmdlets.cs`), JSON to objects (`PSJson.cs`), its manifest and help |
| `src/FosRest.Extensions.DependencyInjection` | `AddFosRest()`, named connections, the client factory |
| `src/FosRest.Generator` | Specs (`Specs/`), drafting (`Drafting/`, `Products/`), configs (`Model/`), emitting C# (`Emit/`), help (`Help/`), the Azure catalog (`Azure/`) |
| `src/FosRest.Generator.Cli` | The `fosrest` command, and the scripts `test` and `install` run (`scripts/`) |
| `tests/` | A test project per library |
| `tools/build-all.ps1` | Builds every `Fos.*` family in a FosRest.Modules checkout |
| `tools/Update-EngineHelp.ps1` | Rewrites the `FosRest.Engine` module's help file |
