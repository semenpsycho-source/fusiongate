using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Windows.Forms;

namespace FusionGateController
{
    // External controller for FusionGate.
    // Watches the Crysis 2 Remastered window, detects the death screen by its static
    // "Press Enter to load last save" text strip, freezes Crysis, launches PvZ Fusion
    // borderless over the Crysis window, starts the next adventure level through the
    // FusionGateDiag mod HTTP endpoint, waits for the confirmed win and unfreezes Crysis.
    static class Program
    {
        // Paths and names come from config.ini (see config.example.ini).
        public static string LogDir = "";
        public static string PvzDir = "";
        public static string PvzExe = "";
        public static string ModUrl = "";
        public static string CrysisName = "Crysis2Remastered";
        public static string PvzName = "PlantsVsZombiesRH";
        public static string DiagLogsDir = "";
        public static string ConfigPath = "";
        public static string GameExe = @"C:\Program Files (x86)\Steam\steamapps\common\Crysis2Remastered\Bin64\Crysis2Remastered.exe";
        public static string GameDir = @"C:\Program Files (x86)\Steam\steamapps\common\Crysis2Remastered";
        public static string OtherGameExe = "";
        public static string OtherGameProcess = "";
        public static bool UseOtherGame = false;
        public static int ResolutionW = 2560;
        public static int ResolutionH = 1440;

        const string Version = "1.2.0";

        // Death screen text strip (from 1600x900 screenshot): white text rows y 656..677,
        // red word "Enter" x 593..640, y 656..673. Bands below use proportions of the window.
        const double BandX0 = 0.25, BandX1 = 0.75, BandY0 = 0.715, BandY1 = 0.765;
        const double RedX0 = 0.34, RedX1 = 0.43;
        const int DeathFramesNeeded = 5;      // consecutive samples (~150 ms each)
        const int WinSaveDelayMs = 3000;      // wait for the game to save after win

        enum State { Idle, LaunchingPvz, StartingLevel, InLevel, Finishing, WaitDeathGone }

        static StreamWriter _log;
        static readonly object _logLock = new object();
        static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(1500) };
        static readonly bool _debug = false;

        static Process _crysis;
        static IntPtr _crysisHandle = IntPtr.Zero; // opened process handle for suspend/resume
        public static bool _crysisFrozen;
        public static int _crysisPid;
        static State _state = State.Idle;
        public static int _currentLevel;
        public static int _pendingLevel; // 0 = pick next uncompleted level
        public static int _deathFrames;
        public static int _goneFrames;
        static DateTime _lastLog = DateTime.MinValue;
        static DateTime _lastStyleLog = DateTime.MinValue;
        static volatile bool _exit;

        // Background warm start of PvZ: 0 = none, 1 = launching/waiting for menu, 2 = frozen ready.
        public static int _prewarmState;
        public static int _prePid;
        static IntPtr _preHandle = IntPtr.Zero;
        public static int _preStable;
        static DateTime _preDeadline;
        static DateTime _preNextPoll = DateTime.MinValue;
        static System.Windows.Forms.NotifyIcon _tray;
        static Thread _loopThread;

        public static int Main(string[] args)
        {
            string configError = LoadConfig();
            if (configError != null)
            {
                try { MessageBox.Show(configError, "FusionGate", MessageBoxButtons.OK, MessageBoxIcon.Error); } catch { }
                try { Console.WriteLine(configError); } catch { }
                return 1;
            }
            try
            {
                Directory.CreateDirectory(LogDir);
                string path = Path.Combine(LogDir, "controller_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".log");
                _log = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(false)) { AutoFlush = true };
            }
            catch { }

            Console.CancelKeyPress += (s, e) => { e.Cancel = true; _exit = true; };
            AppDomain.CurrentDomain.ProcessExit += (s, e) => { ResumeCrysisSafe("process exit"); };
            AppDomain.CurrentDomain.UnhandledException += (s, e) => { ResumeCrysisSafe("unhandled exception"); };

            Log("=== FusionGateController " + Version + " started ===");
            Log("config: " + ConfigPath);
            Log("logs: " + LogDir);
            Log("PvZ exe: " + PvzExe);

            _loopThread = new Thread(() =>
            {
                try { Loop(); }
                catch (Exception ex) { Log("FATAL: " + ex); }
            }) { IsBackground = true, Name = "FusionGateLoop" };
            _loopThread.Start();

            try
            {
                RunTray();
            }
            catch (Exception ex)
            {
                Log("tray error: " + ex.Message);
                try { _loopThread.Join(); } catch { }
            }
            finally
            {
                _exit = true;
                try { _loopThread.Join(1500); } catch { }
                Log("controller stop: closing PvZ");
                KillPvz();
                ResumeCrysisSafe("controller stop");
                Log("=== FusionGateController stopped ===");
            }
            return 0;
        }

        // ---------- tray icon ----------

