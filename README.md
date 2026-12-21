# Festical Doomsday Last Survivors Client

Unofficial multi-account manager for **Doomsday: Last Survivors** (Festical Doomsday). **Version 4.4.0**.

One window for all your accounts: connect them together, run alliance actions, automations and a shared log — with the game protocol, raw TCP client and edge routing written from scratch in C#.

> Unofficial community client — **not** made, endorsed or supported by IGG. Use at your own risk and only with throwaway accounts (see below).

## What's new in 4.4.0

- **Shared Core library and headless API Server** — protocol, TCP client, backend, models, catalogs and all 16 locales now live in Core. The new Server exposes the same backend over `/api/v1` with SSE events, OpenAPI and safe `setting.json` configuration.
- **Core downloads for developers** — every release includes `FesticalDoomsday.Client.Core-net10.0.zip` and `.nupkg`.
- **Faster, more reliable connections** — Connect All uses a paced queue, Auto Connect keeps accounts online, and dead connections are detected.
- **16 languages** — all locale files are in Core, with corrected Persian placeholders.

## Features

- **Two ways to log in** (details below): Direct IGG Login, or build an account from a Wireshark capture.
- **Multi-account dashboard** — account groups/alliance sidebar with filtering, per-account settings (gear dialog), custom names and server hosts, bulk Enable/Disable.
- **Alliance actions** — join/leave by TAG or exact `[TAG]Name` on all connected accounts; **Alliance Auto Help** with Human-like/Fast/Instant pacing.
- **Automations** — Auto Bounty (Battle Royale loop), **Auto Farm** (saved army lists, Start AutoFarm toggle), **Auto Refinery**, **GrowUP** (city upgrades + hero EXP feeding from bag manuals), **Transport Resource** (Trading Post), reward collection and alliance technology.
- **One shared backend & console** — flat memory usage, one log prefixed per account (Off/Normal/Debug), English/Persian UI, Windows (Avalonia + WPF) / Linux / macOS.

## Requirements

| Method | Needs |
| --- | --- |
| **Direct IGG Login** | Microsoft Edge **WebView2 Runtime** (Windows; the app prompts to install it if missing) |
| **Wireshark capture** | **Wireshark with TShark** (`tshark`) installed — keep **TShark** ticked in the installer (on Windows also Npcap). Only needed to *record* a capture; the client uses `tshark` to read it. |
| Building from source | .NET 10 SDK |

Published builds are self-contained single-file executables — nothing else to install.

## Download

