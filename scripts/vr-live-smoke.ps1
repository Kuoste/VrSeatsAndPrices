param(
    [string]$From = "HKI",
    [string]$To = "TPE",
    [string]$Date = "2026-07-27",
    [string]$Train = "35"
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$hostProject = Join-Path $repoRoot "src\VrSeats.Host\VrSeats.Host.csproj"
$captureRoot = Join-Path $env:LOCALAPPDATA "VrSeats\captures"

if (-not (Test-Path $hostProject)) {
    Write-Error "Host project not found: $hostProject"
    exit 10
}

$beforeLatest = $null
if (Test-Path $captureRoot) {
    $beforeLatest = Get-ChildItem $captureRoot -Directory |
        Sort-Object LastWriteTime -Descending |
        Select-Object -First 1
}

Write-Host "Running occupancy smoke: $From -> $To on $Date train $Train"
& dotnet run --project $hostProject -- occupancy $From $To $Date $Train
if ($LASTEXITCODE -ne 0) {
    Write-Error "Occupancy command failed with exit code $LASTEXITCODE"
    exit $LASTEXITCODE
}

if (-not (Test-Path $captureRoot)) {
    Write-Error "Capture directory was not created: $captureRoot"
    exit 20
}

$latest = Get-ChildItem $captureRoot -Directory |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 1

if (-not $latest) {
    Write-Error "No capture directory found under $captureRoot"
    exit 21
}

if ($beforeLatest -and $latest.FullName -eq $beforeLatest.FullName) {
    Write-Warning "Latest capture folder did not change. Continuing with current latest capture."
}

$wagonReqs = @()
$objectCount = 0
$nullCount = 0
$seatFree = 0
$seatTaken = 0

Get-ChildItem $latest.FullName "*-v7.req.json" | Sort-Object Name | ForEach-Object {
    $req = Get-Content $_.FullName -Raw | ConvertFrom-Json
    if ($req.operationName -ne "getWagonMapData") {
        return
    }

    $wagonReqs += $_.Name

    $respPath = Join-Path $latest.FullName ($_.Name -replace "\.req", "")
    if (-not (Test-Path $respPath)) {
        return
    }

    $resp = Get-Content $respPath -Raw | ConvertFrom-Json
    if (-not $resp.data -or -not ($resp.data.PSObject.Properties.Name -contains "wagonMapData")) {
        return
    }

    if ($null -eq $resp.data.wagonMapData) {
        $nullCount++
        return
    }

    $objectCount++

    $mapJson = $resp.data.wagonMapData | ConvertTo-Json -Depth 30 -Compress
    $seatFree += ([regex]::Matches($mapJson, '"bookable":true')).Count
    $seatTaken += ([regex]::Matches($mapJson, '"bookable":false')).Count
}

Write-Host "Capture folder: $($latest.FullName)"
Write-Host "getWagonMapData requests: $($wagonReqs.Count)"
Write-Host "wagonMapData object responses: $objectCount"
Write-Host "wagonMapData null responses: $nullCount"
Write-Host "bookable=true count: $seatFree"
Write-Host "bookable=false count: $seatTaken"

if ($objectCount -lt 1) {
    Write-Error "Smoke check failed: no non-null wagonMapData responses were captured."
    exit 30
}

if (($seatFree + $seatTaken) -lt 1) {
    Write-Error "Smoke check failed: non-null wagonMapData had no seat availability markers."
    exit 31
}

Write-Host "Smoke check passed."
exit 0
