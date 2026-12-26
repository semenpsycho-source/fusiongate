param(
    [string]$PvzDir = "",
    [switch]$NoPrompt,
    [switch]$SkipModInstall,
    [switch]$NoWinget
)

# FusionGate installer.
# Checks dependencies, creates config.ini, builds the controller and the mod,
# and copies the mod into the PvZ Fusion Mods folder.

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$config = Join-Path $root "config.ini"
$configExample = Join-Path $root "config.example.ini"

function Write-Step([string]$Text) { Write-Host ""; Write-Host "== $Text ==" -ForegroundColor Cyan }
function Write-Ok([string]$Text) { Write-Host "OK: $Text" -ForegroundColor Green }
function Write-Warn([string]$Text) { Write-Host "!! $Text" -ForegroundColor Yellow }
function Write-Fail([string]$Text) { Write-Host "ERROR: $Text" -ForegroundColor Red }

function Get-ConfigValue([string]$Path, [string]$Key, [string]$Fallback) {
    if (-not (Test-Path -LiteralPath $Path)) { return $Fallback }
    foreach ($line in Get-Content -LiteralPath $Path -Encoding UTF8) {
        $t = $line.Trim()
        if ($t -match ("^" + [regex]::Escape($Key) + "\s*=")) {
            return ($t -split '=', 2)[1].Trim()
        }
    }
    return $Fallback
}

function Set-ConfigValue([string]$Path, [string]$Key, [string]$Value) {
    $lines = @()
    if (Test-Path -LiteralPath $Path) { $lines = @(Get-Content -LiteralPath $Path -Encoding UTF8) }
    $done = $false
    $out = foreach ($line in $lines) {
        if (-not $done -and $line.Trim() -match ("^" + [regex]::Escape($Key) + "\s*=")) {
            $done = $true
            "$Key=$Value"
        }
        else { $line }
    }
    if (-not $done) { $out = @($out) + @("$Key=$Value") }
    Set-Content -LiteralPath $Path -Value $out -Encoding UTF8
}

function Test-DotnetSdk {
    try {
        $sdks = @(& dotnet --list-sdks 2>$null)
    }
    catch { return $false }
    foreach ($s in $sdks) {
        if ($s -match '^(\d+)\.') {
            if ([int]$Matches[1] -ge 8) { return $true }
        }
    }
    return $false
}

Write-Host "FusionGate install" -ForegroundColor Cyan
Write-Host "Folder: $root"

# 1. .NET SDK
Write-Step "1. Проверка .NET SDK"
if (-not (Test-DotnetSdk)) {
    Write-Warn ".NET SDK 8 не найден. Нужен для сборки Controller и мода."
    if (-not $NoWinget) {
        $winget = Get-Command winget -ErrorAction SilentlyContinue
        if ($winget) {
            Write-Host "Установка Microsoft.DotNet.SDK.8 через winget..."
            & winget install --id Microsoft.DotNet.SDK.8 -e --accept-source-agreements --accept-package-agreements
            $env:Path = [Environment]::GetEnvironmentVariable("Path", "Machine") + ";" + [Environment]::GetEnvironmentVariable("Path", "User")
        }
        else {
            Write-Warn "winget не найден. Установи .NET SDK 8 вручную: https://dotnet.microsoft.com/download/dotnet/8.0"
        }
    }
    if (-not (Test-DotnetSdk)) {
        Write-Fail "Нет .NET SDK 8. Установи его с https://dotnet.microsoft.com/download/dotnet/8.0 и запусти install.ps1 снова."
        exit 1
    }
}
$sdkLine = (@(& dotnet --list-sdks) | Select-Object -Last 1)
Write-Ok ".NET SDK: $sdkLine"

# 2. config.ini
Write-Step "2. Настройка config.ini"
if (-not (Test-Path -LiteralPath $config)) {
    Copy-Item -LiteralPath $configExample -Destination $config
    Write-Ok "Создан config.ini из config.example.ini"
}

$current = Get-ConfigValue $config "PvzDir" ""
if ($PvzDir) { $current = $PvzDir }
$current = $current.Trim('"')
$pvzExeName = Get-ConfigValue $config "PvzExe" "PlantsVsZombiesRH.exe"

function Test-PvzDir([string]$dir) {
    if (-not $dir) { return $false }
    if (-not (Test-Path -LiteralPath (Join-Path $dir $pvzExeName))) { return $false }
    return $true
}