        static void RunTray()
        {
            var menu = new ContextMenuStrip();
            var settingsItem = new ToolStripMenuItem("Настройки");
            settingsItem.Click += (s, e) => OpenSettings();
            var exitItem = new ToolStripMenuItem("Закрыть всё: Crysis, PvZ и FusionGate");
            exitItem.Click += (s, e) => CloseEverything();
            var logItem = new ToolStripMenuItem("Открыть папку логов");
            logItem.Click += (s, e) => OpenLogFolder();
            menu.Items.Add(settingsItem);
            menu.Items.Add(logItem);
            menu.Items.Add(exitItem);

            _tray = new System.Windows.Forms.NotifyIcon
            {
                Icon = SystemIcons.Application,
                Text = "FusionGate (Crysis + PvZ)",
                ContextMenuStrip = menu,
                Visible = true
            };
            _tray.DoubleClick += (s, e) => OpenLogFolder();
            Log("tray icon ready");
            Application.Run(new ApplicationContext());
            try { _tray.Visible = false; _tray.Dispose(); } catch { }
            _tray = null;
        }

        static void OpenLogFolder()
        {
            try { Process.Start(new ProcessStartInfo { FileName = LogDir, UseShellExecute = true }); } catch { }
        }

        static void OpenSettings()
        {
            try
            {
                using (var f = new SettingsForm())
                {
                    f.ShowDialog();
                }
            }
            catch (Exception ex)
            {
                Log("settings error: " + ex.Message);
            }
        }

        static void CloseEverything()
        {
            Log("TRAY: close everything requested");
            _exit = true;
            ResumeCrysisSafe("tray close");
            KillCrysis();
            KillPvz();
            ResetPrewarmState();
            Application.Exit();
        }

        static void Log(string msg)
        {
            string line = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "] " + msg;
            lock (_logLock)
            {
                try { Console.WriteLine(line); } catch { }
                try { _log?.WriteLine(line); } catch { }
            }
        }

        static void Loop()
        {
            while (!_exit)
            {
                try
                {
                    switch (_state)
                    {
                        case State.Idle:
                            TickIdle();
                            Thread.Sleep(150);
                            break;
                        case State.LaunchingPvz:
                            TickLaunchingPvz();
                            break;
                        case State.StartingLevel:
                            TickStartingLevel();
                            break;
                        case State.InLevel:
                            TickInLevel();
                            Thread.Sleep(250);
                            break;
                        case State.Finishing:
                            TickFinishing();
                            break;
                        case State.WaitDeathGone:
                            TickWaitDeathGone();
                            Thread.Sleep(200);
                            break;
                    }
                }
                catch (Exception ex)
                {
                    Log("loop error in " + _state + ": " + ex.GetType().Name + ": " + ex.Message);
                    Thread.Sleep(500);
                }
            }
        }

        // ---------- states ----------

        static void TickIdle()
        {
            Process crysis = FindProcess(CrysisName);
            if (crysis == null)
            {
                // PvZ lives only while Crysis runs: close it and stop warm start.
                if (_prewarmState != 0 || IsPvzRunning())
                {
                    Log("Crysis not running: closing PvZ and stopping background warm start");
                    KillPvz();
                    ResetPrewarmState();
                }
                if ((DateTime.UtcNow - _lastLog).TotalSeconds > 5)
                {
                    Log("waiting for Crysis window (" + CrysisName + " not running)");
                    _lastLog = DateTime.UtcNow;
                }
                _deathFrames = 0;
                return;
            }
            TickPrewarm();
            IntPtr hwnd = GetMainWindow(crysis);
            if (hwnd == IntPtr.Zero)
            {
                _deathFrames = 0;
                return;
            }
            if (!SampleDeath(hwnd, out int white, out int red, out double scale))
            {
                _deathFrames = 0;
                return;
            }
            bool death = white >= 1000 * scale && red >= 120 * scale;
            if (_debug && (DateTime.UtcNow - _lastLog).TotalSeconds > 1)
            {
                Log("band white=" + white + " red=" + red + " scale=" + scale.ToString("0.00") + " death=" + death);
                _lastLog = DateTime.UtcNow;
            }
            if (!death)
            {
                _deathFrames = 0;
                return;
            }
            _deathFrames++;
            if (_deathFrames < DeathFramesNeeded) return;

            // Death confirmed: freeze Crysis.
            _deathFrames = 0;
            Log("DEATH DETECTED: white=" + white + " red=" + red + " (frames=" + DeathFramesNeeded + ")");
            if (!FreezeCrysis(crysis))
            {
                Log("ERROR: could not freeze Crysis process; will retry");
                return;
            }
            _pendingLevel = 0;
            Log("Crysis frozen (pid=" + crysis.Id + "). Starting PvZ flow.");
            _state = State.LaunchingPvz;
        }

