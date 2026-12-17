# product.json reference

A product is one family of generated modules: one API, or one vendor's several. Its `product.json` names the specs,
the engine they run on, and how resources become modules and cmdlets.

The file is JSON with comments and trailing commas allowed. Property names are case-insensitive and enum values are
strings. Relative paths are relative to the file. [`samples/Widgets/product.json`](../samples/Widgets/product.json)
is a small one, and [Fos.TOPdesk's](https://github.com/FosteIT/Fos.TOPdesk/blob/main/product.json) uses most source
options.

```jsonc
{
  "name": "TOPdesk",
  "description": "TOPdesk REST APIs.",
  "propertyNames": "PascalCase",
  "engine": { "name": "TOPdesk", "baseUrl": "https://{topdesk_host}", "authScheme": "Basic", ... },
  "sources": [ { "kind": "SwaggerTopLevel", "spec": "api-docs/specs/*", "module": "Fos.TOPdesk", ... } ]
}
```

## Product

| Property | Default | |
|---|---|---|
| `name` | required | The family's name, e.g. `TOPdesk`. |
| `engine` | required | The engine: a built-in engine's name (`"Graph"`), or a definition (below). |
| `sources` | required | Where resources come from (below). |
| `description` | | The modules' and packages' description. |
| `version` | `0.1.0` | Stamped on every module and package. A prerelease (`0.2.0-preview.1`) is `ModuleVersion` `0.2.0` with `Prerelease` `preview1` in the module manifests. |
| `prefix` | `Fos` | Cmdlet prefix: `Get-` + prefix + noun, `Get-FosTOPdeskIncident`. |
| `packagePrefix` | `Fos` | A module `Fos.X` gets the client package and namespace `Fos.X` and the module assembly `Fos.X.PowerShell`. |
| `author` | `Birk Føste` | Module and package author. |
| `companyName` | `Foste IT ApS` | Module and package company, and the copyright holder. |
| `projectUri` | | The modules' project page, in their manifests: what the PowerShell Gallery links to. |
| `licenseUri` | | The modules' license, in their manifests. |
| `license` | | The license as an SPDX expression (`MIT`): the client packages' license on nuget.org. |
| `notices` | | A file beside `product.json` with the notices the specs' licenses ask for (`THIRD-PARTY-NOTICES.txt`): copied into every module and packed into every client package. |
| `releaseNotes` | | The modules' release notes, in their manifests: text or a link. `{version}` is the version: `https://github.com/me/Fos.X/releases/tag/v{version}`. |
| `tags` | `[]` | Gallery tags beside `FosRest`, `REST`, `API`, `PSEdition_Core` and the family's name. Spaces are dropped. |
| `propertyNames` | `Api` | The names on the cmdlets' output objects. `Api`: as the API sends them. `PascalCase`: the typed models' names (`created_on` is `CreatedOn`), each model a class of the module, so tab completion knows every property before anything runs. Needs `models` on the source. Objects sent back (`-Body`, hashtable parameters) go under the API's names again. |
| `outputTypes` | `false` | Each cmdlet's `[OutputType]` names its model as a PowerShell type of the API's property names (in the module's `Types.ps1xml`), for tab completion with `propertyNames: Api`. Needs `models`. |

## Engine

An engine is everything the runtime knows about an API. A generated module registers its engines on import, and a
generated client when it is created. The built-in engines `Graph`, `Azure`, `PartnerCenter`, `Defender` and `PowerBI`
need no definition: give their name as a string.

A source can have an engine of its own, as a name or a definition. That's for a family whose APIs are on different
hosts or take different sign-ins: UniFi's cloud Site Manager beside the Network API every console serves. Each engine
gets its own `Connect-` cmdlet: in every module calling it, or once, in the source's `connectModule`.

### Address and versions

| Property | Default | |
|---|---|---|
| `name` | required | What requests, sessions and cmdlets call it: `Connect-Fos<Name>`. |
| `baseUrl` | required | Resource paths go below it. A placeholder host (`https://{host}`) means every session names its own: `Connect`'s `-BaseUrl` is then mandatory, and otherwise optional (another region's host). `{TenantId}` and `{Environment}` are filled by `Connect -TenantId -Environment`. |
| `apiVersionMode` | `None` | `PathSegment` (`{baseUrl}/v1.0/...`) or `QueryParam` (`?api-version=`). |
| `apiVersionDefault` | | The version requests use when they name none. |
| `apiVersionRequired` | `false` | Every request must carry a version. |
| `apiVersionValidateSet` | `[]` | The only versions accepted. |
| `skipCertificateCheck` | `false` | Skip TLS validation for every session. Prefer `Connect -SkipCertificateCheck`, which is per session. |

### Lists and paging

Property paths are arrays of property names walked in order: `["links", "next", "uri"]` reads `body.links.next.uri`,
while `["@odata.nextLink"]` is one property whose name has a dot.

| Property | Default | |
|---|---|---|
| `itemsPaths` | `["value"]` | Property names, tried in order, that hold a list's items. `[]`: lists are bare arrays. |
| `resultPath` | `[]` | Where the resource is in a single answer's envelope (Cloudflare's `["result"]`). |
| `singleResultInArray` | `false` | A get by id answers with an array holding the one item (FortiOS). |
| `nextLinkPath` | `[]` | A next-page URL in the body, e.g. `["@odata.nextLink"]`. |
| `nextLinkIsRelative` | `false` | That URL needs the base URL in front of it. |
| `nextLinkHeaderName` | | A header with the next page: an RFC 5988 `Link` (`rel="next"`), or just the URL (TOPdesk's `X-Next-Page-Url`). |
| `pageParamName` | | Computed paging: the page-number parameter set on every request (Cloudflare's `page`). |
| `pageStartValue` | `1` | The first page's number. |
| `pageValuePath` | `[]` | Cursor paging: the next cursor's path in the answer (UniFi's `["nextToken"]`), sent in `pageParamName`. |
| `totalCountPath` | `[]` | A grand total: paging stops once that many items arrived. With it, a list that has an offset parameter (a source's `offsetParameters`) pages by raising the offset. |
| `emptyCountPath` | `[]` | A count that tells an empty list apart from a single resource. |

### Requests and errors

| Property | Default | |
|---|---|---|
| `errorMessagePath` | `[]` | The error message. An array on the path is walked item by item and the messages joined: `["errors", "message"]` reads Cloudflare's `{ errors: [{ message }] }`. With none, the error is the raw body. |
| `errorCodePath` | `[]` | The error code, read the same way. |
| `notFoundBehavior` | `Default` | A 404 is an error (`Default`), nothing (`EmptyResult`), or nothing with `notFoundMessage` as a warning (`EmptyResultWithWarning`). |
| `notFoundMessage` | | That warning. |
| `encodeFilter` | `false` | URL-encode `$filter` values. |
| `addConsistencyLevel` | `false` | Send `ConsistencyLevel: eventual` with `$count=true` (Graph). |
| `ifMatch` | | Sent as `If-Match` on every PATCH, PUT and DELETE that sends none (Business Central's `*`). |
| `jsonRpc` | | Makes the engine JSON-RPC (below). |

### Sign-in

See [Signing in](authentication.md) for what each scheme does and what its `Connect` takes.

| Property | Default | |
|---|---|---|
| `authScheme` | `None` | `None`, `ApiKey`, `Basic`, `OAuth2ClientCredentials`, `OAuth2RefreshToken`, `OAuth2DeviceCode`, `OAuth2Interactive`, `OAuth2Password`, `JsonRpcLogin` or `Custom`. |
| `otherAuthSchemes` | `[]` | More schemes a `Connect` may use, each a parameter set of its own: FortiManager's `["ApiKey", "OAuth2Password"]` beside `JsonRpcLogin`. |
| `authHeaderName` | `Authorization` | The header the credential goes in. |
| `authHeaderValueTemplate` | `Bearer {0}` | The header's value: `{0}` for a raw key, `Basic {0}`. |
| `authLocation` | `Header` | `Query` puts the credential on the URL instead, as `authQueryParamName`. |
| `authQueryParamName` | `access_token` | |
| `suppressAuthHeader` | `false` | Send no auth header (a JSON-RPC session goes in the body). |
| `tokenUrl` | | OAuth2 token endpoint. May contain `{TenantId}`. |
| `tokenRequestJson` | `false` | Token requests send JSON rather than a form (FortiCloud). |
| `defaultScope` | | The scope asked for when a connect names none. |
| `defaultClientId` | | The client a person (or, for `OAuth2Password`, an API user) signs in as when a connect names none: Graph's Microsoft Graph Command Line Tools, FortiCloud's `fortiztp`. Makes `-ClientId` optional. |
| `appRegistration` | | Microsoft APIs: an app registration found or made in the tenant for a person's sign-in. `{ "displayName": ..., "resourceAppId": ..., "scope": "user_impersonation" }`. |
| `authPluginName` | | `Custom`: the registered auth plugin to use. |

### JSON-RPC

With `jsonRpc` set, requests are still REST-shaped (`GET /pm/config/adom/root/obj/firewall/address`), and the engine
sends each as an envelope POSTed to one endpoint: `{ "method": "get", "params": [{ "url": ..., "data": ... }], "session": ..., "id": 1 }`.
The defaults are FortiManager's:

| Property | Default | |
|---|---|---|
| `endpoint` | `jsonrpc` | Under the base URL. |
| `methods` | GET `get`, POST `add`, PUT `set`, PATCH `update`, DELETE `delete` | The method each HTTP method stands for. |
| `envelope` | | More fields sent with every call, e.g. `{ "verbose": 1 }`. |
| `resultPath`, `statusCodePath`, `statusMessagePath`, `dataPath` | `["result"]`, `["status","code"]`, `["status","message"]`, `["data"]` | Where an answer's result, status and data are. |
| `successCode` | `0` | Any other status code is an error. |
| `notFoundCodes` | `[]` | Status codes treated as a 404. |
| `loginUrl`, `loginUserField`, `loginPasswordField` | `/sys/login/user`, `user`, `passwd` | `JsonRpcLogin`'s sign-in. |
| `logoutUrl` | `/sys/logout` | `exec`'d on disconnect. |
| `sessionPath` | `["session"]` | Where the login's answer has the session. |
| `tokenExchangePath` | | An OAuth2 token is exchanged for a session here (FortiManager Cloud). |
| `methodField`, `paramsField`, `urlField`, `dataField`, `sessionField`, `idField` | `method`, `params`, `url`, `data`, `session`, `id` | The envelope's field names. |

## Sources

A source is a spec, or a folder of them, and how its resources are named and grouped.

### Where from

| Property | Default | |
|---|---|---|
| `kind` | required | `SwaggerTopLevel`: a Swagger 2.0 or OpenAPI 3 document's resources (also OData `$metadata` and Fortinet's JSON-RPC Swagger, recognised by their content). `OpenApiTopLevel`: Microsoft Graph's shape, one-segment collections with an item path. `AzureCatalog`: every Azure Resource Manager spec in azure-rest-api-specs, a module per service. |
| `spec` | | A URL (downloaded into `api-docs/`), a file, or a glob (`api-docs/specs/*`) for several. |
| `cacheFile` | | The downloaded spec's file name in `api-docs/`. |
| `engine` | the product's | This source's own engine: a name or a definition. |
| `services` | all | `AzureCatalog`: the services to take, wildcards allowed. |
| `service` | the file's name, or the product's | The spec's `{Service}` in name templates. |
| `apiVersion` | | The version cmdlets default to. `AzureCatalog` uses each file's own. |

### Which resources

| Property | Default | |
|---|---|---|
| `include` | `[]` (all) | Only resources whose list or item path matches one of these globs: `*` is one segment, `**` any number. |
| `exclude` | `[]` | Leave out resources whose path matches. |
| `fileAnswers` | `[]` | Paths (globs) whose GET answers with a file, whatever the spec says: TOPdesk's `["/**/download"]`, documented as `*/*`. Each becomes a cmdlet with `-OutFile`. |
| `verbs` | all the spec supports | Only these: `Get`, `New`, `Set`, `Remove`, `Operations`. `["Get"]` makes a read-only module. |
| `nestedResources` | `false` | Also resources under an item (`/incidents/id/{id}/actions`: `Get-FosTOPdeskIncidentAction -IncidentId`), and every other GET with placeholders. Put `{Parent}` in `noun` with it, or same-named resources collide. |
| `operationCmdlets` | `false` | A cmdlet for every write New, Set and Remove don't cover: actions (`/archive`: `Invoke-…Archive`), uploads, links, a PATCH beside a PUT (`Update-…`). |
| `models` | `false` | Typed models from the answers' schemas, for the .NET client (and for `propertyNames`/`outputTypes`). |
| `requirePost` | `false` | `OpenApiTopLevel`: only collections with a POST. |
| `requiredForNew` | `[]` | Body properties (JSON names) that are mandatory on New. |

### Paths

| Property | Default | |
|---|---|---|
| `convention` | `Arm` | `Arm`: PUT to the item creates (the caller names it), PATCH updates. `Rest`: POST to the collection creates, PUT or PATCH to the item updates. |
| `scopeTokens` | `["subscriptionId", "resourceGroupName"]` | Placeholders a top-level resource may have besides its id. `[]` for anything not Azure. |
| `itemPathPatterns` | `[]` | How an item path relates to its list besides `{list}/{id}`: TOPdesk's `["{list}/id/{id}"]`. |
| `serverUrl` | `Full` | `Full`: paths start with the spec's whole server URL. `PathOnly`: only its path, the host is the engine's or the session's. |
| `server` | `0` | Which of the spec's `servers` to use. |
| `serverVariableParams` | `[]` | Server URL variables kept as path placeholders. |
| `basePath` | the spec's | The path every resource path starts with: Business Central's `/v2.0`. |
| `queryParameters` | `Spec` | `Spec`: Get cmdlets take the query parameters the spec declares. `OData`: `-Select`, `-Expand`, `-Filter`, `-PageSize`, `-OrderBy`. |
| `hiddenQueryParameters` | `[]` | Declared query parameters to leave off the cmdlets. |
| `offsetParameters` | `[]` | Offset parameters (`pageStart`, `start`): hidden, and the engine raises them to page. |
| `optionalPathPrefixes` | `[]` | JSON-RPC: `{ "prefix": "/pm/config/adom/{adom}", "without": "/pm/config/global" }` folds the two into one cmdlet whose `-Adom` is optional. |
| `foldSingletons` | `false` | A singleton beside the collection it is one of, as Graph has them (`/me/calendar` beside `/me/calendars/{calendar-id}`): each path below the singleton folds into its twin below the item, whose placeholder becomes optional, and the singleton itself is named the default one. `Get-FosGraphMeCalendarEvent` lists the default calendar's events, `-CalendarId` another's; `Get-FosGraphMeDefaultCalendar` is the singleton. A pair folds only if every twin has each method of the path folding into it. Coverage lists a folded path as sent by its twin's cmdlet. |
| `locationPrefixes` | `[]` | Prefixes that say where a resource lives, left out of its noun: FortiManager's `/cli/global`. |

### Names

| Property | Default | |
|---|---|---|
| `module` | `Fos.{Engine}` | The module a resource goes in. |
| `modules` | `{}` | Splits `module` by path, once every name is settled (a noun is still one cmdlet across them all): `{ "Fos.Graph.Mail": ["/users/*/messages/**", "/me/messages/**"], ... }`. The first module with a glob matching a resource's list or item path, or an operation's path, takes it; `/users/**` takes `/users` too. What none takes stays in `module`. For an API too big for one module: each has its own help file, so it imports, and shows its first `Get-Help`, in a second or two. |
| `modulesLike` | | Splits as the source whose `module` this names does, its module names renamed to start with this source's `module`: on Fos.Graph.Beta, `"modulesLike": "Fos.Graph"` makes `Fos.Graph.Mail`'s globs `Fos.Graph.Beta.Mail`'s. The source's own `modules` are matched first. |
| `connectModule` | | The module with the engine's `Connect`, `Disconnect` and `Invoke-…Request`: `Fos.{Engine}`. Every other module of the source requires it rather than having its own, so a family split into many modules has one `Connect-FosGraph`, not one a module. It is built with any module needing it (`--only Fos.Azure.Web` builds `Fos.Azure` too), and has no resources unless some go in it. |
| `noun` | `{Engine}{Singular}` | The cmdlet noun. |
| `collisionNoun` | | The noun when the default one is made by more than one service or spec: `TOPdesk{Service}{Parent}{Singular}`. |
| `nouns` | `{}` | Nouns by list (or item) path as the spec writes it: `{ "/incidents/statuses": "TOPdeskIncidentStatus" }`. Use the item path when the list path is another resource's item too (Azure's `.../dnsZones/{zoneName}/{recordType}`). |
| `nounFromOperationId` | `false` | Name resources and writes after their operationIds: Meraki's `rebootDevice` is `Restart-FosMerakiDevice`. |
| `area` | `API/{Singular}` | The folder the generated code goes in. |
| `singular` | `English` | `English`: `branches` is `Branch`, `statuses` `Status`. `None`: names as the path has them. `Naive`: the old PowerShell generator's rule. |
| `notPlural` | `[]` | Words kept as they are: Fortinet's `ips`, `qos`. |
| `duplicateNouns` | `LatestApiVersion` | Which spec file wins when several make the same noun: the newest stable version, or the `First` found. |
| `docsUrl` | | Online help for cmdlets whose operations have no `externalDocs`: `https://developers.topdesk.com/explorer/?page={Service}`. |

Name templates take:

| Placeholder | |
|---|---|
| `{Engine}` | The engine's name. |
| `{Service}` | The source's service: an Azure service or a spec file's name, PascalCase. |
| `{Tag}` | The operation's first tag, PascalCase. |
| `{Singular}` | The collection's last segment, singular, PascalCase. |
| `{Resource}` | The same, not made singular. |
| `{Parent}` | The parent segment, singular, PascalCase. Empty at the top level, or when the noun already starts with it. |
