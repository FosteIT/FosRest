# Developing FosRest

## Building and testing

You need the .NET 10 SDK, and PowerShell 7.6 or later for the module tests.

```powershell
dotnet build                    # everything; lays out artifacts/modules/FosRest.Engine/
dotnet test                     # the engine, generator, DI and PowerShell module tests
Import-Module ./artifacts/modules/FosRest.Engine
```

The tests run against local servers only. The PowerShell module tests import the built module in-process, so build
before testing.

Run the tool from the checkout with
`dotnet run --project src/FosRest.Generator.Cli -- build <product.json>`. Run this way, generated projects reference the
checkout's engine projects, so an engine change is in the next build.

### The engine module's help

`FosRest.Engine`'s cmdlets are written by hand, so their `Get-Help` file is kept in
`src/FosRest.Engine.PowerShell/en-US/` and copied into the module by its build. After changing a cmdlet or its doc
comments, run:

```powershell
./tools/Update-EngineHelp.ps1
```

A generator test fails while the file is out of date.

## Working on the modules

Each `Fos.*` family is a repository of its own ([Fos.TOPdesk](https://github.com/FosteIT/Fos.TOPdesk), ...), and builds
through its `fosrest.ps1`. That script uses a FosRest checkout when it finds one, and otherwise the `FosRest.Tool`
version its `.config/dotnet-tools.json` pins. It looks for a checkout in `$env:FOSREST_ROOT`, then a `FosRest` folder
beside the repository or above it. `$env:FOSREST_ROOT = 'tool'` forces the pinned tool.

So with a family checked out beside FosRest, a generator change is in its next build:

```powershell
../Fos.TOPdesk/build.ps1
../Fos.TOPdesk/fosrest.ps1 test ../Fos.TOPdesk/out
./tools/build-all.ps1                       # every Fos.* family, one after another
./tools/build-all.ps1 -Only Graph,UniFi -Update
```

`tools/build-all.ps1` runs the builds in a separate PowerShell process and logs to `artifacts/build-log.txt`. When
they pass, it puts each family's `out/modules` on this session's `PSModulePath` and imports `FosRest.Engine`
(`-NoImport` skips that). Run one build at a time: each one builds the `fosrest` tool first, and two at once trip over
each other. Close sessions that have a built module imported before rebuilding it.

Before changing how something is generated, build the families it touches and run `fosrest test` on them. The
generated modules are the real test of a generator change.

## Releasing

Pushing a tag `v<version>` releases: `v0.3.0-preview.1`, `v0.3.0`.
[`.github/workflows/release.yml`](../.github/workflows/release.yml) then:

1. checks that the tag is a version;
2. builds and tests at that version;
3. packs `FosRest.Engine`, `FosRest.Engine.PowerShell` (with the laid-out module in its `module/` folder),
   `FosRest.Extensions.DependencyInjection` and `FosRest.Tool`, and checks that exactly those four were packed;
4. checks the `FosRest.Engine` module as the PowerShell Gallery gets it, the `module/` folder of
   `FosRest.Engine.PowerShell`'s package: [`tools/Publish-GalleryModule.ps1`](../tools/Publish-GalleryModule.ps1)
   publishes it to a folder repository, saves it from there and imports it. CI does the same on every push;
5. pushes the packages to nuget.org;
6. publishes the module to the PowerShell Gallery, unless that version is there already;
7. makes a GitHub release with the packages attached. A version with a `-` is a prerelease.

The push uses nuget.org's trusted publishing, so no API key is stored. The workflow runs in the repository's `release`
environment, which deploys only from `v*` tags. A nuget.org trusted publishing policy for `FosteIT/FosRest`, workflow
`release.yml`, environment `release`, hands each run a key that lasts an hour. `NUGET_USER` (an organization variable)
names the nuget.org account the policy belongs to. For a private repository, a new policy is only active for 7 days
until its first publish.

The PowerShell Gallery has no trusted publishing. It takes an API key: the `FOSTEIT_PSGALLERY_APIKEY` secret, scoped to
push `FosRest.Engine`. The release stops before publishing anything if the secret is missing. A Gallery key lasts at
most a year; renew it before then.

A version on nuget.org or the Gallery can be unlisted but never deleted or replaced. Run the build, the tests and the family builds
before tagging.

The tag is also what families call FosRest's reusable workflows at ([`family-update.yml`, `family-release.yml`](family-workflows.md)):
a change to them reaches a family when it moves to the new tag, along with the `fosrest` tool it pins.

### Versions

- `Directory.Build.props` holds the version for local builds. The release overrides it with the tag's.
- The `FosRest.Engine` module's manifest gets the numeric part as `ModuleVersion` and the prerelease, without dots, as
  `Prerelease`: `0.3.0-preview.1` is `0.3.0` and `preview1`.
- Generated modules require `FosRest.Engine` at least at the version they were built against.
- Module repositories pin `FosRest.Tool` in `.config/dotnet-tools.json`. Raise the pin there after a release.

## License

MIT, copyright Foste IT ApS. The packages carry the license expression.
