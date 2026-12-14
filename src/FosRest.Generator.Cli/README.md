# FosRest.Tool

The `fosrest` command. From a product definition (`product.json`: the API's specs and how to name and shape its
cmdlets), it generates and builds a .NET client library and a binary PowerShell module (PowerShell 7.6+). It reads
OpenAPI 3, Swagger 2.0 and OData `$metadata`.

```powershell
dotnet tool install -g FosRest.Tool --prerelease

fosrest build ./product.json --pack       # draft, generate and compile into out/
fosrest test ./out                        # call every cmdlet against a fake API on localhost
fosrest install ./out/modules             # into your PowerShell module folder
fosrest help                              # every command and option
```

Pin it per repository with a tool manifest (`dotnet new tool-manifest`, then `dotnet tool install FosRest.Tool`), so
every build uses the same version. `fosrest test` and `fosrest install` need PowerShell 7 (`pwsh`).
