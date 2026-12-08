param(
    [string]$Version = "1.0.0",
    [string]$SE2InstallDir = "C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers2",
    [string]$OutputDir = "",
    [switch]$SkipTests,
    [switch]$NoRestore
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"

$repoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$SE2InstallDir = $SE2InstallDir.TrimEnd('\', '/')
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $repoRoot "artifacts\release"
}

$packageName = "SE2-Combat-Director-$Version"
$stageDir = Join-Path $OutputDir $packageName
$zipPath = Join-Path $OutputDir "$packageName.zip"
$slnxPath = Join-Path $repoRoot "SE2CombatDirector.slnx"
$appProjPath = Join-Path $repoRoot "SE2CombatDirector.App\SE2CombatDirector.App.csproj"
$bridgeProjPath = Join-Path $repoRoot "companion\SE2CombatDirectorBridge\SE2CombatDirectorBridge.csproj"
$testDllPath = Join-Path $repoRoot "SE2CombatDirector.Tests\bin\Release\net10.0-windows\SE2CombatDirector.Tests.dll"

$buildCommonArgs = @("--disable-build-servers", "-m:1", "/nr:false")
if ($NoRestore) {
    $buildCommonArgs += "--no-restore"
}

Write-Host "1/5 Building SE2CombatDirector.slnx (Release)..." -ForegroundColor Cyan
& dotnet build $slnxPath -c Release @buildCommonArgs
if ($LASTEXITCODE -ne 0) {
    throw "SE2CombatDirector.slnx Release build failed (exit code $LASTEXITCODE)."
}

Write-Host "2/5 Building SE2CombatDirectorBridge (Release)..." -ForegroundColor Cyan
& dotnet build $bridgeProjPath -c Release "-p:SE2InstallDir=$SE2InstallDir" @buildCommonArgs
if ($LASTEXITCODE -ne 0) {
    throw "SE2CombatDirectorBridge Release build failed (exit code $LASTEXITCODE)."
}

if (!$SkipTests) {
    Write-Host "3/5 Running Release unit + STA binding tests..." -ForegroundColor Cyan
    & dotnet vstest $testDllPath
    if ($LASTEXITCODE -ne 0) {
        throw "SE2CombatDirector.Tests failed (exit code $LASTEXITCODE)."
    }

    $smokeExe = Join-Path $repoRoot "SE2CombatDirector.App\bin\Release\net10.0-windows\SE2CombatDirector.App.exe"
    $smokeReport = Join-Path $OutputDir "smoke-test-report.txt"
    New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
    $proc = Start-Process -FilePath $smokeExe -ArgumentList "--smoke-test", $smokeReport -Wait -PassThru
    if ($proc.ExitCode -ne 0) {
        throw "SE2CombatDirector.App --smoke-test failed with exit code $($proc.ExitCode)."
    }
    Write-Host "Smoke test passed (report: $smokeReport)." -ForegroundColor Green
} else {
    Write-Host "3/5 Skipping tests (-SkipTests)." -ForegroundColor Yellow
}

Write-Host "4/5 Publishing desktop app and staging companion plugin..." -ForegroundColor Cyan
if (Test-Path $stageDir) {
    Remove-Item -Path $stageDir -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $stageDir | Out-Null

& dotnet publish $appProjPath -c Release -o $stageDir --no-build --no-restore --disable-build-servers -m:1 /nr:false
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish SE2CombatDirector.App failed (exit code $LASTEXITCODE)."
}

$bridgeOutDir = Join-Path $repoRoot "companion\SE2CombatDirectorBridge\bin\Release\net9.0"
Copy-Item -Path (Join-Path $bridgeOutDir "SE2CombatDirectorBridge.dll") -Destination $stageDir -Force
Copy-Item -Path (Join-Path $bridgeOutDir "SE2CombatDirector.Contracts.dll") -Destination $stageDir -Force
Copy-Item -Path (Join-Path $repoRoot "Launch-SE2-WithCombatDirector.ps1") -Destination $stageDir -Force
Copy-Item -Path (Join-Path $repoRoot "README.md") -Destination $stageDir -Force
Copy-Item -Path (Join-Path $repoRoot "LICENSE") -Destination $stageDir -Force

# Clean-room compliance check: verify ZERO Keen/VRage/Game2 binaries are packaged
$forbidden = Get-ChildItem -Path $stageDir -Recurse -File | Where-Object {
    $_.Name -match '^(VRage|Game2|SpaceEngineers2)'
}
if ($forbidden) {
    $names = ($forbidden | Select-Object -ExpandProperty Name) -join ", "
    throw "Clean-room packaging violation: forbidden Keen binaries found in stage directory: $names"
}

Write-Host "5/5 Creating release archive '$zipPath'..." -ForegroundColor Cyan
if (Test-Path $zipPath) {
    Remove-Item -Path $zipPath -Force
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($stageDir, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)

Write-Host "Package ready: $zipPath" -ForegroundColor Green
