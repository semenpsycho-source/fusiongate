# FusionGate

FusionGate связывает **Crysis 2 Remastered** и **Plants vs Zombies Fusion 2.7** (сборка на MelonLoader).

Смерть в Crysis 2 Remastered запускает следующий уровень кампании в PvZ Fusion. Прогресс PvZ сохраняется, засчитывается только успешное завершение уровня. После победы Crysis размораживается, и можно нажать Enter, чтобы загрузить последнее сохранение.

## Как это работает

Проект состоит из двух частей и работает на одном компьютере через локальный HTTP (`127.0.0.1`).

1. **FusionGateDiag** — мод для PvZ Fusion (MelonLoader, .NET 6).
   - Читает состояние игры через reflection: `GameAPP.advantureLevel`, `GameAPP.theBoardLevel`, `GameAPP.theGameStatus`, `GameAPP.advLevelCompleted` и другие поля.
   - Поднимает локальный HTTP-сервер на `127.0.0.1:18472`:
     - `GET /status` — текущее состояние игры в JSON;
     - `POST /start_level?N` — запуск уровня N через `UIMgr.EnterGame(LevelType.Advanture, N, -1, null)`;
     - `POST /start_next`, `POST /mark?текст` — служебные команды;
     - `POST /punish` — заглушка, сейчас ничего не делает.
   - Пишет лог изменений состояния.

2. **FusionGateController** — внешняя программа на C# (.NET 8, Windows Forms, значок в трее).
   - Следит за окном Crysis 2 Remastered (`Crysis2Remastered.exe`).
   - Определяет экран смерти по цветам полосы экрана (белый текст и красное слово `Enter`).
   - Замораживает Crysis (`NtSuspendProcess`), чтобы таймер и игра не шли, пока идёт PvZ.
   - Запускает PvZ Fusion заранее в фоне, скрывает и замораживает окно до нужного момента.
   - Показывает окно PvZ поверх окна Crysis без рамки и запускает следующий незавершённый уровень.
   - Ждёт подтверждения победы: `advLevelCompleted[уровень] == true`.
   - Если PvZ закрыли без победы, перезапускает игру и повторяет тот же уровень.
   - После победы ждёт 3 секунды (сохранение), закрывает PvZ, возвращает фокус в Crysis и размораживает его.

Схема:

```
Crysis 2 Remastered (окно)  <-- экран смерти, заморозка/разморозка
        |
        v
FusionGateController.exe  --- HTTP 127.0.0.1:18472 --->  FusionGateDiag.dll внутри PvZ Fusion
        |                                                         |
        |  запуск, показ окна поверх Crysis, закрытие             |  чтение состояния, запуск уровня
        v                                                         v
PvZ Fusion 2.7 (PlantsVsZombiesRH.exe)  ---------------------->  сохранение прогресса
```

### Интерфейс

- **Значок в трее** «FusionGate (Crysis + PvZ)»:
  - двойной клик — открыть папку логов;
  - правая кнопка: «Открыть папку логов», «Закрыть всё: Crysis, PvZ и FusionGate».
- **Консольное окно** свёрнуто, в нём идут строки лога контроллера.
- У мода своего окна нет. Его состояние видно через `scripts\Check-Mod.ps1`.

## Что нужно установить и купить отдельно

В репозиторий входит только собственный код FusionGate. Следующее нужно получить самому:

| Что | Где взять | Зачем |
| --- | --- | --- |
| Windows 10/11 x64 | — | Поддерживаемая ОС |
| Steam и **Crysis 2 Remastered** (платная игра) | Steam, AppID `2096600` | Источник смертей |
| **PvZ Fusion 2.7** (фанатская сборка Plants vs. Zombies Fusion, автор — не FusionGate) | Официальная страница сборки PvZ Fusion | Игра, куда переносится прогресс |
| **MelonLoader** (.NET 6) | https://github.com/LavaGang/MelonLoader | Загрузчик мода `FusionGateDiag` |
| **.NET SDK 8** | https://dotnet.microsoft.com/download/dotnet/8.0 | Сборка Controller и мода (`install.ps1` умеет ставить через `winget`) |
| Исходники/бинарь MelonLoader.dll | Лежит в папке PvZ Fusion после установки MelonLoader | Нужен только при сборке мода |

