# FusionGate

FusionGate связывает **Crysis 2 Remastered** и **Plants vs Zombies Fusion 2.7**
(сборка на MelonLoader). Смерть в Crysis 2 открывает следующий незавершённый
уровень кампании в PvZ Fusion. Прогресс PvZ сохраняется, засчитывается только
успешное завершение уровня. После победы Crysis размораживается, и можно нажать
Enter, чтобы загрузить последнее сохранение.

Поддерживаются только **Crysis 2 Remastered** и **PvZ Fusion 2.7**. Другие игры
не поддерживаются.

## Как это работает

Проект состоит из двух частей и работает на одном компьютере через локальный
HTTP (`127.0.0.1`).

1. **FusionGateDiag** — мод для PvZ Fusion (MelonLoader, .NET 6).
   - Читает состояние игры через reflection.
   - Поднимает локальный HTTP-сервер на `127.0.0.1:18472`:
     - `GET /status` — текущее состояние игры в JSON;
     - `POST /start_level?N` — запуск уровня N;
     - `POST /start_next`, `POST /mark?текст` — служебные команды.
   - Пишет лог изменений состояния.

2. **FusionGateController** — внешняя программа на C# (.NET 8, Windows Forms,
   значок в трее).
   - Следит за окном Crysis 2 Remastered (`Crysis2Remastered.exe`).
   - Определяет экран смерти по цветам полосы экрана.
   - Замораживает Crysis (`NtSuspendProcess`), чтобы таймер и игра не шли,
     пока идёт PvZ.
   - Запускает PvZ Fusion заранее в фоне, скрывает и замораживает окно до
     нужного момента.
   - Показывает окно PvZ поверх окна Crysis без рамки и запускает следующий
     незавершённый уровень.
   - Ждёт подтверждения победы: `advLevelCompleted[уровень] == true`.
   - Если PvZ закрыли без победы, перезапускает игру и повторяет тот же
     уровень.
   - После победы ждёт 3 секунды (сохранение), закрывает PvZ, возвращает
     фокус в Crysis и размораживает его.

## Требования

- Windows 10/11 x64.
- Steam и **Crysis 2 Remastered** (платная игра, AppID `2096600`).
- **PvZ Fusion 2.7** (фанатская сборка Plants vs. Zombies Fusion).
- **MelonLoader** (.NET 6) для PvZ Fusion.
- **.NET SDK 8** — для сборки из исходников (`install.ps1` может поставить
  через `winget`).
- Inno Setup 6 — только если собираете установщик сами.

Не входят и не распространяются: exe и ассеты игр, MelonLoader, другие моды
PvZ, декомпилированный код игры, сохранения.

## Установка из установщика (.exe)

Готовый установщик: `FusionGate_Setup_1.0.0.exe` (сборка из
`installer/FusionGate.iss`).

1. Запустите установщик.
2. Выберите папку установки (по умолчанию `C:\Program Files\FusionGate`).
3. На шаге «Папка PvZ Fusion» укажите папку с `PlantsVsZombiesRH.exe`.
4. На шаге «Игра» оставьте `Crysis2Remastered` или введите имя процесса
   основной игры без `.exe`.
5. Нажмите «Далее» и «Установить».
6. После установки появится ярлык **FusionGate** (по выбору — на рабочем
   столе). При запуске контроллер стартует в трее.

Установщик создаёт `config.ini` в папке установки. При необходимости пути
можно изменить вручную или через окно «Настройки» (правый клик по значку в
трее).

## Установка из исходников

1. Установите Steam и Crysis 2 Remastered.
2. Установите PvZ Fusion 2.7 в отдельную папку (например `D:\Games\PvZ Fusion`).
   В папке должны быть `PlantsVsZombiesRH.exe` и папка `MelonLoader`.
3. Установите MelonLoader в эту папку PvZ Fusion по его инструкции. Проверьте,
   что есть файл `MelonLoader\net6\MelonLoader.dll`.
4. Скачайте FusionGate (Code → Download ZIP или `git clone`) и распакуйте.
5. Откройте PowerShell в папке FusionGate и запустите:

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File install.ps1
   ```

   Скрипт проверит .NET SDK 8 (при наличии `winget` установит его), спросит
   путь к папке PvZ Fusion, создаст `config.ini`, соберёт Controller и мод и
   скопирует `FusionGateDiag.dll` в `<PvZ Fusion>\Mods`.

   Можно передать путь сразу:

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File install.ps1 -PvzDir "D:\Games\PvZ Fusion"
   ```

6. Проверьте, что PvZ запускается с модом:

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File scripts\Check-Mod.ps1
   ```

   При запущенном PvZ Fusion скрипт выведет `OK` и состояние игры.

7. Запустите:

   ```bat
   run.bat
   ```

   или

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File scripts\Start-FusionGate.ps1
   ```

   Controller запустится свёрнутым (значок в трее), затем через Steam
   запустится Crysis 2 Remastered.

## Настройки (интерфейс)

Окно «Настройки» открывается из меню значка в трее. В нём задаются:

