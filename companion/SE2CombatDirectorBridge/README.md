# SE2CombatDirectorBridge (Standalone Companion Plugin — MIT)

Lightweight, loopback-only (`127.0.0.1:58422`) companion plugin for **Space Engineers 2** that drives all **SE2 Combat Director** definition patchers and combat directors in-game, and works **standalone** without the WPF Control Panel.

## Architectural & Safety Guardrails
- **Standalone-first:** Designed to run directly inside Space Engineers 2 via `-plugins:<path>\SE2CombatDirectorBridge.dll` (loads `%LocalAppData%\SE2 Combat Director\active-profile.json`, falling back to `Vanilla Standard`).
- **Zero vendored game binaries:** References local Steam `SpaceEngineers2\Game2\*.dll` with `<Private>false</Private>` (`0` Keen/VRage/Game2 DLLs copied to output).
- **Zero Harmony by default.**
- **No world-save poisoning:** Never modifies `GameData` on disk; never persists plugin-created GUIDs. Every mutated vanilla definition field is snapshotted once in `VanillaDefinitionSnapshotStore` and restored on `/api/v1/reset`, `BeforeDefinitionSetPopped`, or plugin unload.
- **Game-thread only:** All engine reads/writes run on `VRageCore.UpdateQueue` using timed `33 ms` / `500 ms` continuations.
- **Loopback security:** Binds exclusively to `127.0.0.1:58422` (`SE2_COMBAT_DIRECTOR_PORT` / `SE2_COMBAT_DIRECTOR_TOKEN`), rejecting non-loopback `Host` headers, browser `Origin` headers, and non-JSON POST requests, with **fail-closed** constant-time SHA-256 Bearer auth provided by [SE2-ProtoBridge-Core](../../../SE2-ProtoBridge-Core): `SE2_COMBAT_DIRECTOR_TOKEN` env -> one-shot handoff -> `SE2_COMBAT_DIRECTOR_ALLOW_UNAUTHENTICATED` opt-in -> plugin-generated `bridge.token` (user-only ACL, removed on exit). Build needs the kit as a sibling checkout or `-p:SE2ProtoBridgeCoreDir=<path>\`. Supports a one-shot `%LocalAppData%\SE2 Combat Director\bridge-session.json` handoff (`180 s` TTL, immediately deleted on read) so Bearer auth survives Steam's automatic `SteamAPI_RestartAppIfNecessary` relaunch.
- **Developer & AI Engineering Reference:** See [SE2_PROTO_BRIDGE_GUIDE.md](SE2_PROTO_BRIDGE_GUIDE.md) for verified SE2 VS4.1 runtime pitfalls, `VRageCore.UpdateQueue` rules, base-class reflection, Steam relaunch auth handoff, Virtual Effective-HP vs. `StatDefinition` RPCs, and vanilla GUIDs.
- **Trademark & Non-Affiliation:** *Space Engineers*, *Space Engineers 2*, *VRage*, and *Keen Software House* are trademarks of Keen Software House a.s. This plugin is an unofficial community tool and is not affiliated with or endorsed by Keen Software House a.s.

## Loopback Endpoints (`http://127.0.0.1:58422`)
| Method & Path | Purpose |
| :--- | :--- |
| `GET /health` | Confirms plugin liveness, game readiness, port, `AppDataPath`, log path, and runtime capabilities (`NativeKeenGrenadesDetected`, `NpcFragSubstituteSupported`). |
| `GET /api/v1/profile` | Returns the active sanitized `CombatDirectorProfile`, Threat Score (`0–100`), and Threat Codename. |
| `POST /api/v1/profile` | Applies a sanitized `CombatDirectorProfile` live on the game thread and optionally persists `%LocalAppData%\SE2 Combat Director\active-profile.json`. |
| `GET /api/v1/telemetry` | Live world snapshot (sessions, services, player position/owner, hostiles/Boatmen counts, wave #, countdown, nearest base block count & multiplier, smoke/paratrooper counts, active NPC list). |
| `POST /api/v1/actions/{action}` | Dispatches live director actions: `spawn-wave`, `spawn-paratroopers`, `unleash-rambo`, `clear-plugin-npcs`, `clear-weather`, `chaos-roll`, and `flashbang`. |
| `POST /api/v1/reset` | Restores all snapshotted vanilla definitions, despawns plugin-spawned NPCs, clears smoke/weather, and resets active profile to `Vanilla Standard`. |
| `POST /api/v1/spike/run` | Retained Phase 0 diagnostic spike harness (`P0-1`..`P0-15`). |

## Build & Launch
```powershell
dotnet build companion/SE2CombatDirectorBridge/SE2CombatDirectorBridge.csproj -c Release
.\companion\SE2CombatDirectorBridge\Launch-SE2-WithCombatDirector.ps1
```
