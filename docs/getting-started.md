# Getting started

This walks through making a module for an API that has an OpenAPI or Swagger description, using Cisco Meraki's
Dashboard API as the example. The same steps work for any spec; [product.json reference](product-json.md) has every
field.

## 1. Install the tool

```powershell
dotnet tool install -g FosRest.Tool --prerelease
fosrest help
```

In a repository, pin the version instead, so every build uses the same one:

```powershell
dotnet new tool-manifest
dotnet tool install FosRest.Tool --prerelease
dotnet tool run fosrest help
```

You need the .NET 10 SDK, and PowerShell 7 for `fosrest test` and `fosrest install`.

## 2. Find out how the API behaves

The spec says what the resources are. It rarely says how the API pages, where errors are, or how you sign in, and the
engine needs all three. Read the API's documentation, or call it once, for:

- **The base URL**: `https://api.meraki.com`. If every customer has their own host (TOPdesk), use a placeholder such as
  `https://{host}`, and each `Connect` takes `-BaseUrl`.
- **Sign-in**: an API key, a username and password, OAuth2? This is the engine's `authScheme`. See
  [Signing in](authentication.md).
- **Lists**: a bare array, or the items inside a property (`value`, `results`, `result`)? This is `itemsPaths`.
- **Paging**: a next-page URL in the body (`nextLinkPath`) or a header (`nextLinkHeaderName`), a page number
  (`pageParamName`), or a cursor (`pageValuePath`)? Meraki sends an RFC 5988 `Link` header.
- **Errors**: where the message is. Meraki answers `{ "errors": ["..."] }`, so `errorMessagePath` is `["errors"]`.

## 3. Write product.json

```jsonc
{
  "name": "Meraki",
  "description": "Cisco Meraki Dashboard API v1.",
  "engine": {
    "name": "Meraki",
    "baseUrl": "https://api.meraki.com",
    "authScheme": "ApiKey",
    "itemsPaths": [],                 // lists are bare arrays
    "nextLinkHeaderName": "Link",     // the next page is in the Link header
    "errorMessagePath": ["errors"]
  },
  "sources": [
    {
      "kind": "SwaggerTopLevel",
      "spec": "https://raw.githubusercontent.com/meraki/openapi/master/openapi/spec3.json",
      "cacheFile": "spec3.json",      // the download's name in api-docs/
      "convention": "Rest",           // POST to a collection creates, PUT to an item updates
      "scopeTokens": [],              // no Azure-style subscription or resource group in the paths
      "serverUrl": "PathOnly",        // paths start with the spec server's path (/api/v1); the host is the engine's
      "module": "Fos.Meraki"
    }
  ]
}
```

The file may have comments and trailing commas. Paths in it are relative to the file.

## 4. Draft and review

```powershell
fosrest draft ./product.json
```

This downloads the spec into `api-docs/` beside the product file and writes one resource config per module to
`out/ResourceConfig/Fos.Meraki.json`: every resource found, its noun, its paths, its verbs and its parameters. The
summary line says how many resources were drafted, how many paths failed, and how many noun collisions were resolved.

Look through the configs before building. The usual adjustments, all in `product.json`:

- **Too much**: `exclude` leaves paths out (`["/login/**", "/**/download"]`), `include` keeps only some.
- **Only part of the API is top-level**: the example drafts 6 resources, because by default only top-level collections
  count. `nestedResources: true` adds the ones under an item, and `"noun": "{Engine}{Parent}{Singular}"` keeps them
  apart: `/organizations/{organizationId}/networks` is `Get-FosMerakiOrganizationNetwork -OrganizationId`, while
  `/networks/{networkId}/devices` is `Get-FosMerakiNetworkDevice`. Without `{Parent}` in the noun, resources that end
  in the same name share a noun, and only one of each is kept (Meraki: 283 of 547). `fosrest draft` warns when that
  happens, and `--verbose` lists what was left out.
- **Writes that aren't New, Set or Remove** (actions, uploads): `operationCmdlets: true`.
- **A noun you don't like**: `nouns` names one by its path as the spec writes it:
  `{ "/organizations/{organizationId}/admins": "MerakiOrgAdmin" }`.
- **Read-only**: `verbs: ["Get"]`.

Run `fosrest draft` again after each change. Drafting reuses the downloaded spec; `--update` downloads it again.

## 5. Build

```powershell
fosrest build ./product.json --clean
```

`build` drafts again and then generates and compiles. `out/` then holds:

| Folder | What |
|---|---|
| `out/ResourceConfig/` | the drafted resource configs |
| `out/src/` | the generated C# projects: the client library and the PowerShell module |
| `out/modules/` | importable modules: `Fos.Meraki`, and `FosRest.Engine` beside it |
| `out/packages/` | the client's NuGet package, with `--pack` |

Close PowerShell sessions that have the module imported before rebuilding: a loaded binary module can't be overwritten.

## 6. Test

```powershell
fosrest test ./out
```

This imports the built modules and calls every cmdlet against a fake API on localhost: each request's method, path,
credential and body are checked, and the answer is written back as the cmdlet expects. It never calls the real API, so
writes are safe to test. `--verb Get` tests only reads; `--name '*Network*'` only some cmdlets.

## 7. Use it

```powershell
fosrest install ./out/modules      # Fos.Meraki and FosRest.Engine into your module folder
Connect-FosMeraki -ApiKey $key
Get-FosMerakiOrganization
Get-Help Get-FosMerakiOrganization -Full
```

Without installing, put `out/modules` on `PSModulePath` for the session. Importing the module by its path alone fails,
because PowerShell finds the `FosRest.Engine` it requires by name only:

```powershell
$env:PSModulePath = "$PWD/out/modules$([IO.Path]::PathSeparator)$env:PSModulePath"
Import-Module Fos.Meraki
```

From .NET, reference the package in `out/packages/` (or the project in `out/src/`). See
[Using a generated .NET client](dotnet.md).

## 8. Hand-edited configs

When a drafted config needs a change `product.json` can't express, edit `out/ResourceConfig/<Module>.json` and run

```powershell
fosrest generate ./product.json
```

`generate` builds from the configs as they are, without drafting. The next `fosrest build` drafts over your edits, so
prefer a `product.json` setting where there is one.

## Next steps

- Typed models for the .NET client: `"models": true` on the source.
- Tab completion on the cmdlets' output: `"propertyNames": "PascalCase"` or `"outputTypes": true` on the product.
- Several APIs in one module, each with its own host or sign-in: an `engine` on the source.
- Azure's whole catalog, OData `$metadata` and Fortinet's JSON-RPC APIs: see [How it works](how-it-works.md).
