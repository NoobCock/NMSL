# NMSL Battlefield — Roadmap v2

Phases 0–8 are done and E2E-verified (see [PLAN.md](PLAN.md)). This file tracks what remains and how each
requested feature will actually be built. **Working agreement: pick the next unchecked item, implement,
verify, tick it off. Never restart a checked item.**

## Legend
`[ ]` todo `[~]` in progress `[x]` done+verified

---

## A. Protocol v2 — the keystone (everything below depends on it)

The current wire contract is strictly 1v1/solo. Rooms, N players, tick rates and admin ops all need it widened.
One batched breaking change, `ProtocolInfo.Version` 1 → 2.

- [ ] **A1. Room/session model**: replace the implicit "two sides" with `RoomId` + `PlayerSlot` (byte). `PosUpdate`
      gains a slot; server relays to all other slots (`PeerPos` carries the slot). Duel = a room of 2, free-roam =
      a room of N, battleground = a room of N with collision flags.
- [ ] **A2. Tick-rate negotiation**: `RoomConfig{SendHz, PhysicsHz, CollisionMode, Ranked}`. Server advertises,
      mod obeys. Verify the game's real `Time.fixedDeltaTime` at runtime first (user reports 120 Hz — log it).
- [ ] **A3. Deferred v1 backlog** (already listed in PLAN.md): elo delta in `MatchEnd`, reconnect/resume token,
      session TTL, `ErrorMsg` correlation id, `SpeedrunResultAck` error code, server broadcast/notice,
      absolute accept deadline, server echoing a client-reachable host.
- [ ] **A4. Admin ops**: authenticated admin channel — list/modify accounts, replays, bot pool; force-end match;
      broadcast; kick/ban with reason.
- [ ] **A5. Challenges**: `ChallengeRequest/Response/Cancel` + notification push.
- [ ] **A6. Replay format v2**: N tracks (one per player slot) + per-track metadata, so multi-player rooms and the
      spectator viewer work off one file. v1 files must still load (version byte already present).

## B. Finish the pre-planned phases

- [ ] **B1. Phase 9 — challenges**: challenge a named player to beat a time; their client gets a notification;
      accepting starts a speedrun session racing the challenger's ghost; result reported to both.
- [ ] **B2. Phase 10 — reconnect grace**: game disconnect mid-duel no longer instant-forfeits; 60 s window using
      the A3 resume token, HUD shows "opponent reconnecting…".
- [ ] **B3. Phase 10 — replay plausibility anticheat**: server-side scan of uploaded replays for teleports
      (position discontinuity), impossible velocity, and finish-without-approach; flag rather than auto-reject,
      surface in the admin panel. Ranked must also enforce default map/mode (no sideways, no fastStart).
- [ ] **B4. Phase 10 — packaging**: one zip per component (server, client, mod) + installer script; mod ships with
      its own BepInEx plugin folder layout.
- [ ] **B5. Phase 10 — game-folder cleanup** (needs user approval before deleting anything): dead `oxide\` install,
      duplicate `Assembly-CSharp*` variants in `Managed` that BepInEx warns about.

## C. Real deployment (VPS 103.236.87.213)

- [ ] **C1. Deployment kit**: `deploy/` with a self-contained published server build, `bootstrap.ps1`
      (creates service via `sc.exe`/Task Scheduler, opens the firewall port, sets `AdvertisedHost` to the public IP),
      `README-DEPLOY.md`. The user runs it on the VPS — I never handle the credentials.
- [ ] **C2. Remote verification**: from this machine, connect a real client to `103.236.87.213:24555`, register,
      queue, and run the full duel handshake over the internet. Measure RTT and confirm the mod's session file
      points at the public host.
- [ ] **C3. Internet-grade netcode**: latency compensation for the ghost (adaptive delay from measured RTT instead
      of the fixed 150 ms), packet-size trimming, and a reconnect path that survives a 5 s network blip.

## D. New capabilities (user requests)

- [ ] **D1. Solid opponents (togglable collision)** — *ships first, cheap*: the opponent ghost keeps its colliders and
      stays kinematic, so it pushes the local dynamic player. Asymmetric by construction (each client is pushed by
      the other's puppet) but immediately fun; `CollisionMode = Off | Solid` per room. Ranked defaults to Off.
- [ ] **D2. Free roam** — CS-deathmatch-style: join a persistent room on a server, everyone sees everyone, no
      ranking, join/leave any time. Needs A1 rooms. Client gets a "Server browser" tab.
- [ ] **D3. Battleground (true shared physics)** — the hard one. Host-authoritative: one client simulates every
      player's bodies and broadcasts state; guests send input (mouse aim vector) and render the host's authority
      with local prediction on their own pot. Chosen over lockstep (GOI's continuous mouse input makes input-delay
      lockstep feel awful) and over server-side physics (would require a headless Unity sim). Gated behind D1+D2.
- [ ] **D4. Higher tick rates** — 20/60/120 Hz send rates (A2). Sample in `FixedUpdate` at the physics rate rather
      than `Update` so samples land on physics steps; delta-compress positions; relay path stays parse-free.
- [ ] **D5. Spectator replay viewer (CS-style)** — in-mod: detach the game camera; free-fly (WASD/arrows + shift),
      lock-on to a player and cycle with Tab, first/third-person toggle, timeline scrub, 0.25×–4× speed, pause.
      Multi-POV needs replay v2 (A6). This is the flagship feature of the viewer work.
- [ ] **D6. Replay inspector/editor** — debug overlay drawing every rigid body of the player model (position,
      rotation, collider outline, joint anchors) plus a WPF-side timeline editor that can trim/annotate/export a
      replay. Depends on D5.
- [ ] **D7. Bot pool + custom difficulty** — donated speedrunner replays become bots. Difficulty = target finish
      time; the bot pool is indexed by finish time, and a chosen replay is time-warped (uniform, or per-segment
      using the zone thresholds) to hit the requested difficulty. Segment-splicing across replays for variety.
      Queue-vs-bot mode so the ladder is playable solo. No ML needed; a "training" tab lets admins import and
      rate donated replays.
- [ ] **D8. Admin management panel** — extend the server WPF UI on top of A4: accounts (create/ban/elo/reset),
      replays (browse/play/delete/flag), bot pool (import/rate/enable), live rooms (spectate/force-end/broadcast),
      anticheat flags queue.

---

## Suggested order (dependency-aware)

1. A2+A3 groundwork and **D1 solid opponents** (fun, cheap, no protocol break) — *in progress*
2. Protocol v2 batch: A1, A4, A5, A6 → then B1 challenges, D2 free roam
3. C1 deployment kit + C2 remote verification (can run in parallel with anything)
4. D5 spectator viewer → D6 inspector
5. D7 bot pool → queue-vs-bot
6. D3 battleground (host-authoritative), D4 high tick rates, C3 internet netcode
7. B2–B5 hardening, packaging, cleanup, D8 admin panel polish

## Progress log

- 2026-07-27: roadmap created after phases 0–8 verified. Starting with D1 + A2 groundwork + C1 deploy kit.
