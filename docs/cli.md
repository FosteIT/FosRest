# The `fosrest` command

```
fosrest build <product.json> [options]       draft, generate and compile every module
fosrest draft <product.json> [options]       draft resource configs only
fosrest generate <product.json> [options]    generate and compile from the resource configs as they are
fosrest test <out> [options]                 call every cmdlet against a fake API on localhost
fosrest install <modules> [--destination <dir>]   install built modules into your PowerShell module folder
fosrest help-file <module.dll> [--out <dir>] write Get-Help text for a binary module's cmdlets
fosrest specs <product.json> [--update] [--check]   fetch the specs and compare them with api-lock.json
fosrest docs <product.json> [--out <dir>]    write reference/ and the README's module table from a build
fosrest diff <product.json> [--since <rev>] [--changelog] [--set-version]   what changed for callers, and the version that makes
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

## specs

```powershell
fosrest specs ./product.json            # compare with api-lock.json, and write it if anything changed
fosrest specs ./product.json --update   # download the specs again first
fosrest specs ./product.json --check    # write nothing; exit 6 if a spec changed
```

`api-lock.json` beside the product file lists every spec file the product reads: its path, the URL it comes from, the
API version in its `info.version`, and a hash of its content (for the Azure catalog, the git blob id, and the
azure-rest-api-specs commit). Commit it with the product. `specs` fetches the specs as `build` would and says which were
added, removed or changed since, with the versions they went from and to:

```
Specs: 16; 1 changed, 0 added, 0 removed since api-lock.json.
  changed api-docs/specs/change.yaml (1.42.0 -> 1.43.0)
```

A scheduled job runs `fosrest specs --update --check`, and only when it exits 6 builds the product and opens a pull
request.

## docs

```powershell
fosrest build ./product.json
fosrest docs ./product.json
```

Writes `reference/` beside the product file from the build in `out/` (or `--out`):

| File | What |
|---|---|
| `reference/<Module>.md` | Each cmdlet's synopsis, syntax per parameter set, and parameters. |
| `reference/<Module>.json` | The same cmdlets as `diff` reads them: each parameter's type, its sets and whether it is mandatory there, its valid values. And the client's models (the classes in its `*.Models` namespace) with their properties' types. |
| `reference/coverage.md` | The build's `coverage.md`: every API operation and the cmdlet that sends it. |

A module no longer built has its files removed (not with `--only`). The README beside the product gets a table of the
modules with links to their pages, the coverage, and the spec versions it was built from, between two markers you put
where it should go:

```markdown
<!-- fosrest:reference -->
<!-- /fosrest:reference -->
```

The rest of the README is left as it is. Commit `reference/` with the product: `diff` compares with it.

## diff

```powershell
fosrest diff ./product.json                               # since HEAD
fosrest diff ./product.json --since v0.2.0 --changelog --set-version
fosrest diff ./old-reference ./new-reference             # two folders of <Module>.json
```

Compares `reference/*.json` and `api-lock.json` in the working tree with the same files at a commit (`--since`, default
`HEAD`), so run it after `specs` and `docs`. It lists what changed for callers and how far that moves the product's
`version`:

| Bump | When |
|---|---|
| Major | A module, cmdlet or parameter removed; a parameter's type changed; a parameter mandatory where it wasn't; a parameter set or a valid value gone. A model or a model's property removed, or a property's type changed. A script or program that worked may break. |
| Minor | A module, cmdlet, parameter or valid value added; a parameter no longer mandatory. A model or a property added. |
| Patch | Only a synopsis or a spec changed. |

Models are compared only when both sides have them in `reference/`: a reference written before 0.3.1 has none, and the
first `docs` after it records them without counting them as new.

Before 1.0.0 a breaking change moves the minor version and anything else the patch version (`0.1.0` -> `0.2.0` or
`0.1.1`). A prerelease counts up its last number (`0.3.0-preview.1` -> `0.3.0-preview.2`). `--set-version` writes the
new version into `product.json`, and `--changelog` puts an entry on top of `CHANGELOG.md` beside it:

```markdown
## 0.2.0 - 2026-12-16

API specs:

- changed api-docs/specs/change.yaml (1.42.0 -> 1.43.0)

Breaking:

- Removed: Get-FosTOPdeskIncidentDeescalationReason

New:

- New: Get-FosTOPdeskReservationNote
```

For a pull request or a workflow:

| Option | Writes |
|---|---|
| `--markdown <file>` | A report for a pull request's body: the specs and their versions, what changed (breaking, new, changed; cmdlets and models), and the coverage before and after with any new operation that has no cmdlet. |
| `--github-output` | `bump`, `previous-version`, `version`, `breaking` (a count) and `title` (a pull request title) to the file in `$GITHUB_OUTPUT`. |

Both are written even when nothing changed for callers. [A family's workflows](family-workflows.md) use them.

## Exit codes

| Code | |
|---|---|
| 0 | Done. |
| 1 | Bad usage. |
| 2 | Failed: a spec that can't be read, a bad `product.json`, a download that failed. The message says which. |
| 3 | The generated projects didn't compile. |
| 4 | `test`: a cmdlet failed. |
| 5 | `install`: a module couldn't be installed. |
| 6 | `specs --check`: a spec changed, or there is no `api-lock.json`. |