From [Releases](https://github.com/Alirezatz/festical-doomsday-last-survivors-client/releases):

| Platform | Archive |
| --- | --- |
| Windows x64 | `FesticalDoomsdayClient-windows-x64.7z` (+ separate `...Wpf-windows-x64.7z`) |
| Linux x64 | `FesticalDoomsdayClient-linux-x64.7z` |
| macOS arm64 / x64 | `FesticalDoomsdayClient-macos-arm64.7z` / `FesticalDoomsdayClient-macos-x64.7z` |
| Headless API Server | `FesticalDoomsdayServer-{windows-x64,linux-x64,macos-arm64,macos-x64}.7z` (includes default `setting.json`) |
| Shared Core for developers | `FesticalDoomsday.Client.Core-net10.0.zip` and `FesticalDoomsday.Client.Core-net10.0.nupkg` |

Unpack and run the executable. CLI builds (`...Cli-...7z`) are also published.
The API Server reads its `setting.json` next to the executable — see [docs/api-server.md](docs/api-server.md).

## Logging in — two methods

### Method 1: Direct IGG Login (no Wireshark)

1. Click **Direct Login** (on an account card, or in the empty state when you have no accounts yet).
2. A WebView2 window opens the **official IGG login page** — enter your IGG **email and password** there and log in.
3. Pick the account ID you want to use; the client creates/refreshes the account JSON, remembers your email for next time, keeps cookies per account and can reuse the saved GPC session after a restart.

> Your password is only entered on IGG's own page inside the WebView; the client stores the resulting session (cookies/account JSON), not your password.

The IGG login settings this method uses (API endpoint, game family, request
signing key, GPC and SDK versions) are read from the installed game by
**Update Client** — run it after every game update, the same as for the
opcode table. See [docs/update-client.md](docs/update-client.md).

### Method 2: Build from a Wireshark capture

1. Install Wireshark (keep **TShark** ticked). Start capturing on the interface your game traffic uses (Wi-Fi/Ethernet/VPN adapter).
2. Launch the game, log in, and wait until the **main map is fully loaded** — then exit the game. Don't stop the capture early; the full login handshake must be recorded.
3. Stop the capture and save it as `.pcapng`/`.pcap`.
4. In the client click **Build from capture** (`Ctrl+B`) and select the file — it writes the account JSON next to the capture and adds it automatically. Existing JSON files can be added with **Add JSON files** (`Ctrl+O`).

## ⚠️ Important

- **Use throwaway accounts only.** Account JSONs contain **live session credentials** — whoever holds the file holds the session. Automation can get accounts flagged or banned.
- **30-day validity:** a login/account file stays valid for ~30 days — keep using the same file, no need to rebuild every session.
- **Single session:** logging into the same account from another device (or the normal game) invalidates the saved session. If that happens, just log in again (Direct Login) or record a new capture.
- Never commit or share your account JSON files (they are git-ignored by default).

## Daily use

1. **Connect** — *Connect All* / *Disconnect All*, or per-account buttons on each card. The account list (only file paths) is remembered between runs.
2. **Alliance** — type a TAG (or exact `[TAG]Name`), then **Join**/**Leave**; both confirm first. Auto Help runs by itself once all accounts are connected.
3. **Automations** — toolbar toggles: Auto Bounty, Auto Refinery, Start AutoFarm, Help Speed. GrowUP and Transport Resource live on each account card; per-account settings (Help Speed, Bounty, Refinery, AutoFarm plans) persist per account.
4. **Custom server** — type a host/IP and enable *Use Custom Server* for new connections without editing files.
5. **Console** — one shared log; the log-level button cycles Off/Normal/Debug. Shortcuts: `Ctrl+O` add JSON, `Ctrl+B` build from capture, `Ctrl+L` clear console.

## Build from source

```bash
git clone https://github.com/Alirezatz/festical-doomsday-last-survivors-client.git
cd festical-doomsday-last-survivors-client
dotnet run --project ./src/FesticalDoomsday.Client/FesticalDoomsday.Client.csproj   # run
dotnet build ./FesticalDoomsdayClient.sln --configuration Release                   # build all
dotnet run --project ./tools/FesticalDoomsday.Cli/FesticalDoomsday.Cli.csproj -- --help  # CLI (JSON lines on stdin/stdout)
dotnet run --project ./src/FesticalDoomsday.Server/FesticalDoomsday.Server.csproj  # headless API server
dotnet pack ./src/FesticalDoomsday.Client.Core/FesticalDoomsday.Client.Core.csproj --configuration Release  # Core NuGet package
```

Project layout: `src/FesticalDoomsday.Client.Core` (shared protocol, TCP client, backend, models, catalogs — no UI framework), Avalonia frontend, WPF frontend, `tools/FesticalDoomsday.Cli`, and `src/FesticalDoomsday.Server` (ASP.NET Core headless API). See [docs/api-server.md](docs/api-server.md) for the API and configuration.

Stack: C# · .NET 10 · Avalonia · WPF · `System.Text.Json`. Tagged `v*` pushes build the release archives automatically (`.github/workflows/release.yml`).

## How it works

The client speaks the game's own protocol (`[len][opcode][protobuf]`) over raw TCP, written from scratch — no third-party game library. On connect it sends a fresh LoginServer request from the account JSON, resolves the live GameServer/edge address (`vn_server_edge` table, DNS with public DoH/UDP fallback, TCP probing), so stale IPs in old files don't break connections. Capture decoding reassembles TCP streams (via `tshark`) and rebuilds the account file from the LoginServer/GameServer handshake.

## Security & privacy

Nothing is uploaded — no telemetry, analytics or update server; captures and account files never leave your machine. Tokens are never printed to the console, and the account list stores only file paths.

## Troubleshooting

- **`tshark not found`** — re-run the Wireshark installer → *Modify* → tick **TShark** (not needed for Direct Login).
- **Capture extraction error** — wrong interface, or recording stopped before the main map loaded. Re-record the full login.
- **Connects then immediately disconnects** — session expired or invalidated by a login elsewhere; log in again (Direct Login) or build a new JSON from a fresh capture.
- **Connection timeout** — try another network, or set a custom server host.

## Disclaimer & terms

Independent, unofficial, community-made software, provided **as is** without warranty. Not affiliated with IGG or its studios; game names/assets belong to their owners. The authors are not liable for bans, lost items or any damage from using it — you are responsible for complying with the game's terms and applicable law. **Use throwaway accounts.**

## Community & support

Questions, setup help and release news in our Telegram group: **https://t.me/DoomsdayFTGroup** (also in the client's footer → *Community*).

Free and open source, maintained in spare time. Donations welcome:

| Network | Address |
| --- | --- |
| USDT (TRC20) | `TYVUbUzjy6wkmqArA9fsFwz4qhRbJNErws` |
| BTC | `bc1q4q93d288fsh8ukp5v6ekrcytz3jwlmcvvv3f7n` |
| Ethereum (ERC20) | `0x4860Caf80CD15e17624A63eE169332EA7306FEeb` |

**Made by the community, for the community.**
