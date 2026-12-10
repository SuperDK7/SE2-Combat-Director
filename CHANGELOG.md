# Changelog

All notable changes to **SE2 Combat Director** are documented here.

## [1.2.1] — 2026-12-10 (Settings Persistence Fix, Pure DI/SoC Hardening & Storefront Showcase)

### Bug Fixes & Hardening
- **Fixed `ui-settings.json` Exit-Overwrite Bug (`A-05`):** Unified window geometry (`Left`, `Top`, `Width`, `Height`, `IsMaximized`) and user preferences (`Port`, `Se2InstallDirOverride`, `PluginDllPathOverride`, `AutoPollTelemetry`, `IsLiveDrawerOpen`, `ApplyCountdown*`) under `IAppUserSettingsStore` so closing the app never overwrites saved custom Space Engineers 2 paths or bridge settings.
- **Pure Constructor DI & Sibling Tab Decoupling (`A-01`, `A-02`, `R-03`):** Removed concrete fallback allocations in ViewModels, decoupled `SquadsAndModesTabViewModel` and `OperationsTabViewModel` settings builders, enabled `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` across all projects, and forwarded the companion launcher script to the root co-launch script.
- **Storefront Documentation, Live Screenshots & Community Trust (`R-04`):** Captured 5 live high-DPI storefront screenshots (`--capture-screenshots`), refreshed `README.md` with all `v1.2.x` gameplay features, and added `SECURITY.md`, `THIRD_PARTY_NOTICES.md`, and `.github/ISSUE_TEMPLATE/bug_report.md`.

## [1.2.0] — 2026-12-10 (Zero-G Jetpack Combat, Direct FMOD 3D Audio & Multi-Plugin Co-Launch)

### Highlights for Players
- **1-Click "Unzip & Play" Release Package (`SE2-Combat-Director-v1.2.0-win-x64.zip`):** Self-contained Windows x64 build — **zero `.NET` install required**, zero `.ps1`/`.bat` scripts, zero `.pdb` symbols, only 5 clean files in the extracted folder, plus `SHA256SUMS.txt`.
- **Zero-Gravity Jetpack Combat Mobility:** Space paratroopers, squads, and bosses now deploy in a 3D spherical combat shell (`18–56 m` standoff, `-10..+22 m` elevation, `1.25 s` retro-brake) and actively strafe and orbit targets in vacuum via `AIMovementComponent.HoldInAir` instead of stalling motionless.
- **Meltdown Blast Wave, Fireball & Fixed 3D Explosion Audio:** Replaced vanilla `VRage.Audio` one-shot pool calls (which silently stopped playing after pool exhaustion/reuse) with direct FMOD Studio 3D spatial playback + `ExplosionGeneric_Particle` / `ExplosionVoxel_V3` / `FragExplosion_Particle` visual effects, plus updated reactor meltdown fireball and blast wave effects.
- **Player Loadout Provisioning & Multi-Plugin Co-Launch:** Added dedicated player loadout provisioning UI/logic, ProtoBridge multi-plugin co-launch registry support, and a clear notice when Space Engineers 2 is already running.

### Bug Fixes & Hardening
- **FMOD Volume Clamp & Pool-Poisoning Fix:** Resolved sound cut-outs caused by exceeding FMOD max volume and bypassed `ExplosionEffectsSessionComponent` pool-poisoning / `ExpMetalMetal` active-count leaks.
- **`BackpackMalfunctionComponent` ECS Data Guard:** Guarded `Damage` / `Phase` reads against uninitialized or detached ECS component data.
- **Wingman & Solar Sensor Fixes:** Cleaned up wingman rover/spare-cockpit edge cases and solar night/day detection.

## [1.1.0] — 2026-12-08 (First Public Windows x64 Release — Space Engineers 2 `4.1.1` Ready)

