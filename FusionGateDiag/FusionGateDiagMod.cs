using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using MelonLoader;

[assembly: MelonInfo(typeof(FusionGateDiag.FusionGateDiagMod), "FusionGateDiag", "0.5.0", "FusionGate")]
[assembly: MelonGame]

namespace FusionGateDiag
{
    // Diagnostic mod. By default it only reads fields/properties through reflection and writes a log.
    // The only write action is a test start of the next adventure level through UIMgr.EnterGame,
    // and it happens only when POST /start_next is sent explicitly.
    public class FusionGateDiagMod : MelonMod
    {
        const int Port = 18472;
        static readonly string LogDir = ResolveLogDir();

        // The controller passes its log folder through FUSIONGATE_DIAG_LOGS.
        // Fallback: %LOCALAPPDATA%\FusionGate\DiagLogs.
        static string ResolveLogDir()
        {
            string env = Environment.GetEnvironmentVariable("FUSIONGATE_DIAG_LOGS");
            if (!string.IsNullOrWhiteSpace(env)) return env;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FusionGate", "DiagLogs");
        }

        static readonly string[] BoardFields = {
            "over", "sceneType", "theWave", "theMaxWave", "enermyCount",
            "theTotalNumOfZombie", "killZombieCount", "theTotalNumOfPlant",
            "theCurrentPlantCount", "startTime", "isEveStarted", "isEveStart"
        };
        static readonly string[] SettlementFields = { "firstWin", "restMower", "duringTime" };
        static readonly string[] GameAppFields = {
            "advantureLevel", "advantureZhouMu", "newAdvArrivedLevel",
            "theBoardLevel", "theBoardType", "theGameStatus", "gameAppLastStatus",
            "theIZLevelName", "hardZombie",
            "advLevelCompleted", "clgLevelCompleted", "gameLevelCompleted", "survivalLevelCompleted",
            "exploreLevelCompleted", "travelLevelCompleted", "skinLevelCompleted", "nameLevelCompleted"
        };
        static readonly string[] SettingsFields = {
            "isSaved",
            "advLevelCompleted", "clgLevelCompleted", "gameLevelCompleted", "survivalLevelCompleted",
            "advLevel", "advZhouMu", "newAdvArrivedLevel", "travelLevelCompleted", "skinLevelCompleted", "nameLevelCompleted"
        };
        // MonoBehaviours used as UI / state markers for win, lose, menu and level flow.
        static readonly string[] MarkerTypeNames = {
            "Board", "InitBoard", "GameLose", "AnimUIOver", "LoseMenuBtn", "InGameText",
            "AdvantureMenu", "Advanture_Btn", "AdvantureLevelText", "ClgLevelMgr", "MainMenu", "SaveMenu"
        };

        readonly ConcurrentQueue<string> _commands = new ConcurrentQueue<string>();
        readonly ConcurrentQueue<string> _marks = new ConcurrentQueue<string>();
        readonly ConcurrentQueue<string> _httpLog = new ConcurrentQueue<string>();
        readonly Dictionary<string, string> _last = new Dictionary<string, string>();
        readonly Dictionary<string, Type> _typeCache = new Dictionary<string, Type>();
        readonly Dictionary<Type, PropertyInfo> _activePropCache = new Dictionary<Type, PropertyInfo>();
        bool _indexBuilt;
        readonly Dictionary<string, string> _markerState = new Dictionary<string, string>();
        readonly HashSet<string> _loggedErrors = new HashSet<string>();
        readonly object _logLock = new object();

        TcpListener _listener;
        volatile bool _running;
        Thread _serverThread;
        StreamWriter _log;
        DateTime _lastSample = DateTime.MinValue;
        DateTime _lastMarkerScan = DateTime.MinValue;
        object _lastBoard;
        object _lastSettlement;
        object _psInstance;
        MemberInfo _psHolder;
        DateTime _lastHolderScan = DateTime.MinValue;
        int _holderAttempts;
        int _pendingWinLevel = -1;
        bool _pendingSeenInGame;
        int _boardCounter;
        int _settlementCounter;
        string _stateJson = "{\"status\":\"online\",\"mod\":\"FusionGateDiag\",\"version\":\"0.5.0\"}";

