# FosRest

Generates a PowerShell module and a .NET client library from a REST API's spec, and the engine both run on.

You describe the API once in a `product.json`: where its specs are, how it signs in, pages and reports errors, and how
its cmdlets are named. The `fosrest` tool reads the specs (OpenAPI 3, Swagger 2.0, OData `$metadata`, Fortinet's JSON-RPC
Swagger), drafts a resource per collection, and builds:

- a binary PowerShell module (PowerShell 7.6+): `Connect-FosMeraki`, `Get-FosMerakiOrganization`, `New-…`, `Set-…`,
  `Remove-…`, with `Get-Help`, `-WhatIf` and tab completion;
- a .NET client library (.NET 10): `client.Organization.ListAsync()`, typed models when you ask for them.

Neither has code of its own for the API. Everything it knows comes from an engine definition, which `FosRest.Engine` runs:
sessions and sign-in, paging, errors, retries.

The modules built with it are the `Fos.*` families, a repository each: [Fos.TOPdesk](https://github.com/FosteIT/Fos.TOPdesk)
is one. A family's repository holds its `product.json`, its build and tests, and its reference docs.

## Packages

| Package | What it is |
|---|---|
| `FosRest.Tool` | The `fosrest` command: build, test and install generated modules |
| `FosRest.Engine` | The runtime every generated client and module calls |
| `FosRest.Engine.PowerShell` | The `FosRest.Engine` PowerShell module, and the base classes generated cmdlets build on |
| `FosRest.Extensions.DependencyInjection` | Generated clients in ASP.NET Core and other hosts, with named connections |

## Quick start

```powershell
dotnet tool install -g FosRest.Tool --prerelease

fosrest build ./product.json         # draft, generate and compile into ./out
fosrest test ./out                   # call every cmdlet against a fake API on localhost
fosrest install ./out/modules        # into your PowerShell module folder

Connect-FosMeraki -ApiKey $key
Get-FosMerakiOrganization
```

A minimal `product.json`:

```jsonc
{
  "name": "Meraki",
  "engine": {
    "name": "Meraki",
    "baseUrl": "https://api.meraki.com",
    "authScheme": "ApiKey",
    "itemsPaths": [],
    "nextLinkHeaderName": "Link",
    "errorMessagePath": ["errors"]
  },
  "sources": [
    {
      "kind": "SwaggerTopLevel",
      "spec": "https://raw.githubusercontent.com/meraki/openapi/master/openapi/spec3.json",
      "convention": "Rest",
      "scopeTokens": [],
      "serverUrl": "PathOnly",
      "module": "Fos.Meraki"
    }
  ]
}
```

## Documentation

- [Getting started](docs/getting-started.md): from a spec to a working module, step by step
- [product.json reference](docs/product-json.md): the product, its engine and its sources, field by field
- [The `fosrest` command](docs/cli.md): every command and option
- [Using a generated PowerShell module](docs/powershell.md): connecting, the cmdlets, `FosRest.Engine`'s own cmdlets
- [Using a generated .NET client](docs/dotnet.md): the client, typed models, dependency injection
- [Signing in](docs/authentication.md): the auth schemes, what each Connect takes, remembered sign-ins
- [How it works](docs/how-it-works.md): drafting, resource configs, generation, the engine
- [A family's update and release workflows](docs/family-workflows.md): a pull request when an API changes, a release when it's merged
- [Developing FosRest](docs/developing.md): building, testing and releasing this repository
- [Comparison with the PowerShell generator](docs/comparison.md): how the C# rebuild was checked against the original

## Naming

Generated products are named `Fos.<Vendor>`: the module `Fos.TOPdesk` (cmdlets `Get-FosTOPdeskIncident`, assembly
`Fos.TOPdesk.PowerShell.dll`), the NuGet package and namespace `Fos.TOPdesk`. The cmdlet prefix is the module's name
without the dot. `FosRest.*` is the generator and runtime; `Fos.*` is what it makes.

## Requirements

- Building: the .NET 10 SDK.
- Generated modules: PowerShell 7.6 or later, which runs on .NET 10. PowerShell 7.4, 7.5 and Windows PowerShell 5.1
  can't load them.
- Generated clients: .NET 10.
- `fosrest test` and `fosrest install`: PowerShell 7 (`pwsh`) on the path.

## License

MIT. See [LICENSE](LICENSE).