### Highlights for Players
- **1-Click "Unzip & Play" Release Package (`SE2-Combat-Director-v1.1.0-win-x64.zip`):** Self-contained Windows x64 build — **zero `.NET` install required**, zero `.ps1`/`.bat` scripts, zero `.pdb` symbols, only 5 clean files in the extracted folder, plus `SHA256SUMS.txt`.
- **NEW `"WAR DEMO"` — Operation: Shock & Awe Guided Showcase:** Load into any SE2 world, click **`WAR DEMO`**, and Alt+Tab back into the game for a guided 5-wave showcase featuring:
  - Automatic starter **Rifle, 10× Rifle Ammo & 5× Medkits** stocked directly into your inventory during the 15-second prep countdown (with a fallback Armory crate if your backpack is full)
  - Immediate deployment of your talkative **SPERA Buddy Companion (`Valkyrie-1`)** with brisk radio threat callouts, 3D spatial voice barks, and real SE2 **Medkit** emergency trauma saves
  - Hero survivability buffs (`650 HP`, `78%` damage reduction, `20 HP/s` regen, `260 m` scoped rifle, **Auto Suit Night Vision** when dark, planet terrain craters disabled)
  - **5 guided 2-minute waves** (`<= 10` NPCs max) separated by a **full 1-minute clear & resupply cooldown** (Ghost Snipers & Pincer Squad → Airborne Paratroopers & Native Jetpack Troopers → Contested Supply Air-Drop & Raiders → Orbital Smoke Screen & Armored Boatmen → Heavy Vanguard Commander climax, with random per-wave storms/fog in later waves that lift cleanly on cooldown)!
- **Space Engineers 2 `4.1.1` ("Grenades, Grids & Jetpacks") Support:** Native Frag & Flashbang throwables, Jetpack Renegades & Jetpack Boatmen (`NPC_JetpackMovement` + backpack weak-spot scaling + malfunction safety), Tier 2/3 Block Schematic loot rewards, `4.1.1` encounter grid blocks, and Tactical Suit Night Vision toggle.
- **Zero-Friction Onboarding:**
  - Standardized **`Launch Proto SE2`** button with **multi-drive Steam `libraryfolders.vdf` auto-discovery** (`C:`, `D:`, `E:`, etc.) + automatic Folder Picker fallback.
  - Built-in **`? Guide`** flyout + **1-click `"Create Desktop Shortcut"`** (native COM, zero PowerShell).
  - Plain-English `HOW_TO_PLAY.txt` bundled right beside the app + unextracted-ZIP detector warning.
  - Preset **Import `.json` / Export `.json`** + persisted `ui-settings.json` (never storing Bearer tokens).

### Bug Fixes & Hardening
- **`VanillaStandard` 100% Vanilla Parity:** Fixed `Operations.BaseEscalation`, `GridCapture.EnableOffensiveGridCapture`, and `4.1.1` `DisableGrenadeVoxelDamage` / `GrenadeMaxVoxelHardness` so Vanilla Standard leaves all vanilla definitions and base directors untouched.
- **Wingman Unsaved-Edit Isolation:** Toggling Wingman deployment or changing tactical orders now patches only `Campaign.Wingman` on the persisted baseline without silently overwriting unapplied edits on other tabs.
- **Nemesis Boss Selection & Reset:** Fixed `rivalId` vs `nemesisId` payload mismatch, added `CanExecute` & confirmation guards, and synced roster resets with the live in-game bridge.
- **Engine Thread & Grid Safety:** Eliminated off-game-thread `DefinitionManager` lookup in `/health`, scoped base antenna brownouts strictly to the hacked grid (instead of world-wide), gated `/api/v1/spike/*` endpoints in Release builds, hardened `0`-byte/corrupt JSON recovery, and added user-only Windows ACLs on `bridge-session.json`.
- **Desktop Stability & AV Hygiene:** Replaced legacy PowerShell SAPI worker with native in-process Windows OneCore speech, added rolling `logs\app.log`, single-instance `Mutex`, and custom `CombatDirector.ico`.