        static void TickLaunchingPvz()
        {
            if (!CrysisAlive())
            {
                Log("Crysis is gone before PvZ start; closing PvZ and returning to idle");
                KillPvz();
                ResetPrewarmState();
                ResetForNextDeath();
                _state = State.Idle;
                return;
            }
            // Fast path: PvZ was started in advance and waits frozen in the background.
            if (_prewarmState == 2 && PidAlive(_prePid) && _preHandle != IntPtr.Zero)
            {
                int st = Native.NtResumeProcess(_preHandle);
                try { Native.CloseHandle(_preHandle); } catch { }
                _preHandle = IntPtr.Zero;
                _prePid = 0;
                _prewarmState = 0;
                _preStable = 0;
                Log("PvZ resumed from background warm start (status=0x" + st.ToString("X8") + ")");
                ShowPvzForGame();
                _state = State.StartingLevel;
                return;
            }
            ResetPrewarmState();
            Log("PvZ: closing any old PvZ process and launching fresh instance");
            KillPvz();
            Thread.Sleep(1000);
            try
            {
                Process.Start(MakePvzStartInfo());
            }
            catch (Exception ex)
            {
                Log("ERROR: PvZ launch failed: " + ex.Message);
                Thread.Sleep(3000);
                return;
            }

            // Wait for the mod HTTP server and the main menu (no active level).
            DateTime deadline = DateTime.UtcNow.AddSeconds(150);
            int stable = 0;
            bool readyLogged = false;
            while (!_exit && DateTime.UtcNow < deadline)
            {
                if (!CrysisAlive())
                {
                    Log("Crysis is gone during PvZ startup; closing PvZ and returning to idle");
                    KillPvz();
                    ResetPrewarmState();
                    ResetForNextDeath();
                    _state = State.Idle;
                    return;
                }
                if (!IsPvzRunning())
                {
                    Log("ERROR: PvZ exited during startup; relaunching");
                    TickLaunchingPvz();
                    return;
                }
                Process pvzCur = FindProcess(PvzName);
                if (pvzCur != null) HidePvzWindows(pvzCur);
                if (TryGetState(out var state))
                {
                    int boardLevel = GetInt(state, "GameAPP.theBoardLevel", -99);
                    string status = GetStr(state, "GameAPP.theGameStatus");
                    bool notBlocked = !status.StartsWith("Pause") && !status.StartsWith("InInterlude") && !status.StartsWith("Selecting");
                    bool ok = boardLevel == -1 && notBlocked;
                    if (ok && !readyLogged)
                    {
                        Log("PvZ mod online (version=" + GetStr(state, "version") + "), boardLevel=-1, status=" + status + "; waiting stable menu");
                        readyLogged = true;
                    }
                    stable = ok ? stable + 1 : 0;
                    if (stable >= 3)
                    {
                        Log("PvZ ready in main menu");
                        ShowPvzForGame();
                        _state = State.StartingLevel;
                        return;
                    }
                }
                Thread.Sleep(700);
            }
            Log("ERROR: PvZ did not become ready in 150 s; relaunching");
        }

        static void TickStartingLevel()
        {
            if (!CrysisAlive())
            {
                Log("Crysis is gone before level start; closing PvZ and returning to idle");
                KillPvz();
                ResetPrewarmState();
                ResetForNextDeath();
                _state = State.Idle;
                return;
            }
            if (!IsPvzRunning())
            {
                Log("PvZ closed before level start; relaunching");
                _state = State.LaunchingPvz;
                return;
            }
            if (!TryGetState(out var state))
            {
                Log("no mod state before start; retrying");
                Thread.Sleep(1000);
                return;
            }

            int level = _pendingLevel;
            if (level <= 0)
            {
                level = ChooseNextLevel(state);
                if (level < 1)
                {
                    Log("ERROR: cannot choose next level from state; retrying");
                    Thread.Sleep(1000);
                    return;
                }
                _currentLevel = level;
                _pendingLevel = level;
            }

            for (int attempt = 1; attempt <= 10 && !_exit; attempt++)
            {
                Log("START_LEVEL: requesting level " + level + " (attempt " + attempt + "/10)");
                try
                {
                    var resp = Http.PostAsync(ModUrl + "/start_level?" + level, null).GetAwaiter().GetResult();
                    string body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    Log("START_LEVEL response: " + body);
                }
                catch (Exception ex)
                {
                    Log("START_LEVEL request failed: " + ex.Message);
                }
                DateTime deadline = DateTime.UtcNow.AddSeconds(8);
                while (!_exit && DateTime.UtcNow < deadline)
                {
                    Thread.Sleep(500);
                    if (!CrysisAlive())
                    {
                        Log("Crysis is gone while starting level; closing PvZ and returning to idle");
                        KillPvz();
                        ResetPrewarmState();
                        ResetForNextDeath();
                        _state = State.Idle;
                        return;
                    }
                    if (!IsPvzRunning())
                    {
                        Log("PvZ closed while starting level; relaunching");
                        _pendingLevel = _currentLevel;
                        _state = State.LaunchingPvz;
                        return;
                    }
                    if (TryGetState(out var st2))
                    {
                        int boardLevel = GetInt(st2, "GameAPP.theBoardLevel", -99);
                        if (boardLevel == level)
                        {
                            Log("LEVEL " + level + " OPEN (theBoardLevel=" + boardLevel + ", status=" + GetStr(st2, "GameAPP.theGameStatus") + ")");
                            _state = State.InLevel;
                            return;
                        }
                    }
                }
            }
            Log("ERROR: level did not open after 10 attempts; will retry after relaunch");
            _pendingLevel = _currentLevel;
            _state = State.LaunchingPvz;
        }

