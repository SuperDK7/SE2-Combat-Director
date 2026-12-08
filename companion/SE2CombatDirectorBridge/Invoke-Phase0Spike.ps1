param(
    [string]$Test = "telemetry",
    [int]$Port = 58422,
    [string]$Token = "",
    [string]$ParamsJson = "{}"
)

$ErrorActionPreference = "Stop"
$baseUrl = "http://127.0.0.1:$Port"
$headers = @{}
if (![string]::IsNullOrWhiteSpace($Token)) {
    $headers["Authorization"] = "Bearer $($Token.Trim())"
}

function Invoke-BridgeGet([string]$path) {
    return Invoke-RestMethod -Method Get -Uri "$baseUrl$path" -Headers $headers -TimeoutSec 15
}

function Invoke-BridgePost([string]$path, [string]$bodyJson) {
    return Invoke-RestMethod -Method Post -Uri "$baseUrl$path" -Headers $headers -ContentType "application/json" -Body $bodyJson -TimeoutSec 15
}

function Run-One([string]$testId, [hashtable]$extra = @{}) {
    $payload = @{ test = $testId }
    foreach ($k in $extra.Keys) { $payload[$k] = $extra[$k] }
    $json = $payload | ConvertTo-Json -Depth 6 -Compress
    Write-Host "`n=== Running $testId ===" -ForegroundColor Cyan
    $res = Invoke-BridgePost "/api/v1/spike/run" $json
    $res | ConvertTo-Json -Depth 8 | Write-Host
    return $res
}

$health = Invoke-BridgeGet "/health"
Write-Host "Bridge Health: $($health.status) | gameReady=$($health.gameReady) | version=$($health.version)" -ForegroundColor Green

switch ($Test.ToLowerInvariant()) {
    "health" { $health | ConvertTo-Json -Depth 6 | Write-Host }
    "telemetry" { (Invoke-BridgeGet "/api/v1/telemetry") | ConvertTo-Json -Depth 8 | Write-Host }
    "reset" { (Invoke-BridgePost "/api/v1/reset" "{}") | ConvertTo-Json -Depth 6 | Write-Host }
    "all-safe" {
        Write-Host "Running automated non-destructive Phase 0 probes (P0-9, P0-8, P0-11, P0-1, P0-2, P0-3, P0-4, P0-5, P0-6, P0-12, P0-13, P0-14, P0-7, P0-15)..." -ForegroundColor Yellow
        Run-One "P0-9" | Out-Null
        Run-One "P0-8" | Out-Null
        Run-One "P0-11" | Out-Null
        Run-One "P0-1" @{ distance = 25; hostile = $true } | Out-Null
        Start-Sleep -Seconds 1
        Run-One "P0-2" @{ visionMaxDistance = 180 } | Out-Null
        Run-One "P0-3" @{ health = 500 } | Out-Null
        Run-One "P0-4" @{ range = 250 } | Out-Null
        Run-One "P0-5" | Out-Null
        Run-One "P0-6" @{ item = "medkit" } | Out-Null
        Run-One "P0-12" @{ sightRange = 250; engagementRange = 60 } | Out-Null
        Run-One "P0-13" @{ distance = 12; durationSeconds = 12; scale = 2.5 } | Out-Null
        Run-One "P0-14" @{ action = "spawn"; eventName = "Rain"; fogMultiplier = 3.0 } | Out-Null
        Start-Sleep -Seconds 2
        Run-One "P0-14" @{ action = "clear" } | Out-Null
        Run-One "P0-7" @{ distance = 22; dropHeight = 30 } | Out-Null
        Run-One "P0-15" @{ distance = 20; damageScalar = 0.2; radiusScalar = 0.3 } | Out-Null
        Write-Host "`nDone! Inspect results above and observe in-game behavior. Run with -Test reset when finished." -ForegroundColor Green
    }
    default {
        $obj = $ParamsJson | ConvertFrom-Json
        $ht = @{}
        if ($null -ne $obj) {
            $obj.PSObject.Properties | ForEach-Object { $ht[$_.Name] = $_.Value }
        }
        Run-One $Test $ht | Out-Null
    }
}
