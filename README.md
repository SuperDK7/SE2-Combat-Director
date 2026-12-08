# SE2 Combat Director

An AI combat difficulty, encounter director, and loadout tuner for **Space Engineers 2** (`net10.0-windows` WPF Control Panel + standalone `net9.0` `IPlugin` companion `SE2CombatDirectorBridge`).

Designed with a **strict clean-room boundary**: zero Keen / `VRage*` / `Game2*` binaries are ever redistributed, zero `GameData` files on disk are modified, Harmony is **OFF**, and world saves remain 100% vanilla-compatible.

---

## Features

### 6 Control Panel Tabs
1. **Enemies** — Separate **Sight Range** vs. **Engagement Range** (NPCs spot and advance at Sight Range, open fire inside Engagement Range), Field of View, Hearing Range, Reaction interval, Accuracy, per-NPC **Health Multiplier** (Virtual Effective-HP on Keen's native `StatDefinition`), Move Speed, Squad Alert Radius, Squad Size, **Boatman Mix Ratio**, Smarter Tactics (`AlertStateSubtree` + `PeekAndShoot`), Grid-Size Scaling (`1.0×–2.25×`), and **Ghost Snipers** (per-NPC overwatch role).
2. **Squads & Modes** — Periodic **Siege Waves** (Approach / Pincer / 360° Surround / Random, escalating, targeting Base/Player/Nearest), **False-Safety Ambush** (triggers when lingering near cleared non-player grids), **Orbital Paratroopers** (Bullseye / Perimeter / High-Ground Hilltop with 33 ms controlled descent + smoke/flare), **Complete Chaos** doctrine mode, and **Safety Guardrails** (max active plugin NPCs `8–60`, auto-despawn distance `250–450 m`, `<= 2` spawns/frame, despawn-on-save/unload).
3. **Player & Loadout** — Max Health, Damage Taken Multiplier, Bullet Damage vs. NPCs, Out-of-Combat Regen (`> 8 s`), Move Speed, Medkit Heal/Cooldown/Duration, Jetpack Fuel Capacity & Restore, Oxygen/Suit Energy multipliers, and **Long-Range Sniper Rifle Mode** (`ProjectileRifle.Range`, ADS/hipfire spread, fire rate RPM, `GunToolCameraADSDefinition` scope zoom + inverse sensitivity scaling, and enemy HUD health bar distance).
4. **Loot** — Presets (`Vanilla`, `Generous`, `Supply Line`, `Custom`) patching NPC backpack ammo (`NPC_AmmoLootTier`) and consumables (`Consumable_LootTierDefinition` with Medkit, Jetpack Fuel Tank, and Suit Battery), optional Boatman/Boss richer drops, and optional secondary floating ground drops (`Q7`).
5. **Smoke, Weather & Grenades** — Tactical smoke particles (`SmokeMedium_V3_ParticleEffect`) with 3D segment-vs-sphere NPC sight occlusion, planet-biome weather spawning (`Rain`, `DenseRain`, `AcidRain`, `Snow`, `Snowstorm`, `Sandstorm`, `MeteorShower`, `Random`) + Fog density scaling + weather sight reduction, automatic **native Keen grenade detector** (`NativeKeenGrenadesDetected`), and safe **Flashbang substitute** (temporarily blinds NPC perception). *Note: NPC frag-grenade explosion substitute is permanently disabled (`P0-15` NO-GO).*
6. **Boss (Protocol: RAMBO)** — Spawns an armored Boatman boss with dedicated Virtual Effective-HP (`300–5,000+` HP, default `3,300`), selectable weapon mode (`Heavy Rifle`, `Rocket + Rifle Hybrid`, `Rocket Barrage`), custom sight/accuracy/speed, and `0–8` escort guards.

### Per-Stat Randomization & Presets
- **No Gameplay Hard Caps (D7):** Every stat row has a slider plus a **Randomize** toggle revealing **Min/Max** sliders (rolled per NPC or per spawn), and numeric text boxes accept uncapped values above the default slider visual range.
- **8 Built-In Presets + Custom Presets:** `Vanilla Standard`, `Eagle-Eye Patrol (+25 m)`, `Rifle Parity Max`, `Ghost Recon & Overwatch`, `Boatman Shock Battalion`, `Verdure Siege Protocol`, `Protocol: RAMBO`, `Complete Chaos`, plus custom user presets saved under `%LocalAppData%\SE2 Combat Director\presets\`.
- **Live Threat Score & Codename (0–100):** Evaluates enemy strength minus player mitigation into tactical tiers from *Sector Cadets* (`0–15`) up to *OMEGA THREAT: PROTOCOL RAMBO* (`93–100`).

---

## What It Changes (In-Memory Vanilla Definitions Only)

All runtime gameplay tweaks are applied **strictly in memory** via `VRageCore.UpdateQueue` on the game thread and recorded once in `VanillaDefinitionSnapshotStore` before mutation:

| System | Vanilla Definitions Mutated In Memory |
| :--- | :--- |
| NPC Perception & AI | `PerceptionProfileDefinition` (`VisionMaxDistance`, FOV cosines, `HearingMaxDistance`, raycast interval), `AIControllerConfiguration` (`WakeDistance`/`SleepDistance`), `AITargetingDefinition` (`MinOpenFireHitChance`, `PreferredHitChance`, `ShootingAccuracy`), `ShareThreatWithAgents`, `WaitNode`, `CooldownNode`, `StandardFight` BT root, `AIMovementDefinition`, `NPCSpawnTableDefinition` |
| NPC & Boss HP | Native registered `StatDefinition` driven per-entity by `VirtualEffectiveHpController` (zero unregistered StatDefinition clones so HUD bars and ragdoll deaths work properly) |
| Player & Consumables | `Health.def` (`MaxValue`), `Hydrogen.def`, `Oxygen.def`, `Energy.def`, projectile damage tables (`Player_Character*` & `NPC_Character*`), cloned `StatEffect`s on `ConsumableMedikitSmall` and `ConsumableJetpackFuelTank`, `CharacterMovementComponentDefinition` |
| Sniper Rifle | `ProjectileRifle.Range`, `Rifle_GunToolDefinition` (deviations, RPM, cooldown + live `ProjectileWeaponData`), `GunToolCameraADSDefinition` (`FieldOfViewMultiplier`, `ADSSensitivityMultiplier`), `CharacterSocialIndicatorComponentDefinition.MaxDisplayDistance` |
| Loot & Weather | `NPC_InventoryLootTableDefinition`, `NPC_AmmoLootTier`, `Consumable_LootTierDefinition`, `FogModifier`, `WeatherEventDefinition`, `PlanetWeatherServerComponent` |

---

## World Save Safety & How to Turn Off

- **Zero World-Save Poisoning:** Never modifies `GameData` on disk and never saves plugin-created GUIDs into entities. Worlds saved while plugin NPCs are active load cleanly in vanilla Steam SE2 without the plugin (`P0-10` verified).
- **Reset Back to Standard:** Restores every snapshotted vanilla definition field, stops active directors, clears smoke/weather, and despawns plugin-spawned NPCs. *(UI note: already-spawned vanilla NPCs keep the stats they spawned with until despawned or replaced.)*
- **Clean Unload & Disable:** Closing Space Engineers 2 and launching normally from Steam (without `-plugins:`) leaves zero modifications behind.

---

## Co-op / Multiplayer Note (Q8)

Because player survivability (`MaxHealth`, damage scaling), consumables, and Sniper Rifle definitions are shared vanilla definitions in `DefinitionManager`, **player-side modifications apply to all connected players** in co-op sessions. Encounter directors and NPC spawning run server/host-side.

---

## Known Findings (`P0-15` NO-GO)

- **NPC Frag-Grenade Explosion Substitute (`P0-15`):** Disabled with an explanatory tooltip in the UI. Phase 0 live testing verified `ExplosionsServerSessionComponent.CreateExplosionAsync` with `Warhead50_ExplosionDefinition` produced no visible or audible explosion in SE2 VS4.1.
- **Native Grenades:** The plugin automatically scans `DefinitionManager` on world load (`NativeKeenGrenadesDetected`) so native Keen grenade settings activate automatically if Keen ships grenade definitions in a future SE2 update.

---

## Quick Start

### Prerequisites
- Windows 10/11 (x64)
- [.NET 10 SDK / Desktop Runtime](https://dotnet.microsoft.com/) (and `.NET 9` runtime for SE2's plugin host if building from source)
- Steam installation of **Space Engineers 2** (defaults to `C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers2`)

### Build & Run (From Source)
```powershell
# Build main WPF desktop solution (Debug or Release)
dotnet build SE2CombatDirector.slnx -c Release

# Build companion SE2 plugin (references local Steam SE2 DLLs with Private=false)
dotnet build companion/SE2CombatDirectorBridge/SE2CombatDirectorBridge.csproj -c Release

# Run unit + WPF STA binding tests (0 binding errors)
dotnet test SE2CombatDirector.slnx -c Release

# Launch WPF Control Panel (then click "Launch SE2 with Combat Director" inside the app)
.\Launch-SE2-WithCombatDirector.ps1
```

### Standalone Mode (Without the WPF App)
The plugin is 100% functional standalone without running the WPF desktop app:
1. Configure a profile once in the WPF app (clicks of **Apply Live** save to `%LocalAppData%\SE2 Combat Director\active-profile.json`), or leave absent for Vanilla Standard.
2. Launch Space Engineers 2 directly with the plugin:
   ```powershell
   .\Launch-SE2-WithCombatDirector.ps1 -Mode Direct
   ```
   Or launch both SE2 and the Control Panel together with a shared random session token:
   ```powershell
   .\Launch-SE2-WithCombatDirector.ps1 -Mode Both
   ```

**Authentication (fail-closed):** the plugin always requires a Bearer token. Resolution order (first match wins): `SE2_COMBAT_DIRECTOR_TOKEN` env var → one-shot `bridge-session.json` handoff (written by the launcher/WPF app for Steam's automatic relaunch) → `SE2_COMBAT_DIRECTOR_ALLOW_UNAUTHENTICATED` explicit opt-in → plugin-generated `%LocalAppData%\SE2 Combat Director\bridge.token` (user-only ACL, removed on exit). A standalone `-Mode Direct` launch without a token therefore generates `bridge.token`; the WPF Control Panel reads it automatically when no token is set in its environment, so no manual step is needed. In the Control Panel's Bridge & Launch Settings popover, the optional **Bearer Token** box is strictly for manual overrides — leaving it blank automatically tracks per-launch session tokens and rotates to fresh `bridge.token` files if SE2 restarts standalone.

### Build prerequisite: SE2-ProtoBridge-Core
The bridge plugin compiles the shared source-only kit [SE2-ProtoBridge-Core](../SE2-ProtoBridge-Core) (HTTP host, auth, lifecycle, reflection helpers, snapshot store) into its own DLL - no extra runtime assemblies. Check out `SE2-ProtoBridge-Core` as a sibling folder of this repo, or pass `-p:SE2ProtoBridgeCoreDir=<path>\` to `dotnet build`. The WPF app, Core and Tests projects do not need it.

### Create a Distributable Release Package
```powershell
.\Package-CombatDirector.ps1 -Version 1.0.0
```
Produces a clean zip under `artifacts\release\` and verifies zero Keen binaries (`VRage*`, `Game2*`, `SpaceEngineers2*`) are included.

### Profile & Log Storage (D8)
All user profiles and logs are stored outside SE2's AppData under `%LocalAppData%\SE2 Combat Director\`:
- `active-profile.json` — current standalone/live profile
- `presets\*.json` — saved custom presets
- `logs\bridge.log` — companion plugin diagnostics log

---

## Keen Software House Curation & Submission Notes

- **License:** MIT (`LICENSE`). Free, open-source community tool; never monetized or uploaded to Workshop/mod.io outside Keen plugin guidelines.
- **No Vendored Keen Binaries:** `SE2CombatDirector.slnx` (`App`, `Core`, `Contracts`, `Tests`) has **zero** references to Keen / `VRage*` / `Game2*` assemblies. `SE2CombatDirectorBridge.csproj` resolves local Steam `Game2\*.dll` exclusively with `<Private>false</Private>`.
- **No Harmony by Default:** Zero IL patching / Harmony hooks.
- **Standalone-First:** Plugin runs cleanly via `-plugins:SE2CombatDirectorBridge.dll` without requiring the external WPF app.
- **Loopback Security:** HTTP bridge binds strictly to `127.0.0.1:58422` (`SE2_COMBAT_DIRECTOR_PORT` / `SE2_COMBAT_DIRECTOR_TOKEN`), rejects non-loopback `Host` and browser `Origin` headers, requires `application/json` on `POST`, and fail-closed Bearer authentication via constant-time SHA-256 comparison (implemented by SE2-ProtoBridge-Core: env token -> handoff -> opt-in -> `bridge.token`), and enforces strict HTTP parsing (single `Host`, no `Transfer-Encoding`, bounded headers/body).

---

## Trademark & Non-Affiliation

*Space Engineers*, *Space Engineers 2*, *VRage*, and *Keen Software House* are trademarks of Keen Software House a.s. **SE2 Combat Director** is an unofficial community tool and is not affiliated with, endorsed by, or supported by Keen Software House a.s.
