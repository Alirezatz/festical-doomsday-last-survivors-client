# Release Notes — Version 4.4.0


## Connections

Bringing a large account list online, and keeping it online, now goes through
one queue. With many accounts (90 and more), Connect All used to take a long
time — one account after another, each waiting about ten idle seconds — and a
network drop brought the whole list back as one burst.

- **Connect All connects a few accounts at a time.** Up to five accounts may
  be connecting at once, each started after a random pause, instead of one
  after another. Turning Auto Connect ON uses the same pace for the accounts
  that are still offline. Advanced: the `DLS_CONNECT_CONCURRENCY`
  environment variable sets the number (1–32).
- **Every connect is shorter.** The world handshake now ends as soon as the
  server has been quiet for one second instead of waiting out its whole
  ten-second window, and the fixed two-second wait after it is gone. Against
  a mock server an account now comes online in about 2 seconds; before it
  took 10.
- **One connect cannot hang.** An attempt has 45 seconds in total. A slow or
  unreachable route can no longer hold the account — and its turn in the
  queue — for minutes; the console says why it failed.
- **A disconnect ends a connect that is still running**, at once. An account
  can no longer come online and be disconnected again right after because
  the window had already given up on it.
- **A dead connection is noticed.** A connected account that receives
  nothing for 60 seconds while its pings keep going out is treated as
  dropped. Before, a connection that died silently (after sleep, a VPN or a
  network switch) could stay "connected" for many minutes.
- **The game's edge is probed far less.** A route that was verified a moment
  ago is reused without a new probe, and accounts that need the same route at
  the same time share one lookup instead of each asking the DNS servers
  again.
- **A LoginServer route that fails during the login** (connection reset, no
  reply in time) now falls through to the next known route, the same as one
  that refuses the connection.
- **Closing the window is quick with many accounts**: every account is
  stopped at once instead of one after another.
- Fixed: Connect All did not lock the other account actions while it ran.
- Fixed: connecting an account that is already online is reported at once
  instead of leaving the card waiting until its timeout.

## Auto Connect

A new switch in the ☰ menu: **Auto Connect → ON / OFF**. It is **OFF by
default** and starts off again on every run (it is not saved).

While it is ON, every account is kept online:

- **Any disconnect is undone at once.** It does not matter why an account went
  offline — the server dropped it, the network blinked, it was disconnected by
  hand from the card or with Disconnect All — it is connected again right away.
- **Turning it ON connects the offline accounts** a few at a time, like
  Connect All, and from then on the backend reconnects each one by itself.
- **The card shows Connecting** during every attempt, and goes back to
  Connected when the login completes.
- **A failed attempt is retried** after about 3 seconds, then 6, 12 and 24,
  and then about every half minute until it works. Each wait is random
  between half and the full of that time, so accounts that went offline
  together do not retry in the same instant, again and again. The console
  shows the reason and when the next try is.
- **A rejected login waits longer.** When the LoginServer no longer accepts the
  saved session, the next try is 2½ to 5 minutes later and the console says to
  log in again (Direct Login) or record a new capture.

Turning it OFF returns to the normal behaviour: a disconnected account stays
offline until it is connected again by hand.

### To keep in mind

- With Auto Connect ON an account cannot be kept offline. Turn Auto Connect OFF
  first before replacing an account JSON or logging into an account elsewhere.
- **Auto Disconnect For Next Farm is paused while Auto Connect is ON.** The
  farm's idle disconnect would be undone immediately, so the account simply
  stays online and the farm keeps running. It works again as before once Auto
  Connect is turned off.
- The switch is for the whole account list, not per account.

## Shared Core, API Server, and developer packages

- **One shared Core library.** Protocol, TCP client, backend, models, catalogs
  and all 16 locale files now live in `src/FesticalDoomsday.Client.Core`
  (`net10.0`, no Avalonia or WPF dependency). The Avalonia client, WPF client,
  CLI and API Server all use this same Core. Backend logic is not duplicated.
- **Headless API Server.** `src/FesticalDoomsday.Server` is a standalone
  ASP.NET Core server with versioned `/api/v1` endpoints for the existing
  backend operations, a Server-Sent Events stream at `/api/v1/events`, recent
  events and logs, and OpenAPI at `/api/v1/openapi.json`.
- **Safe default configuration.** The Server reads `setting.json` next to the
  executable. On first start it creates the file with `Host: 127.0.0.1`,
  `Port: 5000` and an empty API key, and it never overwrites an existing file.
  A non-loopback host requires a non-empty API key. The key is never logged.
- **Server release archives.**
  `FesticalDoomsdayServer-{windows-x64,linux-x64,macos-x64,macos-arm64}.7z`
  each contain the single-file executable, the default `setting.json` and the
  `App Data/Il2CppDumper` runtime files.
- **Core for developers.** Every release includes
  `FesticalDoomsday.Client.Core-net10.0.zip` and
  `FesticalDoomsday.Client.Core-net10.0.nupkg` with the DLL, XML docs,
  dependencies, README and a C# example. The NuGet package has no Avalonia or
  WPF dependency.
- **16 languages preserved.** All 16 locale files contain the same 729 keys.
  196 malformed Persian placeholders were corrected from `{{N}` to `{N}`.
- **Fix: receive error during disconnect.** `GameClient.Recv` now reports a
  closed socket as `ServerClosedException` in all close paths.
- API and configuration details:
  https://github.com/Alirezatz/festical-doomsday-last-survivors-client/blob/main/docs/api-server.md

## Other

- Adding the Direct Login(IGG) section to the Update Client list
- Adding several popular languages ​​to the client
- The shared backend understands the new command `auto_connect_set` with
  `"enabled": true/false` and reports the change as an `auto_connect_state`
  event. The CLI help lists it.
- A `disconnect` command now also ends a `connect` that is still running for
  the same account; the aborted connect reports nothing.
- A `connection` event with `"connected": true` and
  `"already_connected": true` answers a `connect` for an account that is
  already online.

## Release assets

- Desktop clients: `FesticalDoomsdayClient-{windows-x64,linux-x64,macos-arm64,macos-x64}.7z`
- Windows WPF client: `FesticalDoomsdayClient.Wpf-windows-x64.7z`
- CLI: `FesticalDoomsdayClient.Cli-{windows-x64,linux-x64,macos-arm64,macos-x64}.7z`
- API Server: `FesticalDoomsdayServer-{windows-x64,linux-x64,macos-arm64,macos-x64}.7z`
- Core: `FesticalDoomsday.Client.Core-net10.0.zip` and `FesticalDoomsday.Client.Core-net10.0.nupkg`
