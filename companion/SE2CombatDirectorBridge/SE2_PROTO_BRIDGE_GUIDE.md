# Space Engineers 2 — Proto Bridge Engineering & Pitfalls Guide

> **Audience:** Human developers and AI coding agents building, maintaining, or porting `net9.0` `IPlugin` loopback bridges for **Space Engineers 2** (such as `SE2CombatDirectorBridge` and `SE2GridStudioBridge`).  
> **Verified against:** Steam **Space Engineers 2 (VS4.1)** live runtime (`127.0.0.1` loopback plugins, `.NET 9` plugin host, `.NET 10` WPF companion apps).

> **Migration note:** the generic runtime described here (lifecycle, loopback HTTP host, fail-closed auth, reflection helpers, snapshot store, scene discovery) now lives in the shared source-only kit `SE2-ProtoBridge-Core` (sibling repo; see its `docs/`). This guide remains the SE2 pitfalls reference; Combat-specific code is `CombatBridgeRouter` + the patchers/controllers.

---

## 1. Clean-Room Solution & Build Contract

1. **Target Frameworks:**
   - SE2's plugin host runs on **`.NET 9` (`net9.0`)**. Your `IPlugin` DLL **must** target `net9.0`.
   - Desktop companion apps can target **`.NET 10` (`net10.0-windows`)**, sharing DTOs, sanitizers, and pure math through a **`net9.0` Contracts library** (a `net9.0` plugin cannot reference a `net10.0` assembly, whereas `net10.0` cleanly references `net9.0`).
2. **Zero Vendored Keen Binaries:**
   - Keep the companion plugin project **isolated outside the main desktop `.slnx`** (zero references to `VRage*` / `Game2*` / `SpaceEngineers2*` in desktop projects or tests).
   - In the plugin `.csproj`, reference local Steam `$(SE2InstallDir)\Game2\*.dll` with `<Private>false</Private>` and set `<CopyLocalLockFileAssemblies>false</CopyLocalLockFileAssemblies>` so **zero** Keen DLLs ever copy to `bin/` or release zips.
   - Standard verified Keen references (add only what you use): `VRage.Core`, `VRage.Library`, `VRage.Core.Game`, `VRage.DCS`, `VRage.Game`, `VRage.Game.Client`, `VRage.AI`, `VRage.Physics`, `VRage.Render`, `VRage.Voxels`, `Game2.Simulation`, `Game2.Client`.
