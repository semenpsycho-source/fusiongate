# Checks that the FusionGateDiag mod answers inside PvZ Fusion.
# Start PvZ Fusion first, then run: powershell -NoProfile -ExecutionPolicy Bypass -File scripts\Check-Mod.ps1
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$config = Join-Path $root "config.ini"
$port = "18472"

if (Test-Path -LiteralPath $config) {
    foreach ($line in Get-Content -LiteralPath $config -Encoding UTF8) {
        $t = $line.Trim()
        if ($t -match '^ModPort\s*=') { $port = ($t -split '=', 2)[1].Trim() }
    }
}

$url = "http://127.0.0.1:$port/status"
try {
    $response = Invoke-RestMethod -Uri $url -TimeoutSec 3
    Write-Host "OK: мод FusionGateDiag отвечает на $url" -ForegroundColor Green
    Write-Host ("Мод: {0} {1}" -f $response.mod, $response.version)
    if ($response.state) {
        $response.state.PSObject.Properties | ForEach-Object { Write-Host ("  {0} = {1}" -f $_.Name, $_.Value) }
    }
}
catch {
    Write-Host "FAILED: мод не отвечает на $url" -ForegroundColor Red
    Write-Host "Проверь, что PvZ Fusion запущен, MelonLoader установлен, а FusionGateDiag.dll лежит в папке Mods." -ForegroundColor Yellow
    exit 1
}