Не входят и не распространяются: exe и ассеты игр, MelonLoader, другие моды PvZ, декомпилированный код игры, сохранения.

## Установка по шагам

1. Установи Steam и Crysis 2 Remastered.
2. Установи PvZ Fusion 2.7 в отдельную папку (например `D:\Games\PvZ Fusion`). В папке должны быть `PlantsVsZombiesRH.exe` и папка `MelonLoader`.
3. Установи MelonLoader в эту папку PvZ Fusion по его инструкции. Проверь, что появился файл:
   `D:\Games\PvZ Fusion\MelonLoader\net6\MelonLoader.dll`.
4. Скачай FusionGate (кнопка **Code → Download ZIP** или `git clone`) и распакуй, например в `D:\FusionGate`.
5. Открой PowerShell в папке FusionGate и запусти:

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File install.ps1
   ```

   Скрипт проверит .NET SDK 8 (при наличии `winget` установит его), спросит путь к папке PvZ Fusion, создаст `config.ini`, соберёт Controller и мод и скопирует `FusionGateDiag.dll` в `<PvZ Fusion>\Mods`.

   После успешной установки на рабочем столе появляется ярлык
   **FusionGate Controller**. Двойной клик запускает контроллер (значок в трее)
   и Crysis 2 Remastered через Steam — вручную править `config.ini` и
   запускать `run.bat` не нужно. Путь к PvZ Fusion можно изменить в `config.ini`.

   Можно передать путь сразу:

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File install.ps1 -PvzDir "D:\Games\PvZ Fusion"
   ```

6. Проверь, что PvZ запускается с модом:

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File scripts\Check-Mod.ps1
   ```

   При запущенном PvZ Fusion скрипт выведет `OK` и состояние игры.

7. Запусти:

   ```bat
   run.bat
   ```

   или

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File scripts\Start-FusionGate.ps1
   ```

   Controller запустится свёрнутым (значок в трее), затем через Steam запустится Crysis 2 Remastered.

## Настройка путей

Все пути и параметры задаются в `config.ini` в корне проекта (образец — `config.example.ini`):

```ini
PvzDir=D:\Games\PvZ Fusion
PvzExe=PlantsVsZombiesRH.exe
PvzProcess=PlantsVsZombiesRH
SteamAppId=2096600
CrysisProcess=Crysis2Remastered
ModPort=18472
LogsDir=logs
```

- `PvzDir` — папка PvZ Fusion. Относительный путь считается от папки с `config.ini`.
- `LogsDir` — папка логов: `ControllerLogs` и `DiagLogs` создаются внутри. По умолчанию `logs` в корне проекта.
- `FUSIONGATE_CONFIG` — переменная окружения с путём к другому файлу конфигурации.
- `FUSIONGATE_DIAG_LOGS` — переменная окружения для папки логов мода. Контроллер передаёт её в PvZ автоматически. Без контроллера мод пишет логи в `%LOCALAPPDATA%\FusionGate\DiagLogs`.

Пути не прописываются в коде, их не нужно менять в `.cs` или `.ps1` файлах.

## Как проверить, что работает

