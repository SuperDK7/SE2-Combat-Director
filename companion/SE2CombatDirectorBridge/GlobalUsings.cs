// SE2-ProtoBridge-Core (source-only kit) types are compiled into this assembly as `internal`.
// Bringing the kit's namespace into every file keeps existing call sites (BridgeDiagnosticsLogger,
// VanillaDefinitionSnapshotStore, SnapshotRestoreResult, ...) unchanged after the migration.
global using SE2ProtoBridgeCore;
