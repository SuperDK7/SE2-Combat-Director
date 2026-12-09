# Changelog

All notable changes to **SE2 Combat Director** are documented here.

## [1.1.0] — 2026-12-08 (First Public Windows x64 Release — Space Engineers 2 `4.1.1` Ready)

### Highlights for Players
- **1-Click "Unzip & Play" Release Package (`SE2-Combat-Director-v1.1.0-win-x64.zip`):** Self-contained Windows x64 build — **zero `.NET` install required**, zero `.ps1`/`.bat` scripts, zero `.pdb` symbols, only 5 clean files in the extracted folder, plus `SHA256SUMS.txt`.
- **NEW `"WAR DEMO"` — Operation: Shock & Awe Showcase Button:** Load into any SE2 world, click **`WAR DEMO`**, and Alt+Tab back into the game for a staged 5-wave blockbuster showcase featuring:
  - Immediate deployment of your talkative **SPERA Buddy Companion (`Valkyrie-1`)** with rapid SWAT radio comms & 3D spatial voice barks
  - Hero survivability buffs (`650 HP`, `78%` damage reduction, `20 HP/s` regen, `260 m` scoped rifle, planet terrain craters disabled)
  - 15-second countdown -> rolling storm & fog -> Pincer Infantry & Ghost Snipers -> Orbital Paratroopers & Native Jetpack Troopers -> Contested Supply Air-Drop & Grenade/Explosive Salvos -> Orbital Smoke Screen & Armored Boatmen -> Heavy Vanguard Commander climax!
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
