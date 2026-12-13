param(
    [string]$Version = "1.3.0",
    [string]$SE2InstallDir = "C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers2",
    [string]$OutputDir = "",
    [switch]$SkipTests,
    [switch]$NoRestore,
    [switch]$RefreshScreenshots
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"

$repoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$SE2InstallDir = $SE2InstallDir.TrimEnd('\', '/')
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $repoRoot "artifacts\release"
}

$packageName = "SE2-Combat-Director-v$Version-win-x64"
$stageDir = Join-Path $OutputDir $packageName
$zipPath = Join-Path $OutputDir "$packageName.zip"
$checksumsPath = Join-Path $OutputDir "SHA256SUMS.txt"
$slnxPath = Join-Path $repoRoot "SE2CombatDirector.slnx"
$appProjPath = Join-Path $repoRoot "SE2CombatDirector.App\SE2CombatDirector.App.csproj"
$bridgeProjPath = Join-Path $repoRoot "companion\SE2CombatDirectorBridge\SE2CombatDirectorBridge.csproj"
$testDllPath = Join-Path $repoRoot "SE2CombatDirector.Tests\bin\Release\net10.0-windows\SE2CombatDirector.Tests.dll"

$buildCommonArgs = @("--disable-build-servers", "-m:1", "/nr:false")
$localNuGetCache = Join-Path $env:USERPROFILE ".nuget\packages"
if ($NoRestore) {
    $buildCommonArgs += @("--no-restore", "-p:NuGetAudit=false")
}

Write-Host "1/6 Building SE2CombatDirector.slnx (Release, zero warnings)..." -ForegroundColor Cyan
& dotnet build $slnxPath -c Release -warnaserror @buildCommonArgs
if ($LASTEXITCODE -ne 0) {
    throw "SE2CombatDirector.slnx Release build failed (exit code $LASTEXITCODE)."
}

Write-Host "2/6 Building SE2CombatDirectorBridge (Release, zero warnings)..." -ForegroundColor Cyan
& dotnet build $bridgeProjPath -c Release -warnaserror "-p:SE2InstallDir=$SE2InstallDir" @buildCommonArgs
if ($LASTEXITCODE -ne 0) {
    throw "SE2CombatDirectorBridge Release build failed (exit code $LASTEXITCODE)."
}

if (!$SkipTests) {
    Write-Host "3/6 Running Release unit + WPF STA binding tests..." -ForegroundColor Cyan
    & dotnet vstest $testDllPath
    if ($LASTEXITCODE -ne 0) {
        throw "SE2CombatDirector.Tests failed (exit code $LASTEXITCODE)."
    }
} else {
    Write-Host "3/6 Skipping unit tests (-SkipTests)." -ForegroundColor Yellow
}

Write-Host "4/6 Publishing self-contained single-file win-x64 app (uncompressed for AV hygiene)..." -ForegroundColor Cyan
if (Test-Path $stageDir) {
    Remove-Item -Path $stageDir -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $stageDir | Out-Null

# Publish self-contained win-x64 uncompressed single-file executable:
# - Zero .NET 10 install required for gamers
# - Only 5 clean files in the extracted folder (no 250-DLL clutter)
# - EnableCompressionInSingleFile=false avoids self-extracting compression packer AV heuristics
$publishArgs = @(
    "publish", $appProjPath,
    "-c", "Release",
    "-r", "win-x64",
    "--self-contained", "true",
    "-o", $stageDir,
    "-p:PublishSingleFile=true",
    "-p:IncludeNativeLibrariesForSelfExtract=true",
    "-p:EnableCompressionInSingleFile=false",
    "-p:DebugType=None",
    "-p:DebugSymbols=false",
    "-p:SatelliteResourceLanguages=en",
    "--disable-build-servers", "-m:1", "/nr:false"
)
if ($NoRestore -and (Test-Path $localNuGetCache)) {
    $publishArgs += @("--source", $localNuGetCache, "-p:NuGetAudit=false")
}
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish SE2CombatDirector.App (self-contained win-x64) failed (exit code $LASTEXITCODE)."
}

# Re-restore RID-less solution assets so Visual Studio MSBuild (Ctrl+Shift+B / F5) never hits NETSDK1047 after win-x64 publish
$restoreArgs = @("restore", $slnxPath, "--verbosity", "quiet")
if ($NoRestore -and (Test-Path $localNuGetCache)) {
    $restoreArgs += @("--source", $localNuGetCache, "-p:NuGetAudit=false")
}
& dotnet @restoreArgs | Out-Null

# Remove any leftover .pdb or xml docs emitted into stageDir
Get-ChildItem -Path $stageDir -Recurse -File -Include "*.pdb","*.xml" | Remove-Item -Force

# Stage companion SE2 plugin + player quick-start docs (NO .ps1/.bat scripts, NO .pdb symbols)
$bridgeOutDir = Join-Path $repoRoot "companion\SE2CombatDirectorBridge\bin\Release\net9.0"
Copy-Item -Path (Join-Path $bridgeOutDir "SE2CombatDirectorBridge.dll") -Destination $stageDir -Force
Copy-Item -Path (Join-Path $bridgeOutDir "SE2CombatDirector.Contracts.dll") -Destination $stageDir -Force
Copy-Item -Path (Join-Path $repoRoot "HOW_TO_PLAY.txt") -Destination $stageDir -Force
Copy-Item -Path (Join-Path $repoRoot "LICENSE") -Destination $stageDir -Force

# Clean-room & AV hygiene compliance checks
$forbiddenKeen = Get-ChildItem -Path $stageDir -Recurse -File | Where-Object {
    $_.Name -match '^(VRage|Game2|SpaceEngineers2|Avalonia)'
}
if ($forbiddenKeen) {
    $names = ($forbiddenKeen | Select-Object -ExpandProperty Name) -join ", "
    throw "Clean-room packaging violation: forbidden Keen binaries found: $names"
}

$forbiddenScriptsOrPdbs = Get-ChildItem -Path $stageDir -Recurse -File | Where-Object {
    $_.Extension -in @(".ps1", ".bat", ".cmd", ".pdb")
}
if ($forbiddenScriptsOrPdbs) {
    $names = ($forbiddenScriptsOrPdbs | Select-Object -ExpandProperty Name) -join ", "
    throw "Release hygiene violation: scripts or debug symbols found in player package: $names"
}

Write-Host "5/6 Smoke-testing packaged self-contained SE2CombatDirector.App.exe..." -ForegroundColor Cyan
$packagedExe = Join-Path $stageDir "SE2CombatDirector.App.exe"
$smokeReport = Join-Path $OutputDir "smoke-test-report.txt"
$proc = Start-Process -FilePath $packagedExe -ArgumentList "--smoke-test", $smokeReport -Wait -PassThru
if ($proc.ExitCode -ne 0) {
    if (Test-Path $smokeReport) { Get-Content $smokeReport }
    throw "Packaged SE2CombatDirector.App.exe --smoke-test failed with exit code $($proc.ExitCode)."
}
Write-Host "Packaged smoke test passed (report: $smokeReport)." -ForegroundColor Green

if ($RefreshScreenshots) {
    $screenshotsDir = Join-Path $repoRoot "docs\images"
    Write-Host "   Capturing fresh storefront PNG screenshots into '$screenshotsDir'..." -ForegroundColor Cyan
    $shotProc = Start-Process -FilePath $packagedExe -ArgumentList "--capture-screenshots", $screenshotsDir -Wait -PassThru
    if ($shotProc.ExitCode -ne 0) {
        throw "Packaged SE2CombatDirector.App.exe --capture-screenshots failed with exit code $($shotProc.ExitCode)."
    }
    Write-Host "   Storefront screenshots refreshed." -ForegroundColor Green
}

Write-Host "6/6 Creating release archive '$zipPath' and SHA256SUMS.txt..." -ForegroundColor Cyan
$stampNow = Get-Date
Get-ChildItem -Path $stageDir -Recurse -File | ForEach-Object {
    $file = $_
    for ($attempt = 1; $attempt -le 10; $attempt++) {
        try {
            $file.CreationTime = $stampNow
            $file.LastWriteTime = $stampNow
            break
        } catch [System.IO.IOException] {
            if ($attempt -eq 10) { throw }
            Start-Sleep -Milliseconds 350
        }
    }
}
if (Test-Path $zipPath) {
    Remove-Item -Path $zipPath -Force
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($stageDir, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)

$zipHash = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
$zipFileName = Split-Path -Leaf $zipPath
[System.IO.File]::WriteAllText($checksumsPath, "$zipHash  $zipFileName`r`n", (New-Object System.Text.UTF8Encoding($false)))

$stagedFiles = (Get-ChildItem -Path $stageDir -File | Select-Object -ExpandProperty Name) -join ", "
$sizeMb = [Math]::Round((Get-Item $zipPath).Length / 1MB, 2)
Write-Host "Package ready: $zipPath ($sizeMb MB)" -ForegroundColor Green
Write-Host "Staged files ($((Get-ChildItem -Path $stageDir -File).Count)): $stagedFiles" -ForegroundColor Cyan
Write-Host "SHA-256: $zipHash  $zipFileName" -ForegroundColor Cyan
