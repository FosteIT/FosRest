# Signing in

An engine's `authScheme` says how it gets a credential, and `otherAuthSchemes` adds more ways. A generated
`Connect-Fos<Engine>` takes only what those need, and the .NET client takes the same settings as `ConnectOptions`.
`Connect-FosRestSession -Engine <name>` takes every parameter, for any engine.

## The schemes

| Scheme | For | `Connect` takes | `ConnectOptions` |
|---|---|---|---|
| `None` | APIs without sign-in | nothing | nothing |
| `ApiKey` | a key sent with every request | `-ApiKey` | `ApiKey` |
| `Basic` | a user name and password with every request | `-Credential` | `Username`, `Password` |
| `OAuth2ClientCredentials` | an app signing in as itself | `-ClientId -ClientSecret`, `-TenantId` when the token URL has `{TenantId}`, optional `-Scope` | `ClientId`, `ClientSecret`, `TenantId`, `Scope` |
| `OAuth2Password` | an API user's name and password for a token (FortiCloud) | `-Credential`, and `-ClientId` unless the engine has a `defaultClientId` | `Username`, `Password`, `ClientId` |
| `JsonRpcLogin` | a JSON-RPC API's own login (FortiManager) | `-Credential` | `Username`, `Password` |
| `OAuth2Interactive` | a person signing in, in the browser | see below | `ClientId`, `TenantId` |
| `OAuth2DeviceCode` | a person signing in with a code on another device | see below | `ClientId`, `TenantId` |
| `OAuth2RefreshToken` | a refresh token you already have | see below | `RefreshToken`, `ClientId` |
| `Custom` | anything else, through an auth plugin | `-AuthPluginName`, `-PluginParams` | `AuthPluginName`, `PluginParameters` |

Where the credential goes on each request is the engine's: a header (`authHeaderName`, `authHeaderValueTemplate`) or
the query string (`authLocation: Query`). See the [product.json reference](product-json.md#sign-in).

`-ClientSecret` is a `SecureString`. `-Credential` asks for the password when you give only a name:
`Connect-FosTOPdesk -BaseUrl ... -Credential api-user`.

## Hosts and tenants

- **A placeholder host** (`"baseUrl": "https://{topdesk_host}"`): every session names its own. `Connect` has a
  mandatory `-BaseUrl` and an optional `-SkipCertificateCheck`, for a device on a self-signed certificate. Skipping the
  check is for that session only.
- **A fixed host** (`https://api.meraki.com`): `Connect` has no `-BaseUrl`. To use another host for the engine, such as a
  regional one, connect with `Connect-FosRestSession -Engine Meraki -BaseUrl https://api.meraki.cn -ApiKey $key`.
- **`{TenantId}` and `{Environment}` in the base URL** (Business Central's
  `https://api.businesscentral.dynamics.com/v2.0/{TenantId}/{Environment}/api`): `Connect` has `-TenantId` and
  `-Environment` to fill them.

## Several ways to sign in

An engine's `otherAuthSchemes` are parameter sets beside its `authScheme`, told apart by their parameters.
FortiManager has `"authScheme": "JsonRpcLogin"` and `"otherAuthSchemes": ["ApiKey", "OAuth2Password"]`:

```powershell
Connect-FosFortiManager -BaseUrl https://fmg.example.com -Credential admin               # its own login
Connect-FosFortiManager -BaseUrl https://fmg.example.com -ApiKey $key                    # an API key
Connect-FosFortiManager -BaseUrl https://acme.eu.fortimanager.forticloud.com -Credential $apiId -ClientId $clientId   # FortiCloud
```

Two schemes that would take the same parameters can't be told apart, and the build fails with a message saying so.

## Microsoft APIs

An engine whose token URL is Microsoft's identity platform (`login.microsoftonline.com`) and whose scheme is a person's
sign-in gets a `Connect` with four parameter sets, like `Connect-MgGraph`:

```powershell
Connect-FosGraph                                         # a person, in the browser (the default)
Connect-FosGraph -UseDeviceCode                          # a person, with a code: over SSH or with no browser
Connect-FosGraph -TenantId contoso.onmicrosoft.com -ClientId $appId -ClientSecret $secret   # an app, unattended
Connect-FosGraph -RefreshToken $token                    # a refresh token you already have
```

- **The browser sign-in** is an authorization code with PKCE, redirected to a listener on `http://localhost:<port>`. It
  falls back to a device code over SSH or with no display.
- **Without `-TenantId`**, a person signs in to their own tenant, through Microsoft's `organizations` endpoint, and the
  token's tenant fills `{TenantId}`.
- **Without `-ClientId`**, a person signs in as the engine's `appRegistration`, or else its `defaultClientId`.
  - An `appRegistration` is found or made in the tenant through Microsoft Graph: a public client with an
    `http://localhost` redirect, the API's delegated scope, and consent for the tenant. Its client ID is remembered per
    tenant in `%LOCALAPPDATA%/FosRest/app-registrations.json`.
  - A `defaultClientId` is one of Microsoft's own apps every tenant has: the Graph engine uses Microsoft Graph Command Line
    Tools, the Azure engine Azure PowerShell.
- **`-Scope`** asks for other permissions than the engine's default (the API's `.default`: whatever has been consented).

Other engines whose scheme is a person's sign-in (`OAuth2Interactive`, `OAuth2DeviceCode`, `OAuth2RefreshToken`) get
`Connect-FosRestSession`'s full set of parameters.

## Remembered sign-ins

A person's sign-in asks for `offline_access`, and its refresh token is kept in `%LOCALAPPDATA%/FosRest/sign-ins.dat`:
encrypted with DPAPI on Windows, readable only by you elsewhere. A new PowerShell session then connects without anyone
signing in again, until you disconnect. Disconnecting forgets the sign-in.

Apps using dependency injection remember nothing, and never start a person's sign-in. See
[Using a generated .NET client](dotnet.md#dependency-injection).

## Sessions

- A session is per engine, and shared by every module, runspace and client in the process that uses the same context.
- OAuth2 tokens are refreshed shortly before they expire: with the refresh token when there is one, or by signing in
  again (client credentials, `OAuth2Password` without a refresh token).
- `Get-FosRestSession` lists the sessions, without secrets. `Disconnect-Fos<Engine>` ends one. For `JsonRpcLogin`,
  disconnecting also logs out on the device.

## Custom sign-in

For an API whose sign-in none of the schemes fit, register an auth plugin and give the engine `"authScheme": "Custom"`:

```powershell
Register-FosRestAuthPlugin -Name Example.Login -Login { ... } -Refresh { ... } -Logout { ... }
Connect-FosRestSession -Engine Example -AuthPluginName Example.Login -PluginParams @{ Account = 'x' }
```

`-Login` gets `-PluginParams` and returns `@{ AccessToken = ...; ExpiresOn = <UTC datetime>; State = ... }`.
`-Refresh` gets the last `State` and is called within 60 seconds of expiry; `-Logout` gets it on disconnect. Both are
optional. Name plugins `Engine.Plugin`: modules share one registry.