- **Игра (слежение за смертью)**: путь к exe, папка, имя процесса.
- **PvZ Fusion (запускается после смерти)**: папка, имя exe, имя процесса.
- Кнопки:
  - **Сохранить** — записать значения в `config.ini`.
  - **Запустить игру** — запустить exe основной игры.
  - **Проверить путь** — проверить, что пути существуют.
  - **Сбросить к Crysis 2 + PvZ** — вернуть значения по умолчанию
    (Crysis 2 Remastered + PvZ Fusion).

Окно настроек использует фон `assets/background.jpg` и иконку
`assets/icon.ico`.

## Настройка путей (config.ini)

Все пути и параметры задаются в `config.ini` в корне проекта (образец —
`config.example.ini`):

```ini
PvzDir=D:\Games\PvZ Fusion
PvzExe=PlantsVsZombiesRH.exe
PvzProcess=PlantsVsZombiesRH
SteamAppId=2096600
CrysisProcess=Crysis2Remastered
ModPort=18472
LogsDir=logs
```

- `PvzDir` — папка PvZ Fusion. Относительный путь считается от папки с
  `config.ini`.
- `LogsDir` — папка логов: `ControllerLogs` и `DiagLogs` создаются внутри.
  По умолчанию `logs` в корне проекта.
- `FUSIONGATE_CONFIG` — переменная окружения с путём к другому файлу
  конфигурации.
- `FUSIONGATE_DIAG_LOGS` — переменная окружения для папки логов мода.
  Контроллер передаёт её в PvZ автоматически.

Пути не прописываются в коде, их не нужно менять в `.cs` или `.ps1`
файлах.

## Как проверить, что работает

1. `install.ps1` завершился без `ERROR`, в `Controller\bin\` и
   `FusionGateDiag\bin\` есть файлы.
2. Запустите PvZ Fusion и выполните `scripts\Check-Mod.ps1` — должен быть
   ответ `OK` и строка `"status":"online"`.
3. Запустите `run.bat`. В трее появится значок FusionGate. В
   `logs\ControllerLogs` появится свежий лог.
4. Запустите Crysis 2 Remastered в окне или безрамочном полном экране.
   Умрите в Crysis — окно PvZ появится поверх, запустится следующий уровень.
   После победы Crysis вернётся, нажмите Enter, чтобы загрузиться.
5. Если долго нет реакции, смотрите `logs\ControllerLogs\controller_*.log` и
   `logs\DiagLogs\diag_*.log`.

## Частые ошибки

- **`Не найден config.ini`** — скопируйте `config.example.ini` в `config.ini`
  или запустите `install.ps1`.
- **`Не найден файл игры: ...\PlantsVsZombiesRH.exe`** — в `config.ini`
  указан неверный `PvzDir` или другое имя exe (`PvzExe`).
- **`В папке PvZ Fusion нет MelonLoader`** — установите MelonLoader в папку
  PvZ Fusion, проверьте файл `MelonLoader\net6\MelonLoader.dll`.
- **`GameDir is empty` / `MelonLoader.dll not found` при сборке мода** —
  запускайте сборку через `install.ps1` или передайте
  `-p:GameDir="путь к PvZ Fusion"` в `dotnet build`.
- **`Check-Mod.ps1` пишет `FAILED`** — PvZ Fusion не запущен, мод не лежит
  в `Mods`, MelonLoader не загрузился или порт `18472` занят.
- **`Сборка не удалась`** — нет интернета для первого восстановления
  пакетов .NET или не установлен .NET SDK 8.
- **PvZ не появляется после смерти** — Crysis свёрнут или окно не на
  переднем плане; запустите Crysis в оконном/безрамочном режиме.
- **Crysis завис после аварийного закрытия Controller** — запустите
  `powershell -NoProfile -ExecutionPolicy Bypass -File scripts\ResumeCrysis.ps1`.
- **Не засчитывается победа** — мод считает победу только при
  `advLevelCompleted[уровень] = true`. Если уровень не сохранился, PvZ
  закроется и уровень повторится.

## Структура проекта

```
FusionGate/
├── Controller/                 # FusionGateController (C#, .NET 8, WinForms)
├── FusionGateDiag/             # Мод для PvZ Fusion (C#, MelonLoader, .NET 6)
├── scripts/
├── installer/FusionGate.iss    # Скрипт установщика Inno Setup
├── assets/                     # icon.ico, icon.png, background.jpg
├── config.example.ini
├── install.ps1
├── run.bat
├── LICENSE
└── README.md
```

## Ограничения и предупреждения

- Проект использует отладочные возможности: reflection к полям игры,
  `NtSuspendProcess`, перемещение чужого окна. Античит в Crysis 2 Remastered
  отсутствует (одиночная игра), но запускайте всё на свой риск.
- Мод `FusionGateDiag` запускает уровень вызовом `UIMgr.EnterGame`. Если
  обновление PvZ Fusion изменит классы или поля, мод и Controller могут
  перестать работать — смотрите логи.
- Проверка смерти привязана к раскладке экрана смерти 16:9. При другом
  соотношении сторон или локализации может не сработать.
- Контроллер не работает, если Crysis свёрнут: он читает пиксели с экрана.
- Поддерживаются только PvZ Fusion + Crysis 2 Remastered. Надёжной поддержки
  других игр нет.

## Лицензия

MIT, см. [LICENSE](LICENSE).
