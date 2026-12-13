# SE2 Combat Director — AI Agent Rules (`AGENTS.md`)

## 1. Project Architecture & Clean-Room Boundaries

1. **`.NET 10` Main Desktop Solution (`SE2CombatDirector.slnx`):**
   - Strictly follow **MVVM**, **SOLID**, **Separation of Concerns (SoC)**, and **Dependency Injection (DI)**.
   - **Zero** references to Keen / `VRage*` / `Game2*` DLLs in any `.slnx` project (`App`, `Core`, `Contracts`, `Tests`).
   - `SE2CombatDirector.Contracts` targets `net9.0` so both the `net10.0` desktop solution and the `net9.0` in-game plugin can share DTOs, sanitizers, and pure math.
   - Verify all NuGet packages and class names against existing `.csproj` and `.cs` files (`0` warnings, `0` errors in both `Debug` and `Release`).
   - Allowed NuGet packages: `CommunityToolkit.Mvvm 8.4.0`, `Microsoft.Extensions.DependencyInjection 10.0.0`, `Microsoft.NET.Test.Sdk 17.13.0`, `xunit 2.9.3`, `xunit.runner.visualstudio 3.0.2`.

2. **Isolated In-Game Plugin (`companion/SE2CombatDirectorBridge/SE2CombatDirectorBridge.csproj`, `net9.0`, MIT):**
   - Separate from `.slnx`; references local Steam `SpaceEngineers2\Game2\*.dll` with `<Private>false</Private>` (`0` Keen DLLs copied to output, `0` vendored Keen binaries).
   - **Harmony stays OFF by default.**
   - **Plugin is fully functional standalone without the WPF app** (loads `%LocalAppData%\SE2 Combat Director\active-profile.json`; defaults to Vanilla).
   - **Proto Bridge Engineering Reference:** Read `companion/SE2CombatDirectorBridge/SE2_PROTO_BRIDGE_GUIDE.md` before modifying plugin lifecycle, reflection, threading, or SE2 definition-patching code.

3. **Non-Negotiable SE2 Runtime Safety Rules:**
   - **No world-save poisoning:** Never write to `GameData`. Never persist plugin-created GUIDs in saved entities. Edit only vanilla definitions in memory.
   - **Despawn plugin-spawned NPCs on world save/unload** unless Phase 0 proves saved NPCs reference vanilla data only.
   - **Snapshot before mutate:** Record every mutated vanilla definition field once in `VanillaDefinitionSnapshotStore`; restore completely on Reset and plugin unload.
   - **Game-thread only:** All engine reads/writes run on `VRageCore.UpdateQueue`.
   - **Loopback security:** Bind strictly to `127.0.0.1:58422` (`SE2_COMBAT_DIRECTOR_PORT` / `SE2_COMBAT_DIRECTOR_TOKEN`). The HTTP host, Host/Origin anti-CSRF checks and fail-closed Bearer auth (env -> handoff -> opt-in -> `bridge.token`) come from the shared kit `SE2-ProtoBridge-Core`, vendored in-repo at `companion/SE2ProtoBridgeCore/` (refreshed read-only from `../SE2-ProtoBridge-Core` via `Sync-ProtoBridgeCore.ps1` so single-repo builders like `se2pl.dev` compile standalone; do not re-implement kit code here).
   - **Desktop client / ViewModel auth token ownership:** Keep `BridgeConnectionViewModel.BearerToken` strictly for **manual user overrides** (never populate it with auto-discovered `bridge.token`, env, or launcher-generated tokens; check `ICombatBridgeClient.HasExplicitBearerTokenOverride`). Register launcher-minted per-launch tokens via `ICombatBridgeClient.SetLaunchSessionToken(...)` rather than `Configure(BearerToken: ...)`. `CombatBridgeClient.Configure(..., BearerToken: null)` clears any manual override while preserving active non-override tokens (`launch -> env -> bridge.token`), so `401` rotation adopts fresh `bridge.token` values across consecutive probes while manual overrides and `SE2_COMBAT_DIRECTOR_TOKEN` env tokens are never silently replaced.
   - **Shared kit:** `Se2PluginLifecycleHost`, `BridgeHostCore`, `BridgeDiagnosticsLogger`, `VanillaDefinitionSnapshotStore`, `BridgeReflectionHelpers` and `Se2SceneDiscoveryHelpers` live in `SE2-ProtoBridge-Core` (vendored at `companion/SE2ProtoBridgeCore/`). Combat-specific routes live in `CombatBridgeRouter`; keep Keen-touching code thin.
   - **Performance guards:** Enforce active-NPC cap (default 28, slider 8–60), auto-despawn distance (default 350 m, slider 250–450 m), and spawn budget (`<= 2` spawns/frame).

4. **Workspace Isolation:**
   - Never modify sibling repositories outside this workspace. Any ported code is read-only copy only.
