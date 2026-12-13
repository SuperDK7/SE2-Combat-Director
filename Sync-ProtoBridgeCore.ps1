param(
    [string]$SourceDir = "",
    [switch]$VerifyOnly
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
if ([string]::IsNullOrWhiteSpace($SourceDir)) {
    $SourceDir = [System.IO.Path]::GetFullPath((Join-Path $repoRoot "..\SE2-ProtoBridge-Core"))
}

$destRoot = Join-Path $repoRoot "companion\SE2ProtoBridgeCore"

if (-not (Test-Path (Join-Path $SourceDir "build\SE2ProtoBridgeCore.props"))) {
    throw "SE2-ProtoBridge-Core source checkout not found at '$SourceDir'. Pass -SourceDir <path> to sync."
}

$relativeFolders = @(
    "build",
    "src\Core",
    "src\Se2"
)

$expectedFiles = New-Object System.Collections.Generic.List[string]
$expectedFiles.Add("LICENSE")

foreach ($folder in $relativeFolders) {
    $srcFolder = Join-Path $SourceDir $folder
    if (-not (Test-Path $srcFolder)) {
        throw "Expected folder '$srcFolder' not found in SE2-ProtoBridge-Core."
    }

    $pattern = if ($folder -eq "build") { "*.*" } else { "*.cs" }
    Get-ChildItem -Path $srcFolder -File -Filter $pattern | Sort-Object Name | ForEach-Object {
        $expectedFiles.Add((Join-Path $folder $_.Name))
    }
}

if ($VerifyOnly) {
    $drifted = New-Object System.Collections.Generic.List[string]
    foreach ($rel in $expectedFiles) {
        $srcPath = Join-Path $SourceDir $rel
        $dstPath = Join-Path $destRoot $rel
        if (-not (Test-Path $dstPath)) {
            $drifted.Add("MISSING: $rel")
            continue
        }

        $srcHash = (Get-FileHash -Path $srcPath -Algorithm SHA256).Hash
        $dstHash = (Get-FileHash -Path $dstPath -Algorithm SHA256).Hash
        if ($srcHash -ne $dstHash) {
            $drifted.Add("DIFFERS: $rel")
        }
    }

    if ($drifted.Count -gt 0) {
        Write-Error ("Vendored companion\SE2ProtoBridgeCore is out of sync with '$SourceDir':`n - " + ($drifted -join "`n - "))
        exit 1
    }

    Write-Host "Vendored companion\SE2ProtoBridgeCore matches '$SourceDir' ($($expectedFiles.Count) files)." -ForegroundColor Green
    exit 0
}

if (Test-Path $destRoot) {
    Remove-Item -Path $destRoot -Recurse -Force
}

foreach ($rel in $expectedFiles) {
    $srcPath = Join-Path $SourceDir $rel
    $dstPath = Join-Path $destRoot $rel
    $dstDir = Split-Path -Parent $dstPath
    New-Item -ItemType Directory -Force -Path $dstDir | Out-Null
    Copy-Item -Path $srcPath -Destination $dstPath -Force
}

Write-Host "Synced $($expectedFiles.Count) SE2-ProtoBridge-Core runtime files into '$destRoot'." -ForegroundColor Green
