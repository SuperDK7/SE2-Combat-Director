param(
    [string]$SE2InstallDir = "C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers2",
    [string]$Configuration = "Release",
    [switch]$NoBuild,
    [int]$Port = 0,
    [string]$Token = "",
    [switch]$PauseOnError
)

$ErrorActionPreference = "Stop"
$repoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot "..\.."))
$rootLauncher = Join-Path $repoRoot "Launch-SE2-WithCombatDirector.ps1"

if (!(Test-Path $rootLauncher)) {
    throw "Root launcher script not found at '$rootLauncher'."
}

& $rootLauncher `
    -Mode "PluginOnly" `
    -SE2InstallDir $SE2InstallDir `
    -Configuration $Configuration `
    -NoBuild:$NoBuild `
    -Port $Port `
    -Token $Token `
    -PauseOnError:$PauseOnError