        static void TickInLevel()
        {
            if (!CrysisAlive())
            {
                Log("Crysis process is gone during PvZ level; closing PvZ and returning to idle");
                KillPvz();
                ResetPrewarmState();
                ResumeCrysisSafe("crysis gone");
                ResetForNextDeath();
                _state = State.Idle;
                return;
            }
            KeepPvzOverCrysis();

            if (!TryGetState(out var state))
            {
                // Mod not reachable: PvZ was closed or crashed.
                if (!IsPvzRunning())
                {
                    Log("PvZ was closed during level " + _currentLevel + " without win; relaunching PvZ and repeating the level");
                    _pendingLevel = _currentLevel;
                    _state = State.LaunchingPvz;
                }
                return;
            }

            if (IsLevelDone(state, _currentLevel))
            {
                Log("WIN CONFIRMED by controller: level " + _currentLevel + " (advLevelCompleted=" + GetStr(state, "GameAPP.advLevelCompleted") + ", advantureLevel=" + GetInt(state, "GameAPP.advantureLevel", -1) + ")");
                _state = State.Finishing;
            }
        }

        static void TickFinishing()
        {
            Log("WIN: waiting " + WinSaveDelayMs + " ms for game save");
            for (int i = 0; i < WinSaveDelayMs / 250 && !_exit; i++) Thread.Sleep(250);
            Log("WIN: closing PvZ");
            KillPvz();
            ResetPrewarmState();
            ResumeCrysisSafe("win");
            FocusCrysis();
            _goneFrames = 0;
            _state = State.WaitDeathGone;
            Log("Crysis unfrozen; waiting for death screen to disappear (press Enter in Crysis to load last save)");
        }

        static void TickWaitDeathGone()
        {
            if (!CrysisAlive())
            {
                Log("Crysis is gone while waiting for death screen; closing PvZ and returning to idle");
                KillPvz();
                ResetPrewarmState();
                ResetForNextDeath();
                _state = State.Idle;
                return;
            }
            TickPrewarm();
            Process crysis = FindProcess(CrysisName);
            IntPtr hwnd = crysis == null ? IntPtr.Zero : GetMainWindow(crysis);
            if (hwnd == IntPtr.Zero)
            {
                _goneFrames++;
            }
            else if (SampleDeath(hwnd, out int white, out int red, out double scale))
            {
                bool death = white >= 1000 * scale && red >= 120 * scale;
                _goneFrames = death ? 0 : _goneFrames + 1;
            }
            if (_goneFrames >= 3)
            {
                Log("death screen gone; controller armed again");
                ResetForNextDeath();
                _state = State.Idle;
            }
        }

        static void ResetForNextDeath()
        {
            _currentLevel = 0;
            _pendingLevel = 0;
            _deathFrames = 0;
        }

        // ---------- background warm start of PvZ ----------

        static void TickPrewarm()
        {
            if (FindProcess(CrysisName) == null)
            {
                if (_prewarmState != 0 || IsPvzRunning())
                {
                    KillPvz();
                    ResetPrewarmState();
                }
                return;
            }
            if (_prewarmState == 2)
            {
                if (PidAlive(_prePid)) return;
                Log("prewarmed PvZ exited; will warm start again");
                ResetPrewarmState();
            }
            if (_prewarmState == 0)
            {
                KillPvz();
                _preStable = 0;
                _preNextPoll = DateTime.MinValue;
                try
                {
                    Process p = Process.Start(MakePvzStartInfo());
                    _prePid = p != null ? p.Id : 0;
                }
                catch (Exception ex)
                {
                    Log("prewarm: launch failed: " + ex.Message);
                    Thread.Sleep(3000);
                    return;
                }
                _preDeadline = DateTime.UtcNow.AddSeconds(180);
                _prewarmState = 1;
                Log("prewarm: PvZ launched in background (pid=" + _prePid + ")");
                return;
            }

            // State 1: wait for the main menu, then freeze and hide PvZ.
            if (!PidAlive(_prePid) && FindProcess(PvzName) == null)
            {
                Log("prewarm: PvZ exited during startup; relaunching");
                ResetPrewarmState();
                return;
            }
            if (DateTime.UtcNow > _preDeadline)
            {
                Log("prewarm: PvZ not ready in 180 s; relaunching");
                KillPvz();
                ResetPrewarmState();
                return;
            }
            if (DateTime.UtcNow < _preNextPoll) return;
            _preNextPoll = DateTime.UtcNow.AddMilliseconds(700);

            Process pvz = FindProcess(PvzName);
            if (pvz == null) return;
            // Keep both the game window and the MelonLoader console hidden while PvZ loads.
            HidePvzWindows(pvz);
            if (!TryGetState(out var state)) return;
            int boardLevel = GetInt(state, "GameAPP.theBoardLevel", -99);
            string status = GetStr(state, "GameAPP.theGameStatus");
            bool ok = boardLevel == -1 && !status.StartsWith("Pause") && !status.StartsWith("InInterlude") && !status.StartsWith("Selecting");
            _preStable = ok ? _preStable + 1 : 0;
            if (_preStable < 3) return;

            _prePid = pvz.Id;
            // Hide the game window and the MelonLoader console BEFORE suspending:
            // ShowWindow sends a message to the target process and would block forever
            // while that process is suspended.
            IntPtr gw = GetPvzGameWindow(pvz);
            IntPtr cw = GetPvzConsoleWindow(pvz);
            if (gw != IntPtr.Zero) Native.ShowWindow(gw, Native.SW_HIDE);
            if (cw != IntPtr.Zero) Native.ShowWindow(cw, Native.SW_HIDE);
            Log("prewarm: hidden windows game=0x" + gw.ToString("X") + " console=0x" + cw.ToString("X"));
            Thread.Sleep(150);
            IntPtr h = Native.OpenProcess(Native.PROCESS_SUSPEND_RESUME, false, _prePid);
            if (h == IntPtr.Zero)
            {
                Log("prewarm: OpenProcess failed (err=" + Marshal.GetLastWin32Error() + ")");
                _preStable = 0;
                return;
            }
            int st = Native.NtSuspendProcess(h);
            if (st != 0)
            {
                Native.CloseHandle(h);
                Log("prewarm: NtSuspendProcess failed (status=0x" + st.ToString("X8") + ")");
                _preStable = 0;
                return;
            }
            _preHandle = h;
            _prewarmState = 2;
            Log("prewarm: PvZ ready, hidden and frozen in background (pid=" + _prePid + ")");
        }

