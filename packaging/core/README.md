# FesticalDoomsday.Client.Core — Developer Distribution

Version **4.4.0** · Target framework **net10.0** · No Avalonia or WPF dependency.

This archive contains the shared Festical Doomsday Last Survivors Client Core library:

- `lib/net10.0/FesticalDoomsday.Client.Core.dll` — the library
- `lib/net10.0/FesticalDoomsday.Client.Core.xml` — XML documentation
- `DEPENDENCIES.md` — NuGet dependency list
- `example/` — a small C# console example that references this DLL

## Using the DLL directly

1. Extract the archive.
2. Reference `lib/net10.0/FesticalDoomsday.Client.Core.dll` from your .NET 10 project.
3. Add the required NuGet dependency:

```bash
dotnet add package AssetsTools.NET --version 3.0.6
```

The dependency is only needed for the in-process catalog extraction used by
`update-client`. The NuGet package (`FesticalDoomsday.Client.Core`) declares it
automatically.

The example project shows a direct DLL reference:

```bash
cd example
dotnet run
```

## Using the NuGet package

If the release includes `FesticalDoomsday.Client.Core-net10.0.nupkg`:

```bash
dotnet add package FesticalDoomsday.Client.Core --version 4.4.0 --source ./path/to/release-folder
```

## What is supported

The public API includes:

- `BackendService` and `BackendBridge` (`FesticalDoomsday.Client.Services`)
- Protocol/TCP client and account automation backend (`FesticalDoomsday.Client.Backend`)
- Models such as `AccountSession`, `AutoFarmSettings`, `AutoFarmPlanPayload`, `ConsoleEntry` (`FesticalDoomsday.Client.Models`)
- Account, catalog, localization and update services (`FesticalDoomsday.Client.Services`, `FesticalDoomsday.Client.Updates`)

Internal types and `InternalsVisibleTo` members are implementation details and
are not supported for external consumption.

## Embedded assets

The DLL embeds its JSON catalogs, the edge-server table and all locale files.
They are read through the public services (`Localizer`, `ItemCatalog`,
`FarmCatalog`, `BuffCatalog`, `BountyCatalog`, `AllianceTechCatalog`, protocol
catalogs, etc.) — you do not need to copy JSON files manually.

## Runtime support files

`App Data/Il2CppDumper/` is not inside the DLL. If your application uses the
Update Client flow (`OpcodesUpdateService` and `Il2CppDumperRunner`), copy that
folder next to your executable. The desktop clients, CLI and API Server release
archives already include it.

## Security

Account JSON files contain live session credentials. Do not log, commit, embed
or share them. The backend never prints tokens to its event stream.
