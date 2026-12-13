# SE2CombatDirectorBridge (Standalone Companion Plugin — MIT)

Lightweight, loopback-only (`127.0.0.1:58422`) companion plugin for **Space Engineers 2** that drives all **SE2 Combat Director** definition patchers and combat directors in-game, and works **standalone** without the WPF Control Panel.

## Architectural & Safety Guardrails
- **Standalone-first (`se2pl.dev` Ready) with Native In-Game Tactical Menu (`F3`):** Runs directly inside Space Engineers 2 via SE2 Plugin Loader (`https://se2pl.dev/`) or `-plugins:<path>\SE2CombatDirectorBridge.dll` with zero external `.exe` required. Includes a pure-C# Avalonia `10.1.11` in-game tactical menu (`F3`, `Esc`/`×` closes) isolated behind a single `VRage.UI` adapter (`UI/InGameUiHost.cs`) for Player Health/Armor Buff Tiers, Battle Loadout, `WAR DEMO` Launch/Cancel, Clean-Slate World Cleanup, every `"Do This Now"` live action & `360° Explosions` toggle, and NPC Spawn Count sliders — plus cross-platform native `VRage.Input` hotkeys (`Ctrl+Alt+F8` WAR DEMO, `Ctrl+Alt+F9` Cycle Presets, `Ctrl+Alt+F10` Valkyrie-1 Wingman, `Ctrl+Alt+F12` Reset to Vanilla; disable via `SE2_COMBAT_DIRECTOR_DISABLE_HOTKEYS=1`), standalone Windows SAPI Male Wave Announcer & Female `Valkyrie-1` SWAT vocals, and auto-seeded `%LocalAppData%\SE2 Combat Director\presets\*.json`.
- **Zero vendored game binaries:** References local `Game2\*.dll` (`VRage.*`, `Game2.*`, `Avalonia.Base`, `Avalonia.Controls`, resolved via `SE2Game2Dir` → `Game2Dir` → `Game2` → `SE2Bin` → `$(SE2InstallDir)\Game2`) strictly with `<Private>false</Private>` (`0` Keen/Avalonia DLLs copied to output, `0` `.pdb` symbols in `Release`).
- **Zero Harmony by default.**
- **No world-save poisoning:** Never modifies `GameData` on disk; never persists plugin-created GUIDs. Every mutated vanilla definition field is snapshotted once in `VanillaDefinitionSnapshotStore` and restored on `/api/v1/reset`, `BeforeDefinitionSetPopped`, or plugin unload.
- **Game-thread only:** All engine reads/writes run on `VRageCore.UpdateQueue` using timed `33 ms` / `100 ms` / `500 ms` continuations.
- **Loopback security:** Binds exclusively to `127.0.0.1:58422` (`SE2_COMBAT_DIRECTOR_PORT` / `SE2_COMBAT_DIRECTOR_TOKEN`), rejecting non-loopback `Host` headers, browser `Origin` headers, and non-JSON POST requests, with **fail-closed** constant-time SHA-256 Bearer auth provided by the bundled MIT source kit [SE2ProtoBridgeCore](../SE2ProtoBridgeCore/): `SE2_COMBAT_DIRECTOR_TOKEN` env -> one-shot handoff -> `SE2_COMBAT_DIRECTOR_ALLOW_UNAUTHENTICATED` opt-in -> plugin-generated `bridge.token` (user-only ACL, removed on exit). No external sibling checkout is required (`-p:SE2ProtoBridgeCoreDir=<path>\` remains overridable for kit development). Supports a one-shot `%LocalAppData%\SE2 Combat Director\bridge-session.json` handoff (`180 s` TTL, immediately deleted on read) so Bearer auth survives Steam's automatic `SteamAPI_RestartAppIfNecessary` relaunch.
- **Developer & AI Engineering Reference:** See [SE2_PROTO_BRIDGE_GUIDE.md](SE2_PROTO_BRIDGE_GUIDE.md) for verified SE2 VS4.1 runtime pitfalls, `VRageCore.UpdateQueue` rules, base-class reflection, Steam relaunch auth handoff, Virtual Effective-HP vs. `StatDefinition` RPCs, and vanilla GUIDs.
- **Trademark & Non-Affiliation:** *Space Engineers*, *Space Engineers 2*, *VRage*, and *Keen Software House* are trademarks of Keen Software House a.s. This plugin is an unofficial community tool and is not affiliated with or endorsed by Keen Software House a.s.

## Loopback Endpoints (`http://127.0.0.1:58422`)
| Method & Path | Purpose |
| :--- | :--- |
| `GET /health` | Confirms plugin liveness, game readiness, port, `AppDataPath`, log path, and runtime capabilities (`NativeKeenGrenadesDetected`, `NpcFragSubstituteSupported`). |
| `GET /api/v1/profile` | Returns the active sanitized `CombatDirectorProfile`, Threat Score (`0–100`), and Threat Codename. |
| `POST /api/v1/profile` | Applies a sanitized `CombatDirectorProfile` live on the game thread and optionally persists `%LocalAppData%\SE2 Combat Director\active-profile.json`. |
| `GET /api/v1/telemetry` | Live world snapshot (sessions, services, player position/owner, hostiles/Boatmen counts, wave #, countdown, nearest base block count & multiplier, smoke/paratrooper counts, active NPC list). |
| `POST /api/v1/actions/{action}` | Dispatches live director actions (`spawn-wave`, `spawn-paratroopers`, `unleash-rambo`, `clear-plugin-npcs`, `clear-weather`, `clear-all-previous`, `chaos-roll`, `flashbang`, `surround-explosion-test`, `start-war-demo`, `stop-war-demo`, `grant-player-loadout`, world operations, wingman, nemesis, requisition, etc.). |
| `POST /api/v1/reset` | Restores all snapshotted vanilla definitions, despawns plugin-spawned NPCs, clears smoke/weather, and resets active profile to `Vanilla Standard`. |
| `POST /api/v1/spike/run` | Dev-only Phase 0 diagnostic spike harness (`Debug` builds or `-p:IncludePhase0Spike=true`; excluded from `Release` compilation). |

## Build & Launch
```powershell
# Self-contained Release build (auto-resolves Game2Dir / Game2 / SE2Bin / SE2InstallDir)
dotnet build companion/SE2CombatDirectorBridge/SE2CombatDirectorBridge.csproj -c Release -warnaserror

# Optional local dev launch script
.\companion\SE2CombatDirectorBridge\Launch-SE2-WithCombatDirector.ps1
```
