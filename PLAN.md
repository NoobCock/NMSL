# NMSL Battlefield — Project Plan

Competitive platform ("Naked Men Strike Ledges Battlefield") for **Getting Over It with Bennett Foddy** (Steam AppID **240720**), in the style of third-party Counter-Strike ladder platforms: queue → match → auto-launch game → play → results → elo/divisions, plus a speedrun mode and a replay system.

## Environment facts (verified 2026-07-26)

| Fact | Value |
|---|---|
| Game version | 1.6 (Anjo2 speedrun modpack 2148 installed on top) |
| Engine | Unity **2020.3.25**, Mono, CLR 4.x (`mscorlib` 4.0) |
| Mod loader | **BepInEx 5.4.11** — working (chainloader completes, 4 plugins load) |
| Game path | `E:\SteamLibrary\steamapps\common\Getting Over It` |
| Input system | Rewired (`Rewired_Core.dll`) |
| Existing multiplayer | Anjo2 modpack MP 0.6.3 (`GOILauncher.Multiplayer.Client.dll`, Lidgren/LiteNetLib) — useful as reference for what to sync |
| Broken bits | Oxide install (`oxide\`, `Oxide.*.dll` in Managed) is dead weight; ~30 duplicate `Assembly-CSharp*` variants pollute `Managed` (BepInEx skips them with warnings) |
| Dev SDK | .NET 10 SDK (10.0.203) → desktop apps target `net10.0-windows` (WPF), mod targets `net472`, shared lib `netstandard2.0` |

## Components

```
┌──────────────────┐        ┌───────────────────────────────┐
│  NMSL.Client     │        │  NMSL.Server (WPF mgmt UI)    │
│  (player, WPF)   │◄──TCP──►  hosts NMSL.Server.Core       │
│  queue/elo/      │        │  ├ accounts + PBKDF2 auth     │
│  leaderboards/   │        │  ├ matchmaking + elo          │
│  replays         │        │  ├ match state machines       │
└───────┬──────────┘        │  ├ speedrun leaderboards      │
        │ writes session.ini│  ├ replay store (files)       │
        │ + steam launch    │  └ SQLite persistence         │
        ▼                   └───────────────▲───────────────┘
┌──────────────────┐                        │ TCP (same port,
│  Getting Over It │                        │  same binary protocol)
│  + NMSL.Mod      │◄───────────────────────┘
│  (BepInEx net472)│   hello/ready/countdown/pos-relay/
│  HUD, ghost,     │   finish/replay-upload
│  timer, recorder │
└──────────────────┘
```

All five projects live in one solution; **everything desktop is C# / WPF** as required.

| Project | Target | Role |
|---|---|---|
| `src/NMSL.Shared` | `netstandard2.0` | Binary protocol (framing + messages), DTOs, Elo + divisions, replay file format, session handshake file. Zero dependencies — consumed by mod (net472) and apps (net10). |
| `src/NMSL.Server.Core` | `net10.0` | All server logic, testable, UI-free. SQLite via `Microsoft.Data.Sqlite`. |
| `src/NMSL.Server` | `net10.0-windows` | WPF management UI hosting the core in-process (start/stop, dashboard, players, matches, log). |
| `src/NMSL.Client` | `net10.0-windows` | Player app: login, queue, accept-match, launch game, leaderboards, history, replays, settings. |
| `src/NMSL.Mod` | `net472` | BepInEx plugin: HUD, net client, timer, finish detection, opponent ghost, replay record/playback. |
| `tests/NMSL.Server.Tests` | `net10.0` | xUnit: elo, matchmaking, protocol roundtrip, match state machine, account auth. |
| `tools/NMSL.Recon` | `net10.0` | Mono.Cecil dumper for `Assembly-CSharp.dll` recon (dev tool only). |

## Key design decisions

- **Transport**: one TCP port (default **24555**), length-prefixed **binary** messages (`[int32 len][byte type][payload]`), hand-rolled `BinaryWriter/Reader` codec in Shared. No JSON/serializer dependencies → identical code runs inside Unity's Mono and .NET 10. Platform clients and game mods both connect to the same listener; a connection identifies itself as *platform* (Login) or *game* (GameHello + one-time token).
- **Game handshake**: on match found/speedrun start the client gets a one-time `gameToken`, writes `session.ini`, launches `steam://rungameid/240720`. The mod (file-watcher) picks it up, connects to the server, authenticates with the token. The game can stay open between matches — the mod re-reads the file when it changes. **The primary session file location is `<GameDir>\BepInEx\plugins\NMSLBattlefield\session.ini`** (with `%APPDATA%\NMSLBattlefield\session.ini` as secondary): verified in-process that the game cannot see user-profile files written by other processes on this machine, while game-folder I/O is always shared. The mod also forces `Application.runInBackground = true` — the stock game freezes its entire Update loop when unfocused, which would deadlock the handshake (the player is in the WPF client at that moment).
- **1v1 duel flow**: queue (elo window widens over time) → both accept (30 s) → launch → both `GameHello`+`GameReady` → 5 s countdown freeze → `Go` → live position relay (~20 Hz) renders opponent as translucent ghost → win = first `RunFinished`, or higher max-altitude at the time limit (default 30 min) → server adjudicates, applies elo, pushes results to game HUD and platform clients, stores replays.
- **Speedrun mode**: solo session token → timed run (timer starts at `Go`, ends at finish detection) → replay uploaded and required for leaderboard entry (it *is* the anticheat evidence) → PB/rank returned. Challenges (race a downloaded ghost) come after the core loop works.
- **Elo/divisions**: standard Elo, K=40 for first 10 duels then K=20, start 1000. Divisions themed on the mountain: Tutorial Tree → Paperboy Playground → Devil's Chimney → Furniture Land → Orange Hell → Bucket Jump → Ice Mountain → The Tower → Snake Pit → Outer Space.
- **Replays**: fixed 30 Hz frames of pot(x, y, rot) + hammer(x, y), gzip — ~1 MB per 30 min. Same format for speedrun evidence, duel records, and ghost playback.
- **Progress metric**: max altitude (y) reached, plus a coarse zone index — Getting Over It's height maps ~monotonically to progress; good enough for timeout adjudication and progress bars.

## Phases (simplest → hardest), each with a verification gate

| # | Phase | Verify by |
|---|---|---|
| 0 | Recon: Cecil-dump `Assembly-CSharp.dll` + the modpack's MP client dll; document player/pot/hammer classes, win trigger, scenes → `docs/GameRecon.md` | Report reviewed against dump output |
| 1 | Scaffold solution + author `NMSL.Shared` | `dotnet build` green |
| 2 | Server core + unit tests | `dotnet test` green |
| 3 | Server WPF UI | launch locally, start listener, see log/dashboard |
| 4 | Player client | two client instances vs local server: register, login, queue, match-found handshake — no game needed yet |
| 5 | Mod skeleton (loads, HUD, session watcher, connects+heartbeats) | build copies dll to `BepInEx\plugins`; **user (or I, with your go-ahead) Steam-launches once**; check `BepInEx\LogOutput.log` for our plugin; HUD visible needs your eyes |
| 6 | Game integration: transforms, timer, finish detection, countdown freeze | in-game test — needs you |
| 7 | Replay record/upload/ghost playback | record a short run, replay it in-game — needs you |
| 8 | Full duel E2E with live ghost | two Steam accounts/machines or one game + one headless fake client (I'll build a bot client that simulates a second player for testing) |
| 9 | Speedrun E2E + challenges | run → leaderboard → challenge ghost |
| 10 | Hardening: reconnect grace, replay plausibility anticheat, packaging, cleanup of Oxide + duplicate dlls (with your approval) | regression pass |

## Risks / notes

- **Modpack coexistence**: Anjo2's modpack has fly/teleport/savestate hotkeys — a competitive integrity problem. Short-term: replays make cheating visible; the mod also flags obvious anomalies (teleports, impossible velocity). Long-term option: a "clean profile" launch that disables modpack plugins for ranked matches.
- **Oxide**: confirmed dead (not even in the BepInEx chain). Removal is cleanup, not a fix — I won't delete anything in the game folder without your OK.
- **No TLS** on the TCP link initially (hobby-platform scope); tokens are one-time and short-lived. Can add TLS later if the server leaves LAN.
- **Trust model**: game client reports its own finish time; the replay upload is the audit trail. True server-side physics validation is out of scope.

## Protocol v2 backlog (gaps found during phase 1–5 implementation)

Deferred wire-contract changes, to be batched into one ProtocolInfo.Version bump:
- `MatchEnd` should carry elo delta / new elo so the in-game HUD can show rating changes.
- Session-resume token for reconnect grace (phase 10); today a game disconnect mid-match is instant forfeit.
- `SessionInfo` TTL/expiry so a stale `session.ini` from a crash doesn't trigger a dead-token connect.
- `ErrorMsg` correlation id; `SpeedrunResultAck` error-code field.
- Optional server broadcast/notice message type (admin UI has no broadcast today).
- `MatchFound` absolute accept deadline (client currently starts the countdown at receive time).
- Consider syncing Handle/Slider rotations in `PosUpdate`/`ReplayFrame` if the derived ghost arm pose looks bad in phase 8 (reference MP mod syncs 3 full transforms at 60 Hz; we send pot+hammer at 20 Hz).
- Server should always echo a client-reachable host in `MatchLaunch.ServerHost` (client currently substitutes its own connection host when blank/0.0.0.0).

## Current status (updated 2026-07-26)

- [x] Environment recon
- [x] Phase 0 — game recon (`docs/GameRecon.md`: player structure, win detection y≥470 in "Mian" + Scroller.Start Harmony confirm, zone table, ghost recipe, PauseInput freeze)
- [x] Phase 1 — scaffold + shared protocol (solution builds 0 warnings)
- [x] Phase 2 — server core (76/76 tests incl. socket E2E duel)
- [x] Phase 3 — server WPF management UI (boot-smoked)
- [x] Phase 4 — player WPF client (boot-smoked + harness: zero binding errors)
- [x] Phase 5 — mod skeleton (verified in real game: BepInEx loads `NMSL Battlefield 0.2.0`, runtime ticking; HUD visual check pending user)
- [x] Phase 6 — game integration. Verified live E2E in the real game: session pickup → GameHello → ready gating on scene "Mian" + player located → countdown with input freeze (`PauseInput(-1)`) → GO + timer → 1 Hz progress with correct zone transitions (Start→Tutorial Tree→Devil's Chimney→Paperboy Slide→Furniture Land→Orange Hell→Anvil Jump observed against live play) → abort-on-disconnect. Still needs a summit to verify: finish detection (y≥470 crossing + `Scroller.Start` postfix). Environment findings: the modpack shows a menu (player must click New Game/Continue before "Mian" loads — the AwaitingScene state handles this); game-local session file + forced `runInBackground` (see handshake section).
- [x] Phase 7 — replay record/upload/playback. Verified E2E: 30 Hz recording, gzip upload, leaderboard PB flow (`pb=True rank=1`), offline ghost playback via Practice sessions, client "Watch in game" flow. Ghost recipe (learned the hard way): clone must KEEP joints + kinematic rigidbodies (`PoseControl.LateUpdate` reads `HingeJoint2D.jointAngle`) with `interpolation = None` (an interpolating body renders behind its transform — the "floating ghost" bug); strip `OnlyColliders_*` scripts; exact hammer-tip placement via measured residual after arm-aim.
- [x] Phase 8 — 1v1 live ghost + full duel E2E. Two complete ranked duels ran end-to-end against a scripted opponent (`tools/DuelBot`): queue → accept → launch (menu auto-start) → spawn pin (per-frame rig pinning; one-shot teleport loses to the game's async save-restore) → countdown freeze → GO → 20 Hz position relay → interpolated live opponent ghost (3 s pose ring buffer; a 2-sample window stutters under TCP packet bursts) → finish → elo ±20 → personalized results + duel replay stored (both the winning FinishRun path and losing MatchEnd-finalize path implemented). Server accepts early GameReady during Launching (fast-loading side must not lose its ready).
- [x] Phase 9 — challenges + Protocol v2. Verified live E2E (2026-07-27): create → notify → accept → ghost replay download → session `challenge:<id>|<file>` → competitive ghost-race run (challenger's ghost on the run clock, target-time HUD) → finish → server adjudication → `CompletedBeaten` persisted, results pushed to game HUD + both platform clients. Server suite 89/89 incl. a socket E2E challenge round. v2 additions live: MatchEnd elo fields, MatchFound absolute accept deadline, SpeedrunResultAck error codes, ServerNotice broadcasts (admin UI button), session-file TTL. The live test incidentally produced a *teleported 16.27 s "run"* that reached the leaderboard — preserved as `tests/.../Fixtures/teleported-16s-run.nmslrpl`, now the anticheat's primary test fixture (alongside `legit-53s-run.nmslrpl`).
- [x] Phase 10 — hardening (except cleanup). 112/112 tests. Reconnect grace: mid-run disconnects (duel/speedrun/challenge) hold 30 s for token re-hello instead of instant forfeit/abort. ReplayValidator: TELEPORT_UP/TELEPORT_LATERAL/SUSTAINED_ASCENT/FROZEN_CLIMB, calibrated on real fixtures — key finding: the game's own async save-restore produces legit +100..197-unit snaps mid-replay, so the per-frame teleport threshold is 250 u and the 35 u/s sustained-ascent window is the fine net; flagged runs are stored as evidence, rejected in strict mode ("replay_flagged"), excluded from leaderboards, and never become challenge targets. Mod ranked guard (0.6.1, verified live both ways): BLOCKS sideways/custom-map/gameplay-mods/map-maker-fly; WARNS on teleport-availability (modpack default-on; usage is what gets flagged) and fastStart (neutralized by our freeze+pin+GO start control). Packaging: scripts/package.ps1 → versioned dist zip (Server/Client/Mod + INSTALL docs).
- [ ] Phase 10 cleanup — **awaiting explicit user approval**: delete dead Oxide install (oxide\, Oxide.*.dll in Managed) + ~30 duplicate Assembly-CSharp variants + stale packed-exe experiments from the game folder.

Test harnesses live in `tools/E2eSpeedrun` (solo speedrun loop) and `tools/DuelBot` (full duel with scripted opponent) — both host a real server and drive the real game via the session file; run them, then Steam-launch the game and read `BepInEx\LogOutput.log`.

## Enhancement roadmap (user-requested, post-phase-10)

Ordered roughly by dependency and payoff:

1. ~~**Bot opponents with difficulty tiers**~~ — DONE (2026-07-27, live-verified "Duel vs BOT Elite" E2E). Protocol v3 (`BotDuelRequest/Response`), server `BotLibrary` (anticheat-screened imports, auto-tiering Elite&lt;2min≤Expert&lt;5min≤Skilled&lt;12min≤Casual, tier elos 800/1200/1600/2000) + `BotPlayer` virtual channel (wire-indistinguishable duels, elo-neutral, `is_bot` match rows), admin Bot Library tab (multiselect import + per-file anticheat verdicts), client VS BOT panel. 139/139 tests. Harness: `tools/BotDuelE2E`.
2. ~~**Spectator replay viewer**~~ — DONE (0.7.0, live-verified): "spectate:<f1>;<f2>" sessions, up to 4 tinted ghosts on one master clock, free camera (CameraControl disabled-not-destroyed, state restored), POV lock/cycle, pause/seek/speed/restart, spectate HUD strip + legend. Client: SPECTATE per replay + SPECTATE DUEL (both sides) on history rows.
3. ~~**Replay editor/inspector**~~ — DONE (0.8.0, live-verified: overlay attached, 1606 trail segments built): "inspect:<file>" sessions add GL overlays on the spectate machinery — M recorded markers (exact file coords), B rigid-body points + legend, T pot/hammer trails, V velocity vectors; ,/. frame stepping, Home/End, inspector HUD card with raw frame values. Client INSPECT button.
4. ~~**Higher sync rates**~~ — DONE (Protocol v4): MatchRules.PosRateHz (20/60/120, clamp 10..120, 0=legacy 20) honored by the mod's send loop, the opponent-ghost delay buffer (max(50ms, 2.5/rate)), and BotPlayer streaming. Config: ServerConfig.DefaultRules.PosRateHz (admin-panel UI knob pending). Optional: a live 120 Hz duel smoke.
5. **True live multiplayer** — phases (a)+(b) DONE (2026-07-27, live-verified: 60 Hz room, collision ON, physical peer ghost shoving): Protocol v5 rooms (list/join/leave/roster/N-way peer fan-out on the lock-free path, GameMode.FreeRoam), mod 0.9.0 Roaming state (unceremonious: no freeze/timer/scoring; up to 8 tinted live peers with per-peer interpolation), client Rooms tab, rooms↔ranked mutual exclusion, 158/158 tests, `tools/RoomBot` harness. Phase (c) battleground modes (structured competitions inside rooms) remains. Tech debt: room collision rides the documented `WinCondition==1` FreeRoam convention — promote to a proper MatchRules field at the next protocol bump.
6. ~~**Admin management panel expansion**~~ — DONE (2026-07-27, 175/175 tests). Server.Core `AdminService` (all mutations audited, no UI SQL): rename (live ProfileUpdate push), password reset (PBKDF2 pipeline + kicks live sessions), account delete (queue/room/match cascade as aborted; history rows kept via tombstone `deleted:<id>` — row anonymized, not dropped, so joins survive and `:` makes the name unregisterable), ban with reason + duration (additive schema `players.ban_reason`/`ban_until_unix_ms`; timed bans auto-lift at login), replay delete/unflag/promote (delete guarded while a bot-library entry streams from the replay). New WPF tabs: Replays (all replays paged, player/mode/flagged filters, download/promote/unflag/delete), Settings (DefaultRules incl. 20/60/120 Hz dropdown, AnticheatStrict, ReconnectGraceSec — applied via a *fresh* MatchRules instance so in-flight matches keep theirs; live room add/edit/remove kicks members with a ServerNotice), Audit (own tab, not a Players pane — read-only, newest first, paged 200; written by AdminService + hub set-elo/ban/kick/broadcast + ban auto-lift). `server.ini` extended additively via Core `ServerIni` (legacy 2-key files still load; WPF `ServerSettings` retired). Room ids are now stable/never recycled (RoomManager add/remove/replace).
