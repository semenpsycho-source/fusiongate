param([switch]$NoSteam)

# Starts the FusionGate controller (minimized) and then launches Crysis 2 Remastered through Steam.
$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$config = Join-Path $root "config.ini"
$controller = Join-Path $root "Controller\bin\FusionGateController.exe"

if (-not (Test-Path -LiteralPath $config)) {
    Write-Host "Не найден config.ini. Запусти install.ps1 или скопируй config.example.ini в config.ini." -ForegroundColor Red
    exit 1
}

if (-not (Test-Path -LiteralPath $controller)) {
    Write-Host "Не найден $controller. Сначала запусти install.ps1." -ForegroundColor Red
    exit 1
}

$steamId = ""
foreach ($line in Get-Content -LiteralPath $config -Encoding UTF8) {
    $t = $line.Trim()
    if ($t -match '^SteamAppId\s*=') { $steamId = ($t -split '=', 2)[1].Trim() }
}

$running = Get-Process -Name "FusionGateController" -ErrorAction SilentlyContinue
if (-not $running) {
    Start-Process -FilePath $controller -WorkingDirectory (Split-Path -Parent $controller) -WindowStyle Minimized
    Start-Sleep -Seconds 1
    Write-Host "FusionGate Controller запущен (значок в трее)." -ForegroundColor Green
}
else {
    Write-Host "FusionGate Controller уже запущен." -ForegroundColor Yellow
}

if (-not $NoSteam -and $steamId) {
    Start-Process ("steam://rungameid/" + $steamId)
    Write-Host "Запуск Crysis 2 Remastered через Steam (AppID $steamId)..." -ForegroundColor Green
}