        static void ResetPrewarmState()
        {
            if (_preHandle != IntPtr.Zero)
            {
                try { Native.CloseHandle(_preHandle); } catch { }
            }
            _preHandle = IntPtr.Zero;
            _prePid = 0;
            _preStable = 0;
            _prewarmState = 0;
        }

        static ProcessStartInfo MakePvzStartInfo()
        {
            // UseShellExecute=false lets us pass the log folder to the FusionGateDiag mod.
            var psi = new ProcessStartInfo { FileName = PvzExe, WorkingDirectory = PvzDir, UseShellExecute = false };
            psi.EnvironmentVariables["FUSIONGATE_DIAG_LOGS"] = DiagLogsDir;
            return psi;
        }

        public static string LoadConfig()
        {
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            string env = Environment.GetEnvironmentVariable("FUSIONGATE_CONFIG");
            string found = null;
            if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) found = Path.GetFullPath(env);
            if (found == null)
            {
                string dir = exeDir;
                for (int i = 0; i < 4 && found == null; i++)
                {
                    string p = Path.Combine(dir, "config.ini");
                    if (File.Exists(p)) found = p;
                    DirectoryInfo parent = Directory.GetParent(dir);
                    if (parent == null) break;
                    dir = parent.FullName;
                }
            }
            if (found == null)
                return "Не найден config.ini.\nСкопируй config.example.ini в config.ini в корне проекта и укажи путь к PvZ Fusion.";