        public override void OnInitializeMelon()
        {
            try
            {
                Directory.CreateDirectory(LogDir);
                string path = Path.Combine(LogDir, "diag_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".log");
                _log = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(false));
                _log.AutoFlush = true;
            }
            catch (Exception e)
            {
                MelonLogger.Error("Diag log file failed: " + e.Message);
            }
            Write("=== FusionGateDiag 0.5.0 started ===");
            try { MelonLogger.Msg("FusionGateDiag 0.5.0 started"); } catch { }
            StartServer();
        }

        public override void OnApplicationQuit()
        {
            try
            {
                _running = false;
                try { _listener?.Stop(); } catch { }
                Write("=== FusionGateDiag stopped ===");
                lock (_logLock) { try { _log?.Flush(); _log?.Dispose(); } catch { } _log = null; }
            }
            catch { }
        }

        // ---------- logging ----------

        void Write(string line)
        {
            string full = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "] " + line;
            lock (_logLock) { try { _log?.WriteLine(full); } catch { } }
        }

        void LogErrorOnce(string tag, Exception e)
        {
            if (_loggedErrors.Add(tag))
                Write("ERROR " + tag + ": " + e.GetType().Name + ": " + e.Message);
        }

        // ---------- HTTP server ----------

        void StartServer()
        {
            try
            {
                _listener = new TcpListener(IPAddress.Loopback, Port);
                _listener.Start();
                _running = true;
                _serverThread = new Thread(AcceptLoop) { IsBackground = true, Name = "FusionGateDiagHttp" };
                _serverThread.Start();
                Write("HTTP listening on 127.0.0.1:" + Port);
            }
            catch (Exception e)
            {
                Write("HTTP server failed to start: " + e.Message);
                MelonLogger.Error("HTTP server failed: " + e.Message);
            }
        }

        void AcceptLoop()
        {
            while (_running)
            {
                TcpClient client;
                try { client = _listener.AcceptTcpClient(); }
                catch { if (!_running) break; continue; }
                try { HandleClient(client); }
                catch { }
                finally { try { client.Close(); } catch { } }
            }
        }

        void HandleClient(TcpClient client)
        {
            client.ReceiveTimeout = 2000;
            client.SendTimeout = 2000;
            using (var stream = client.GetStream())
            using (var reader = new StreamReader(stream, Encoding.ASCII))
            {
                string requestLine = reader.ReadLine();
                if (string.IsNullOrEmpty(requestLine)) return;
                while (true)
                {
                    string h = reader.ReadLine();
                    if (string.IsNullOrEmpty(h)) break;
                }
                string[] parts = requestLine.Split(' ');
                if (parts.Length < 2) return;
                string method = parts[0].ToUpperInvariant();
                string path = parts[1];
                int code = 200;
                string body;
                if (method == "GET" && (path == "/status" || path == "/state"))
                {
                    body = _stateJson;
                }
                else if (method == "POST" && path == "/punish")
                {
                    _commands.Enqueue("PUNISH_REQUEST");
                    body = "{\"status\":\"queued\",\"command\":\"PUNISH_REQUEST\"}";
                }
                else if (method == "POST" && path == "/start_next")
                {
                    _commands.Enqueue("START_NEXT");
                    body = "{\"status\":\"queued\",\"command\":\"START_NEXT\"}";
                }
                else if (method == "POST" && path.StartsWith("/start_level", StringComparison.Ordinal))
                {
                    int q = path.IndexOf('?');
                    string lv = q >= 0 ? Uri.UnescapeDataString(path.Substring(q + 1)) : "";
                    _commands.Enqueue("START_LEVEL:" + lv);
                    body = "{\"status\":\"queued\",\"command\":\"START_LEVEL\",\"level\":\"" + Escape(lv) + "\"}";
                }
                else if (method == "POST" && path.StartsWith("/mark", StringComparison.Ordinal))
                {
                    int q = path.IndexOf('?');
                    string label = q >= 0 ? Uri.UnescapeDataString(path.Substring(q + 1)) : "";
                    _marks.Enqueue(label);
                    body = "{\"status\":\"queued\",\"mark\":\"" + Escape(label) + "\"}";
                }
                else
                {
                    code = 404;
                    body = "{\"error\":\"unknown_endpoint\"}";
                }
                if (path != "/status" && path != "/state") _httpLog.Enqueue("HTTP " + method + " " + path);
                byte[] payload = Encoding.UTF8.GetBytes(body);
                string header = "HTTP/1.1 " + code + " " + (code == 200 ? "OK" : "Not Found") +
                    "\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: " + payload.Length +
                    "\r\nConnection: close\r\n\r\n";
                byte[] hb = Encoding.ASCII.GetBytes(header);
                stream.Write(hb, 0, hb.Length);
                stream.Write(payload, 0, payload.Length);
                stream.Flush();
            }
        }

