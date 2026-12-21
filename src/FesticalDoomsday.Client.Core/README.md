# FesticalDoomsday.Client.Core

Shared .NET 10 class library for the Festical Doomsday Last Survivors Client.
It contains the game protocol, the raw TCP client, the shared backend that runs
every account, account/catalog services and the update-client services.

The library has no Avalonia or WPF dependency. It is used in-process by the
Avalonia desktop client, the WPF desktop client, the standalone CLI and the
standalone headless API Server.

## Target framework

`net10.0`

## Dependencies

- `AssetsTools.NET` 3.0.6 — in-process catalog extraction from game bundles.

## Runtime support files

`App Data/Il2CppDumper/` ships next to the host executable. It is only needed
by `update-client` (opcode, protocol-layout and catalog refresh). The embedded
JSON catalogs and locale files are inside the DLL itself.

## Quick start

```csharp
using FesticalDoomsday.Client.Backend;
using FesticalDoomsday.Client.Models;
using FesticalDoomsday.Client.Services;

// Inspect an account file without connecting.
AccountStore.Validate(@"C:\accounts\account.json");
var account = new AccountSession(@"C:\accounts\account.json");

// Start the shared backend and send its JSON command model.
using var bridge = new BackendBridge(element => Console.WriteLine(element.GetRawText()));
bridge.Start();
bridge.Send(new { action = "connect", account = account.CapturePath });
bridge.Send(new { action = "account_stats", account = account.CapturePath });
```

See the integration example in the release ZIP for a complete console program.

## Public API notes

The public API includes `BackendService`, `BackendBridge`, the models under
`FesticalDoomsday.Client.Models`, the catalog/account services under
`FesticalDoomsday.Client.Services`, and the protocol/update types. Internal
helpers and `InternalsVisibleTo` members are implementation details and are not
supported for external use.

Account JSON files contain live session credentials. Do not log, commit or
share them.
