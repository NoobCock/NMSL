# NMSL Battlefield — Installation Guide

How to set up the three parts of the platform: the **server** (one machine hosts it), the **client** (every player runs it), and the **in-game mod** (every player installs it into Getting Over It).

All three ship together in one package: run `scripts\package.ps1` (or unzip a released `NMSLBattlefield-<version>.zip`) to get a folder with `Server\`, `Client\`, and `Mod\` inside.

## Prerequisites

| Component | Requirement |
|---|---|
| Server & Client apps | Windows x64 with the **.NET 10 Desktop Runtime** ([download](https://dotnet.microsoft.com/download/dotnet/10.0) — pick ".NET Desktop Runtime", x64). Both apps are framework-dependent WPF apps; if the runtime is missing, launching the exe shows a prompt with the correct download link. |
| In-game mod | **Getting Over It with Bennett Foddy 1.6** (Steam AppID 240720). **Vanilla installs are fine** — NMSL.Client can install BepInEx 5.4.x and the NMSL plugin automatically. |

The client and server can run on the same machine (use server address `127.0.0.1`) or across a LAN.

## 1. Server setup (one host)

1. Copy the `Server\` folder anywhere on the host machine and run `NMSL.Server.exe`.
2. Press **Start** in the management UI to open the listener (default port **24555**, TCP).
3. If players connect from other machines, allow inbound TCP 24555 through Windows Firewall (an elevated prompt may appear on first start) and, across the internet, forward the port on your router.
4. Accounts, ratings, leaderboards, and replays persist in the server's SQLite database and replay store — back up the server folder's data files to keep them.

Both platform clients and in-game mods connect to this single port with the same binary protocol.

## 2. Client setup (every player)

1. Copy the `Client\` folder anywhere and run `NMSL.Client.exe`.
2. In **Settings**, enter:
   - **Server address / port** — the host running NMSL.Server (port 24555 unless changed).
   - **Game path** — your Getting Over It install folder, e.g. `E:\SteamLibrary\steamapps\common\Getting Over It` (the folder that contains `GettingOverIt.exe`).
3. Click **INSTALL / UPDATE MOD** (or **Save** — save also deploys when the path is valid). On a **vanilla** game this installs BepInEx 5.4.x plus the NMSL plugin; on an existing modded install it only fills in missing loader files and refreshes the NMSL DLLs.
4. The hint under the game path turns **green** when BepInEx + the plugin are ready. Queuing a match also auto-deploys before launch if anything is missing.

The client looks for plugin DLLs in `Client\Mod\` (shipped in the package) and for an offline BepInEx tree in `Client\BepInExPack\`. If the pack is absent, the first install downloads BepInEx from the official GitHub release (cached under `%APPDATA%\NMSLBattlefield\Client\cache`).

## 3. Mod install (automatic — preferred)

No manual copy is required when you use NMSL.Client as above. After deploy you should see:

- `<game>\winhttp.dll` + `doorstop_config.ini` (Unity doorstop)
- `<game>\BepInEx\core\BepInEx.Preloader.dll`
- `<game>\BepInEx\plugins\NMSLBattlefield\NMSL.Mod.dll` + `NMSL.Shared.Game.dll`

Launch the game once and check `<game>\BepInEx\LogOutput.log` for a `NMSL Battlefield` load line; the HUD overlay appears in the top-left corner in game (configurable via BepInEx config `com.nmsl.battlefield.cfg`).

The mod is idle until the client writes a session file — it does not change normal solo play.

### Manual install (optional)

If you prefer not to use the client deploy button: install BepInEx 5.4.x yourself, then copy **both** `NMSL.Mod.dll` and `NMSL.Shared.Game.dll` from the package's `Mod\` folder into `<game>\BepInEx\plugins\NMSLBattlefield`.

## 4. Quickstart (first session)

1. Start **NMSL.Server** on the host and press Start.
2. In **NMSL.Client**: **Register** a new account (username + password), then log in.
3. Pick a mode:
   - **Ranked duel** — open **Play** and queue. When a match is found, both players accept within 30 s; the game launches via Steam (the game window is pulled to the front), the mod auto-starts a **fresh New Game**. You enter a **warmup free-roam** (no freeze, no recording) while waiting for the opponent to load — you can climb freely and see their ghost. When **everyone is loaded**, the server force-resets both pots to spawn, runs the countdown, then GO starts the scored run and replay recording. **Best finish time wins** (not merely first across the line): the first player to summit becomes a **spectator** of the opponent until they finish or the session cap ends. Session caps shrink by division (30 min below 1200 Elo down to 5 min at Blastbolt). **Ctrl+R** soft-resets your attempt without resetting the session clock. Elo and division update on the results screen. **Hold Tab** for the in-game player tablist (avatars, division, Elo, delay). **Chat**: press **Y** when connected (Enter sends, Esc cancels; toasts fade; no IMGUI focus steal — T / Ctrl+M / Ctrl+R stay free for the game/modpack). Server admins can broadcast from the server UI (`SERVER:` toasts).
   - **Speedrun** — start a speedrun session from **Play**; the same division time cap applies. The attempt timer runs from GO; Ctrl+R restarts an attempt. The replay uploads automatically and is required for the leaderboard entry; your PB and rank come back immediately.
   - **Challenge** — from **Challenges**, pick a leaderboard entry and race that player's recorded ghost in game; the result is reported back to the server.
4. The mod auto-starts New Game from the title menu when a session is waiting (vanilla and modpack installs). See the **Divisions** tab in the client for the full ladder bands and time caps.
5. Replays of your runs and duels can be re-watched any time from the **Replays** tab ("Watch in game").

## Troubleshooting

- **Client cannot connect** — check the server is started (log shows the listener port) and TCP 24555 is reachable (`Test-NetConnection <host> -Port 24555`).
- **Game launches but the match never starts** — Settings → INSTALL / UPDATE MOD, confirm the game path (green hint), then check `BepInEx\LogOutput.log` for the plugin and `session.ini` pickup.
- **Install / update mod fails to download BepInEx** — place an extracted BepInEx 5.4.x pack in `Client\BepInExPack\` (or ship `BepInEx_win_x64_5.4.23.2.zip` next to the client) and retry offline.
- **Ranked run invalidated** — sideways mode, custom maps, gameplay mods, and map-maker fly **block** ranked arming; actual fly/teleport use is flagged by server-side replay anticheat. **fastStart is allowed** (start animation already counts in total time).
- **Server crashed / no UI log** — check `<Server>\data\logs\server-yyyy-MM-dd.log` next to `NMSL.Server.exe` (also printed in the server window on startup).
