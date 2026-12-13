# SE2 Combat Director

**Turn Space Engineers 2 into a live, customizable planetary & zero-G warzone — 100% vanilla save-safe, zero game files modified.**

[![Download Latest Release](https://img.shields.io/badge/Download-v1.3.0%20Windows%20x64-2ea44f?style=for-the-badge&logo=windows)](https://github.com/SuperDK7/SE2-Combat-Director/releases/latest)

> **Verified for Space Engineers 2 `4.1.1` ("Grenades, Grids & Jetpacks")** — now with a **Native In-Game Tactical Command Menu (`F3`)**, **Clean-Slate World Reset**, **1-Button `WAR DEMO`** with **Pre-Wave Supply Air-Drops**, **Cave & Indoor CQB Awareness**, **Standalone Male Wave Announcer + Female `Valkyrie-1` SWAT Vocals**, **Zero-Gravity 3D Jetpack Troopers**, **Native Frag & Flashbang Throwables**, **Configurable Player Battle Loadout**, **Tactical Suit Night Vision**, **Meltdown Fireball & 360° FMOD Spatial Explosions**, and **SE2 Plugin Loader (`se2pl.dev`) Standalone Support**!

![SE2 Combat Director Control Panel — Enemies & Live Director Drawer](docs/images/control-panel-hero.png)

---

## Download & Play (60 Seconds — No Coding or .NET Install Needed)

1. **[Download `SE2-Combat-Director-v1.3.0-win-x64.zip` from GitHub Releases](https://github.com/SuperDK7/SE2-Combat-Director/releases/latest)** *(self-contained — includes everything you need; zero PowerShell scripts, zero `.NET` installation required)*.
2. **Right-click the `.zip` → Extract All...** into any folder (for example `Documents\SE2 Combat Director`).  
   *(Important: always extract the whole ZIP so `SE2CombatDirectorBridge.dll` stays next to the app.)*
3. **Double-click `SE2CombatDirector.App.exe`** *(optional: click **`? Guide` → Create Desktop Shortcut** in the top-right bar to pin an icon to your Desktop)*.  
   - *Windows SmartScreen note:* Because this is a free open-source community tool without a paid Microsoft signing certificate, Windows may show *"Windows protected your PC"* on first launch. Click **More info → Run anyway**.
4. **Click the green `Launch Proto SE2` button** on the left sidebar *(auto-discovers Steam libraries across `C:`, `D:`, `E:`, etc., and seamlessly co-launches alongside any other installed SE2 ProtoBridge plugins)*:
   - If Steam pops up **"Allow game launch?"** showing `-plugins:"...\SE2CombatDirectorBridge.dll"`, click **OK / Allow** — that is normal for SE2 plugins.
   - Load any Survival or Creative world. When the sidebar dot turns green (**`Connected · In World`**):
     - **Control right inside Space Engineers 2:** Press **`F3`** in-game at any time to open the native **In-Game Tactical Command Menu** (Player Health/Armor Buff Tiers, Battle Loadout, **`WAR DEMO`** Launch/Cancel, **`Clear All Previous`**, every **`"Do This Now"`** live action & `360° Explosions` toggle, and **NPC Spawn Count** sliders) — changes stay synced with the Windows Control Panel!
     - **Want a guided tour of everything?** Click **`WAR DEMO`** in-game (or press **`Ctrl + Alt + F8`**) to start 5 guided showcase waves with **pre-Wave-1 & between-wave Supply Air-Drops**, vanilla `100 HP` combat by default (or your chosen `F3` Health Buff Tier), `Valkyrie-1` wingman with `30 s` SWAT check-ins & `25 s` auto-respawn, and cave-smart spawns!
     - **Or customize every detail in the Desktop Control Panel:** Pick any of the **12 built-in presets** or tune sliders across all 8 tabs, then click **Apply Live**.

### Quick FAQ
- **Will this break or corrupt my Space Engineers 2 saves?** **No.** All tweaks happen strictly in memory (`VanillaDefinitionSnapshotStore`). Zero `GameData` files are ever modified on disk, Harmony is **OFF**, and worlds saved during combat load 100% cleanly in normal vanilla SE2.
- **How do I go back to normal vanilla Space Engineers 2?** Click **Reset** inside the app, or simply close SE2 and launch it normally from Steam.
- **How do I uninstall?** Just delete the extracted folder (and optionally delete `%LocalAppData%\SE2 Combat Director`).
- **Does it work in Co-op / Multiplayer?** Yes — the host runs Combat Director. Note that shared player definitions (Max Health, Sniper Rifle range/zoom, medkits) apply to all connected players in the host's session.

---

## Visual Tour — Inside the Control Panel

| Long-Range Sniper Rifle & Custom Battle Loadout | Tactical Smoke, Planet Storms & Native `4.1.1` Grenades |
| :---: | :---: |
| ![Player & Battle Loadout Tab](docs/images/player-loadout-tab.png) | ![Smoke, Weather & Grenades Tab](docs/images/smoke-weather-tab.png) |
| **World Operations, Convoys, Bunkers & Reactor Meltdown** | **Talkative Wingman (`Valkyrie-1`), Nemesis Rivals & Radio Deck** |
| ![World Operations Tab](docs/images/operations-tab.png) | ![Allies & Campaign Tab](docs/images/allies-campaign-tab.png) |

---

## Features

### 1-Button **`WAR DEMO`** — Operation: Shock & Awe
- **Guided 5-Wave Live Showcase:** Stocks a **Rifle, 10× Rifle Ammo & 5× Medkits** directly in your inventory, keeps **vanilla `100 HP` / `1.0×` damage / `0` passive regen** by default (or honors your chosen `F3` Health Buff Tier, restoring your previous preset when `WAR DEMO` ends), equips a `260 m` scoped Sniper Rifle with **Auto Suit Night Vision** when dark and planet terrain craters OFF, deploys your **talkative SPERA Wingman (`Valkyrie-1`)** immediately with real SE2 Medkit emergency support, and counts down **15 seconds** so you can equip your weapon. Then runs **5 guided showcase waves** with a **30-second clear & resupply cooldown** between waves—announcing each incoming threat via studio radio announcer & buddy callouts (Ghost Snipers & Pincer Squad → Airborne Paratroopers & Jetpack Troopers → Contested Supply Air-Drop & Raiders → Orbital Smoke Screen & Armored Boatmen → Heavy Boatman Commander Finale).

### 8 Control Panel Tabs
1. **Enemies** — Separate **Sight Range** vs. **Engagement Range**, FOV, Hearing, Reaction time, Accuracy, per-NPC **Health Multiplier** (Virtual Effective-HP), Move Speed, Squad Alert Radius, Squad Size, **Boatman Mix Ratio**, **Native `4.1.1` Jetpack Troopers** (ratio, thrust, backpack weak-spot scaling + ECS safety), **Zero-Gravity 3D Jetpack Combat** (active 3D orbiting & strafing in vacuum), Smarter Tactics, Grid-Size Scaling (`1.0×–2.25×`), and **Ghost Snipers**.
2. **Squads & Modes** — Periodic **Siege Waves** (Approach / Pincer / 360° Surround / Random, escalating), **False-Safety Ambush**, **Orbital & Zero-G Paratroopers** (planetary chute drops or 3D spherical zero-G jetpack insertion with descent smoke/flares), **Complete Chaos** doctrine mode, and **Safety Guardrails** (max active plugin NPCs `8–60`, auto-despawn `250–450 m`, `<= 2` spawns/frame, despawn-on-save/unload, corpse cleanup).
3. **Player & Loadout** — Max Health, Damage Taken Multiplier, Bullet Damage vs. NPCs, Out-of-Combat Regen, Move Speed, Medkit Heal/Cooldown/Duration, Jetpack Fuel & Suit Reserves, **Long-Range Sniper Rifle Mode** (range, ADS/hipfire spread, RPM, scope zoom + sensitivity scaling, HUD health bar distance), and **Battle Loadout & Starting Gear** (top-up-to-minimum Rifle, Pistol, Rocket Launcher, Frag/Flashbangs, Medkits, Suit Batteries & Jetpack Fuel on Wingman deploy, world load, or 1-click **Give Loadout Now**).
4. **Loot & Supply Drops** — Presets (`Vanilla`, `Generous`, `Supply Line`, `Custom`), NPC backpack ammo & consumables, **native Frag & Flashbang grenade drops**, rare **Tier 2/3 Block Schematic rewards**, optional floating ground drops, and **Contested Supply Air-Drop Crates** with signal fire/smoke beacons.
5. **Smoke, Weather & Grenades** — Tactical smoke particles with 3D NPC sight occlusion, planet-biome storms (`Rain`, `DenseRain`, `AcidRain`, `Snow`, `Snowstorm`, `Sandstorm`, `MeteorShower`, `Random`) + Fog density + weather sight reduction, **Native `4.1.1` Frag & Flashbang throwable tuning** with optional **zero terrain crater protection**, and **360° Direct FMOD Spatial Explosions** (pool-leak-free 3D blast audio & particles).
6. **Boss (Protocol: RAMBO)** — Armored Boatman or **Jetpack Boatman Boss** (`300–5,000+` HP, default `3,300`), selectable weapon mode (`Heavy Rifle`, `Rocket + Rifle Hybrid`, `Rocket Barrage`), custom sight/accuracy/speed, and `0–8` escort guards.
7. **World Operations** — **Expedition Cargo Pods & Derelict Satellites**, **Offensive Grid Capture & Base Antenna Defense**, **Armored Convoys**, **Enemy Command Bunkers**, **Reactor Meltdown Evacuation** (configurable fireball, shockwave blast radius & fallout windstorm), **Downed SPERA VIP Rescue**, and **Orbital Landing Pods**.
8. **Allies & Campaign** — **Friendly SPERA Wingman / Wingwoman (`Valkyrie-1`)** with Follow/Hold/Guard/Medic orders, Jetpack Boost catch-up, rover/ship spare-cockpit passenger boarding, Last-Stand Emergency Revive, and **Talkative Buddy Comms**; persistent **Bounty & Nemesis Rivals** + **Requisition Support** call-ins; **Base Siege Escalation** & **Night-Ops Stealth / Suit Night Vision**; and an in-process **44.1 kHz Windows OneCore Tactical Radio & Music Deck** (zero child processes).

### Per-Stat Randomization, 12 Presets & Live Threat Score
- Every stat row supports **Fixed** or **Randomize (Min/Max)** per NPC/spawn, with uncapped numeric input.
- **12 Built-In Presets** (`Vanilla Standard`, `Eagle-Eye Patrol`, `Rifle Parity Max`, `Ghost Recon & Overwatch`, `Boatman Shock Battalion`, `Verdure Siege Protocol`, `Protocol: RAMBO`, `Complete Chaos`, `Spec-Ops Night Infiltration`, `Planetary Convoy & Outpost War`, `Nemesis Uprising`, `Omega Base Evacuation`) plus **Custom Presets** with **Import `.json` / Export `.json`** sharing.
- **Live Threat Score & Codename (`0–100`)** scaling from *Sector Cadets* up to *OMEGA THREAT: PROTOCOL RAMBO*.

---

## Standalone Mode, SE2 Plugin Loader (`se2pl.dev`) & Multi-Plugin Co-Launch

- **100% Standalone In-Game Play (No External `.exe` Required):**
  Install `SE2CombatDirectorBridge` through **SE2 Plugin Loader (`https://se2pl.dev/`)** or via Steam Launch Options (`-plugins:"C:\Full\Path\To\SE2CombatDirectorBridge.dll"`). Once loaded into a Survival world (or Creative world if `AllowInCreativeWorlds` is enabled), your Battle Loadout and `Valkyrie-1` auto-deploy on world start with a 12-second anti-ambush grace window (togglable in-game), leftover plugin battles/unclaimed encounter grids auto-clear and the active combat preset resets to `Vanilla Standard` (**Clean Slate**), and you have both the full **In-Game Tactical Menu** and quick hotkeys:
  - **`F3`** — Open / Close the **Native In-Game Tactical Menu** (`Esc` or `×` also closes):
    - **Pinned Header:** Preset picker + `Apply Preset`, 1-click **`WAR DEMO` Launch / Cancel**, **`Clear All Previous`**, `Reset Vanilla`, and live Threat/Hostiles status.
    - **Tab 1 — `Player & Loadout`:** 3-way Player Health/Armor Buff Tier (`No Extra Health` / `More Extra Health` / `Max Extra Health`), Scoped Sniper Rifle, Zero Terrain Craters, Creative Mode unlock, Clean-Slate on World Load, Auto-Deploy Support, and full Battle Loadout + **`Give Loadout Now`**.
    - **Tab 2 — `"Do This Now" Actions`:** Live **`360° Surround Explosions`** toggle + every live action button (Waves, Paratroopers, Supply Drops, Rambo Boss, Flashbang, Night Vision, Chaos Roll, Convoy, Enemy Bunker, Expedition Drop, VIP Rescue, Landing Pod, Reactor Meltdown Start/Cancel, `Valkyrie-1` + Orders, Nemesis, and Requisition Support).
    - **Tab 3 — `NPC Spawn Counts`:** Squad Size, Max Active NPC Cap, Boatman %, Jetpack %, Enemy HP ×, Periodic Waves + Interval, and Voice Announcer / SWAT vocals toggle.
  - **`Ctrl + Alt + F8`** — Start / Stop **`WAR DEMO`** (5 guided showcase waves + pre-wave & between-wave Supply Air-Drops + `Valkyrie-1`)
  - **`Ctrl + Alt + F9`** — Cycle through all **12 Built-In Combat Presets** (automatically saved to `active-profile.json`)
  - **`Ctrl + Alt + F10`** — Deploy / Dismiss friendly SPERA Wingman (**`Valkyrie-1`**)
  - **`Ctrl + Alt + F12`** — Reset all in-memory mutations & despawn plugin NPCs back to **`Vanilla Standard`**
  - **JSON Preset Tuning:** On first boot, all 12 built-in presets + `war-demo.json` are written to `%LocalAppData%\SE2 Combat Director\presets\`. Copy any preset to `%LocalAppData%\SE2 Combat Director\active-profile.json` (or save via `F3`; uncheck Clean-Slate on World Load if you want a non-vanilla preset to stay armed across world restarts). Set `SE2_COMBAT_DIRECTOR_DISABLE_HOTKEYS=1` to disable hotkeys or `SE2_COMBAT_DIRECTOR_NO_AUTO_START_SUPPORT=1` to disable world-start auto-support.
- **Co-Launches Automatically With Other SE2 ProtoBridge Tools:** Clicking **Launch Proto SE2** in the optional Windows Control Panel reads `%LocalAppData%\SE2-ProtoBridge\plugins.json` and launches Space Engineers 2 with all registered companion plugins together (and stays in safe `Vanilla Standby` whenever `active-profile.json` is absent or set to `Vanilla Standard`).

---

## Architecture, Save Safety & Security (Keen Curation Notes)

- **Clean-Room & MIT Licensed ([`LICENSE`](LICENSE)):** `SE2CombatDirector.slnx` (`App`, `Core`, `Contracts`, `Tests`) has **zero** references to Keen / `VRage*` / `Game2*` assemblies. `SE2CombatDirectorBridge.csproj` resolves local Steam `Game2\*.dll` exclusively with `<Private>false</Private>` (`0` Keen binaries ever packaged or redistributed).
- **Harmony OFF & In-Memory Only:** Zero IL patching, zero `GameData` disk edits. Every mutated vanilla definition field is snapshotted once in `VanillaDefinitionSnapshotStore` on `VRageCore.UpdateQueue` and cleanly restored on Reset, world unload, and plugin exit.
- **Loopback-Only Security ([`SECURITY.md`](SECURITY.md)):** HTTP bridge binds strictly to `127.0.0.1:58422` (`SE2-ProtoBridge-Core`), rejects non-loopback `Host` and browser `Origin` headers, enforces constant-time SHA-256 Bearer auth (`env` → one-shot user-ACL `bridge-session.json` handoff → `bridge.token`), and stores user data strictly outside SE2's AppData under `%LocalAppData%\SE2 Combat Director\`.
- **Known `P0-15` Note:** Legacy `Warhead50` `CreateExplosionAsync` NPC frag substitute stays permanently disabled (replaced by Keen's native `4.1.1` Frag & Flashbang throwables).

---

## Building From Source (Developers)

### Prerequisites
- Windows 10/11 (x64) with [.NET 10 SDK](https://dotnet.microsoft.com/) and `.NET 9` SDK/Runtime
- Local Steam installation of **Space Engineers 2** (only required to build `companion/SE2CombatDirectorBridge`; the main `.slnx` desktop solution & all tests build standalone without SE2)
- **Self-contained single-repo checkout:** The `SE2-ProtoBridge-Core` source-only runtime kit is bundled in [`companion/SE2ProtoBridgeCore/`](companion/SE2ProtoBridgeCore/) — no separate repository clone is required:
  ```powershell
  git clone https://github.com/SuperDK7/SE2-Combat-Director.git
  ```
  *(Pass `-p:Game2Dir="<path-to-Game2>"` or `-p:SE2InstallDir="<path-to-SpaceEngineers2>"` if Space Engineers 2 is installed in a custom directory.)*

### Build, Test & Package
```powershell
# Build & test main WPF desktop solution (Debug & Release, 0 warnings)
dotnet build SE2CombatDirector.slnx -c Release -warnaserror
dotnet test SE2CombatDirector.slnx -c Release

# Build companion SE2 plugin (references local Steam SE2 DLLs with Private=false)
dotnet build companion/SE2CombatDirectorBridge/SE2CombatDirectorBridge.csproj -c Release -warnaserror

# Build self-contained 5-file player release zip + SHA256SUMS.txt (+ optional live screenshot refresh)
.\Package-CombatDirector.ps1 -Version 1.3.0 -RefreshScreenshots
```

---

## Trademark & Non-Affiliation

*Space Engineers*, *Space Engineers 2*, *VRage*, and *Keen Software House* are trademarks of Keen Software House a.s. **SE2 Combat Director** is an unofficial community tool and is not affiliated with, endorsed by, or supported by Keen Software House a.s.
