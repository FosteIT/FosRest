# A family's update and release workflows

FosRest has two reusable GitHub workflows for a family's repository (a `Fos.*` repository with a `product.json`):

| Workflow | Runs | Does |
|---|---|---|
| [`family-update.yml`](../.github/workflows/family-update.yml) | On a schedule | Has an API changed? If so, a pull request with the rebuilt module and what changed for callers. |
| [`family-release.yml`](../.github/workflows/family-release.yml) | When a merge changes `product.json`'s version | Builds that version, publishes the modules to the PowerShell Gallery, and hands the client packages to the family's workflow for nuget.org. |

Together: TOPdesk publishes a new API version, a pull request says what it changes, you review and merge it, and the
merge releases. [Fos.TOPdesk](https://github.com/FosteIT/Fos.TOPdesk/tree/main/.github/workflows) uses both.

## The update

```yaml
on:
  schedule:
    - cron: '17 5 * * 1-5'
  workflow_dispatch:

permissions:
  contents: write
  pull-requests: write

jobs:
  update:
    uses: FosteIT/FosRest/.github/workflows/family-update.yml@v0.3.1
    with:
      fetch: ./Get-TOPdeskApis.ps1 -Force          # or leave it out: fosrest specs --update
      tests: ./tests/Test-FosTOPdeskWrites.ps1     # the family's own tests, fake servers only
```

1. It fetches the newest specs and compares them with `api-lock.json` (`fosrest specs --check`). If nothing changed,
   the run ends there, in about a minute.
2. If something changed, it builds, runs `fosrest test` and the family's tests, and writes `api-lock.json`,
   `reference/`, the README's table, the `CHANGELOG.md` entry and the next version (`fosrest docs`,
   `fosrest diff --changelog --set-version`).
3. It commits that to the `api-update` branch and opens a pull request:

   - **Title:** the specs that changed and where the version goes: `TOPdesk API update: visitors 1.2.0 -> 1.3.0 (minor, 0.2.0)`.
   - **Body:** the specs with their versions, then what changed for callers, breaking first: cmdlets and parameters,
     and the client's models and their properties. Then the coverage before and after, any new operation without a
     cmdlet, and the tests' results.
   - **Files:** `reference/<Module>.md` shows each cmdlet's syntax before and after.
   - **Labels:** `api-update`, and `breaking` when something was removed or changed type.

There is one pull request at a time. While it is open, every run builds it again from the default branch with the
newest specs, and updates it if anything is different: a commit of yours on the branch is replaced, so push one (a
different version, a longer changelog entry) just before merging. If the build or a test fails, the pull request is still opened,
as a draft, with the last lines of what failed, and the run fails, so GitHub's notification tells you.

The pull request is made with the workflow's own token, so it doesn't start other workflows. The update has run the
tests itself.

## The release

```yaml
on:
  push:
    branches: [main]
    paths: [product.json]
  workflow_dispatch:

jobs:
  build:
    uses: FosteIT/FosRest/.github/workflows/family-release.yml@v0.3.1
    with:
      fetch: ./Get-TOPdeskApis.ps1 -Force
      tests: ./tests/Test-FosTOPdeskWrites.ps1
    secrets:
      psgallery-api-key: ${{ secrets.FOSTEIT_PSGALLERY_APIKEY }}

  publish:
    needs: build
    if: needs.build.outputs.version != ''
    environment: release
    # NuGet login, dotnet nuget push, gh release create: see Fos.TOPdesk's release.yml
```

- **What releases.** A push releases only when it changed the version, so an update's merge releases and an edit to
  the rest of `product.json` doesn't. Run by hand, it releases the version in `product.json` if that isn't released
  yet: that's how a family's first version goes out. A version with a `v<version>` tag is left alone.
- **What was reviewed is what releases.** The specs aren't in the repository (they're the vendor's), so the release
  fetches them again, and stops if they're no longer the ones `api-lock.json` lists. The next update takes that change.
  It also stops if `reference/` doesn't match the build.
- **The Gallery.** Each module is checked against a folder repository first, then published. A version already on the
  Gallery is skipped, so a failed run can be run again.
- **nuget.org and the tag.** The client packages and the `CHANGELOG.md` entry go to the family's own `publish` job as
  the artifact `release`. That job pushes the packages by trusted publishing and makes the GitHub release, which tags
  `v<version>` last.

nuget.org's trusted publishing policy names the repository and workflow file that push. The push is in the family's
own job, so the policy is plain: the family's repository, `release.yml`, environment `release`.

## Setting up a family

1. Copy Fos.TOPdesk's [`.github/workflows`](https://github.com/FosteIT/Fos.TOPdesk/tree/main/.github/workflows), and
   change `fetch` and `tests`.
2. In the family's repository, under Settings, Actions, General: **Allow GitHub Actions to create and approve pull
   requests**.
3. While FosRest is private: in FosRest under Settings, Actions, General, **Access**: accessible from repositories in
   the organization.
4. The secret `FOSTEIT_PSGALLERY_APIKEY` (an organization secret available to the family's repository), with a Gallery
   key that can push the family's modules (a glob such as `Fos.*`).
5. A nuget.org trusted publishing policy for the family's repository, workflow `release.yml`, environment `release`.
   For a private repository the policy is temporary for 7 days, until its first publish.
6. `api-lock.json` and `reference/` committed (`fosrest specs`, `fosrest docs`), so the first update has something to
   compare with.

## Versions

`fosrest diff` decides the version from what changed for callers ([the CLI](cli.md#diff)). Before 1.0.0, a breaking
change moves the minor version and anything else the patch version.
