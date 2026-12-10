# Security Policy

## Security & Save-Safety Architecture

**SE2 Combat Director** is designed with strict local-only isolation and Space Engineers 2 world-save safety:

1. **Strict Loopback Binding (`127.0.0.1:58422`):** The in-game bridge listens exclusively on `127.0.0.1` (`SE2-ProtoBridge-Core`) and never binds to external network interfaces (`0.0.0.0` / `*`).
2. **Anti-CSRF & Constant-Time Bearer Auth:** Every request validates loopback `Host` headers, rejects browser `Origin` headers, enforces JSON `Content-Type` and payload-size caps, and requires constant-time SHA-256 Bearer token authentication.
3. **Windows User-Only File ACLs:** Per-session token handoff files (`bridge.token`, `bridge-session.json`, `launch-session.json`) under `%LocalAppData%\SE2 Combat Director\` are locked to the current Windows user SID via explicit NTFS ACLs (`WindowsUserOnlyFileAcl`), and `ui-settings.json` never writes Bearer tokens to disk.
4. **Zero Telemetry & Zero Child Processes:** Neither the WPF desktop app nor the companion SE2 plugin makes outbound internet connections, collects analytics, or spawns hidden shell/script processes.
5. **Zero `GameData` Edits & Zero Harmony:** All Space Engineers 2 definition changes run strictly in memory on `VRageCore.UpdateQueue`, snapshotted once in `VanillaDefinitionSnapshotStore`, and restored cleanly on Reset, world unload, and game exit. Zero Keen Software House binaries are ever bundled or redistributed.

## Supported Versions

| Version | Supported |
| :--- | :---: |
| `1.2.x` | Yes |
| `< 1.2.0` | Upgrade to latest GitHub Release |

## Reporting a Vulnerability

Please report security issues privately via [GitHub Security Advisories](https://github.com/SuperDK7/SE2-Combat-Director/security/advisories/new) rather than opening a public issue, including reproduction steps and affected version details.
