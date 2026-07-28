# Game Recon — Getting Over It v1.6 (+ Anjo2 modpack 2148)

Definitive integration guide for the NMSL.Mod BepInEx phases. Every claim below was verified against
the **live** `Assembly-CSharp.dll` (`E:\SteamLibrary\steamapps\common\Getting Over It\GettingOverIt_Data\Managed\Assembly-CSharp.dll`)
using `tools\NMSL.Recon` (Mono.Cecil dumper) and full ilspycmd decompilation. Raw dumps live in
`docs\recon\` (type list, per-type detail dumps, IL dumps, and decompiled reference sources).

> Important context: this Assembly-CSharp is the **modpack-patched** build. Vanilla gameplay classes
> (`PlayerControl`, `PoseControl`, `Saviour`, `Scroller`, `RewardLogic`, `Narrator`, …) are intact,
> but many `Mod*` classes and a speedrun `Timer`/`Map` system are compiled in. Scene names:
> **`Mian`** = the mountain (yes, the famous typo), `Loader` = title/menu, `Credits` = menu credits,
> **`Reward Loader`** = post-win reward scene.

---

## (a) Locating the pot & hammer at runtime

### The player hierarchy (verified via decompiled MP mod + PlayerControl/PoseControl fields)

```
Player                          <- root GameObject, literally named "Player" (GameObject.Find works)
├─ (PlayerControl)              <- input + hammer joints. Fields: hj (HingeJoint2D), sj (SliderJoint2D),
│                                  tip (Transform of hammer HEAD), fakeCursor, potMesh
├─ (Saviour)                    <- save system. Fields: playerTransform, hammer (Rigidbody2D),
│                                  slider (SliderJoint2D), hinge (HingeJoint2D), cursor (Rigidbody2D)
├─ (Screener, MipmapBias)       <- cosmetic components
├─ Hub
│  └─ Slider                    <- prismatic arm segment
│     └─ Handle                 <- hammer handle transform (hammer head = PlayerControl.tip below it)
├─ PotCollider
│  └─ Sensor                    <- trigger sensor child
└─ dude
   └─ mixamorig:Hips            <- has PoseControl (IK/visual pose). Fields: anim, potAnim (Animators),
                                   leftHand/rightHand/center/handle transforms, tip, dudeMeshHub,
                                   hammerMeshHub, potMeshHub
