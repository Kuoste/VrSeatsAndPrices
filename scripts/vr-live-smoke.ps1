param(
    [string]$From = "HKI",
    [string]$To = "TPE",
    [string]$Date = (Get-Date).AddDays(14).ToString("yyyy-MM-dd"),
    [string]$Train = "",  # empty = first direct train of the day
    [string]$Configuration = "Debug"
)

# Manual live check of the seat-map flow: runs the occupancy self-test (the host closes itself when
# done), then verifies in the newest capture that wagonMap.getWagonMapData answered with seat data
# and that no sales session was created.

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
    $beforeLatest = Get-ChildItem $captureRoot -Directory -Filter "capture-*" |
        Sort-Object LastWriteTime -Descending |
        Select-Object -First 1
}

$hostArgs = @("occupancy", $From, $To, $Date)
if ($Train) { $hostArgs += $Train }
Write-Host "Running occupancy smoke: $From -> $To on $Date train $(if ($Train) { $Train } else { '(auto)' })"
& dotnet run --project $hostProject -c $Configuration -- @hostArgs
$hostExit = $LASTEXITCODE

$latest = Get-ChildItem $captureRoot -Directory -Filter "capture-*" |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 1

if ($hostExit -ne 0) {
    $errorFile = if ($latest) { Join-Path $latest.FullName "occupancy-error.txt" }
    if ($errorFile -and (Test-Path $errorFile)) { Get-Content $errorFile -TotalCount 5 | Write-Host }
    Write-Error "Occupancy command failed with exit code $hostExit"
    exit $hostExit
}

if (-not $latest) {
    Write-Error "No capture directory found under $captureRoot"
    exit 21
}

if ($beforeLatest -and $latest.FullName -eq $beforeLatest.FullName) {
    Write-Warning "Latest capture folder did not change. Continuing with current latest capture."
}

$mapFiles = @(Get-ChildItem $latest.FullName -Filter "*-wagonMap_getWagonMapData.json" | Sort-Object Name)
$saleFiles = @(Get-ChildItem $latest.FullName -Filter "*-sales_*.json")
$objectCount = 0
$seatFree = 0
$seatTaken = 0

foreach ($f in $mapFiles) {
    $resp = Get-Content $f.FullName -Raw | ConvertFrom-Json
    $map = @($resp)[0].result.data
    if ($null -eq $map -or $null -eq $map.coaches) { continue }

    $objectCount++
    $mapJson = $map | ConvertTo-Json -Depth 30 -Compress
    $seatFree += ([regex]::Matches($mapJson, '"bookable":true')).Count
    $seatTaken += ([regex]::Matches($mapJson, '"bookable":false')).Count
}

Write-Host "Capture folder: $($latest.FullName)"
Write-Host "getWagonMapData responses: $($mapFiles.Count) ($objectCount with coaches)"
Write-Host "sales.* calls: $($saleFiles.Count)"
Write-Host "bookable=true count: $seatFree"
Write-Host "bookable=false count: $seatTaken"

if ($saleFiles.Count -gt 0) {
    Write-Error "Smoke check failed: the run called sales.* endpoints; the seat flow must not create sales."
    exit 32
}

if ($objectCount -lt 1) {
    Write-Error "Smoke check failed: no wagon map with coaches was captured."
    exit 30
}

if (($seatFree + $seatTaken) -lt 1) {
    Write-Error "Smoke check failed: the wagon maps had no seat availability markers."
    exit 31
}

if ($seatFree -lt 1) {
    Write-Error "Smoke check failed: no seat was bookable on any segment. Is the train sold out? Try another -Train or -Date."
    exit 33
}

Write-Host "Smoke check passed."
exit 0
