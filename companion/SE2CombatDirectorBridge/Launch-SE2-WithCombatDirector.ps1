param(
    [string]$SE2InstallDir = "C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers2",
    [string]$Configuration = "Release",
    [switch]$NoBuild,
    [int]$Port = 0,
    [string]$Token = "",
    [switch]$PauseOnError
)

$ErrorActionPreference = "Stop"
$prevPort = $env:SE2_COMBAT_DIRECTOR_PORT
$prevToken = $env:SE2_COMBAT_DIRECTOR_TOKEN

function Write-BridgeLaunchHandoff {
    # One-shot handoff (bridge-session.json, 180 s) so a Steam-relaunched SE2 process that lost the
    # environment variables can still authenticate. Atomic write (temp + move); user-profile ACL applies.
    param([int]$HandoffPort, [string]$HandoffToken)

    $dir = Join-Path $env:LOCALAPPDATA "SE2 Combat Director"
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    $final = Join-Path $dir "bridge-session.json"
    $temp = "$final.$([guid]::NewGuid().ToString('N')).tmp"
    $json = [ordered]@{
        port        = $HandoffPort
        bearerToken = $HandoffToken
        issuedUtc   = [DateTimeOffset]::UtcNow.ToString("o")
    } | ConvertTo-Json -Compress
    try {
        [System.IO.File]::WriteAllText($temp, $json, (New-Object System.Text.UTF8Encoding($false)))
        Move-Item -LiteralPath $temp -Destination $final -Force
    }
    finally {
        if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue }
    }
    return $final
}

try {
    $SE2InstallDir = $SE2InstallDir.TrimEnd('\', '/')
    $exePath = Join-Path $SE2InstallDir "Game2\SpaceEngineers2.exe"
    if (!(Test-Path $exePath)) {
        throw "SpaceEngineers2.exe not found at '$exePath'. Pass -SE2InstallDir to specify your Steam SE2 path."
    }

    $pluginDir = Split-Path -Parent $MyInvocation.MyCommand.Path
    $dllPath = Join-Path $pluginDir "bin\$Configuration\net9.0\SE2CombatDirectorBridge.dll"

    if (!$NoBuild -or !(Test-Path $dllPath)) {
        Write-Host "Building SE2CombatDirectorBridge ($Configuration)..." -ForegroundColor Cyan
        & dotnet build (Join-Path $pluginDir "SE2CombatDirectorBridge.csproj") -c $Configuration "-p:SE2InstallDir=$SE2InstallDir"
        if ($LASTEXITCODE -ne 0) {
            throw "Failed to build SE2CombatDirectorBridge (exit code $LASTEXITCODE)."
        }
    }

    if (!(Test-Path $dllPath)) {
        throw "Expected built plugin DLL not found at '$dllPath'."
    }

    if ($Port -lt 0 -or $Port -gt 65535) {
        throw "Invalid -Port value '$Port'. Specify 0 (default 58422) or a TCP port between 1 and 65535."
    }

    if ($Port -gt 0) {
        $env:SE2_COMBAT_DIRECTOR_PORT = "$Port"
    }
    if (![string]::IsNullOrWhiteSpace($Token)) {
        $env:SE2_COMBAT_DIRECTOR_TOKEN = $Token.Trim()
    }

    $handoffPath = $null
    if (![string]::IsNullOrWhiteSpace($Token)) {
        $handoffPath = Write-BridgeLaunchHandoff -HandoffPort $(if ($Port -gt 0) { $Port } else { 58422 }) -HandoffToken $Token.Trim()
    }

    Write-Host "Launching Space Engineers 2 with SE2CombatDirectorBridge plugin..." -ForegroundColor Green
    Write-Host "Loopback endpoint: http://127.0.0.1:$(if ($Port -gt 0) { $Port } else { 58422 })" -ForegroundColor Cyan
    Write-Host "To turn off later, simply close SE2 and launch normally from Steam." -ForegroundColor Yellow
    try {
        Start-Process -FilePath $exePath -ArgumentList "`"-plugins:$dllPath`"" -WorkingDirectory (Split-Path -Parent $exePath)
    }
    catch {
        if ($handoffPath) { Remove-Item -LiteralPath $handoffPath -Force -ErrorAction SilentlyContinue }
        throw
    }
}
catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    if ($PauseOnError) {
        try { Read-Host "Press Enter to close this window" | Out-Null } catch { }
    }
    throw
}
finally {
    if ($null -eq $prevPort) { Remove-Item Env:SE2_COMBAT_DIRECTOR_PORT -ErrorAction SilentlyContinue } else { $env:SE2_COMBAT_DIRECTOR_PORT = $prevPort }
    if ($null -eq $prevToken) { Remove-Item Env:SE2_COMBAT_DIRECTOR_TOKEN -ErrorAction SilentlyContinue } else { $env:SE2_COMBAT_DIRECTOR_TOKEN = $prevToken }
}
