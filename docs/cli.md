# The `fosrest` command

```
fosrest build <product.json> [options]       draft, generate and compile every module
fosrest draft <product.json> [options]       draft resource configs only
fosrest generate <product.json> [options]    generate and compile from the resource configs as they are
fosrest test <out> [options]                 call every cmdlet against a fake API on localhost
fosrest install <modules> [--destination <dir>]   install built modules into your PowerShell module folder
fosrest help-file <module.dll> [--out <dir>] write Get-Help text for a binary module's cmdlets
fosrest help                                 this list, with every option
```

Install it with `dotnet tool install -g FosRest.Tool --prerelease`, or pin it in a repository's tool manifest
(`dotnet tool install FosRest.Tool`) and run it as `dotnet tool run fosrest`.

## build, draft, generate

`draft` reads the specs and writes the resource configs: what each resource is called, its paths, verbs and
parameters. `generate` writes the C# projects from those configs and compiles them. `build` does both. Use `draft` to
review what a `product.json` change does, and `generate` to build from configs you edited by hand
(see [How it works](how-it-works.md#resource-configs)).

A draft ends by accounting for every operation in the specs:

```
Operations: 582 of 588 have a cmdlet (47 through a twin), 6 excluded, 0 not among the verbs asked for, 0 missing
```

"Through a twin" is an operation another cmdlet sends by another key (`/incidents/number/{number}` beside
`/incidents/id/{id}`). Excluded ones are left out by `exclude` or `include`, and the missing ones are listed with the
reason - all of them with `--verbose`, and in `ResourceConfig/coverage.md`.

Everything goes under `--out` (default: `out/` beside the product file):

| Folder | What |
|---|---|
| `ResourceConfig/` | `<Module>.json` per module, `Models/<Module>.json` with the typed models, and `coverage.md`: every operation of the specs and the cmdlet that sends it, or why none does |
| `src/` | the generated projects: the client library and `<Module>.PowerShell` per module, and a solution |
| `modules/` | importable modules, with `FosRest.Engine` beside them |
| `packages/` | the client libraries' NuGet packages, with `--pack` |

Downloaded specs are cached in `api-docs/` beside the product file, and Azure's spec repository in `.cache/`. Neither
belongs in source control.

| Option | |
|---|---|
| `--out <dir>` | The output folder. |
| `--clean` | Delete the drafted configs first, so resources that are gone don't linger. |
| `--only <a,b>` | Only these modules. |
| `--verbs <a,b>` | Only these verbs (`Get`, `New`, `Set`, `Remove`, `Operations`) in place of each source's own, or `*` for all: build a read-only product with its writes into another folder. |
| `--update` | Download the specs again. |
| `--service <a,b>` | `AzureCatalog`: only these services (wildcards allowed). |
| `--duplicate-nouns <LatestApiVersion\|First>` | Which spec file wins when several define a noun, for every source. |
| `--pack` | Also write the client libraries' NuGet packages. |
| `--no-compile` | Write the projects without building them. |
| `--engine-package` | Reference FosRest.Engine from NuGet packages, even when run from a FosRest checkout. |
| `--fosrest-src <dir>` | Reference FosRest.Engine's projects in this `src` folder. |
| `--spec-cache <dir>` | Where downloaded specs go. |
| `--azure-repo-cache <dir>` | Where the azure-rest-api-specs clone goes. |
| `--verbose` | More output, and the full exception on a failure. |

### Which FosRest.Engine a build uses

Run from a FosRest checkout (`dotnet run --project src/FosRest.Generator.Cli`), the generated projects reference the
checkout's engine projects, so an engine change is in the next build. Run as the installed tool, they reference the
`FosRest.Engine` and `FosRest.Engine.PowerShell` packages of the tool's own version, and the `FosRest.Engine` module in
`modules/` is copied out of the restored package.

## test

```powershell
fosrest test ./out
fosrest test ./out --module Fos.UniFi --name '*Site*' --verb Get
```

Starts a fake API on localhost, connects each engine to it with a made-up credential, and runs the built modules'
cmdlets against it, one PowerShell process per module:

- every Get cmdlet, as a list and by id;
- every write (New, Set, Remove and the operation cmdlets) once with `-WhatIf`, which must send nothing, then for real;
- every download, whose output must be the file.

Each request is checked against the drafted resource config: the method, the path with every placeholder filled, the
credential header, and a write's body (the property given, `-Body` as JSON or as text, or the uploaded file). JSON-RPC engines are answered
in envelopes and checked inside them. Nothing reaches a real API, so writes are safe to test. Failures and a summary
are written; the build's `out` folder needs its `ResourceConfig/` and `modules/`.

| Option | |
|---|---|
| `--module <a,b>` | Only these modules. |
| `--name <*x*,...>` | Only cmdlets whose names match. |
| `--verb <All\|Get\|Write>` | Only the Get cmdlets, or only the writes. |
| `--verbose` | More output. |

## install

```powershell
fosrest install ./out/modules
fosrest install ./out/modules --destination D:\Modules
```

Copies each built module, `FosRest.Engine` included, into your PowerShell module folder as
`<Name>/<Version>/`, the way `Install-Module` lays modules out. A version already there is replaced: close sessions
that have it imported first.

## help-file

```powershell
fosrest help-file ./bin/My.Module.dll
```

Writes `en-US/<assembly>.dll-Help.xml`, the MAML file `Get-Help` reads, from a binary module's cmdlet attributes and
XML doc comments. `build` and `generate` do this for every generated module. This command is for modules built some
other way.

## Exit codes

| Code | |
|---|---|
| 0 | Done. |
| 1 | Bad usage. |
| 2 | Failed: a spec that can't be read, a bad `product.json`, a download that failed. The message says which. |
| 3 | The generated projects didn't compile. |
| 4 | `test`: a cmdlet failed. |
| 5 | `install`: a module couldn't be installed. |
