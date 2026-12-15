# Using a generated PowerShell module

A generated module is a binary module for PowerShell 7.6 or later. It needs the `FosRest.Engine` module, which its
manifest requires, and every generated module in a session shares that one engine.

## Loading it

PowerShell finds a required module by name on `PSModulePath` only, never beside a module imported by its path. So
`Import-Module ./out/modules/Fos.Meraki` alone fails. Either install the build:

```powershell
fosrest install ./out/modules      # Fos.Meraki and FosRest.Engine, into your module folder
Connect-FosMeraki -ApiKey $key     # auto-loads the module from anywhere
```

or put the build on `PSModulePath` for this session:

```powershell
$env:PSModulePath = "$PWD/out/modules$([IO.Path]::PathSeparator)$env:PSModulePath"
Import-Module Fos.Meraki           # imports FosRest.Engine first
```

A loaded binary module holds its files open: close sessions that have it imported before rebuilding or reinstalling.

## Connecting

Each engine has a `Connect-` and a `Disconnect-` cmdlet: `Connect-FosMeraki`, `Connect-FosGraph`. A family of many
modules has them once, in a module of their own that the others require: `Connect-FosGraph` is in `Fos.Graph`,
`Connect-FosAzure` in `Fos.Azure`. A Connect takes only
what that engine's sign-in needs, so its parameters tell you what to pass:

```powershell
Connect-FosMeraki -ApiKey $key
Connect-FosMeraki -ApiKey $key -BaseUrl https://api.meraki.cn      # another region
Connect-FosTOPdesk -BaseUrl https://yourcompany.topdesk.net -Credential (Get-Credential)
Connect-FosGraph                                   # a person signs in, in the browser
Connect-FosFortiOS -BaseUrl https://fw.example.com -ApiKey $key -SkipCertificateCheck
```

Sessions are per engine and process-wide: connect once, and every cmdlet of that engine uses the session, from any
runspace (`ForEach-Object -Parallel` included). Modules of different families can be connected and used side by side.
OAuth2 tokens are refreshed before they expire. `-PassThru` returns the session, without secrets.

[Signing in](authentication.md) has what each sign-in method takes, and which ones are remembered between sessions.

## The cmdlets

Each resource gets the cmdlets its API supports:

| Cmdlet | Does |
|---|---|
| `Get-Fos<Noun>` | Without an id, lists every item, following every page. With the id parameter, gets one. |
| `New-Fos<Noun>` | Creates one. |
| `Set-Fos<Noun>` | Changes one: only the parameters you give are sent. |
| `Remove-Fos<Noun>` | Deletes one. Asks first; writes `$true`, or a warning and `$false`. |
| Operation cmdlets | Actions, uploads, downloads and other writes: `Invoke-FosTOPdeskIncidentArchive`, `Restart-FosMerakiDevice`, `Get-FosUniFiProtectCameraSnapshot`. |
| `Invoke-Fos<Engine>Request` | Any path under the engine's base URL, with its session: `-Get`, `-Post`, `-Put`, `-Patch`, `-Delete`. |

```powershell
Get-FosMerakiOrganization
Get-FosMerakiOrganizationNetwork -OrganizationId 123456
Get-FosUniFiProtectCameraSnapshot -CameraId $cameraId -OutFile ./snapshot.jpg
New-FosTOPdeskIncident -BriefDescription 'Printer on fire' -Caller @{ id = $personId }
Remove-FosTOPdeskIncidentAction -IncidentId $id -ActionId $actionId -Confirm:$false
Invoke-FosMerakiRequest -Get '/api/v1/organizations/123456/inventory/devices'
```

- **Parameters:** path placeholders are mandatory parameters (`-OrganizationId`). A New or Set has a parameter per
  property of the body. An object-valued property takes a hashtable or an object. Query parameters are the ones the spec
  declares, or OData's `-Select`, `-Expand`, `-Filter`, `-PageSize` and `-OrderBy` where the API is OData.
- **Uploads** take file paths, relative to the current location: a multipart file field by its name (`-File`), a body
  that is a file's bytes as `-InFile`. A body that is text as it is (a SQL query) is `-Body`, a string.
- **Downloads:** an answer that is a file (an image, a PDF) is written to `-OutFile` - a path, or a folder to write it
  into under the name the API suggests - and the file is output. Without `-OutFile`, the download itself is output:
  `Content` (the bytes), `ContentType`, `FileName`, and `SaveAsync(path)`.
- **`-WhatIf` and `-Confirm`** work on every cmdlet that changes something. Remove (and any DELETE) asks first;
  `-Confirm:$false` or `$ConfirmPreference = 'None'` skips that.
- **`-APIVersion`** calls another version than the one the cmdlet was generated from.
- **Errors:** a failed Get is a warning, so a pipeline of reads goes on. A failed New, Set or operation is a terminating
  error with the API's message. Throttling (429) and gateway timeouts (504) are retried, up to 10 times.

`Get-Help <cmdlet> -Full` has each cmdlet's description, its parameters and examples, from the spec.

## What they return

Answers are PowerShell objects made from the JSON. A list is written item by item, page by page.

By default the objects keep the API's property names. A module built with `"propertyNames": "PascalCase"` (Meraki,
TOPdesk, Cloudflare and UniFi in FosRest.Modules) gives them the typed models' names instead: `created_on` is
`CreatedOn`. Its cmdlets declare their output types, so tab completion offers properties before anything has run:

```powershell
(Get-FosTOPdeskIncident | Select-Object -First 1).Operator.<Tab>
```

The objects are still built from the JSON, so a property the spec doesn't describe is there, under the API's name.
Objects you send back, as `-Body` or as a hashtable parameter, go back under the API's names. Use
`ConvertTo-FosRestJson` rather than `ConvertTo-Json` to get the JSON as the API writes it.

## FosRest.Engine's own cmdlets

For an API without a generated module, or for calls the generated cmdlets don't cover:

| Cmdlet | |
|---|---|
| `Register-FosRestEngine` | Register an engine from parameters (the same fields as `product.json`'s engine), or an `EngineConfig`: `[FosRest.Engine.EngineConfig]::FromJson($json) \| Register-FosRestEngine`. |
| `Get-FosRestEngineConfig` | One engine's definition, or every registered engine's. |
| `Test-FosRestEngineRegistered` | Whether an engine is registered. |
| `Connect-FosRestSession` | Connect any engine, with every sign-in parameter: `-Engine Graph -AuthScheme OAuth2ClientCredentials ...`. |
| `Disconnect-FosRestSession` | End an engine's session. |
| `Get-FosRestSession` | The connected sessions, without secrets. |
| `Get-FosRestSessionAccessToken` | A session's current access token, refreshed if needed. |
| `Get-FosRestAccessToken` | A token without a session, for one-off calls. |
| `Invoke-FosRestRequest` | A request through an engine: `-Engine Graph -Get 'users'`. Pages, errors and retries as the engine says. |
| `New-FosRestUri` | A request URL as the engine builds it. |
| `Register-FosRestAuthPlugin` | A sign-in of your own, as script blocks, for engines with auth scheme `Custom`. |
| `ConvertTo-FosRestJson` | An object as JSON under the API's property names. |

```powershell
Register-FosRestEngine -Name Example -BaseUrl https://api.example.com -AuthScheme ApiKey -ItemsPaths data
Connect-FosRestSession -Engine Example -ApiKey $key
Invoke-FosRestRequest -Engine Example -Get 'widgets'
```