        static string Escape(string s)
        {
            if (s == null) return "";
            var sb = new StringBuilder(s.Length + 8);
            foreach (char ch in s)
            {
                switch (ch)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch < 0x20) sb.Append("\\u").Append(((int)ch).ToString("x4"));
                        else sb.Append(ch);
                        break;
                }
            }
            return sb.ToString();
        }

        // ---------- main thread ----------

        public override void OnUpdate()
        {
            while (_commands.TryDequeue(out string c))
            {
                Write("MAIN THREAD COMMAND RECEIVED: " + c);
                if (c == "START_NEXT")
                {
                    try { StartNextLevel(0); }
                    catch (Exception e) { Write("START_NEXT ERROR: " + e.GetType().Name + ": " + e.Message); }
                }
                else if (c.StartsWith("START_LEVEL:", StringComparison.Ordinal))
                {
                    int lv = 0;
                    int.TryParse(c.Substring("START_LEVEL:".Length), out lv);
                    try { StartNextLevel(lv); }
                    catch (Exception e) { Write("START_LEVEL ERROR: " + e.GetType().Name + ": " + e.Message); }
                }
            }
            while (_marks.TryDequeue(out string m)) Write("MARK: " + m);
            while (_httpLog.TryDequeue(out string h)) Write(h);
            DateTime now = DateTime.UtcNow;
            if ((now - _lastSample).TotalMilliseconds < 1000) return;
            _lastSample = now;
            try { Sample(); } catch (Exception e) { LogErrorOnce("sample", e); }
        }

        void Sample()
        {
            var s = new Dictionary<string, string>();
            // Light mode: only the state needed by the controller is sampled. This avoids freezes in the game.

            // Board not sampled in light mode.
            Type boardType = null;
            if (boardType != null)
            {
                object board = GetMember(null, boardType, "Instance", out bool bFound);
                bool present = board != null && !IsNativeZero(board) && !(board is string);
                s["Board.Instance.present"] = present ? "true" : "false";
                if (present)
                {
                    if (!ReferenceEquals(board, _lastBoard))
                    {
                        _lastBoard = board;
                        _boardCounter++;
                        Write("BOARD INSTANCE CHANGED: id=" + _boardCounter);
                    }
                    s["Board.instance_id"] = _boardCounter.ToString();
                    foreach (string f in BoardFields)
                    {
                        object v = GetMember(board, boardType, f, out bool found);
                        if (found) s["Board." + f] = Format(v);
                    }
                    object sd = GetMember(board, boardType, "settlementData", out bool sdFound);
                    bool sdPresent = sdFound && sd != null && !(sd is string) && !IsNativeZero(sd);
                    s["Board.settlementData.present"] = sdPresent ? "true" : "false";
                    if (sdPresent)
                    {
                        if (!ReferenceEquals(sd, _lastSettlement))
                        {
                            _lastSettlement = sd;
                            _settlementCounter++;
                            Write("SETTLEMENT INSTANCE CHANGED: id=" + _settlementCounter);
                        }
                        s["SettlementData.instance_id"] = _settlementCounter.ToString();
                        Type sdType = sd.GetType();
                        foreach (string f in SettlementFields)
                        {
                            object v = GetMember(sd, sdType, f, out bool f2);
                            if (f2) s["SettlementData." + f] = Format(v);
                        }
                    }
                    else
                    {
                        _lastSettlement = null;
                    }
                }
                else
                {
                    _lastSettlement = null;
                    if (_lastBoard != null)
                    {
                        _lastBoard = null;
                        Write("BOARD INSTANCE CLEARED");
                    }
                }
            }
            else
            {
                s["Board.type"] = "not_found";
            }

            // GameAPP statics
            Type gameAppType = GetTypeCached("GameAPP");
            if (gameAppType != null)
            {
                foreach (string f in GameAppFields)
                {
                    object v = GetMember(null, gameAppType, f, out bool found);
                    if (found) s["GameAPP." + f] = Format(v);
                }
            }

            // Test start: check win for the pending level by the confirmed sign (advLevelCompleted[level]).
            if (gameAppType != null)
            {
                object statusObj = GetMember(null, gameAppType, "theGameStatus", out bool stFound);
                long statusNum = -1;
                if (stFound) { try { statusNum = Convert.ToInt64(statusObj); } catch { } }
                bool levelWon = false;
                if (_pendingWinLevel > 0)
                {
                    object compl = GetMember(null, gameAppType, "advLevelCompleted", out bool cf);
                    if (cf && TryGetBoolAt(compl, _pendingWinLevel, out bool done) && done)
                    {
                        object lvlNow = GetMember(null, gameAppType, "advantureLevel", out bool _);
                        Write("WIN CONFIRMED: level " + _pendingWinLevel + " advLevelCompleted[" + _pendingWinLevel + "]=true, advantureLevel=" + Format(lvlNow));
                        levelWon = true;
                        _pendingWinLevel = -1;
                        _pendingSeenInGame = false;
                    }
                }
                if (!levelWon && _pendingWinLevel > 0)
                {
                    if (statusNum == 0) _pendingSeenInGame = true;
                    else if (_pendingSeenInGame && statusNum == -1)
                    {
                        Write("NO WIN: left level " + _pendingWinLevel + " without win, advLevelCompleted[" + _pendingWinLevel + "]=false");
                        _pendingWinLevel = -1;
                        _pendingSeenInGame = false;
                    }
                }
            }

            // PlatyerSettings: plain class, normally held by a static field/property of another type.
            Type psType = null; // light mode: PlatyerSettings fields are not sampled
            if (psType != null)
            {
                object inst = ResolveSettingsInstance(psType);
                if (inst != null && !IsNativeZero(inst))
                {
                    foreach (string f in SettingsFields)
                    {
                        object v = GetMember(inst, psType, f, out bool found);
                        if (found) s["PlatyerSettings." + f] = Format(v);
                    }
                }
                else
                {
                    s["PlatyerSettings.instance"] = "not_found";
                }
            }

            // UI / flow markers (scanned less often).
            if (false && (DateTime.UtcNow - _lastMarkerScan).TotalMilliseconds >= 1500)
            {
                _lastMarkerScan = DateTime.UtcNow;
                try { ScanMarkers(); } catch (Exception e) { LogErrorOnce("markers", e); }
            }
            foreach (var kv in _markerState) s[kv.Key] = kv.Value;

            // diff against last sample
            foreach (var kv in s)
            {
                if (!_last.TryGetValue(kv.Key, out string oldVal))
                    Write("NEW " + kv.Key + " = " + kv.Value);
                else if (oldVal != kv.Value)
                    Write("CHANGE " + kv.Key + ": " + oldVal + " -> " + kv.Value);
                _last[kv.Key] = kv.Value;
            }
            var removed = new List<string>();
            foreach (string k in _last.Keys) if (!s.ContainsKey(k)) removed.Add(k);
            foreach (string k in removed) { _last.Remove(k); Write("GONE " + k); }

            // state JSON for HTTP
            var sb = new StringBuilder();
            sb.Append("{\"status\":\"online\",\"mod\":\"FusionGateDiag\",\"version\":\"0.5.0\",\"state\":{");
            bool first = true;
            foreach (var kv in s)
            {
                if (!first) sb.Append(',');
                first = false;
                sb.Append('"').Append(Escape(kv.Key)).Append("\":\"").Append(Escape(kv.Value)).Append('"');
            }
            sb.Append("}}");
            _stateJson = sb.ToString();
        }

        // ---------- test start of the next adventure level ----------

        void StartNextLevel(int requestedLevel)
        {
            Type gameAppType = GetTypeCached("GameAPP");
            Type uiMgrType = GetTypeCached("UIMgr");
            if (gameAppType == null || uiMgrType == null)
            {
                Write("START_NEXT aborted: type not found (GameAPP=" + (gameAppType != null) + ", UIMgr=" + (uiMgrType != null) + ")");
                return;
            }

            object statusObj = GetMember(null, gameAppType, "theGameStatus", out bool stFound);
            long statusNum = -2;
            if (stFound) { try { statusNum = Convert.ToInt64(statusObj); } catch { } }
            object blObj = GetMember(null, gameAppType, "theBoardLevel", out bool blFound);
            int boardLevel = -2;
            if (blFound) { try { boardLevel = Convert.ToInt32(blObj); } catch { } }
            Type boardType = GetTypeCached("Board");
            bool boardPresent = false;
            if (boardType != null)
            {
                object b = GetMember(null, boardType, "Instance", out bool bf);
                boardPresent = bf && b != null && !(b is string) && !IsNativeZero(b);
            }
            // In the main menu the game can report InGame(0), and the old Board object may stay after exit.
            // Allow start only when no level is active: board level is -1 and status is not Pause/Interlude.
            if (boardLevel != -1 || statusNum == 1 || statusNum == 2)
            {
                Write("START_NEXT refused: level is active (status=" + Format(statusObj) + ", theBoardLevel=" + boardLevel + ", boardPresent=" + boardPresent + ")");
                return;
            }

            object lvlObj = GetMember(null, gameAppType, "advantureLevel", out bool lf);
            int level = -1;
            if (requestedLevel > 0) level = requestedLevel;
            else if (lf) { try { level = Convert.ToInt32(lvlObj); } catch { } }
            if (level < 1)
            {
                Write("START_NEXT refused: bad level (requested=" + requestedLevel + ", advantureLevel=" + Format(lvlObj) + ")");
                return;
            }

            const BindingFlags pflags = BindingFlags.Public | BindingFlags.Static;
            MethodInfo enter = null;
            ParameterInfo[] ps = null;
            var overloads = new List<string>();
            foreach (MethodInfo m in uiMgrType.GetMethods(pflags))
            {
                if (m.Name != "EnterGame") continue;
                ParameterInfo[] p = m.GetParameters();
                overloads.Add(m.Name + "(" + string.Join(", ", Array.ConvertAll(p, x => x.ParameterType.Name + " " + x.Name)) + ")");
                if (p.Length == 4 && p[0].ParameterType.IsEnum && p[0].ParameterType.Name == "LevelType"
                    && p[1].ParameterType == typeof(int) && p[2].ParameterType == typeof(int) && p[3].ParameterType == typeof(string))
                {
                    enter = m;
                    ps = p;
                }
            }
            if (enter == null)
            {
                Write("START_NEXT aborted: expected EnterGame(LevelType, int, int, string) not found; overloads=[" + string.Join("; ", overloads) + "]");
                return;
            }

            Type lt = ps[0].ParameterType;
            object advValue = Enum.ToObject(lt, 0);
            string advName = Enum.GetName(lt, 0) ?? "?";
            if (advName != "Advanture")
            {
                Write("START_NEXT aborted: LevelType value 0 is " + advName + ", expected Advanture");
                return;
            }

            bool already = false;
            object complBefore = GetMember(null, gameAppType, "advLevelCompleted", out bool cf);
            if (cf) TryGetBoolAt(complBefore, level, out already);

            _pendingWinLevel = level;
            _pendingSeenInGame = false;
            Write("START_NEXT: calling UIMgr.EnterGame(LevelType.Advanture(0), " + level + ", -1, null); advLevelCompleted[" + level + "] before=" + (already ? "true" : "false"));
            try
            {
                enter.Invoke(null, new object[] { advValue, level, -1, null });
                Write("START_NEXT: EnterGame returned without exception");
            }
            catch (Exception e)
            {
                Exception inner = e is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : e;
                Write("START_NEXT: EnterGame threw " + inner.GetType().Name + ": " + inner.Message);
                _pendingWinLevel = -1;
                _pendingSeenInGame = false;
            }
        }

        static bool TryGetBoolAt(object arr, int index, out bool value)
        {
            value = false;
            if (arr == null || index < 0) return false;
            if (arr is Array a)
            {
                if (index >= a.Length) return false;
                object v = a.GetValue(index);
                if (v is bool b) { value = b; return true; }
                return false;
            }
            try
            {
                PropertyInfo p = arr.GetType().GetProperty("Item", BindingFlags.Public | BindingFlags.Instance);
                if (p == null) return false;
                object v = p.GetValue(arr, new object[] { index });
                if (v is bool bb) { value = bb; return true; }
            }
            catch { }
            return false;
        }

        // ---------- PlatyerSettings instance lookup ----------

        object ResolveSettingsInstance(Type psType)
        {
            if (_psInstance != null && !IsNativeZero(_psInstance))
                return _psInstance;

            // Rare retries only (max 12, every 5 s). No full scans per frame.
            if (_holderAttempts >= 12) return null;
            DateTime now = DateTime.UtcNow;
            if (_holderAttempts > 0 && (now - _lastHolderScan).TotalSeconds < 5) return null;
            _lastHolderScan = now;
            _holderAttempts++;

            object inst = null;
            if (_psHolder == null)
            {
                _psHolder = FindStaticHolder(psType);
                if (_psHolder != null)
                    Write("PlatyerSettings holder found: " + _psHolder.DeclaringType.FullName + "." + _psHolder.Name);
            }
            if (_psHolder is FieldInfo fi)
            {
                try { inst = fi.GetValue(null); } catch { }
            }
            else if (_psHolder is PropertyInfo pi)
            {
                try { inst = pi.GetValue(null, null); } catch { }
            }

            if (inst == null || IsNativeZero(inst))
                inst = FindInSaveInfo(psType);

            if (inst != null && !(inst is string) && !IsNativeZero(inst))
            {
                _psInstance = inst;
                Write("PlatyerSettings instance found via " + (_psHolder != null ? _psHolder.Name : "SaveInfo"));
                return inst;
            }
            if (_holderAttempts == 1 || _holderAttempts == 12)
                Write("PlatyerSettings instance not found (attempt " + _holderAttempts + "/12)");
            return null;
        }

        object FindInSaveInfo(Type psType)
        {
            Type saveInfoType = GetTypeCached("SaveInfo");
            if (saveInfoType == null) return null;
            object saveInfo = GetMember(null, saveInfoType, "Instance", out bool found);
            if (saveInfo == null || saveInfo is string || IsNativeZero(saveInfo)) return null;
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            try
            {
                foreach (FieldInfo f in saveInfoType.GetFields(flags))
                {
                    if (f.FieldType == psType)
                    {
                        object v = f.GetValue(saveInfo);
                        if (v != null && !IsNativeZero(v)) return v;
                    }
                }
                foreach (PropertyInfo p in saveInfoType.GetProperties(flags))
                {
                    if (p.PropertyType == psType && p.GetIndexParameters().Length == 0 && p.GetMethod != null)
                    {
                        object v = p.GetValue(saveInfo, null);
                        if (v != null && !IsNativeZero(v)) return v;
                    }
                }
            }
            catch { }
            return null;
        }

        MemberInfo FindStaticHolder(Type psType)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            var seen = new HashSet<Type>();
            foreach (Type t in _typeCache.Values)
            {
                if (t == null || t == psType || !seen.Add(t)) continue;
                try
                {
                    foreach (FieldInfo f in t.GetFields(flags))
                    {
                        if (f.FieldType == psType)
                        {
                            try { if (f.GetValue(null) != null) return f; } catch { }
                        }
                    }
                    foreach (PropertyInfo p in t.GetProperties(flags))
                    {
                        if (p.PropertyType == psType && p.GetIndexParameters().Length == 0)
                        {
                            try { if (p.GetValue(null, null) != null) return p; } catch { }
                        }
                    }
                }
                catch { }
            }
            return null;
        }

        // ---------- UI markers ----------

        void ScanMarkers()
        {
            Type resType = GetTypeCachedFull("UnityEngine.Resources");
            if (resType == null) return;
            MethodInfo findAll = resType.GetMethod("FindObjectsOfTypeAll", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Type) }, null);
            if (findAll == null) return;

            foreach (string name in MarkerTypeNames)
            {
                Type t = GetTypeCached(name);
                string key = "UI." + name;
                if (t == null)
                {
                    _markerState[key] = "type_not_found";
                    continue;
                }
                try
                {
                    Array arr = findAll.Invoke(null, new object[] { t }) as Array;
                    int count = arr == null ? 0 : arr.Length;
                    int active = 0;
                    if (arr != null)
                    {
                        foreach (object o in arr)
                        {
                            if (o == null) continue;
                            try { if (IsActiveInHierarchy(o)) active++; } catch { active++; }
                        }
                    }
                    _markerState[key] = "count=" + count + " active=" + active;
                }
                catch (Exception e)
                {
                    _markerState[key] = "error:" + e.GetType().Name;
                }
            }
        }

        bool IsActiveInHierarchy(object component)
        {
            Type t = component.GetType();
            if (!_activePropCache.TryGetValue(t, out PropertyInfo activeProp))
            {
                PropertyInfo goProp = t.GetProperty("gameObject", BindingFlags.Public | BindingFlags.Instance);
                activeProp = null;
                if (goProp != null)
                {
                    Type goType = goProp.PropertyType;
                    if (goType != null)
                        activeProp = goType.GetProperty("activeInHierarchy", BindingFlags.Public | BindingFlags.Instance);
                }
                _activePropCache[t] = activeProp;
            }
            if (activeProp == null) return true;
            try
            {
                PropertyInfo goProp = t.GetProperty("gameObject", BindingFlags.Public | BindingFlags.Instance);
                if (goProp == null) return true;
                object go = goProp.GetValue(component, null);
                if (go == null) return false;
                object v = activeProp.GetValue(go, null);
                return v is bool b && b;
            }
            catch { return true; }
        }

        // ---------- reflection helpers ----------

        static string Format(object v)
        {
            if (v == null) return "null";
            string tn = v.GetType().Name;
            if (v is string str) return "\"" + (str.Length > 120 ? str.Substring(0, 120) + "..." : str) + "\"";
            if (v is bool b) return b ? "true" : "false";
            if (v.GetType().IsEnum)
            {
                try { return v.ToString() + "(" + Convert.ToInt64(v) + ")"; }
                catch { return v.ToString(); }
            }
            if (v is IEnumerable en)
            {
                try
                {
                    var trueIdx = new List<int>();
                    var other = new List<string>();
                    int count = 0;
                    bool allBool = true;
                    foreach (object item in en)
                    {
                        if (count > 5000) break;
                        if (item is bool bb) { if (bb) trueIdx.Add(count); }
                        else { allBool = false; if (other.Count < 64) other.Add(item == null ? "null" : item.ToString()); }
                        count++;
                    }
                    if (allBool) return "count=" + count + " true=[" + string.Join(",", trueIdx) + "]";
                    return "count=" + count + " values=[" + string.Join(",", other) + (count > other.Count ? ",..." : "") + "]";
                }
                catch { return tn + "(enumerable_error)"; }
            }
            if (v is float fv) return fv.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            if (v is double dv) return dv.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            try { return Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "null"; }
            catch { return tn + "(tostring_error)"; }
        }

        static bool IsNativeZero(object obj)
        {
            if (obj == null) return true;
            try
            {
                PropertyInfo p = obj.GetType().GetProperty("Pointer", BindingFlags.Public | BindingFlags.Instance);
                if (p != null && p.PropertyType == typeof(IntPtr))
                    return (IntPtr)p.GetValue(obj, null) == IntPtr.Zero;
            }
            catch { }
            return false;
        }

        void EnsureTypeIndex()
        {
            if (_indexBuilt) return;
            _indexBuilt = true;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            int n = 0;
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] types;
                try { types = asm.GetTypes(); }
                catch (ReflectionTypeLoadException ex) { types = ex.Types; }
                catch { continue; }
                if (types == null) continue;
                foreach (Type tt in types)
                {
                    if (tt == null) continue;
                    n++;
                    string sk = "short:" + tt.Name;
                    if (!_typeCache.ContainsKey(sk)) _typeCache[sk] = tt;
                    if (tt.FullName != null)
                    {
                        string fk = "full:" + tt.FullName;
                        if (!_typeCache.ContainsKey(fk)) _typeCache[fk] = tt;
                    }
                }
            }
            Write("type index built: " + n + " types in " + sw.ElapsedMilliseconds + " ms");
        }

        Type GetTypeCached(string name)
        {
            EnsureTypeIndex();
            return _typeCache.TryGetValue("short:" + name, out Type t) ? t : null;
        }

        Type GetTypeCachedFull(string fullName)
        {
            EnsureTypeIndex();
            return _typeCache.TryGetValue("full:" + fullName, out Type t) ? t : null;
        }

        string SceneName()
        {
            Type smType = GetTypeCachedFull("UnityEngine.SceneManagement.SceneManager");
            if (smType == null) return "unknown";
            MethodInfo m = smType.GetMethod("GetActiveScene", BindingFlags.Public | BindingFlags.Static);
            if (m == null) return "unknown";
            object scene = m.Invoke(null, null);
            if (scene == null) return "unknown";
            PropertyInfo p = scene.GetType().GetProperty("name");
            if (p == null) return "unknown";
            return Convert.ToString(p.GetValue(scene, null));
        }

        static object GetMember(object target, Type type, string name, out bool found)
        {
            found = false;
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy;
            try
            {
                bool isStaticTarget = target == null;
                FieldInfo f = type.GetField(name, flags);
                if (f != null && (isStaticTarget ? f.IsStatic : !f.IsStatic || true))
                {
                    if (!isStaticTarget && f.IsStatic)
                    {
                        found = true;
                        return f.GetValue(null);
                    }
                    if (isStaticTarget && !f.IsStatic)
                    {
                        // Non-static field: not readable without an instance.
                    }
                    else
                    {
                        found = true;
                        return f.GetValue(target);
                    }
                }
                PropertyInfo p = type.GetProperty(name, flags);
                if (p != null && p.GetIndexParameters().Length == 0)
                {
                    bool getterStatic = p.GetMethod != null && p.GetMethod.IsStatic;
                    if ((isStaticTarget && getterStatic) || (!isStaticTarget && p.GetMethod != null))
                    {
                        found = true;
                        return p.GetValue(target, null);
                    }
                }
            }
            catch (Exception e)
            {
                found = true;
                return "<error " + e.GetType().Name + ": " + e.Message + ">";
            }
            return null;
        }
    }
}