1. `install.ps1` завершился без `ERROR`, в `Controller\bin\FusionGateController.exe` и `FusionGateDiag\bin\FusionGateDiag.dll` есть файлы.
2. Запусти PvZ Fusion и выполни `scripts\Check-Mod.ps1` — должен быть ответ `OK` и строка `"status":"online"`.
3. Запусти `run.bat`. В трее появится значок FusionGate. В `logs\ControllerLogs` появится свежий лог со строками `waiting for Crysis window (Crysis2Remastered not running)` или `tray icon ready`.
4. Запусти Crysis 2 Remastered в окне или безрамочном полном экране (игра не должна быть свёрнута: экран смерти определяется по картинке на экране). Умри в Crysis — окно PvZ появится поверх, запустится следующий уровень. После победы Crysis вернётся, нажми Enter, чтобы загрузиться.
5. Если долго нет реакции, смотり `logs\ControllerLogs\controller_*.log` и `logs\DiagLogs\diag_*.log`.

## Частые ошибки

- **`Не найден config.ini`** — скопируй `config.example.ini` в `config.ini` или запусти `install.ps1`.
- **`Не найден файл игры: ...\PlantsVsZombiesRH.exe`** — в `config.ini` указан неверный `PvzDir` или другое имя exe (`PvzExe`).
- **`В папке PvZ Fusion нет MelonLoader`** — установи MelonLoader в папку PvZ Fusion, проверь файл `MelonLoader\net6\MelonLoader.dll`.
- **`GameDir is empty` / `MelonLoader.dll not found` при сборке мода** — запускай сборку через `install.ps1` или передай `-p:GameDir="путь к PvZ Fusion"` в `dotnet build`.
- **`Check-Mod.ps1` пишет `FAILED`** — PvZ Fusion не запущен, мод не лежит в `Mods`, MelonLoader не загрузился (смотри консоль MelonLoader) или порт `18472` занят.
- **`Сборка не удалась`** — нет интернета для первого восстановления пакетов .NET или не установлен .NET SDK 8.
- **PvZ не появляется после смерти** — Crysis свёрнут или окно не на переднем плане; запусти Crysis в оконном/безрамочном режиме.
- **Crysis завис после аварийного закрытия Controller** — запусти `powershell -NoProfile -ExecutionPolicy Bypass -File scripts\ResumeCrysis.ps1`, это разморозит процесс `Crysis2Remastered`.
- **Не засчитывается победа** — мод считает победу только при `advLevelCompleted[уровень] = true`. Если уровень не сохранился, PvZ закроется и уровень повторится.

## Структура проекта

```
FusionGate/
├── Controller/                 # FusionGateController (C#, .NET 8, WinForms)
│   ├── Program.cs
│   └── FusionGateController.csproj
├── FusionGateDiag/             # Мод для PvZ Fusion (C#, MelonLoader, .NET 6)
│   ├── FusionGateDiagMod.cs
│   └── FusionGateDiag.csproj
├── scripts/
│   ├── Start-FusionGate.ps1    # Запуск Controller и Crysis через Steam
│   ├── Check-Mod.ps1           # Проверка HTTP-ответа мода
│   ├── Mark.ps1                # Метка в лог мода
│   └── ResumeCrysis.ps1        # Аварийная разморозка Crysis
├── config.example.ini          # Образец конфигурации
├── install.ps1                 # Установка зависимостей, сборка, установка мода
├── run.bat                     # Запуск для новичка
├── LICENSE                     # MIT
└── README.md
```

## Ограничения и предупреждения

- Проект использует отладочные возможности: reflection к полям игры, `NtSuspendProcess`, перемещение чужого окна. Античит в Crysis 2 Remastered отсутствует (одиночная игра), но запускай всё на свой риск.
- Мод `FusionGateDiag` запускает уровень вызовом `UIMgr.EnterGame`. Если обновление PvZ Fusion изменит классы или поля, мод и Controller могут перестать работать — смотри логи.
- Проверка смерти привязана к раскладке экрана смерти 16:9 (полоса с текстом `Press Enter to load last save`). При другом соотношении сторон или локализации может не сработать.
- Контроллер не работает, если Crysis свёрнут: он читает пиксели с экрана.

## Лицензия

MIT, см. [LICENSE](LICENSE).
