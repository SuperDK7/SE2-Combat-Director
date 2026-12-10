# SE2 Combat Director

**Turn Space Engineers 2 into a live, customizable planetary & zero-G warzone — 100% vanilla save-safe, zero game files modified.**

[![Download Latest Release](https://img.shields.io/badge/Download-v1.2.1%20Windows%20x64-2ea44f?style=for-the-badge&logo=windows)](https://github.com/SuperDK7/SE2-Combat-Director/releases/latest)

> **Verified for Space Engineers 2 `4.1.1` ("Grenades, Grids & Jetpacks")** — features **1-Button `WAR DEMO`**, **Zero-Gravity 3D Jetpack Troopers**, **Native Frag & Flashbang Throwables**, **Configurable Player Battle Loadout**, **Tactical Suit Night Vision**, **Meltdown Fireball & 360° FMOD Spatial Explosions**, a talkative SPERA Buddy Companion (**`Valkyrie-1`**), and **ProtoBridge Multi-Plugin Co-Launch**!

![SE2 Combat Director Control Panel — Enemies & Live Director Drawer](docs/images/control-panel-hero.png)

---

## Download & Play (60 Seconds — No Coding or .NET Install Needed)

1. **[Download `SE2-Combat-Director-v1.2.1-win-x64.zip` from GitHub Releases](https://github.com/SuperDK7/SE2-Combat-Director/releases/latest)** *(self-contained — includes everything you need; zero PowerShell scripts, zero `.NET` installation required)*.
2. **Right-click the `.zip` → Extract All...** into any folder (for example `Documents\SE2 Combat Director`).  
   *(Important: always extract the whole ZIP so `SE2CombatDirectorBridge.dll` stays next to the app.)*
3. **Double-click `SE2CombatDirector.App.exe`** *(optional: click **`? Guide` → Create Desktop Shortcut** in the top-right bar to pin an icon to your Desktop)*.  
   - *Windows SmartScreen note:* Because this is a free open-source community tool without a paid Microsoft signing certificate, Windows may show *"Windows protected your PC"* on first launch. Click **More info → Run anyway**.
4. **Click the green `Launch Proto SE2` button** on the left sidebar *(auto-discovers Steam libraries across `C:`, `D:`, `E:`, etc., and seamlessly co-launches alongside any other installed SE2 ProtoBridge plugins)*:
   - If Steam pops up **"Allow game launch?"** showing `-plugins:"...\SE2CombatDirectorBridge.dll"`, click **OK / Allow** — that is normal for SE2 plugins.
   - Load any Survival or Creative world. When the sidebar dot turns green (**`Connected · In World`**):
     - **Want a guided tour of everything?** Click **`WAR DEMO`** at the top, click **Yes**, **Alt+Tab back into Space Engineers 2**, and equip the **Rifle, Ammo & Medkits** automatically stocked in your inventory during the 15-second prep! Your talkative `Valkyrie-1` buddy deploys immediately (with `650 HP` hero armor, Auto Suit Night Vision when dark, and terrain crater protection) and announces each incoming threat across **5 guided 2-minute showcase waves** (`<= 12` NPCs max, separated by a **1-minute clear & resupply breather**, with random storms/fog in later waves).
     - **Or customize your own rules:** Pick any of the **12 built-in presets** or tune sliders across all 8 tabs, then click **Apply Live**.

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
- **Guided 5-Wave Live Showcase:** Stocks a **Rifle, 10× Rifle Ammo & 5× Medkits** directly in your inventory, buffs player survivability (`650 HP`, `78%` damage reduction, `20 HP/s` regen, `260 m` scoped Sniper Rifle, **Auto Suit Night Vision** when dark, planet terrain craters OFF), deploys your **talkative SPERA Wingman (`Valkyrie-1`)** immediately with real SE2 Medkit emergency support, and counts down **15 seconds** so you can equip your weapon. Then runs **5 guided 2-minute showcase waves** with a **full 1-minute clear & resupply cooldown** between waves—announcing each incoming threat via studio radio announcer & buddy callouts (Ghost Snipers & Pincer Squad → Airborne Paratroopers & Jetpack Troopers → Contested Supply Air-Drop & Raiders → Orbital Smoke Screen & Armored Boatmen → Heavy Boatman Commander Finale).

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

## Standalone Mode & Multi-Plugin Co-Launch

- **Co-Launches Automatically With Other SE2 ProtoBridge Tools:** Clicking **Launch Proto SE2** reads `%LocalAppData%\SE2-ProtoBridge\plugins.json` and launches Space Engineers 2 with all registered companion plugins together (and warns cleanly if SE2 is already running).
- **100% Standalone Mode (Without Keeping the Control Panel Open):**
  1. Configure a profile once in the Control Panel and click **Apply Live** (saved to `%LocalAppData%\SE2 Combat Director\active-profile.json`).
  2. Add this to **Steam → Space Engineers 2 → Properties → Launch Options**:
     ```text
     -plugins:"C:\Full\Path\To\SE2CombatDirectorBridge.dll"
     ```
  3. Launch Space Engineers 2 directly from Steam! *(Remove the Launch Option anytime to return to 100% vanilla SE2.)*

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
- Local Steam installation of **Space Engineers 2** (only required to build `companion/SE2CombatDirectorBridge`; the main `.slnx` desktop solution & all 223 tests build standalone without SE2)
- Sibling checkout of [SE2-ProtoBridge-Core](https://github.com/SuperDK7/SE2-ProtoBridge-Core) (source-only MSBuild kit compiled into `SE2CombatDirectorBridge.dll`):
  ```powershell
  git clone https://github.com/SuperDK7/SE2-ProtoBridge-Core.git
  git clone https://github.com/SuperDK7/SE2-Combat-Director.git
  ```

### Build, Test & Package
```powershell
# Build & test main WPF desktop solution (Debug & Release, 0 warnings)
dotnet build SE2CombatDirector.slnx -c Release -warnaserror
dotnet test SE2CombatDirector.slnx -c Release

# Build companion SE2 plugin (references local Steam SE2 DLLs with Private=false)
dotnet build companion/SE2CombatDirectorBridge/SE2CombatDirectorBridge.csproj -c Release -warnaserror

# Build self-contained 5-file player release zip + SHA256SUMS.txt (+ optional live screenshot refresh)
.\Package-CombatDirector.ps1 -Version 1.2.1 -RefreshScreenshots
```

---

## Trademark & Non-Affiliation

*Space Engineers*, *Space Engineers 2*, *VRage*, and *Keen Software House* are trademarks of Keen Software House a.s. **SE2 Combat Director** is an unofficial community tool and is not affiliated with, endorsed by, or supported by Keen Software House a.s.
