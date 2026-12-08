# Update Client

The apps' **Update Client** dialog (Avalonia and WPF) only requires the
original game-client folder. It locates `GameAssembly.dll` and
`*_Data/il2cpp_data/Metadata/global-metadata.dat`, detects the client
version, runs Il2CppDumper silently, and refreshes every version-dependent
structure the app consumes from that install. The game installation is
read-only. A restart is required afterwards: the runtime tables are loaded
once at startup.

## What gets refreshed

All files land in `%LocalAppData%\DlsResourceFarm\`, next to each other,
with a timestamped `.bak` kept for the tables that replace a previous copy.
Nothing is written if dumping, parsing, or validation fails.

| File | Source | Consumed by |
|---|---|---|
| `opcodes.json` | `Msgtype.MsgType` in `dump.cs` (~5,956 constants; the `KMsgBegin = 0` sentinel is excluded) | the runtime MsgType name table, replacing the compiled copy in `Backend/Opcodes.cs` |
| `protocol-layout.json` | every `Protomsg` message's `XxxFieldNumber` constants plus the `Protomsg` / `IGG.Game.Data.Cache.Bag` enums from the same `dump.cs` | protobuf field numbers and enum values, resolved through `ProtocolLayout` |
| `edge_servers.json` | `CatalogExtractors.ExtractEdgeServers` (`vn_server_edge`) | `EdgeRoute` |
| `buff_catalog.json` | `CatalogExtractors.ExtractBuffCatalog` | `BuffCatalog` |
| `item_catalog.json` | `CatalogExtractors.ExtractItemCatalog` | `ItemCatalog` |
| `city_growth_catalog.json` | `CatalogExtractors.ExtractCityGrowthCatalog` | `CityGrowthCatalog` |
| `alliance_tech_catalog.json` | `CatalogExtractors.ExtractAllianceTechCatalog` | `AllianceTechCatalog` |
| `farm_catalog.json` | `CatalogExtractors.ExtractFarmCatalog` (troops, heroes, nodes, castle/VIP limits, Refinery exp costs + seed ores, workshop-vehicle names) | `FarmCatalog` |
| `trading_post_levels.json` | `CatalogExtractors.ExtractTradingPostLevels` (`CityTradingpostLv`) | `TradingPostLevels` |
| `name_book.json` | `CatalogExtractors.ExtractNameBook` (`hero_name{id}` / `troop_name{id}` string keys) | `FarmNameBook` |
| `bounty_catalog.json` | `CatalogExtractors.ExtractBountyCatalog` (`ChickenParam` 17/18, activity 104053) | Bounty turntable constants in `Protocol` |

The catalogs are extracted **in-process** by the C# ports in
`Services/CatalogExtraction/` (AssetsTools.NET reads the same MonoBehaviour
tables UnityPy used to). No Python, no loose script files: a published
single-file build refreshes everything by itself. Extraction is
best-effort per catalog — a shape drift in one table reports itself failed
with the reason and the embedded snapshot keeps working, without failing
the opcode/layout update.

If the detected version already matches the active table but the layout
file or any catalog file is missing, the missing pieces are regenerated
instead of reporting "already up to date" forever.

## How a game renumbering is absorbed

* **Opcodes** — `Protocol.Pack` translates every compiled opcode constant
  to the installed client's numbering by `Msgtype.MsgType` name (all
  `ProtocolBindings` plus the startup-burst opcodes), and
  `Protocol.FrameReader` translates inbound wire opcodes back to the
  compiled constants. Downstream code keeps comparing compiled constants;
  a renumbering needs no rebuild.
* **Protobuf fields** — every builder/parser field number goes through
  `LayoutField(message, field, compiledDefault)`. `ProtocolLayoutRegistry`
  (`FollowedFields` / `FollowedEnums` / `ConnectionFields`) lists every
  (message, field) pair consumed this way; the update requires the names
  to still exist and follows any renumbering at runtime. The Alliance Fort
  player-resource claim registers its empty request and reply names, and the
  reply's repeated `Resources` and `ErrorCode` fields; each nested `Resource`
  field is validated as well.
* **Enums** — the hard-coded values (`BaseResType` subtypes,
  `MarchCommandTarget`, `GuildGiftType`, `TaskStatus`, `EntityType` kinds)
  resolve through `ProtocolLayout.Enum`.

If a bound MsgType name, a registered field, or a registered enum member
was *renamed or removed* by the game update, the update refuses to install
(`ProtocolBindingMismatch` / `ProtocolLayoutMismatch`) rather than letting
the client desynchronise silently.

## Known exceptions (not derivable from `dump.cs`)

* The entity-blob component framing inside `SyncEntitiesDataNotice`
  (component kind ids and the inner fields of kinds 1/9/15) is a custom
  binary format, not Protomsg layout; the payloads that *are* Protomsg
  (`PlayerShowInfo` profiles, `vector2d` coordinates) do follow the layout.
* `google.protobuf.Any` fields (1/2) are fixed by the protobuf spec.
* Two legacy `ErrorCode` fallback probes (old builds that carried the code
  at a different field) stay literal.
* Config-id constants that are identities, not layout (building type ids
  1031/1074, `DefaultGameId`, the 0x04B3 container header constants).
* Portraits: PNGs dropped into `portraits/<kind>/` under the runtime data
  folder override the embedded ones. Extracting sprites from the game's
  FairyGUI atlases is not automated; new heroes/troops without an icon keep
  the drawn fallback avatar.

## CLI

```powershell
dotnet run --project tools\FesticalDoomsday.Cli -- update-client --game-path "<game-folder>" --check
dotnet run --project tools\FesticalDoomsday.Cli -- update-client --game-path "<game-folder>" --dry-run
dotnet run --project tools\FesticalDoomsday.Cli -- update-client --game-path "<game-folder>" --dump "<existing-dump.cs>" --dry-run
```

`opcodes-update` remains accepted as an alias. `--check` performs version
detection only and exits non-zero when the client is out of date.
`--dry-run` performs the full dump and extraction, then prints the change
summary without writing runtime files (catalog refresh is skipped).
`--dump` skips Il2CppDumper and uses the supplied `dump.cs`.

## Il2CppDumper notes

Il2CppDumper **v6.7.46** (net6 build, kept in the repository as
`tools/Il2CppDumper-net6-v6.7.46.zip` and extracted under
`src/FesticalDoomsday.Client/App Data/Il2CppDumper`) ships loose in an
`App Data` folder next to the executable on every published build — no
download and no internet needed. Only when neither the bundled copy nor a
previously downloaded cache copy exists is the user asked whether the
official Windows release may be downloaded from GitHub; the download is
verified against pinned SHA-256 hashes before execution.

Dumper output goes to a unique `%TEMP%\FesticalDoomsday\il2cpp-dump-{guid}`
directory, never the game folder, and is removed after parsing. The
process runs hidden with redirected output, and the dialog shows progress
states while validating, detecting, dumping, extracting, and writing.

Version detection uses the release token in `globalgamemanagers`
(e.g. `1.63.0` for Unity `2022.3.62f2`) and falls back to the SHA-256 of
`global-metadata.dat` as the comparison fingerprint when no unambiguous
release version is present.

If Il2CppDumper reports `ERROR: Metadata file supplied is not valid metadata file.`
or `ERROR: Can't use auto mode to process file, try manual mode.`, stop and
verify that both game inputs came from the same install and update. These
errors can indicate mismatched files, an unsupported/obfuscated metadata
format, or a dumper incompatibility. Do not work around them by parsing
`global-metadata.dat` directly. The app displays a concise error without a
stack trace and does not write the runtime files.