while (-not (Test-PvzDir $current)) {
    if ($NoPrompt) {
        Write-Fail "Папка PvZ Fusion не найдена: '$current'. Запусти install.ps1 с параметром -PvzDir 'D:\путь\к\PvZ Fusion' или укажи путь в config.ini."
        exit 1
    }
    Write-Host "Нужна папка PvZ Fusion. В ней должны лежать $pvzExeName и папка MelonLoader." -ForegroundColor Yellow
    $answer = Read-Host "Вставь полный путь к папке PvZ Fusion (например D:\Games\PvZ Fusion)"
    $current = $answer.Trim().Trim('"')
}

Set-ConfigValue $config "PvzDir" $current
$pvzExe = Join-Path $current $pvzExeName
Write-Ok "PvZ Fusion: $current"

$melon = Join-Path $current "MelonLoader\net6\MelonLoader.dll"
if (-not (Test-Path -LiteralPath $melon)) {
    Write-Fail "В папке PvZ Fusion нет MelonLoader (не найден MelonLoader\net6\MelonLoader.dll)."
    Write-Host "Установи MelonLoader в папку PvZ Fusion (см. README, раздел 'Что нужно установить заранее'), потом запусти install.ps1 снова." -ForegroundColor Yellow
    exit 1
}
Write-Ok "MelonLoader найден"

# 3. Steam and Crysis (only a hint, games are not checked here)
Write-Step "3. Проверка игр"
Write-Warn "Crysis 2 Remastered и Steam проверяются только при запуске. Убедись, что игра куплена в Steam и установлена."

# 4. Build Controller
Write-Step "4. Сборка FusionGateController"
$ctrlProj = Join-Path $root "Controller\FusionGateController.csproj"
& dotnet build $ctrlProj -c Release --nologo
if ($LASTEXITCODE -ne 0) { Write-Fail "Сборка Controller не удалась."; exit 1 }
$ctrlExe = Join-Path $root "Controller\bin\FusionGateController.exe"
if (-not (Test-Path -LiteralPath $ctrlExe)) { Write-Fail "Не найден $ctrlExe после сборки."; exit 1 }
Write-Ok "Controller собран: Controller\bin\FusionGateController.exe"

# 5. Build mod
Write-Step "5. Сборка мода FusionGateDiag"
$modProj = Join-Path $root "FusionGateDiag\FusionGateDiag.csproj"
# Pass the game folder through an environment variable: MSBuild splits -p values on commas.
$env:FUSIONGATE_PVZ_DIR = $current
& dotnet build $modProj -c Release --nologo
if ($LASTEXITCODE -ne 0) { Write-Fail "Сборка мода не удалась."; exit 1 }
$modDll = Join-Path $root "FusionGateDiag\bin\FusionGateDiag.dll"
if (-not (Test-Path -LiteralPath $modDll)) { Write-Fail "Не найден $modDll после сборки."; exit 1 }
Write-Ok "Мод собран: FusionGateDiag\bin\FusionGateDiag.dll"

# 6. Install mod
if (-not $SkipModInstall) {
    Write-Step "6. Установка мода в PvZ Fusion"
    $modsDir = Join-Path $current "Mods"
    New-Item -ItemType Directory -Force -Path $modsDir | Out-Null
    $target = Join-Path $modsDir "FusionGateDiag.dll"
    if (Get-Process -Name "PlantsVsZombiesRH" -ErrorAction SilentlyContinue) {
        Write-Warn "PvZ Fusion запущен. Закрой игру и перезапусти install.ps1, иначе новая DLL не загрузится."
    }
    Copy-Item -LiteralPath $modDll -Destination $target -Force
    Write-Ok "Мод установлен: $target"
}

# Ярлык на рабочем столе
Write-Step "7. Ярлык на рабочем столе"
$desktop = [Environment]::GetFolderPath("Desktop")
$shortcutPath = Join-Path $desktop "FusionGate Controller.lnk"
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($shortcutPath)
$shortcut.TargetPath = "powershell.exe"
$shortcut.Arguments = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"`"$(Join-Path $root 'scripts\Start-FusionGate.ps1')`"`""
$shortcut.WorkingDirectory = $root
$shortcut.Description = "FusionGate Controller"
$shortcut.Save()
Write-Ok "Ярлык: $shortcutPath"

Write-Host ""
Write-Host "Установка завершена." -ForegroundColor Green
Write-Host "Запуск: ярлык FusionGate Controller на рабочем столе (или run.bat)."
Write-Host "Логи:   $(Join-Path $root (Get-ConfigValue $config 'LogsDir' 'logs'))"
