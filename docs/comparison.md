# C# generator vs. PowerShell generator: Microsoft modules

How the C# rebuild was checked against the PowerShell generator it replaces, on Microsoft Graph v1.0 and ten Azure
services (resources, storage, compute, network, keyvault, web, sql, monitor, authorization, containerservice).

This is a record. The PowerShell generator and the comparison tools (`tools/Compare-Microsoft.ps1`,
`tools/FosRest.Compare`, `tools/FosRest.CompareModules`, `tools/baseline-builds`, `tools/compare-products`) were removed
once the C# rebuild replaced it. Commit `62e5a8e` is the last one that has them, if the comparison ever needs running
again.

## What was compared

1. **Resource configs.** The C# drafter's output against the PowerShell drafter's ResourceConfig files, field by
   field and property by property.
2. **Cmdlet parameters.** For every command: its parameter sets and default set, and every parameter's name, type,
   mandatory flag and validation.
3. **Calls.** Every Get/New/Set/Remove cmdlet, in each parameter set, called with the same arguments on both sides.
   Both engines point at a local recording server, first answering with success and then with 400. What gets
   compared: the requests (method, path, query, Authorization and ConsistencyLevel headers, content type, JSON body),
   the output, the warnings and the errors.

Levels 2 and 3 ran twice. Once on modules the C# generator built from the PowerShell generator's own resource
configs, which isolates the emitter and engine. Once, for Graph, on modules built from the C# drafts.

## Results

| | Graph v1.0 | Azure (10 services) |
|---|---|---|
| Resource configs | 39 = 39; identical except property types (below) | 162 = 162 compared per spec file; **identical** |
| Commands | 153 = 153 | 552 = 552 (525 visible on the old side, see below) |
| Resource cmdlets with identical parameters | all (from the same configs) | all |
| Calls, API succeeding | 189 / 189 identical (from the same configs) | 666 / 666 identical |
| Calls, API answering 400 | same warnings and errors in all 189; message text differs (below) | same in all 666; message text differs |

Built from the C# drafts, Graph differs only in the intended type fixes. 173 of 189 calls are identical. The other 16
send integers as numbers, and that's the whole difference. The 599 array and object parameters can't be called with
one value on both sides, because the old types were wrong. Each was called on the new side alone, and all 599 reached
the body as the JSON array or object their type promises.

## Differences, and why

**Graph property types (intended).** The PowerShell drafter read Graph's YAML by indentation. It mapped arrays to
`[hashtable]`, so `-BusinessPhones @('1')` could not bind, and it mapped anything without a direct `type:` to
`[string]`, which included every `$ref` and every `anyOf: [$ref, null]` object. The C# drafter follows the reference
to the real type:

| Old → new | Properties |
|---|---|
| hashtable → array | 206 |
| string → hashtable | 108 |
| string → int (`number`/`int32`) | 10 |
| string → decimal | 1 |

Which resources, verbs, paths and properties are generated is unchanged.

**Which spec file wins a duplicate noun (Azure).** Several spec files in a service can define the same resource:
azure-rest-api-specs keeps older API versions in legacy folders beside the current layout. The PowerShell generator
kept whichever file finished parsing first under `ForEach-Object -Parallel`, so its picks vary from run to run. Two of
its own runs on identical input differ in 10 of 162 resources. That's why level 1 compares Azure per spec file. The
C# generator now keeps the newest stable API version (`duplicateNouns: LatestApiVersion`, the default), or the first
in catalog order with `First`. With the default, 65 resources move to a newer API version than the old build happened
to pick (`AzureSite` was on 2015-08-01).

**Error text.** When New or Set fails, the old generator threw `BadRequest: Nope`. The new one throws
`Graph API request failed with status code '400 (BadRequest)'. Error details: BadRequest - Nope`. Remove's
`Failed to remove …:` warning carries the same longer text. The behaviour is the same: a terminating error, or a
warning and `$false`. Failed Get warnings are word for word the same.

**Engine cmdlets** (`Connect-`, `Disconnect-`, `Invoke-<Prefix><Engine>Request`):

- `-AuthScheme` is the engine's `AuthScheme` enum instead of a string with a ValidateSet.
- Connect has `-AuthPluginName`, `-PluginParams`, `-PassThru` and `-Credential`.
- Invoke-Request's `-Body` is mandatory for POST/PATCH/PUT. The old wrapper declared it optional, but the engine
  behind it required it.
- Invoke-Request's `-ContentType` is free text.

**"Commands only in new" (Azure, 27).** Every module has its own `Connect-PSAzure`, `Disconnect-PSAzure` and
`Invoke-PSAzureRequest`. With the old script modules imported together, each function shadows the previous module's,
so only one module's copies are visible. Binary cmdlets coexist.

## Also changed, not visible in this comparison

- Path parameters are URL-escaped. The old cmdlets pasted them into the URL as they were.
- `$filter` is URL-encoded for engines that ask for it (`EncodeFilter`: PartnerCenter, Defender, Power BI). The old Get
  cmdlets never passed the flag on.
- One unusable path costs only its own resource. The old Azure build lost all of
  `resources/…/templateSpecs.json` to one path ending in `/`. That path now generates too (`AzureBuiltInTemplateSpec`,
  the one "resource only in new" in the Azure config comparison).
- Graph and Azure draft in about 2–5 seconds each, rather than minutes.
- Generated cmdlets have full `Get-Help`: synopsis, the spec's own description of the operation, every parameter described (from the spec where it has one), and examples. The old script cmdlets had shorter comment-based help.
