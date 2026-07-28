# NMSL Battlefield

**N**aked **M**en **S**trike **L**edges Battlefield — a competitive ladder + speedrun platform for *Getting Over It with Bennett Foddy*, with a matchmaking server, WPF desktop apps, and a BepInEx in-game mod.

See [PLAN.md](PLAN.md) for architecture and roadmap, and `docs/GameRecon.md` for game-internals notes.

## Layout

- `src/NMSL.Shared` — protocol, DTOs, elo, replay format (netstandard2.0)
- `src/NMSL.Server.Core` — server logic + SQLite (net10.0)
- `src/NMSL.Server` — WPF management UI hosting the server
- `src/NMSL.Client` — WPF player client (queue, elo, leaderboards, replays)
- `src/NMSL.Mod` — BepInEx 5 plugin (net472) for Getting Over It 1.6 / Unity 2020.3
- `tests/NMSL.Server.Tests` — xUnit tests
- `tools/NMSL.Recon` — Mono.Cecil assembly dumper (dev tool)
- `tools/E2eSpeedrun`, `tools/DuelBot`, `tools/ChallengeBot` — E2E harnesses: each hosts a real server and drives the real game via the session file (solo speedrun loop / full duel with a scripted opponent / challenge ghost-race). Run one, Steam-launch the game, then read `BepInEx\LogOutput.log`.

## Build

```
dotnet build NMSL.slnx
```

Building `NMSL.Mod` references BepInEx/Unity assemblies from the game folder (override with `-p:GameDir=...`) and copies the plugin into `BepInEx\plugins\NMSLBattlefield` automatically (pass `-p:SkipDeploy=true` to skip the copy).

## Package

```
powershell -ExecutionPolicy Bypass -File scripts\package.ps1
```

Builds Release and produces `dist\NMSLBattlefield-<version>\` (`Server\` + `Client\` framework-dependent win-x64 publishes, `Mod\` with the two plugin DLLs and an INSTALL.txt) plus `dist\NMSLBattlefield-<version>.zip`. The version comes from `PluginVersion` in `src\NMSL.Mod\NmslPlugin.cs`; the mod is built with `SkipDeploy=true` so packaging never touches the live game folder. End-user setup instructions live in [docs/INSTALL.md](docs/INSTALL.md).
