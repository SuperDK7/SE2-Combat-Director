param(
    [ValidateSet("App", "Direct", "Both")]
    [string]$Mode = "App",
    [string]$SE2InstallDir = "C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers2",
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [switch]$NoBuild,
    [switch]$NoRestore,
    [int]$Port = 0,
    [string]$Token = "",
    [switch]$PauseOnError
)

$ErrorActionPreference = "Stop"
$prevPort = $env:SE2_COMBAT_DIRECTOR_PORT
$prevToken = $env:SE2_COMBAT_DIRECTOR_TOKEN

function New-RandomHexToken {
    $bytes = New-Object byte[] 32
    [System.Security.Cryptography.RandomNumberGenerator]::Fill($bytes)
    return ([System.BitConverter]::ToString($bytes) -replace '-', '')
}

function Resolve-ProtoBridgePluginsArgument {
    param(
        [string]$PrimaryDllPath,
        [int]$PrimaryPort = 58422
    )

    $normalizedPrimary = [System.IO.Path]::GetFullPath($PrimaryDllPath)
    $resolved = New-Object System.Collections.Generic.List[string]
    $seenPaths = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    $seenIds = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    $claimedPorts = @{}

    [void]$resolved.Add($normalizedPrimary)
    [void]$seenPaths.Add($normalizedPrimary)
    [void]$seenIds.Add("SE2CombatDirectorBridge")
    if ($PrimaryPort -gt 0) { $claimedPorts[$PrimaryPort] = "SE2CombatDirectorBridge" }

    $registryPath = Join-Path $env:LOCALAPPDATA "SE2-ProtoBridge\plugins.json"
    if (Test-Path -LiteralPath $registryPath) {
        try {
            $info = Get-Item -LiteralPath $registryPath
            if ($info.Length -gt 0 -and $info.Length -le 65536 -and (($info.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -eq 0)) {
                $doc = Get-Content -LiteralPath $registryPath -Raw -Encoding UTF8 | ConvertFrom-Json
                if ($null -ne $doc -and $doc.schemaVersion -eq 1 -and $null -ne $doc.plugins) {
                    foreach ($entry in $doc.plugins) {
                        if ($null -eq $entry -or !$entry.enabled) { continue }
                        $id = "$($entry.pluginId)".Trim()
                        $dll = "$($entry.dllPath)".Trim()
                        if ([string]::IsNullOrWhiteSpace($id) -or [string]::IsNullOrWhiteSpace($dll)) { continue }
                        if ($dll.Contains(';') -or $dll.Contains('"') -or $dll.StartsWith('\\') -or !$dll.EndsWith('.dll', [System.StringComparison]::OrdinalIgnoreCase)) { continue }
                        $fullDll = [System.IO.Path]::GetFullPath($dll)
                        if ($seenIds.Contains($id) -or $seenPaths.Contains($fullDll)) { continue }
                        if (!(Test-Path -LiteralPath $fullDll)) { continue }
                        if ($null -ne $entry.defaultPort) {
                            $p = [int]$entry.defaultPort
                            if ($claimedPorts.ContainsKey($p)) { continue }
                            $claimedPorts[$p] = $id
                        }
                        [void]$seenIds.Add($id)
                        [void]$seenPaths.Add($fullDll)
                        [void]$resolved.Add($fullDll)
                    }
                }
            }
        }
        catch {
            Write-Warning "Unable to read shared ProtoBridge plugins.json; launching with primary plugin only."
        }
    }

    return "`"-plugins:$($resolved -join ';')`""
}

function Write-BridgeLaunchHandoff {
    # One-shot handoff (bridge-session.json, 180 s) so a Steam-relaunched SE2 process that lost the
    # environment variables can still authenticate. Atomic write (temp + move); user-profile ACL applies.
    param(
        [int]$HandoffPort,
        [string]$HandoffToken,
        [string]$FileName = "bridge-session.json"
    )

    $dir = Join-Path $env:LOCALAPPDATA "SE2 Combat Director"
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    $final = Join-Path $dir $FileName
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
    $rootDir = Split-Path -Parent $MyInvocation.MyCommand.Path
    $SE2InstallDir = $SE2InstallDir.TrimEnd('\', '/')

    if ($Port -lt 0 -or $Port -gt 65535) {
        throw "Invalid -Port value '$Port'. Specify 0 (default 58422) or a TCP port between 1 and 65535."
    }

    $effectivePort = if ($Port -gt 0) { $Port } else { 58422 }

    # Detect packaged release layout vs repository source layout
    $packagedAppExe = Join-Path $rootDir "SE2CombatDirector.App.exe"
    $packagedPluginDll = Join-Path $rootDir "SE2CombatDirectorBridge.dll"
    $slnxPath = Join-Path $rootDir "SE2CombatDirector.slnx"
    $bridgeProjPath = Join-Path $rootDir "companion\SE2CombatDirectorBridge\SE2CombatDirectorBridge.csproj"

    $isSourceRepo = (Test-Path $slnxPath) -and (Test-Path $bridgeProjPath)

    if ($isSourceRepo -and !$NoBuild) {
        $buildArgs = @("--disable-build-servers", "-m:1", "/nr:false")
        if ($NoRestore) {
            $buildArgs += "--no-restore"
        }

        if ($Mode -eq "App" -or $Mode -eq "Both") {
            Write-Host "Building SE2CombatDirector.slnx ($Configuration)..." -ForegroundColor Cyan
            & dotnet build $slnxPath -c $Configuration @buildArgs
            if ($LASTEXITCODE -ne 0) {
                throw "Failed to build SE2CombatDirector.slnx (exit code $LASTEXITCODE)."
            }
        }

        if ($Mode -eq "Direct" -or $Mode -eq "Both") {
            Write-Host "Building SE2CombatDirectorBridge ($Configuration)..." -ForegroundColor Cyan
            & dotnet build $bridgeProjPath -c $Configuration "-p:SE2InstallDir=$SE2InstallDir" @buildArgs
            if ($LASTEXITCODE -ne 0) {
                throw "Failed to build SE2CombatDirectorBridge (exit code $LASTEXITCODE)."
            }
        }
    }

    $appExePath = if (Test-Path $packagedAppExe) {
        $packagedAppExe
    } else {
        Join-Path $rootDir "SE2CombatDirector.App\bin\$Configuration\net10.0-windows\SE2CombatDirector.App.exe"
    }

    $pluginDllPath = if (Test-Path $packagedPluginDll) {
        $packagedPluginDll
    } else {
        Join-Path $rootDir "companion\SE2CombatDirectorBridge\bin\$Configuration\net9.0\SE2CombatDirectorBridge.dll"
    }

    $explicitTokenProvided = ![string]::IsNullOrWhiteSpace($Token)
    $effectiveToken = $Token.Trim()
    if ($Mode -eq "Both" -and [string]::IsNullOrWhiteSpace($effectiveToken)) {
        $effectiveToken = New-RandomHexToken
    }

    if ($Port -gt 0) {
        $env:SE2_COMBAT_DIRECTOR_PORT = "$effectivePort"
    }
    if (![string]::IsNullOrWhiteSpace($effectiveToken)) {
        $env:SE2_COMBAT_DIRECTOR_TOKEN = $effectiveToken
    }

    if ($Mode -eq "Direct" -or $Mode -eq "Both") {
        $se2ExePath = Join-Path $SE2InstallDir "Game2\SpaceEngineers2.exe"
        if (!(Test-Path $se2ExePath)) {
            throw "SpaceEngineers2.exe not found at '$se2ExePath'. Pass -SE2InstallDir to specify your Steam SE2 path."
        }
        if (!(Test-Path $pluginDllPath)) {
            throw "SE2CombatDirectorBridge.dll not found at '$pluginDllPath'. Build companion\SE2CombatDirectorBridge first."
        }

        $handoffPath = $null
        $launchSessionPath = $null
        if (![string]::IsNullOrWhiteSpace($effectiveToken)) {
            $handoffPath = Write-BridgeLaunchHandoff -HandoffPort $effectivePort -HandoffToken $effectiveToken -FileName "bridge-session.json"
            $launchSessionPath = Write-BridgeLaunchHandoff -HandoffPort $effectivePort -HandoffToken $effectiveToken -FileName "launch-session.json"
        }

        $pluginsArg = Resolve-ProtoBridgePluginsArgument -PrimaryDllPath $pluginDllPath -PrimaryPort $effectivePort
        Write-Host "Launching Space Engineers 2 with SE2CombatDirectorBridge..." -ForegroundColor Green
        Write-Host "Plugins arg: $pluginsArg" -ForegroundColor DarkCyan
        Write-Host "Loopback endpoint: http://127.0.0.1:$effectivePort" -ForegroundColor Cyan
        Write-Host "To turn off later, close SE2 and launch normally from Steam." -ForegroundColor Yellow
        try {
            Start-Process -FilePath $se2ExePath -ArgumentList $pluginsArg -WorkingDirectory (Split-Path -Parent $se2ExePath)
        }
        catch {
            if ($handoffPath) { Remove-Item -LiteralPath $handoffPath -Force -ErrorAction SilentlyContinue }
            if ($launchSessionPath) { Remove-Item -LiteralPath $launchSessionPath -Force -ErrorAction SilentlyContinue }
            throw
        }
    }

    if ($Mode -eq "App" -or $Mode -eq "Both") {
        if (!(Test-Path $appExePath)) {
            throw "SE2CombatDirector.App.exe not found at '$appExePath'. Build SE2CombatDirector.slnx first."
        }

        # A-07: Do not inject an auto-generated -Mode Both session token as a permanent SE2_COMBAT_DIRECTOR_TOKEN
        # env var into the WPF app; launch-session.json passes it cleanly while preserving 401 bridge.token rotation.
        if ($Mode -eq "Both" -and !$explicitTokenProvided) {
            if ($null -eq $prevToken) { Remove-Item Env:SE2_COMBAT_DIRECTOR_TOKEN -ErrorAction SilentlyContinue } else { $env:SE2_COMBAT_DIRECTOR_TOKEN = $prevToken }
        }

        Write-Host "Launching SE2 Combat Director Control Panel..." -ForegroundColor Green
        Start-Process -FilePath $appExePath -WorkingDirectory (Split-Path -Parent $appExePath)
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