```

### Primary lookup (use this)

```csharp
var pc  = UnityEngine.Object.FindObjectOfType<PlayerControl>();   // component on "Player" root
Transform pot    = pc.transform;   // pot/body position; rotation = pot.eulerAngles.z
Transform hammer = pc.tip;         // hammer head ("tip" is a public field, has PolygonCollider2D + HammerCollisions)
```

- **Pot for PosUpdate/replay**: `pot.position.x/.y`, `pot.eulerAngles.z` → `PotX, PotY, PotRotDeg`.
- **Hammer for PosUpdate/replay**: `hammer.position.x/.y` → `HammerX, HammerY`.
- The physics chain (for ghost fidelity, matches what the existing MP mod syncs):
  `Player` (pos+rot), `Player/Hub/Slider` (pos+rot), `Player/Hub/Slider/Handle` (pos+rot).

### Fallbacks (in order)

1. `GameObject.Find("Player")` — the root is literally named `Player`; this is exactly what the
   existing MP mod does (`GamePlayerManager.CreatePlayerPrefab`). Beware: MP/ghost clones are renamed
   (`PlayerPrefab`, `[id][platform]name`), so `Find("Player")` still hits the real one first.
2. `FindObjectOfType<Saviour>().playerTransform` (public field), hammer rigidbody via `Saviour.hammer`.
3. Scene search: iterate `SceneManager.GetActiveScene().GetRootGameObjects()` for the object that
   owns a `PlayerControl`; then `transform.Find("Hub/Slider/Handle")` for the handle.

### When references are valid

Grab references after scene `Mian` finishes loading **plus 1–2 frames** (the MP mod waits 2 frames in
`UnitySceneManager.OnGameSceneEntered`). `PlayerControl.Start` runs `player = ReInput.players.GetPlayer(0)`
and locks the cursor; `PlayerControl.loadFinished` (public bool) tells you its Update loop is live.
Re-acquire on every `SceneManager.sceneLoaded` with `scene.name == "Mian"` (restart = scene reload).

---

## (b) Win detection

### How the game actually ends (decompiled evidence)

- The mountain scene is `Mian`. High up, entering the ending sequence activates a credits object with
  the **`Scroller`** component (`inGame` variant). Activation itself is scene-baked (trigger/animation,
  not in code), but the code path after it is unambiguous:
- **`Scroller.Start()`** (docs\recon\game-src\Scroller.cs): when active scene is `Mian`, finds the
  `Narrator` object and immediately writes `PlayerPrefs.SetFloat("LastTime", narrator.timePlayedThisGame)`.
  This is the community-accepted final time (the modpack timer consumes exactly this key).
- When the credits finish scrolling (or Esc/Space pressed), `Scroller.QuitToTitle()`:
  deletes `NumSaves`/`SaveGame0`/`SaveGame1`, increments `NumWins`, `PlayerPrefs.Save()`, then
  `SceneManager.LoadScene("Reward Loader")`.
- `RewardLogic.Start()` (scene `Reward Loader`) reads `LastTime`, updates `BestTime`, and calls
  `SettingsManager.timer.FinishRun()` — the modpack treats arrival here as run finished.
- The modpack speedrun timer's own finish line (`MapDefault`, consumed by `Timer.Update(t, playerPos)`)
  is the **"Space" split: `Rect(0, 470, 200, 2)`** — i.e. the pot entering `x∈[0,200], y∈[470,472]` in
  `Mian`. `Timer.Update` also snaps its final time to `PlayerPrefs "LastTime"` when within 1 s (IL dump
  `docs\recon\il-Timer-Update.txt`), so the rect crossing and `Scroller.Start` happen within ~1 s of
  each other.
- Custom levels (GOILevelImporter) finish via `CustomTrigger.OnTriggerEnter2D` with
  `TriggerType == Finish` → same `LastTime`/`NumWins`/`Reward Loader` dance. Irrelevant for ranked
  (main mountain only) but good to know.

### Recommendation for NMSL.Mod (belt + suspenders)

1. **Primary (deterministic, replay-verifiable): altitude line.** While in `Mian`, declare
   `RunFinished` the first frame `pot.position.y >= 470f` (optionally require `x∈[0,200]` to mirror the
   modpack rect exactly). Fires the moment the community finish line is crossed, identically on both
   duel clients, and is checkable server-side from the replay. Time = our own `Go`-anchored timer.
2. **Confirmation: Harmony postfix on `Scroller.Start`**, guarded by
   `SceneManager.GetActiveScene().name == "Mian"` (the same component also runs in the menu credits —
   the guard is mandatory). At that moment read `Narrator.timePlayedThisGame` (public float, +=
   `Time.deltaTime` each frame, save/load-aware via `Saviour`) as the game's own clock for the
   plausibility check.
3. **Backstop: `SceneManager.sceneLoaded` == `"Reward Loader"`** — catches any path we missed
   (CustomTrigger, ModAutoWins cheating attempts — see anticheat note) but is ~30–60 s late (credits).

**Anticheat note:** the modpack ships `ModAutoWins` which just calls
`SceneManager.LoadScene("Reward Loader")` — i.e. the *backstop* signal is spoofable in one click.
Never trust `Reward Loader`/`LastTime` alone: require the replay to actually show the pot crossing
y≥470 with plausible velocity history. `SaveState` (dumped in `docs\recon\detail-SaveState.txt`)
shows teleport savestates restore full rigidbody state — teleports appear as position discontinuities
in our 30 Hz replay, which is exactly what the server-side plausibility pass should flag.

---

## (c) Altitude → progress zones

Authoritative source: the modpack's own speedrun splits, `MapDefault.Load()`
(`docs\recon\game-src\MapDefault.cs`), in vanilla `Mian` world coordinates. Player spawn plateau is at
y ≈ −2.5 (the timer's run-start rect is `Rect(-44.35, -2.5, 0.15, 0.1)`, from `Timer.Update` IL).

| ZoneIndex | Zone (split name)   | Split rect (x, y, w, h) | Y threshold for zone entry |
|-----------|---------------------|--------------------------|----------------------------|
| 0  | Start / spawn              | —                        | y < 7        |
| 1  | Tutorial (tree)            | (-12, 7, 4, 15)          | y ≥ 7        |
| 2  | Devil's Chimney            | (24, 82, 4, 14)          | y ≥ 82       |
| 3  | Slide Skip (Paperboy)      | (12, 123, 6, 5)          | y ≥ 123      |
| 4  | Furniture Land             | (4, 162, 2, 5)           | y ≥ 162      |
| 5  | Orange Hell                | (18, 216, 6, 14)         | y ≥ 216      |
| 6  | Anvil Jump                 | (73, 249, 4, 10)         | y ≥ 249      |
| 7  | Bucket Jump                | (18, 281, 4, 14)         | y ≥ 281      |
| 8  | Ice Mountain               | (42, 317, 4, 14)         | y ≥ 317      |
| 9  | Tower                      | (0, 359, 200, 2)         | y ≥ 359      |
| 10 | Space (FINISH)             | (0, 470, 200, 2)         | y ≥ 470      |

- For `ProgressUpdate.ZoneIndex` use the **max-altitude** y against the thresholds above (height maps
  ~monotonically to progress; using max-y absorbs falls). `MaxAltitude` = raw max `pot.position.y`.
- These thresholds line up with our `Divisions` theme (Tutorial Tree … Outer Space).
- **`pos.json` verdict**: `Managed\pos.json` (copied to `docs\recon\pos.json`) is a chain of
  `MapTools.TeleportSaveState`-shaped savestate presets (hingePos/sliderPos/rbAngles/playerPos/camPos,
  loaded by the map-tools `.mpc` pipeline, see `MapDefault.cs`). Its `playerPos` y-values run
  13.8 → 2155.3, far beyond the main mountain's y≈470 finish, so it is **not** in main-map
  coordinates (likely sideways-mode or custom-map presets) — **do not use it for the zone table**.
  The `MapDefault` splits above are labeled, in-map, and are what the community timer itself uses.

---

## (d) How the existing multiplayer mod syncs players (GOILauncher.Multiplayer 0.6.3)

Decompiled sources: `docs\recon\mpclient\` and `docs\recon\mpshared\`. (This is the LiteNetLib-based
launcher MP; the older Oxide `ModMultiplayer` in Assembly-CSharp is the dead Skippy 0.6.3 hook.
Nothing in Assembly-CSharp bootstraps `UnityGameClient` — the external GOILauncher injects it.)

### What it reads from the local player (`PlayerBase.Awake` / `GetMove`)

- Root: the component sits **on the `Player` GameObject itself** (`LocalPlayer` added via
  `gameObject.AddComponent<LocalPlayer>()` after `GameObject.Find("Player")`).
- `Slider = transform.Find("Hub").Find("Slider")`, `Handle = Slider.Find("Handle")`.
- A `Move` = **Player pos+rot, Handle pos+rot, Slider pos+rot** (3 transforms, full pose of body+arm+hammer).

### Wire format & rates

- `PlayerMovePacket { int Id; Move Move }`, LiteNetLib `DeliveryMethod.Unreliable`; everything else
  (join/leave/chat) `ReliableOrdered`. Sent at **60 Hz** from `GamePlayerManager.Update`.
- Scene gating via `UnitySceneManager`: `IsInGame = scene.name == "Mian"`, with `sceneLoaded` events
  and a 2-frame delay before touching objects; re-creates ghosts on scene reload ("GameRestarted").

### How it spawns/renders remote players (`GamePlayerManager.CreatePlayerPrefab`) — the recipe to copy

Clone the real player, strip the live bits, keep the visuals:

```csharp
var src = GameObject.Find("Player");
var prefab = Object.Instantiate(src);                    prefab.name = "PlayerPrefab";
prefab.GetComponent<PlayerControl>().enabled = false;    // no input
Object.Destroy(prefab.GetComponent<MipmapBias>());
Object.Destroy(prefab.GetComponent<Saviour>());          // no save writes from the ghost!
Object.Destroy(prefab.GetComponent<Screener>());
Object.Destroy(prefab.GetComponentInChildren<PotSounds>());
Object.Destroy(prefab.GetComponentInChildren<HammerCollisions>());
Object.Destroy(prefab.GetComponentInChildren<PlayerSounds>());
Object.Destroy(prefab.transform.Find("PotCollider/Sensor").gameObject);
var pose = prefab.transform.Find("dude/mixamorig:Hips").GetComponent<PoseControl>();
pose.anim.Update(6f); pose.potAnim.Update(6f);           // fast-forward past the 6 s wake-up anim
foreach (var cam in prefab.GetComponentsInChildren<Camera>()) Object.Destroy(cam);
foreach (var rb in prefab.GetComponentsInChildren<Rigidbody2D>()) rb.isKinematic = true;
foreach (var col in prefab.GetComponentsInChildren<Collider2D>()) Object.Destroy(col);
prefab.SetActive(false);                                 // template; Instantiate per remote player
```

Remote playback (`RemotePlayer.LateUpdate`): keeps `Move`/`NextMove`, interpolates
`Vector3.Lerp`/`Quaternion.Slerp` across one 1/60 s frame, then applies the next move.

### Copy vs avoid

- **Copy**: the prefab-strip recipe verbatim (it is the distilled knowledge of what breaks — Saviour
  on a clone corrupts saves, colliders make the ghost physical, cameras double-render); kinematic
  rigidbodies; the `anim.Update(6f)` wake-up skip; 2-frame delay after sceneLoaded; interpolated
  LateUpdate application.
- **Adapt**: they send 60 Hz × 3 transforms reliable-transport-adjacent; we send 20 Hz over TCP with
  only pot(x, y, rotZ) + hammer(x, y) (`PosUpdate`). So interpolate over 50 ms (not 16.7 ms), and
  drive the clone from pot + hammer only: set `Player` pos/rot directly; place `Handle` so its tip
  matches `HammerX/Y` (aim the Slider/Handle chain along `hammer − pot`). Alternatively skip the
  cloned dude entirely and render a translucent pot+hammer sprite pair — decide in Phase 8 after
  seeing the clone's look. Make ghost materials translucent (their ghost is fully opaque).
- **Avoid**: their per-ghost `OnGUI` labels (IMGUI every frame; we have our own HUD); collision
  toggle between players (`RemotePlayer.UseCollision` in the old Oxide mod) — competitive ghosts must
  never collide; `GameObject.Find` every respawn without null checks.

---

## (e) Input freeze for the countdown (Rewired)

How input flows (`PlayerControl`, decompiled: `docs\recon\game-src\PlayerControl.cs`):

- `PlayerControl.Start`: `player = ReInput.players.GetPlayer(0)` (Rewired). Each `Update` reads
  `player.GetAxis("mouseX"/"mouseY")` (and `StickLX/StickLY/StickRX/StickRY`), applies sensitivity
  curves, and drives `fakeCursorRB` + the hinge/slider joint motors in `FixedUpdate`.
- Built-in gate #1 — **`public void PauseInput(float timeToPause)`**:
  - `timeToPause > 0`: pauses for that many seconds (`pauseInputTimer = t*2`, decremented by
    `2*fixedDeltaTime`, input eases back in). The opening animation uses `PauseInput(6f)`.
  - **`timeToPause < 0`: input disabled indefinitely** (`pauseInputTimer` stays negative; every frame
    `mouseInput *= 0` and the cursor is pinned to the hammer tip). Logs "disabling input".
  - `PauseInput(0f)`: re-enables ("enabling input").
- Built-in gate #2 — `Pause()` / `UnPause()` (`menuPause` flag, used by the ESC menu; `UnPause` skips
  10 input frames to swallow mouse deltas).

**Recommendation**: on `CountdownStart` call `pc.PauseInput(-1f)`; on `Go` call `pc.PauseInput(0f)`.
This is the game's own freeze mechanism (survives its interplay with fakeCursor, mouse-snap, joint
motors) and needs no Harmony. Do **not** disable the `PlayerControl` component on the live player
(joint motors keep their last speed and stuck-detection state rots); that trick is only for ghost
clones. If we ever need a hard freeze, the Rewired-level alternative is
`ReInput.players.GetPlayer(0).controllers.maps.SetAllMapsEnabled(false)` — but `PauseInput` suffices.
Beware the modpack's `fastStart` (`SettingsManager.fastStart` shortens the 6 s opening pause and
offsets timer math by `6 − fastStartTime`); ranked runs should record which mode was active.

Useful extras: `PlayerControl.PlayOpeningAnimation()` (replays wake-up), `Saviour.SaveGameNow(bool)`,
`Saviour.ResetPlayer(Vector3 pos, bool anim)` (clean respawn — candidate for "reset to start" before
a duel), `Narrator.timePlayedThisGame` (the game's own run clock).

---

## (f) Open questions — only resolvable by running the game

1. **What activates the in-game credits `Scroller`** in `Mian` (scene-baked trigger/animation — not
   visible in code). Need to confirm the Harmony postfix on `Scroller.Start` fires exactly once at
   ending start, and how many seconds after crossing y = 470 it fires.
2. **Exact geometry at the finish**: does every legit route cross `y ≥ 470` with `x ∈ [0, 200]`
   before the ending cutscene takes control of the pot (snake ride/space float)? Verify our altitude
   line always triggers before input is taken away.
3. **`GameObject.Find("Player")` uniqueness** with the full modpack active (ModPBTimebody's
   `DupePlayer`, golf modes, MP ghosts) — verify our lookup grabs the live player in all cases;
   prefer `FindObjectOfType<PlayerControl>()` with `enabled && loadFinished` as tiebreaker.
4. **`PauseInput(-1)` interactions**: does it fight the 6 s opening `PauseInput(6f)` if our countdown
   overlaps game load? Does ESC-menu `Pause()/UnPause()` reset our freeze? (Both write the same timer.)
5. **`pos.json` coordinate space** (y up to 2155): confirm whether these presets are sideways-mode or
   custom-map savestates — pure curiosity, zone table does not depend on it.
6. **Rewired timing**: earliest frame after `sceneLoaded("Mian")` at which `ReInput.players` and
   `PlayerControl.tip` are non-null (the MP mod's 2-frame wait suggests 2 frames; verify under load).
7. **Ghost visual quality** at 20 Hz with pot+hammer-only data (no Slider/Handle rotations on the
   wire — `PosUpdate` limitation): check whether the IK/pose look is acceptable or whether we fall
   back to a stylized sprite ghost.
8. **Modpack timer overlay coexistence**: our HUD vs the modpack `Timer` IMGUI overlay (cosmetic only,
   but check overlap). *(The "should ranked enforce default mode" half is RESOLVED — see (g).)*

---

## (g) Ranked-mode guard (phase 10, mod `RankedModeGuard`, plugin 0.6.1)

At GameReady time, competitive sessions (Duel/Speedrun incl. challenges) are blocked — no GameReady;
`RunAborted{"non_default_mode:<reason>"}`; HUD "RANKED BLOCKED: … — fix settings and restart the
game" — when the modpack state invalidates the run. Verified against the live dll
(`detail-SettingsManager.txt` + ilspy decompiles of `SettingsManager`/`Mod`/`ModForMapMakers`/`Timer`):

| Check | Member (visibility) | Reason slug |
|---|---|---|
| Sideways mode | `SettingsManager.sideWay` (public static) | `sideways_mode` |
| Fast start | `SettingsManager.fastStart` (public static) | `fast_start` |
| Savestate/teleport hotkeys | `SettingsManager.teleportEnabled` (**private** static; **defaults ON** — missing PlayerPrefs `"TeleportEnabled"` counts as enabled; Ctrl+Mouse0 load-state teleport works even with the modpack master toggle off) | `teleport_hotkeys` |
| Custom map loaded | `Timer.map` (private, via public `SettingsManager.timer`) — any `Map` implementation other than `MapDefault` (incl. `MapLevelSplits` = imported level) | `custom_map:<Type>` |
| Gameplay mod active | `SettingsManager.modObjects` (private static `Mod[]`; `Mod` is an **internal** interface): any entry with `enabled && enableSplits` — `enableSplits` is the modpack's own "changes the run category" flag, false for cosmetics (pot color, trails, backgrounds), which stay allowed | `mod:<Type>` |
| Map-maker fly | `ModForMapMakers.isEnabled` (public static) — grants middle-click flight + sticky hammer but ships `enableSplits=false`, so the generic mod check can't see it | `map_maker_fly` |

Deliberately not checked: `ModAutoWins` (spoofs only the Reward Loader backstop, which NMSL never
trusts) and numeric physics tweakables (gravity/friction/multipliers/`cursorRange`/`Strength`) whose
factory defaults can't be verified offline — the server-side replay plausibility pass backstops those.
A missing member (future game/modpack update, or vanilla GOI) logs once and passes: reflection
failure never blocks a ranked run.

---

## docs\recon\ inventory

| Path | Content |
|---|---|
| `AssemblyCSharp-types.txt` | full type list (1 377 lines) of live Assembly-CSharp |
| `detail-*.txt` | field/method dumps: PlayerControl, PoseControl, Saviour, CameraControl, ProgressMeter, RewardLogic, HammerCollisions, SceneMenu, SaveState, MapTools, Map, FakeCursor, PlayerSounds, PotSounds, RattlePot, Loader, Timer, Fade, Narrator, ModAutoWins, ModPB, SettingsManager (added for the phase-10 ranked guard — all modpack static toggles) |
| `il-Timer-Update.txt`, `il-RewardLogic-Start.txt` | IL of the timer/finish logic |
| `game-src\` | decompiled key sources: PlayerControl, PoseControl, Saviour, Scroller, CustomTrigger, MapDefault, ProgressMeter, Narrator |
| `mpclient\`, `mpshared\` | decompiled GOILauncher.Multiplayer client + shared game/packet sources |
| `pos.json` | copy of the modpack teleport-preset file (see (c) verdict) |