            ConfigPath = found;
            string configDir = Path.GetDirectoryName(found);
            var cfg = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in File.ReadAllLines(found))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                cfg[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
            }

            string Get(string key, string fallback)
            {
                return cfg.TryGetValue(key, out string v) && !string.IsNullOrWhiteSpace(v) ? v : fallback;
            }

            string logs = Get("LogsDir", "logs");
            if (!Path.IsPathRooted(logs)) logs = Path.Combine(configDir, logs);
            LogDir = Path.Combine(logs, "ControllerLogs");
            DiagLogsDir = Path.Combine(logs, "DiagLogs");

            PvzDir = Get("PvzDir", "");
            if (PvzDir.Length == 0)
                return "В config.ini не указан PvzDir (папка с PvZ Fusion).\nФайл: " + found;
            if (!Path.IsPathRooted(PvzDir)) PvzDir = Path.GetFullPath(Path.Combine(configDir, PvzDir));

            PvzExe = Path.Combine(PvzDir, Get("PvzExe", "PlantsVsZombiesRH.exe"));
            if (!File.Exists(PvzExe))
                return "Не найден файл игры:\n" + PvzExe + "\nПроверь PvzDir в config.ini:\n" + found;

            CrysisName = Get("CrysisProcess", "Crysis2Remastered");
            PvzName = Get("PvzProcess", "PlantsVsZombiesRH");
            ModUrl = "http://127.0.0.1:" + Get("ModPort", "18472");

            GameExe = Get("GameExe", GameExe);
            GameDir = Get("GameDir", GameDir);
            OtherGameExe = Get("OtherGameExe", "");
            OtherGameProcess = Get("OtherGameProcess", "");
            string useOther = Get("UseOtherGame", "false");
            UseOtherGame = useOther.Equals("true", StringComparison.OrdinalIgnoreCase) || useOther == "1";
            if (UseOtherGame && !string.IsNullOrWhiteSpace(OtherGameProcess)) CrysisName = OtherGameProcess;

            string res = Get("Resolution", "2560x1440");
            var rp = res.Split('x');
            if (rp.Length == 2 && int.TryParse(rp[0], out int rw) && int.TryParse(rp[1], out int rh))
            {
                ResolutionW = rw;
                ResolutionH = rh;
            }
            return null;
        }

        public static bool PidAlive(int pid)
        {
            if (pid <= 0) return false;
            try { using (Process p = Process.GetProcessById(pid)) { return !p.HasExited; } }
            catch { return false; }
        }

        static void ShowPvzForGame()
        {
            Process pvz = FindProcess(PvzName);
            if (pvz == null) return;
            // Keep the MelonLoader console hidden; show only the Unity game window.
            IntPtr cw = GetPvzConsoleWindow(pvz);
            if (cw != IntPtr.Zero) Native.ShowWindow(cw, Native.SW_HIDE);
            IntPtr ph = GetPvzGameWindow(pvz);
            if (ph != IntPtr.Zero)
            {
                Native.ShowWindow(ph, Native.SW_RESTORE);
                Native.ShowWindow(ph, Native.SW_SHOW);
            }
            KeepPvzOverCrysis();
            if (ph != IntPtr.Zero) Native.SetForegroundWindow(ph);
        }

        static void HidePvzConsole()
        {
            Process pvz = FindProcess(PvzName);
            if (pvz == null) return;
            IntPtr cw = GetPvzConsoleWindow(pvz);
            if (cw != IntPtr.Zero && Native.IsWindowVisible(cw)) Native.ShowWindow(cw, Native.SW_HIDE);
        }

        static void HidePvzWindows(Process pvz)
        {
            if (pvz == null) return;
            IntPtr gw = GetPvzGameWindow(pvz);
            if (gw != IntPtr.Zero && Native.IsWindowVisible(gw)) Native.ShowWindow(gw, Native.SW_HIDE);
            IntPtr cw = GetPvzConsoleWindow(pvz);
            if (cw != IntPtr.Zero && Native.IsWindowVisible(cw)) Native.ShowWindow(cw, Native.SW_HIDE);
        }

        static IntPtr GetPvzGameWindow(Process p)
        {
            if (p == null) return IntPtr.Zero;
            IntPtr h = Native.FindWindowByClass(p.Id, "UnityWndClass");
            if (h != IntPtr.Zero) return h;
            return GetMainWindow(p);
        }

        static IntPtr GetPvzConsoleWindow(Process p)
        {
            if (p == null) return IntPtr.Zero;
            IntPtr h = Native.FindWindowByClass(p.Id, "ConsoleWindowClass");
            if (h == IntPtr.Zero) h = Native.FindWindowByClass(p.Id, "CASCADIA_HOSTING_WINDOW_CLASS");
            return h;
        }

        // ---------- level logic ----------

        public static int ChooseNextLevel(JsonElement state)
        {
            var done = GetCompletedSet(state);
            int adv = GetInt(state, "GameAPP.advantureLevel", -1);
            if (adv >= 1 && !done.Contains(adv)) return adv;
            for (int i = 1; i < 128; i++)
            {
                if (!done.Contains(i)) return i;
            }
            return -1;
        }

        public static bool IsLevelDone(JsonElement state, int level)
        {
            return GetCompletedSet(state).Contains(level);
        }

        static HashSet<int> GetCompletedSet(JsonElement state)
        {
            var set = new HashSet<int>();
            string raw = GetStr(state, "GameAPP.advLevelCompleted");
            int a = raw.IndexOf('[');
            int b = raw.IndexOf(']');
            if (a >= 0 && b > a)
            {
                foreach (string part in raw.Substring(a + 1, b - a - 1).Split(','))
                {
                    if (int.TryParse(part.Trim(), out int v)) set.Add(v);
                }
            }
            return set;
        }

        public static int GetInt(JsonElement state, string key, int fallback)
        {
            if (state.ValueKind != JsonValueKind.Object) return fallback;
            if (!state.TryGetProperty(key, out var p)) return fallback;
            if (p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out int n)) return n;
            if (p.ValueKind == JsonValueKind.String && int.TryParse(p.GetString(), out int m)) return m;
            return fallback;
        }

        public static string GetStr(JsonElement state, string key)
        {
            if (state.ValueKind == JsonValueKind.Object && state.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String)
                return p.GetString() ?? "";
            return "";
        }

        public static bool TryGetState(out JsonElement state)
        {
            state = default;
            try
            {
                string json = Http.GetStringAsync(ModUrl + "/status").GetAwaiter().GetResult();
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("state", out var st) && st.ValueKind == JsonValueKind.Object)
                {
                    state = st.Clone();
                    return true;
                }
            }
            catch { }
            return false;
        }

        // ---------- processes ----------

        static Process FindProcess(string name)
        {
            Process[] list;
            try { list = Process.GetProcessesByName(name); } catch { return null; }
            foreach (Process p in list)
            {
                try
                {
                    if (!p.HasExited) return p;
                }
                catch { }
            }
            return null;
        }

        public static bool IsPvzRunning() => FindProcess(PvzName) != null;

        public static bool CrysisAlive()
        {
            if (_crysisPid <= 0) return false;
            try { return Process.GetProcessById(_crysisPid) != null; } catch { return false; }
        }

        static IntPtr GetMainWindow(Process p)
        {
            try
            {
                p.Refresh();
                IntPtr h = p.MainWindowHandle;
                if (h == IntPtr.Zero)
                {
                    // Fallback: search top-level windows by pid.
                    h = Native.FindTopWindow(p.Id);
                }
                return h;
            }
            catch { return IntPtr.Zero; }
        }

        public static bool FreezeCrysis(Process crysis)
        {
            _crysis = crysis;
            _crysisPid = crysis.Id;
            IntPtr h = Native.OpenProcess(Native.PROCESS_SUSPEND_RESUME, false, crysis.Id);
            if (h == IntPtr.Zero)
            {
                Log("ERROR: OpenProcess for suspend failed (err=" + Marshal.GetLastWin32Error() + ")");
                return false;
            }
            int st = Native.NtSuspendProcess(h);
            if (st != 0)
            {
                Native.CloseHandle(h);
                Log("ERROR: NtSuspendProcess failed (status=0x" + st.ToString("X8") + ")");
                return false;
            }
            _crysisHandle = h;
            _crysisFrozen = true;
            Log("NtSuspendProcess OK: Crysis pid=" + _crysisPid);
            return true;
        }

        static void ResumeCrysisSafe(string reason)
        {
            if (!_crysisFrozen || _crysisHandle == IntPtr.Zero) return;
            try
            {
                int st = Native.NtResumeProcess(_crysisHandle);
                Log("NtResumeProcess (" + reason + "): status=0x" + st.ToString("X8"));
            }
            catch (Exception ex)
            {
                Log("ERROR: resume failed: " + ex.Message);
            }
            try { Native.CloseHandle(_crysisHandle); } catch { }
            _crysisHandle = IntPtr.Zero;
            _crysisFrozen = false;
        }

        static void FocusCrysis()
        {
            Process crysis = FindProcess(CrysisName);
            IntPtr hwnd = crysis == null ? IntPtr.Zero : GetMainWindow(crysis);
            if (hwnd == IntPtr.Zero) return;
            try
            {
                Native.ShowWindow(hwnd, Native.SW_RESTORE);
                Native.ShowWindow(hwnd, Native.SW_SHOW);
                Native.SetWindowPos(hwnd, Native.HWND_TOP, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_SHOWWINDOW);
                bool ok = Native.SetForegroundWindow(hwnd);
                Log("focus returned to Crysis: SetForegroundWindow=" + ok);
            }
            catch (Exception ex)
            {
                Log("focus error: " + ex.Message);
            }
        }

        static void KillCrysis()
        {
            foreach (Process p in Process.GetProcessesByName(CrysisName))
            {
                try
                {
                    if (p.HasExited) continue;
                    Log("closing Crysis pid=" + p.Id);
                    if (!p.CloseMainWindow() || !p.WaitForExit(4000))
                    {
                        p.Kill();
                        p.WaitForExit(3000);
                        Log("Crysis killed pid=" + p.Id);
                    }
                }
                catch (Exception ex)
                {
                    Log("Crysis close warning: " + ex.Message);
                }
            }
            _crysisPid = 0;
        }

        static void KillPvz()
        {
            foreach (Process p in Process.GetProcessesByName(PvzName))
            {
                try
                {
                    if (p.HasExited) continue;
                    Log("closing PvZ pid=" + p.Id);
                    p.CloseMainWindow();
                    if (!p.WaitForExit(2500))
                    {
                        p.Kill();
                        p.WaitForExit(2000);
                        Log("PvZ killed pid=" + p.Id);
                    }
                }
                catch (Exception ex)
                {
                    Log("PvZ close warning: " + ex.Message);
                }
            }
        }

        // ---------- PvZ window over Crysis ----------

        static void KeepPvzOverCrysis()
        {
            Process pvz = FindProcess(PvzName);
            Process crysis = FindProcess(CrysisName);
            if (pvz == null || crysis == null) return;
            IntPtr ph = GetPvzGameWindow(pvz);
            IntPtr ch = GetMainWindow(crysis);
            if (ph == IntPtr.Zero || ch == IntPtr.Zero) return;

            if (!Native.GetWindowRect(ch, out Native.RECT cr)) return;
            int w = cr.Right - cr.Left, h = cr.Bottom - cr.Top;
            if (w < 200 || h < 200) return;

            // Borderless style once.
            long style = Native.GetWindowLongPtr(ph, Native.GWL_STYLE).ToInt64();
            const long WS_CAPTION = 0x00C00000, WS_THICKFRAME = 0x00040000, WS_SYSMENU = 0x00080000,
                       WS_MINIMIZEBOX = 0x00020000, WS_MAXIMIZEBOX = 0x00010000, WS_POPUP = unchecked((int)0x80000000L), WS_VISIBLE = 0x10000000;
            long wanted = (style & ~(WS_CAPTION | WS_THICKFRAME | WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX)) | WS_POPUP | WS_VISIBLE;
            if (style != wanted)
            {
                Native.SetWindowLongPtr(ph, Native.GWL_STYLE, new IntPtr(wanted));
                Native.SetWindowPos(ph, Native.HWND_TOPMOST, cr.Left, cr.Top, w, h, Native.SWP_FRAMECHANGED | Native.SWP_SHOWWINDOW);
                if ((DateTime.UtcNow - _lastStyleLog).TotalSeconds > 5)
                {
                    Log("PvZ window set borderless over Crysis rect (" + cr.Left + "," + cr.Top + " " + w + "x" + h + ")");
                    _lastStyleLog = DateTime.UtcNow;
                }
            }
            if (!Native.GetWindowRect(ph, out Native.RECT pr) || pr.Left != cr.Left || pr.Top != cr.Top || pr.Right != cr.Right || pr.Bottom != cr.Bottom)
            {
                Native.SetWindowPos(ph, Native.HWND_TOPMOST, cr.Left, cr.Top, w, h, Native.SWP_SHOWWINDOW);
            }
            else
            {
                Native.SetWindowPos(ph, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            }
        }

        // ---------- death screen detector ----------

        public static bool SampleDeath(IntPtr hwnd, out int white, out int red, out double scale)
        {
            white = 0; red = 0; scale = 1.0;
            if (!Native.GetWindowRect(hwnd, out Native.RECT r)) return false;
            int w = r.Right - r.Left, h = r.Bottom - r.Top;
            if (w < 320 || h < 200) return false;
            scale = (w * (double)h) / (1600.0 * 900.0);

            int bx = r.Left + (int)Math.Round(w * BandX0);
            int by = r.Top + (int)Math.Round(h * BandY0);
            int bw = (int)Math.Round(w * (BandX1 - BandX0));
            int bh = (int)Math.Round(h * (BandY1 - BandY0));
            if (bw < 20 || bh < 4) return false;

            int rx0 = bx + (int)Math.Round(w * (RedX0 - BandX0));
            int rx1 = bx + (int)Math.Round(w * (RedX1 - BandX0));
            if (rx1 > bx + bw) rx1 = bx + bw;

            try
            {
                using var bmp = new Bitmap(bw, bh, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.CopyFromScreen(bx, by, 0, 0, new Size(bw, bh), CopyPixelOperation.SourceCopy);
                }
                var data = bmp.LockBits(new Rectangle(0, 0, bw, bh), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    byte[] buf = new byte[data.Stride * bh];
                    Marshal.Copy(data.Scan0, buf, 0, buf.Length);
                    for (int y = 0; y < bh; y++)
                    {
                        int off = y * data.Stride;
                        for (int x = 0; x < bw; x++)
                        {
                            int i = off + x * 4;
                            byte b = buf[i], g2 = buf[i + 1], rr = buf[i + 2];
                            if (rr >= 220 && g2 >= 220 && b >= 220) white++;
                            if (bx + x >= rx0 && bx + x < rx1 && rr >= 150 && g2 <= 100 && b <= 100 && rr - g2 >= 80 && rr - b >= 80) red++;
                        }
                    }
                }
                finally { bmp.UnlockBits(data); }
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    static class Native
    {
        public const uint PROCESS_SUSPEND_RESUME = 0x0800;
        public const int GWL_STYLE = -16;
        public const int SW_SHOW = 5, SW_RESTORE = 9, SW_HIDE = 0, SW_MINIMIZE = 6, SW_SHOWMINNOACTIVE = 7;
        public static readonly IntPtr HWND_TOP = IntPtr.Zero, HWND_TOPMOST = new IntPtr(-1);
        public const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOACTIVATE = 0x0010,
                          SWP_FRAMECHANGED = 0x0020, SWP_SHOWWINDOW = 0x0040;

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("ntdll.dll")]
        public static extern int NtSuspendProcess(IntPtr handle);
        [DllImport("ntdll.dll")]
        public static extern int NtResumeProcess(IntPtr handle);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")]
        public static extern bool CloseHandle(IntPtr handle);

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value);
        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int cmd);
        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetClassName(IntPtr hWnd, StringBuilder text, int max);

        delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll")]
        static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

        public static IntPtr FindWindowByClass(int pid, string cls)
        {
            IntPtr found = IntPtr.Zero;
            int bestArea = 0;
            EnumWindows((hWnd, lParam) =>
            {
                GetWindowThreadProcessId(hWnd, out uint wp);
                if (wp != (uint)pid) return true;
                var sb = new StringBuilder(128);
                GetClassName(hWnd, sb, 128);
                if (!string.Equals(sb.ToString(), cls, StringComparison.OrdinalIgnoreCase)) return true;
                if (!GetWindowRect(hWnd, out RECT r)) return true;
                int area = (r.Right - r.Left) * (r.Bottom - r.Top);
                if (area > bestArea)
                {
                    bestArea = area;
                    found = hWnd;
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        public static IntPtr FindTopWindow(int pid)
        {
            IntPtr found = IntPtr.Zero;
            int bestArea = 0;
            EnumWindows((hWnd, lParam) =>
            {
                GetWindowThreadProcessId(hWnd, out uint wp);
                if (wp != (uint)pid) return true;
                if (!IsWindowVisible(hWnd)) return true;
                if (!GetWindowRect(hWnd, out RECT r)) return true;
                int area = (r.Right - r.Left) * (r.Bottom - r.Top);
                if (area > bestArea)
                {
                    bestArea = area;
                    found = hWnd;
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }
    }
}