3. **Standalone-First & Harmony OFF:**
   - Design the plugin to load cleanly via `SpaceEngineers2.exe -plugins:"<path>\YourBridge.dll"` **without** requiring the external desktop app (load persisted config from `%LocalAppData%\<YourApp>\`, falling back to vanilla defaults).
   - Keep Harmony / IL patching **OFF** — everything below works through official runtime APIs, `DefinitionManager`, and safe in-memory field snapshots.

---

## 2. Plugin Boot Lifecycle & Steam Relaunch Traps

### 2.1 Bootstrapper Phase Guard (`VRageCore` is `null` on First Load)
SE2 constructs plugins during an early bootstrapper pass **before** `VRageCore` initializes.
- **Pitfall:** Binding a `TcpListener` unconditionally in the plugin constructor throws port-in-use errors or leaks an orphaned socket when the real game host initializes.
- **Fix:** Check `var core = Singleton<VRageCore>.Instance; if (core is null) return;` at the top of your `IPlugin` constructor before subscribing to events or starting the loopback server.
- Also check `IsApplicationAlreadyReady(core)` (`IsApplicationShown` or `Singleton<DefinitionManager>.Instance is not null`) in case the plugin loads after `OnApplicationReady` already fired.

### 2.2 Steam `SteamAPI_RestartAppIfNecessary` Drops Custom Environment Variables
When a desktop launcher starts `SpaceEngineers2.exe` directly with `-plugins:"..."` plus custom environment variables (`SE2_COMBAT_DIRECTOR_PORT`, `SE2_COMBAT_DIRECTOR_TOKEN`):
1. **Process #1** starts with your env vars (`BearerAuth=True, AuthSource=Env`).
2. ~5–6 seconds later, Steam's `SteamAPI_RestartAppIfNecessary` exits Process #1 and **relaunches Process #2** under `steam.exe`.
3. Steam **preserves `-plugins:` CLI arguments**, but **strips custom environment variables** — silently dropping Process #2 into `BearerAuth=False` unless you hand off the session token!

**Verified One-Shot Handoff Pattern:**
- Right before `Process.Start`, the desktop launcher atomically writes `%LocalAppData%\<YourApp>\bridge-session.json` (`{ port, bearerToken, issuedUtc }`, TTL `180 s`; delete it if `Process.Start` fails).
- On plugin startup (after the `VRageCore` guard):
  1. If the env-var token is present (**Process #1**), use it (`AuthSource=Env`) and **leave `bridge-session.json` untouched** for Process #2.
  2. If the env-var token is absent (**Process #2**), read `bridge-session.json`, **immediately delete it** in a `finally` block, verify freshness (`<= 180 s`) and token validity, and adopt its token/port (`AuthSource=HandoffFile`).
  3. If no env var and no fresh handoff file exist (direct standalone launch without desktop app), fail closed via `SE2-ProtoBridge-Core` by minting a user-ACL `%LocalAppData%\<YourApp>\bridge.token` file (removed on exit), unless the explicit `SE2_COMBAT_DIRECTOR_ALLOW_UNAUTHENTICATED` opt-in is set.

### 2.3 Coalescing Main Menu `DefinitionSetPushed` Bursts
During cold boot and Main Menu loading, `DefinitionManager.DefinitionSetPushed` fires in bursts while `serverSession` is still `null`.
- **Pitfall:** Keeping `_hasPendingApply = (_lastServerSession is null)` causes a 500 ms runtime loop plus every `DefinitionSetPushed` event to re-apply and log ~1,500 redundant lines before a world even loads.
- **Fix:**
  - Clear `_hasPendingApply = false` as soon as `ApplyProfileOnGameThread` finishes against a non-null `DefinitionManager`.
  - Coalesce `DefinitionSetPushed` callbacks by setting `_hasPendingApply = true` (logging only when transitioning `false -> true`) so the 500 ms game-thread loop executes a single consolidated re-apply.
  - Detect world entry/exit via `!ReferenceEquals(_lastServerSession, serverSession)` in the 500 ms loop to re-apply once when entering a world.
  - Subscribe to `DefinitionSetPushed` and `BeforeDefinitionSetPopped` using reflection-built 0/1/2-parameter void delegates so signature shifts across SE2 updates don't break subscriptions.

---

## 3. Game-Thread Execution & `VRageCore.UpdateQueue` Starvation

- **Rule:** Every read/write to `DefinitionManager`, sessions, entities, AI, weather, or particles **must** run on `VRageCore.UpdateQueue`. Never mutate engine objects from HTTP/socket worker threads.
- **CRITICAL PITFALL — Zero-Delay Recursive Enqueue Freezes the Queue:**
  Calling `VRageCore.UpdateQueue.Enqueue(action)` recursively with **no delay** starves/freezes SE2's continuation queue.
- **Fix:** All recurring game-thread ticks **must** use timed continuations:
  ```csharp
  Singleton<VRageCore>.Instance?.UpdateQueue.Enqueue(action, TimeSpan.FromMilliseconds(33));  // physics / HP / descent
  Singleton<VRageCore>.Instance?.UpdateQueue.Enqueue(action, TimeSpan.FromMilliseconds(500)); // directors / session watch
  ```
- For HTTP request dispatch, bridge async callers onto `UpdateQueue.Enqueue(...)` via `TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously)` with a bounded timeout (e.g., `10 s`).

---

## 4. Loopback HTTP Security (`127.0.0.1`)

- **Port Allocation & Multi-Plugin Co-Launch Convention (Side-by-Side Compatibility):**
  - `127.0.0.1:58421` — SE1-SE2 Grid Design Studio (`SE2GridStudioBridge`)
  - `127.0.0.1:58422` — SE2 Combat Director (`SE2CombatDirectorBridge`)
  - Desktop launchers auto-register their `.dll` in `%LocalAppData%\SE2-ProtoBridge\plugins.json` (`BridgePluginRegistry` / `FileCompanionPluginRegistry`, user-only DACL + `Local\SE2ProtoBridge_PluginRegistry` mutex) and launch `SpaceEngineers2.exe` with SE2's semicolon-delimited `"-plugins:<Primary.dll>;<Peer1.dll>;..."` switch (`PluginHost.LoadPlugins`). Co-launched peer plugins authenticate automatically via their own Tier-4 `bridge.token`. If `SpaceEngineers2.exe` is already running without the plugin loaded on initial probe, surface a clear one-time SE2 restart notice.
- **Mandatory Hardening on Raw `TcpListener(IPAddress.Loopback, port)`:**
  - Enforce single-value security headers (`Host`, `Origin`, `Authorization`, `Content-Length`, `Transfer-Encoding`, `Content-Type`).
  - Reject non-loopback `Host` headers and any browser `Origin` header (`403 Forbidden` anti-CSRF).
  - Require `application/json` `Content-Type` on `POST` requests with bounded header/body sizes.
  - Validate Bearer tokens using constant-time SHA-256 comparison (`CryptographicOperations.FixedTimeEquals`) and return `401 Unauthorized` on every endpoint when a token is configured.
  - Enforce client-side loopback-only base URL validation (`AllowAutoRedirect = false`, `UseProxy = false`) to prevent SSRF.
- **Desktop Client & ViewModel `bridge.token` Rotation Pitfall (2nd-Probe `401` Bug):**
  - **Pitfall:** Copying auto-discovered `bridge.token`, env, or per-launch tokens into the ViewModel's editable `BearerToken` property (or passing per-launch tokens into `Configure(BearerToken: ...)`) causes the 2nd probe after a standalone SE2 restart to fail with `HTTP 401`: the 1st probe rotates the client to the new `bridge.token`, then the 2nd probe's `TryApplyEndpointConfig()` calls `Configure(...)` with the stale ViewModel `BearerToken`, overwriting the rotated token so the client treats the stale value as an explicit user override and refuses to re-read `bridge.token`.
  - **Fix:**
    - Keep `BearerToken` on the ViewModel strictly for **manual user overrides** (initialize from `CurrentOptions.BearerToken` only when `HasExplicitBearerTokenOverride` is `true`; leave empty on auto-launch).
    - Register launcher-generated per-launch tokens via `SetLaunchSessionToken(...)` instead of `Configure(BearerToken: ...)`.
    - In the HTTP client, track explicit manual overrides separately from non-override tokens (`_launchSessionToken` → env var → `_lastSessionFileToken`). Calling `Configure(..., BearerToken: null)` clears any manual override while preserving the active non-override token; on `HTTP 401`, rotate from `bridge.token` only when no manual override or env token is active (clearing `_launchSessionToken` on rotation).

---

## 5. Safe In-Memory Definition Mutation & Snapshot/Restore

### 5.1 Non-Negotiable Save Safety
- Never write to `GameData` on disk.
- Never persist plugin-created definition GUIDs into saved entities.
- Verified in `P0-10`: worlds saved with live plugin-spawned NPCs (using vanilla prefabs and in-memory mutations) load **100% cleanly in vanilla Steam SE2 without the plugin**; saved NPCs simply revert to normal unbuffed vanilla Renegades.

### 5.2 Base-Class Reflection Hierarchy Walk (Critical!)
Many SE2 definitions inherit mutable properties/fields from abstract base classes — for example, `GunToolDefinition` inherits `MaxAngleDeviation`, `RoundsPerMinute`, and `CooldownTime` from `ProjectileWeaponBaseDefinition`.
- **Pitfall:** `target.GetType().GetProperty(name, ...)` or `GetField($"<{name}>k__BackingField", ...)` **without** walking `BaseType` fails to find base-class private setters and compiler-generated backing fields, throwing `MissingMemberException`.
- **Fix:** Always walk the inheritance chain using `BindingFlags.DeclaredOnly`:
  ```csharp
  private const BindingFlags DeclaredInstanceFlags =
      BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;

  for (var cur = target.GetType(); cur is not null; cur = cur.BaseType)
  {
      // 1. Check declared property setter (GetSetMethod(nonPublic: true))
      // 2. Check declared auto-property backing field ($"<{memberName}>k__BackingField")
      // 3. Check declared field (memberName)
  }
  ```

### 5.3 Atomic Snapshot Rollback & Reference-Identity Keys
- Key your snapshot dictionary by `(object Target, string MemberName)` using **`ReferenceEquals` / `RuntimeHelpers.GetHashCode`** (never value-based `Equals` on Keen definition objects).
- Record each original vanilla value **once** before the first mutation.
- **Atomic rollback:** If `SetMemberValue` throws inside `SnapshotAndSet`, immediately remove the newly added key before rethrowing so `_snapshots` never retains an un-restorable entry that fails again during Reset.
- Register `PostRestoreAction` callbacks (e.g., rebuilding loot `DiscreteSampler`, calling `ReloadTrees()`, restoring per-entity perception/movement, clearing cached FOV cosines).
- Always invoke full restore on `/api/v1/reset`, `BeforeDefinitionSetPopped`, pre-apply profile switch, and `OnApplicationExiting` / `Dispose()`.

---

## 6. Cloning, Per-Entity Overrides & the `StatDefinition` RPC Trap

1. **`Definition.DeepClone()` Returns the Shared Singleton:**
   - Never rely on Keen's `Definition.DeepClone()` to create isolated per-entity definition copies.
   - Use CLR `object.MemberwiseClone()` via cached `MethodInfo` for per-NPC copies (`PerceptionProfileDefinition`, `AITargetingDefinition`, `NPCDefinition`).
2. **Perception FOV Cosine Cache:**
   - When mutating FOV fields on `PerceptionProfileDefinition`, clear/recompute cached `_cosPrimaryFOVHalf` and `_cosSecondaryFOVHalf` fields or the AI keeps using the old FOV cone.
   - Also scale `AIControllerConfiguration.WakeDistance` (vanilla `400 m`) / `SleepDistance` (vanilla `500 m`) and notify `AISleepSessionComponent.UpdatePlayerTrigger` if sight exceeds `400 m`.
3. **Per-NPC Health — NEVER Clone an Unregistered `StatDefinition` (`P0-3`):**
   - Replacing an NPC's `StatDefinition` with an unregistered `MemberwiseClone` breaks `StatCollectionComponent.UpdateStatHandler` (`[Clients]` RPC), causing **frozen HUD health bars** and **missing client ragdoll death**.
   - **Verified Pattern (`VirtualEffectiveHpController`):** Keep Keen's registered vanilla `StatDefinition` untouched and drive per-NPC scaled HP (`0.05×–1000×`) on a `33 ms` `VRageCore.UpdateQueue` tick using `Stats.TrySetValue`, buffering native HP above a dynamic single-hit safe floor (`_estimatedMaxSingleHitDamage`) so high-damage sniper crits don't bypass virtual HP before the next tick absorbs the delta.

---

## 7. Verified Engine Patterns & Ordering Invariants

| System | Verified Pattern / Pitfall |
| :--- | :--- |
| **Sight vs. Engagement Ordering (`P0-12`)** | Always apply weapon/rifle spread edits (`ProjectileRifle.Range`, `Rifle_GunToolDefinition` deviations + live `ProjectileWeaponData`) **before** solving `AITargetingDefinition.MinOpenFireHitChance` & `PreferredHitChance` via `AITargetingDefinition.EstimateHitChance`. Do **not** `Math.Max` `PreferredHitChance` with vanilla `0.052` when targeting > `110 m`, or long-range snipers won't open fire. |
| **Scope Zoom, Camera Observer & Render Culling (`P0-4`)** | `GunToolCameraADSDefinition` (`84f771be…`) exposes mutable `FieldOfViewMultiplier` (vanilla Rifle `1.5×`, Rocket `3.0×`) and `ADSSensitivityMultiplier` (scale inversely with zoom). Raise `CharacterSocialIndicatorComponentDefinition.MaxDisplayDistance` (vanilla `100 m`) **and** `CameraObserver.def` (`60baa8b2…`, `ObserverComponentDefinition.InfluenceRadius`, vanilla `200 m`). **Important:** SE2's character LOD/apparent-size culler still fades `1.8 m` human meshes around `~150–200 m` regardless of scope FOV while server AI (`WakeDistance = 400 m+`) keeps firing hitscan rays — cap NPC open-fire engagement distance (`~165 m` default) unless invisible long-range fire is explicitly opted into. |
| **Planet-Up Spawn Orientation (`P0-1`)** | Always align spawned NPC transforms to local planet-up (`bodyWt.Orientation` tangent plane / local gravity up) and face toward the target — **never** world `(0,1,0)` or `Quaternion.Identity`. |
| **NPC Ownership, Jetpack & Grid Detection (`P0-1`, `P0-9`)** | `NPCSpawnerSessionComponent.SpawnNPC` (`PatrolandRest`, `Rifle_Server`) with `ownerId: "2"` spawns hostile Renegades/Boatmen (`"1"` = Colony ally). `OwnershipSessionComponent.TryGetOwnerOf` + `GetDefaultOwner()` identifies local player grids (`RigidBodyComponent.CurrentMotionType`: `Static`/`Fixed` = building/base, `Dynamic`/`Keyframed` = vehicle/ship). `PlayerControllerComponent.GetTopControllable()` -> `TryResolveOwningCubeGrid` detects piloting a ship/base seat; `CharacterPhysicsComponent` -> `CharacterPhysicsState.State == CharacterState.Floating` detects active jetpack flight; `AntennaComponent` (`Keen.Game2.Simulation.GameSystems.Antennas`) identifies grid antennas. |
| **Despawn & Reset State Hygiene** | On Reset, explicitly reset cached patcher profiles back to `VanillaStandard` (`ResetProfileToVanilla`) so the 500 ms runtime loop doesn't spawn "ghost" extra-encounter NPCs 500 ms later. On manual `Clear NPCs`, set a replenish cooldown window (`20 s`) and immediately refresh live hostile/Boatman counts. |
| **Entity & Corpse Closing (`moveToStaging: true` Required — `4.1.1.84`)** | **CRITICAL:** Never pass `moveToStaging: false` to `Session.MarkEntityForClose`! `moveToStaging: false` skips immediate `RemoveEntityFromScene`, leaving corpses/containers inside Keen's `TrashRemovalJobSystem` (`CorpseTrashRemovalSessionComponent`) while queued in `PendingEntitiesForClose`; on the next server tick, `TrashRemovalJob` double-closes the corpse and triggers a fatal `NullReferenceException` in `Session.AreParentsPendingForClose -> HierarchyComponent.get_Parent()`. Always check `serverSession.IsEntityInScene(entity)`, untrack NPCs via `NPCSpawnerSessionComponent.DespawnNPC`, and pass `moveToStaging: true` (`Se2DefinitionHelper.SafeCloseServerEntity`). |
| **Server-Thread `SeatComponent` Boarding, Client-vs-Server `PilotedGrid` & `KeyNotFoundException: Controllable` (`4.1.1.90`)** | **CRITICAL (Two Fatal Traps):**<br>**1. Never use `clientSession`'s `PilotedGrid` or `ModelChangingSeatComponent`:** `PlayerControllerComponent.GetTopControllable()` lives in `clientSession`, so its owning `CubeGridComponent` is a **client** grid whose seats are `Keen.Game2.Client.WorldObjects.CubeBlocks.Cockpit.ModelChangingSeatComponent` with sibling `CockpitControllableComponent`. Passing a `serverSession` NPC (`NpcCharacterComposite`, which lacks the client-only `"Controllable"` tag) into a client `ModelChangingSeatComponent.TrySetPilotAsync` fires `CockpitControllableComponent.PossessPilot -> Entity.Get("Controllable")` and crashes SE2 with **`KeyNotFoundException: Controllable`**! Always resolve `PlayerContextInfo.PilotedGrid` inside `serverSession` (via server `SeatableComponent.CurrentSeat` / `SeatComponent.Pilot` / server counterpart grid), verify `seat.GetType() == typeof(SeatComponent)` and `serverSession.IsEntityInScene(seat.Entity)` (`Se2DefinitionHelper.IsServerSimulationSeat`), so `BroadcastSetPilot` replicates the **client** NPC replica (`NpcCharacterCompositeClient`, which *does* carry `"Controllable"` with `Controller == null` and returns cleanly from `PossessPilot`).<br>**2. Server-thread dispatch & `SeatableComponent` asserts:** Never call `SeatComponent.TrySetPilotAsync` or `TryClearPilotAsync` directly from `VRageCore.UpdateQueue`; dispatch via `TimerSessionComponent.InvokeOnce(TimeSpan.Zero, ..., TimeSource.GameTime)` (`Se2DefinitionHelper.TryBoardSeatOnServerThread` / `TryUnboardSeatOnServerThread`), pause `BehaviorTreeComponent.IsPaused = true` while seated (resuming on unboard), reserve each `SeatComponent` across multiple companions, verify `SeatableComponent.CurrentSeat == null` before boarding, and verify `seat.HasPilot && ReferenceEquals(seat.Pilot, entity) && IsEntityInServerScene(serverSession, seat.Parent) && ReferenceEquals(seatable.CurrentSeat, seat)` before unboarding. |
| **Multi-Inventory NPC Backpack Loot Trap (`Inventory` vs. `ConsumableInventory`)** | **CRITICAL:** Every NPC (`NpcCharacterComposite.def` `ead53e18…`) has **three separate whitelisted `InventoryComponent`s**: index `0` `"Inventory"` (`43c8c11a…`, ammo/tools/components — **rejects `Consumable` items** via `StaticWhitelistedTypes`!), index `1` **`"ConsumableInventory"`** (`6db9434e…` -> `Consumable_LootTierDefinition` `940393d9…`, plus FTUE's separate `77554e4a…` -> `273069a1…` tier — **the ONLY slot accepting Medkits, Jetpack Fuel & Suit Batteries**), and index `2` `"DatapadInventory"` (`1ac14927…`). Never append `Consumable_LootTierDefinition` into `NPC_InventoryLootTableDefinition` (`"Inventory"` rejects it), and never use `FindComponentOnEntity<InventoryComponent>` (returns index `0` only) — always iterate all `InventoryComponent`s checking `IsItemCompatibleWithInventory`. Furthermore, `SpawnWithLootServerComponent.Generated` runs once at spawn and `CharacterDeathServerComponent.OnCharacterDeathSignal()` packs character inventories into `TrySpawnContainer` **before** `NPCSpawnerSessionComponent.NPCDied` fires — seed live NPC inventories **while alive**, never inside `NPCDied`! |
| **`800 RPM` Rocket Launcher Reload Bypass & Stale Spawn Threat Traps** | **1. Rocket spam:** `RocketLauncher_RocketLauncherGunToolDefinition` (`4f74a415…`) has `RoundsPerMinute = 800` (`75 ms` = `13.3` rockets/s!), `MaxAngleDeviation = 0.2618 rad` (`15°`), `MaxCapacity = 1`, and `ReloadTime = 3.0 s` — vanilla relies 100% on the `1`-round clip reload to limit fire rate! Setting `HasUnlimitedAmmo = true` + `Ammo > 1` on `ProjectileWeaponData` unleashes dozens of rockets/sec and backlogs `ProjectileSystemSessionComponent`. Keep `HasUnlimitedAmmo = false`, `Ammo <= 1`, and `CooldownTime >= 3.5 s`. **2. Stale threat blind-fire:** Writing a long `AudioThreatPosition` / `PerceptionBlackboardKeys.ThreatPosition` (e.g., `90 s`) without refreshing live `ThreatEntity` causes `ShootAtTargetNode` (`UseTheLastPosition = true`) to blind-fire at the player's old spawn point after they move away. |
| **Working Ground Explosions, Zero-Crater Detonation Trap & Supply Containers (`ProjectileSystem`, `ExplosionEffects` & `TrySpawnContainer`)** | Firing a downward `ProjectileRocketLauncher` (`e080664d…`) via `ProjectileSystemSessionComponent.ShootProjectile` on the Server Thread produces full client+server ground explosion VFX, SFX, and splash damage (compute `RelativeTransform` live inside `TimerSessionComponent.InvokeOnce` to avoid moving-source lever-arm drift). **CRITICAL Zero-Crater Trap:** Never set `ProjectileDefinition.MaximumVoxelHardnessAffected = 0` — `VoxelHitReceiverComponent.TryReceiveProjectileHit` returns early *without* reducing `projectileIntegrity`, causing rockets to phase straight through planet ground without calling `ExplodeProjectile`! For zero-crater detonation, set `ExplosionDefinition.MaximumVoxelHardnessAffected = 0`, keep `ProjectileDefinition.MaximumVoxelHardnessAffected = 1`, and set `ProjectileDefinition.AreaEffectsRadius = 0f` (`ApplyDamage(0f)` skips `OperationCutOut` and returns `1f`, dealing `50 > 15` integrity damage for instant detonation with zero voxel edits). For pure audio/visual zero-damage bursts (e.g. space or inside grid AABBs), call `ExplosionEffectsServerSessionComponent.CreateExplosionEffect` with `RocketExplosion.CollisionMaterial` (`ProjectileMaterial`) for both `materialA` and `materialB` (both materials must resolve to a `MaterialEffectGroup` in `ExplosionEffectsSessionComponent.OnRequestCreateExplosionEffect`). `FloatingObjectSpawnerSessionComponent.TrySpawnContainer(ContainerParameters)` spawns lootable backpack/supply crates; `GPSSessionComponent` / `GPSMarkersConfiguration` (`ab128087…`) manages HUD markers (always clean up plugin markers/containers on Reset & unload). |
| **Smoke & Weather (`P0-13`, `P0-14`)** | `ParticleEffectsSessionComponent.TrySpawnEffect` (`SmokeMedium_V3_ParticleEffect`, `211a8659…`) spawns visible clouds; particles don't block engine raycasts, so check 3D segment-vs-sphere LOS and apply temporary per-NPC perception overrides. For `PlanetWeatherServerComponent.TrySpawnWeatherEvent`, query each planet's exact biome `WeatherSpawnPoint` / `StringId`s — requesting generic `"Rain"` on Verdure falls back to Snowstorm. Scale `FogModifier` density in memory for fog thickness. |
| **Mid-Air Paratroopers (`P0-7`)** | Mid-air NPC spawns (`30 m+`) survive landing with zero fall damage; drive controlled descent + `<= 15 m` AGL retro slowdown on a `33 ms` `UpdateQueue` tick with arrival smoke/flare particles. |
| **Shared Movement Speed Compensation** | `CharacterMovementComponentDefinition` (`eddb2647…`) affects both players and NPCs — expose the applied player speed scale and compensate `AIMovementDefinition` / `AIMovementComponent` so player speed buffs don't unintentionally speed up NPCs. |

---

## 8. Confirmed NO-GOs & Engine Quirks (SE2 VS4.1 -> `4.1.1.84`)

- **`CreateExplosionAsync` / `ExplosionEffects` Material Pair & Specific Warhead Effects (`P0-15` Explained):** `Phase0SpikeRunner` `P0-15` produced no visible or audible explosion because `Warhead50_ExplosionDefinition` has `CollisionMaterial == null` **and** `P0-15` passed `materialHit: null!`. `ExplosionEffectsSessionComponent.OnRequestCreateExplosionEffect` returns early if either `materialA` (`explosion.CollisionMaterial`) or `materialB` (`materialHit`) fails `MaterialEffectGroupPostProcessor.TryGetMaterialGroup`. Passing `RocketExplosion.CollisionMaterial` (`ProjectileMaterial`, `cb3c95ed…`) for both materials resolves `(ProjectileMaterialGroup, ProjectileMaterialGroup)` -> `ExplosionGeneric` (`ExpMetalMetal` + fireball particles). For massive scripted warhead/meltdown detonations with native `ExplosionWarhead250` mushroom VFX, 3D audio, `CameraShake`, and scorch decals, call `ExplosionEffectsServerSessionComponent.CreateExplosionEffect(center, normal, radius, warhead250ServerComposition, audioParameter: null, useExtendedLightRadius: true)` (`Warhead250_ServerComposition` `369adcdc…`) on the Server Thread, paired with `ExplosionsServerSessionComponent.CreateExplosionAsync(hit, materialHit: rocketExp.CollisionMaterial, applyDamage: true, useExtendedLightRadius: true)` using `Warhead250_ExplosionDefinition` (`e17de747…`, `18 m`, `14,000` block dmg, hardness `9`) or `Reactor750_ExplosionDefinition` (`c055a0d5…`, `13 m`, `7,000` block dmg, hardness `8`) when destructive grid/voxel damage is requested. For reversible EMP base blackouts, toggle `PowerableBlockComponent.Enabled` on the Server Thread and restore tracked blocks on timer expiry, Reset, and session unload. As of **SE2 `4.1.1.84`**, native throwables (`FragGrenadeItem_Server` / `FlashGrenadeItem_Server` via `SimpleEntitySpawnerSessionComponent`) are live — always auto-suppress the legacy downward-rocket `SimulatedGrenade` loop whenever `NativeKeenGrenadesDetected && EnableNativeKeenGrenadesWhenDetected` is active.
- **Native Throwables (`4.1.1.84`):** Keen added `FragGrenade` (`f6bdfed0…`, `561b9483…` hardness `6`, `GrenadeThrowSubtree` / `GrenadeThrowWardenSubtree` with `25 s` `grenade_gate`) and `FlashGrenade` (`23b6bb19…`, `318b89ea…`). Only NPCs carrying `FragGrenade_ItemDefinition` throw natives; mutate `FragGrenade_ExplosionDefinition.MaximumVoxelHardnessAffected` via `VanillaDefinitionSnapshotStore` when `DisableGrenadeVoxelDamage` / `DisableVoxelCraterDamage` is enabled. **Server-thread fuse invariant:** Always spawn armed `FragGrenadeItem_Server` / `FlashGrenadeItem_Server` entities on the In-Process Server Thread via `TimerSessionComponent.InvokeOnce(TimeSpan.Zero, ..., TimeSource.GameTime)` so `ThrowableFuseComponent.OnAddedToScene()` owns `_fuseTimer`; **never** invoke private `ThrowableFuseComponent.GoOff()` from `VRageCore.UpdateQueue` (Main Thread), which clears `_fuseTimer` without cancelling the server timer and crashes `Session.RemoveEntityFromScene` on double-close.
- **Sun Direction Vector (`ISun.GetSunNormal`):** `ISun.GetSunNormal()` returns the directional light ray vector pointing *from* the sun *toward* the planet (Keen's `SolarGeneratorComponent.get_DirectionToSun` and `MeteorShowerSpawnerComponent` both negate it). Always dot `-sun.GetSunNormal()` with local planetary `up` for solar elevation (`+` = daytime, `-` = nighttime).
- **Behavior Tree Reload (`ReloadTrees`):** Retail Steam SE2 builds omit `DefinitionHotReloadManagerComponent`; calling `BehaviorTreeSessionComponent.ReloadTrees()` unconditionally logs `[BT-Reload] DefinitionHotReloadManagerComponent not found!` and triggers Keen's exit-time `DiagnosticReporter`. Always guard with `EngineComponent.TryGet<DefinitionHotReloadManagerComponent>() is not null`.
- **Native Jetpack NPCs, Backpack Malfunctions & Powered Ragdolls (`4.1.1.84`):**
  - Keen added male/female Jetpack Renegades (`300 HP`, `RenegadeJetpack_Health`) and Jetpack Boatmen (`600 HP`, `BoatmanJetpack_Health`), distinct `JetpackNPCPerceptionProfileDefinition` (`7016b591…`, `200 m` sight / `150 m` hearing), Jetpack targeting defs, 3 Jetpack spawn tables, and 13 Jetpack behavior trees (`JetpackPatrolandRest` `86318270…`). Never identify Boatmen by `life.MaxHealth >= 200f`; use `NPCComponent.Definition` / targeting / `Se2DefinitionHelper.IsBoatmanNpc`.
  - Jetpack NPCs carry `BackpackMalfunctionComponent` (`Phase != None` / `DamageToMalfunction = 90`, `JetpackExplosion` `8e9bf7be…` with hardness `10`) and all NPCs carry `CharacterRagdollImpactServerComponent`. Always abort forced `33 ms` `WorldTransform` / `RigidBodyData` overrides if `IsNpcRagdolledOrMalfunctioning(entity)` returns `true`.
  - `AIMovementComponent.MoveTo(...)` changed in `4.1.1.84` from 6 parameters to 8 parameters (`bool? flight = null, bool groundOnly = false`) — plugin binaries MUST be compiled against matching `4.1.1.84` `Game2.*.dll` references.
- **Vanilla Character Weapon Roster:** `GameData\Vanilla\Content\CharacterTools` weapon guns remain `Pistol`, `Rifle` (`Rifle_ItemDefinition` `759a8207…`), and `RocketLauncher` (plus `FragGrenade` / `FlashGrenade` throwables; tune per-entity `ProjectileWeaponData` on an NPC's equipped `Rifle` for heavy variants; `CharacterDeathServerDefinition.DropActiveTool` is `false` on NPCs by default).
- **`BlockSchematicItemDefinition` Loot Rules (`4.1.1.84`):** Block Schematics (`Type = BlockSchematic`) must ONLY be placed in compatible cargo/crate inventories checking `InventoryComponent.IsItemCompatibleWithInventory(...)` — never force them into NPC character slot `0`.
- **Night Vision (`4.1.1.84`):** `NightVisionSessionComponent` (`Keen.Game2.Client.GameSystems.NightVision`) exposes `Enabled`, `Enable()`, and `Disable()` on the client session; `FighterCockpit300` / `Cockpit150` include passive `CockpitNightVisionComponent` separate from suit `HeadLightsStat` (`b4de981d…`).
- **Acid Rain Has No Damage:** `RainAcidWeatherEvent_ServerComposition.def` deals no block or player damage.
- **Floating Loot Visibility (`P0-6`):** `FloatingObjectSpawnerSessionComponent.SpawnItem` works live, but small loose items disappear in tall grass — prefer body/backpack loot or `TrySpawnContainer` crates as primary.
- **Active Burst Caching:** `ShootAtTargetNode` caches weapon stats per active burst; mid-burst rifle edits take effect on the next burst.
- **Co-op Scope:** Shared vanilla definitions (`Health.def`, consumables, `ProjectileRifle`, `Rifle_GunToolDefinition`) affect all connected players when mutated.
- **Meltdown Crater Hardness, Shockwave VFX, Fallout Weather & FMOD Audio Cap (`4.1.1.90`):**
  - `VoxelHitReceiverComponent.CalculateFalloffRadius` scales crater radius by `1 - (avgHardness / maxHardness)^2`. Against planetary Stone (`8`), vanilla `Reactor750` (`maxHardness = 8`) carves `0 m` and `Warhead250` (`maxHardness = 9`) carves only `21%`. Temporarily snapshot & raise `MaximumVoxelHardnessAffected = 18` via `VanillaDefinitionSnapshotStore` during Hardcore meltdowns (and restore immediately after the blast chain / on cancel / reset / unload) for true deep craters.
  - Separate **physics blast depth** (`0 m` Ground Level or `-SubsurfaceDepthMeters`, clamped `<= 65%` radius with alternating `+0.5 m` surface shear ring charges) from **VFX anchor height** (`+0.5 m` above surface) so buried blasts never occlude fireballs.
  - `ExplosionEffectsSessionComponent.PlayExplosionEffect` hardcodes `EmitterScaleMultiplier = 1.0f` and most generic particles default to `EffectMaxDistance = 200f`; snapshot & raise `ParticleEffectDefinition.EffectMaxDistance = 3500f` during meltdowns, spawn wide 6-wave expanding `FireLarge_V3` (`21202bf6…`) + `MassiveExplosion_ParticleEffect` (`4391c4ae…`) + `MeteorExplosionParticleEffect` (`501388f3…`) 360° firewalls out to `3.2x` blast radius, and sculpt the vertical Mushroom Cloud (`~44x44 m+` base dust vortex, 7 rising grey column tiers, and overhanging toroidal cap) using **wind-immune** `MeteorSmokeV3_ParticleEffect` (`2fe8aeaf…`, `WindMultiplier = 0`) paired with upward-buoyant `MeteorFireV3_ParticleEffect` (`f0bf87f8…`, `GravityMultiplier = -1`).
  - **Fallout Windstorm Power & Server-Thread Clear Invariant:** Boost `SandStormWindGeneratorDefinition` (`873e0247…`, `BaseSpeed = 85f`, gusts `2.2–3.8x`) and `SandStormCameraWeatherEffectsDefinition` (`4406374c…`, `WindSettingsOverride = 11x / 7.5x / 3.6x`, `WindShake = 7.5 / 28`, `ParticleSpawnCount = 75`) via `VanillaDefinitionSnapshotStore`, and fire `CameraShakeComponent.Shake(...)` (`WeatherCameraShakeSettingsDef` `82ac2e73…`) when the `300 m/s` expanding `WeatherEventComponent.BoundingSphere` crosses the local player. **Never** rely solely on calling `PlanetWeatherComponent.OnClearAllWeatherEvents()` from `VRageCore.UpdateQueue` — `IEntitySpawner.DeleteEntity` must run on the **In-Process Server Thread** (`TimerSessionComponent.InvokeOnce`) AND client/server `WeatherEventComponent.BoundingSphere` should be collapsed immediately out of camera range so `CameraWeatherEffectsComponent` triggers `OnWeatherEventExit` (`ResetWindSettings` + `StopAmbientSound`) on Sector All Clear without leaving sideways wind stuck.
  - Cap heavy `ExplosionWarhead250` FMOD audio calls to 2 spaced climax pulses (`>= 5 s` apart) during meltdown sequences to avoid tripping SE2's vanilla FMOD SFX-bus ducking / voice-saturation bug.
  - Player Battle Loadout provisioning (`PlayerLoadoutProvisioner`) uses `Se2DefinitionHelper.EnsureMinimumInventoryItemCount` (top-up-to-minimum, multi-inventory whitelist aware) for Rifle (`759a8207…`), Pistol (`054a0637…`), Pistol Ammo (`00bbce06…`), Rocket Launcher (`081f7c14…`), Rocket Ammo (`248b2687…`), Grenades, and Consumables, with a `"Battle Loadout Crate"` fallback 2.5 m ahead when backpack slots are full.
- **`ExplosionEffectsSessionComponent.PlayExplosionSound` Pool-Poisoning & `ExpMetalMetal` Active-Count Leak (`4.1.1.90`):**
  - Keen's `ExplosionEffectsSessionComponent.PlayExplosionSound` borrows an `AudioEventOneShotInstance3D` via `IAudioManager.CreateAudioEventInstance3D` and calls `MarkDisposeOnStop()`.
  - **Two vanilla `VRage.Audio` bugs break repeated 3D explosion sounds:** (1) For non-pooled events (`ExplosionWarhead50`, `ExplosionWarhead250`, `FragExplosion`, `RocketLauncherImpact*`), `CreateAudioEventInstance3D` borrows from `AudioManager._oneshotEvent3DPool` (`emitEvents = true`); on FMOD `STOPPED`, `AudioEventInstance.Dispose()` pushes the wrapper back onto `_oneshotEvent3DPool` (`_poolToken.Dispose()`) and then sets `_isDisposed = true` + releases its FMOD handle, so subsequent borrows from `_oneshotEvent3DPool` exit `AudioEventInstance.Initialize` at `if (_isDisposed) return;` with zero sound. (2) For pooled events (`ExpMetalMetal` in `AudioEventPoolConfiguration.Pools`, `PoolSize = 32`), `AudioEventInstancePoolAllocator<T>.Allocate()` initializes with `emitEvents = false` (no FMOD `STOPPED` callback), leaking `AudioManager._eventActiveCount["event:/SFX/Explosions/ExpMetalMetal"]` on every blast until blast #32 permanently hits `CanSpawnNewInstance == false`.
  - **Verified Direct FMOD Studio 3D Fix (`CombatAudioAndVoiceController` + `SmokeAndWeatherDirector`):** Bypass `ExplosionEffectsServerSessionComponent.CreateExplosionEffect` and `_oneshotEvent3DPool` for tactical/360° surround explosions: spawn visual bursts directly via `ParticleEffectsSessionComponent.TrySpawnEffect` (`ExplosionGeneric_ParticleEffect` `b41e3b65…` + `ExplosionVoxel_V3` `86376315…` on surfaces / `FragExplosion_ParticleEffect` `221a01c7…` in space + `ConstructionSpark`), and play 3D spatial audio directly via `IAudioManager.GetEventDescription(evt)` -> `EventDescription.createInstance(out var inst)` -> `inst.set3DAttributes(attrs)` (Gram-Schmidt orthonormalized relative to `AudioManager.ListenerTransform`) -> `inst.setParameterByName("Distance", dist, ignoreseekspeed: true)` / `"ExplosionIntensity"` -> `inst.start()` -> `inst.release()` in `finally`.
- **Zero-Gravity Jetpack Combat Mobility & `BackpackMalfunctionComponent` ECS Data Guard (`4.1.1.90`):**
  - In zero/micro gravity (`|GravitySessionComponent.GetGravityAtPoint(...).GravitySum| < 0.5 m/s^2`), walk-only `PatrolandRest` infantry have zero locomotion capability, and even native Jetpack NPCs (`JetpackPatrolandRest`) stall motionless while firing once within rifle range because `JetpackAlertStateSubtree`'s movement branches (`GenerateSearchPoint` and `FindVantagePoint`) fail when no walkable ground/perch exists and fall through to stationary ground combat (`49fb8089…`).
  - **Fix:** Always enforce 100% native Jetpack NPC prefabs + `JetpackPatrolandRest` when spawning paratroopers, squads, or bosses in zero/micro gravity, use 3D spherical tactical insertion (`18–56 m` standoff, `-10..+22 m` elevation, `1.25 s` retro-brake instead of a `+95 m` / `55 s` planetary chute drop), and drive 3D strafing/orbiting waypoints via `AIMovementComponent.HoldInAir(waypoint, targetEntity, targetPos)` (`TurnOnJetpack` + `DriveFlightHold` + `360 deg/s` target facing, zero voxel navmesh required), calling `ReleaseAirHold()` on despawn or gravity entry.
  - Always access `BackpackMalfunctionComponent.Damage` and `Phase` through a `try/catch` helper (`Se2DefinitionHelper.TryReadBackpackMalfunctionState`) because `Entity.Data.Get<...>()` throws `System.Exception: Data not found` when ECS data is uninitialized or detached.

---

## 9. Verified Vanilla Definition GUIDs (Quick Reference — Updated for SE2 `4.1.1.84`)

| Category | Name | GUID |
| :--- | :--- | :--- |
| **Player Stats** | `PlayerHealth` (`Health.def`, Max `100`) | `3a40976e-7f57-46ea-a1a3-4d8124722e04` |
| | `Hydrogen` (`Max 100`) | `fec470a5-43de-4c0d-a712-1bcffd731373` |
| | `Oxygen` | `c162f32f-75ab-4d17-8a49-696dc6caf1ff` |
| | `Energy` | `675206d7-7a7a-445c-946c-e0a74bbcd862` |
| **NPC Health** | `Renegade_Health` (`125`) / `Boatman_Health` (`275`) | `73431543-ca95-4e95-93bb-58144c3c8602` / `425a2423-9e02-4bdd-b2e2-0e5e39f2571f` |
| | `RenegadeJetpack_Health` (`300`) / `BoatmanJetpack_Health` (`600`) | `404d5cb4-ceb3-4a93-878a-89eaabcfe315` / `20186f53-072c-42dc-812a-e0f357c841ea` |
| **Damage Types** | `Player_Character` / `Player_Character_Critical` | `a28e367b-9919-4601-99f6-d333fcbdb0ba` / `086749bf-91d2-4089-b62e-71764eb54fc2` |
| | `NPC_Character` / `NPC_Character_Critical` | `798fe06a-94c8-4b50-9732-c7e957941646` / `b10eb750-79e5-4393-84d7-55a535184fa2` |
| **Weapons & Throwables** | `ProjectileRifle` (`60 m`) / `ProjectileRocketLauncher` / `FragGrenade_ShrapnelProjectile` | `12953d5b-2c87-4f9b-8375-edbe4b25fbdb` / `e080664d-8ad4-4c2a-ace0-6ce53dc503c1` / `65c06a09-8f61-4958-a561-01b430410575` |
| | `Rifle_GunToolDefinition` / `RocketLauncher_GunTool` / `FragGrenade_ThrowableTool` | `15598221-dc91-4fd4-9a16-9fb00c9bb90b` / `4f74a415-652c-4142-90dc-4431e7d821a2` / `23ffc668-9ecd-4e6a-938e-cc75f6afac3c` |
| | `FragGrenade_Server` / `FragGrenadeItem_Server` / `FragGrenade_ExplosionDefinition` | `0cfb4e77-fb98-4471-9586-51479ab4c09f` / `f71483d1-7d25-4d6f-b623-0cfd9c24e867` / `561b9483-a25b-41a7-9418-71cb73ac4740` |
| | `FlashGrenade_Server` / `FlashGrenadeItem_Server` / `FlashGrenadeItem_ThrowableFlash` | `1f7dfae7-3173-4a74-a626-a9b77dc00d26` / `90264a77-f7ae-4f2b-a372-c585da6f2a0b` / `318b89ea-a9c3-4175-ac35-c22253505a8a` |
| | `GunToolCameraADSDefinition` (Scope Zoom) / `CameraObserver` (`200 m`) | `84f771be-af7e-4fcf-8502-0f62553afece` / `60baa8b2-89b4-4e10-a4c4-81d82ecb6fa3` |
| | `CharacterSocialIndicatorComponentDefinition` / `CharacterMovementComponentDefinition` | `5017917f-78cb-4896-a3ac-0c3102680da5` / `eddb2647-ddb7-447f-92c3-502f37141260` |
| **AI, Jetpack & Trees** | `PerceptionProfileDefinition` / `JetpackNPCPerceptionProfileDefinition` | `eef3712d-27f4-4422-8fdd-fda61122c53e` / `7016b591-7df0-42fe-8001-436955c4ec98` |
| | `Renegade_AITargeting` / `Boatman_AITargeting` | `f9116236-0c26-4a3f-8e55-9218859fa5b0` / `8eca5cff-0381-4830-b91d-5ae89a8b684c` |
| | `RenegadeJetpackNPC_AITargeting` / `BoatmanJetpack_AITargeting` | `e2a9d8cc-c092-4ff4-9664-792c09f3ce17` / `ecb4d3be-0edd-4ad4-b50e-ba245c2e262f` |
| | `JetpackPatrolandRest` / `NPC_JetpackMovement` / `NPCBackpackMalfunction` / `JetpackExplosion` | `86318270-8bb3-4edc-b320-a2a3c401437b` / `b560bb8b-f7e3-47cd-9925-d6ae46ce18b8` / `4536cb4d-4c97-43f4-8a93-8bbf3ed798a2` / `8e9bf7be-a145-43b2-b006-b437b26c9e6a` |
| | `GrenadeThrowSubtree` / `GrenadeThrowWardenSubtree` | `1b16438e-10e1-47c2-a3a7-061f013be5a8` / `6d0c7f0e-4b1a-4e55-9a3e-2f5b8c1d7a90` |
| **Consumables & Loot** | `MedikitSmall` / `JetpackFuelTank` / `SuitBattery` / `RifleAmmo` | `3042ad6b-e888-4ee0-9e04-bf7cf77afd4a` / `e5554fdd-3bd3-4489-99a7-3fdbaeea3e8b` / `20e40fb1-92ba-47d5-9e15-4cc4353aa6c9` / `64ceb520-d2f0-433f-88fa-5ddc900b5f60` |
| | `Rifle_Item` / `Pistol_Item` / `PistolMagazine` / `RocketLauncher_Item` / `RocketAmmo` | `759a8207-9953-4b2d-bd78-8ec3d2e6fe8c` / `054a0637-0129-4009-a223-8fa95a74ddb0` / `00bbce06-a2f3-4ab4-96ed-cb29e76f94ba` / `081f7c14-9d34-4552-9fae-27600e9311eb` / `248b2687-a9c6-4806-8c55-d0fe4ba65784` |
| | `NPC_InventoryLootTable` (`"Inventory"`) / `NPC_AmmoLootTier` | `43c8c11a-1ea1-4291-8cc6-c328c7a4dca5` / `c0729674-361a-428a-ad9f-3f1a9cd1ec4a` |
| | `NPC_InventoryLootTableConsumable` (`"ConsumableInventory"`) / `Consumable_LootTier` | `6db9434e-bbe4-4d69-b59b-1644c75ffa46` / `940393d9-de8c-4cbc-9296-5266dc640971` |
| **Grids & Visuals** | `FighterCockpit300_Server` / `Cockpit150_Server` / `NightVisionDefinition` | `e8be08f9-dd84-48a9-b66f-98691e0c014c` / `e3b5f8ef-2446-4504-83ad-8c4091ffdf2f` / `1c8387f8-5176-45f5-854d-637bbddacc45` |
| | `Warhead250_ExplosionDefinition` / `Warhead250_ServerComposition` / `Reactor750_ExplosionDefinition` | `e17de747-821c-419d-913f-d396302c2a12` / `369adcdc-cae9-4910-9deb-db895f7c550c` / `c055a0d5-f32b-4b57-a838-117b01e7ca3d` |
| | `SmokeMedium_V3` / `SmokeLarge_V3` / `FireMedium_V3` / `ConstructionSpark` | `211a8659-ce9a-43df-acf0-b9b7f78cde1e` / `00c66317-6b35-4d2b-9dd1-6dedf28b147d` / `75eef969-0ec5-4551-99ca-544fbff5de89` / `01e8797b-c0a8-4659-9d92-4b9efbf4cf25` |
| | `ExplosionGeneric_Particle` / `FragExplosion_Particle` | `b41e3b65-0919-4ff9-95b0-72c0ddad7409` / `221a01c7-2f43-4226-a753-a29514fa10be` |
| | `MassiveExplosion_ParticleEffect` / `ExplosionVoxelV3Particle` / `VoxelExplosion` | `4391c4ae-8536-4f15-99c3-d017433a7fe6` / `86376315-5016-4202-9f7b-fddce5b5660a` / `7c892ac6-0d6b-4ae4-ba63-9b75716357d0` |
| | `FireLarge_V3` / `MeteorExplosion` / `MeteorSmoke_V3` (`WindMult=0`) / `MeteorFire_V3` (`Grav=-1`) | `21202bf6-7c7e-4e2f-b6f0-a687a6234a26` / `501388f3-a4bb-407a-823b-fd7ca4102583` / `2fe8aeaf-e027-481f-ad83-46dbded464a2` / `f0bf87f8-e638-459b-ade3-9317bf8fec48` |
| | `SandStormWindGeneratorDef` / `SandStormCameraWeatherEffectsDef` / `WeatherCameraShakeSettings` | `873e0247-99f9-45cf-87b9-41947fe0d3e2` / `4406374c-6ea6-4391-a5f3-3b0475db3c17` / `82ac2e73-052c-49c8-af64-6f775be3e523` |

*(Full spawn table, behavior tree, and weather GUID tables live in [Se2DefinitionHelper.cs](Se2DefinitionHelper.cs).)*
