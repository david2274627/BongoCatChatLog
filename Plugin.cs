// BongoCatChatLog — 把 Bongo Cat 多人連線的聊天訊息留存成可捲動的聊天室視窗。
// 唯讀：只監聽聊天（channel 3）與房間訊息，不修改任何遊戲數值、物品，也不送出任何網路訊息。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BongoCat.Multiplayer;
using HarmonyLib;
using Heathen.SteamworksIntegration;
using Steamworks;
using UnityEngine;

namespace BongoCatChatLog
{
    [BepInPlugin(Guid, Name, Version)]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "local.bongocat.chatlog";
        public const string Name = "Bongo Cat Chat Log";
        public const string Version = "0.2.0";

        internal static Plugin Instance;
        internal static ManualLogSource Log;

        // ---- 設定 ----
        private readonly List<ConfigEntryBase> _allConfig = new List<ConfigEntryBase>();
        private ConfigEntry<KeyboardShortcut> _toggleKey;
        private ConfigEntry<bool> _showOnStart;
        private ConfigEntry<bool> _windowVisible;
        private ConfigEntry<int> _windowX, _windowY, _windowW, _windowH;
        private ConfigEntry<int> _fontSize;
        private ConfigEntry<float> _opacity;
        private ConfigEntry<float> _fadeDelay;
        private ConfigEntry<float> _fadedOpacity;
        private ConfigEntry<BadgeCorner> _badgeCorner;
        private ConfigEntry<int> _badgeOffsetX, _badgeOffsetY;
        private ConfigEntry<bool> _writeToFile;
        private ConfigEntry<bool> _applyGameLanguageFilter;
        private ConfigEntry<int> _maxMessages;
        private ConfigEntry<float> _mergeJoinSeconds;
        private ConfigEntry<bool> _debugEnabled;

        // ---- 狀態 ----
        private readonly List<ChatEntry> _entries = new List<ChatEntry>();
        private readonly List<PendingOwn> _pendingOwn = new List<PendingOwn>();
        private SteamMultiplayer _hookedInstance;
        private Action<CSteamID, string> _busCallback;
        private ulong _lastLobbyId;
        // 「加入房間」先不寫檔，等確定不會被下一筆合併掉（或逾時）才寫
        private ChatEntry? _unwrittenJoin;
        private int _unread;
        private float _saveLayoutAt;
        private readonly System.Random _rng = new System.Random();

        // ---- UI ----
        private ChatWindow _window;
        private DebugPanel _debugPanel;

        private struct ChatEntry
        {
            public DateTime Time;
            public string Sender;
            public ulong SenderId;
            public string Text;
            public bool IsSystem;
            public bool IsOwn;
            public bool IsLobbyJoin;
            // 純文字（複製、寫檔用）
            public override string ToString() =>
                IsSystem ? $"[{Time:HH:mm:ss}] --- {Text} ---" : $"[{Time:HH:mm:ss}] {Sender}: {Text}";
        }

        private struct PendingOwn
        {
            public string Text;
            public float At;
        }

        private ConfigEntry<T> Bind<T>(string section, string key, T value, ConfigDescription desc)
        {
            var e = Config.Bind(section, key, value, desc);
            _allConfig.Add(e);
            return e;
        }

        private ConfigEntry<T> Bind<T>(string section, string key, T value, string desc) =>
            Bind(section, key, value, new ConfigDescription(desc));

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            _toggleKey = Bind("UI", "ToggleKey", new KeyboardShortcut(KeyCode.F9),
                "顯示/隱藏聊天紀錄視窗的快捷鍵。不要用遊戲已佔用的鍵：F1-F4、F6、F8、F12、Enter、Esc、C、F、M、R，以及 Ctrl/Shift/Win 組合鍵");
            MigrateToggleKey();
            _showOnStart = Bind("UI", "ShowOnStart", false, "遊戲啟動時一律顯示視窗（關閉時依 WindowVisible 決定）");
            _windowVisible = Bind("UI", "WindowVisible", false, "上次關閉遊戲時視窗是否顯示（自動記錄）");
            _windowX = Bind("UI", "WindowX", 40, "視窗左上角 X（距離畫面左邊，像素；自動記錄）");
            _windowY = Bind("UI", "WindowY", 40, "視窗左上角 Y（距離畫面上方，像素；自動記錄）");
            _windowW = Bind("UI", "WindowW", 420, "視窗寬度（像素；自動記錄）");
            _windowH = Bind("UI", "WindowH", 320, "視窗高度（像素；自動記錄）");
            _fontSize = Bind("UI", "FontSize", 14, new ConfigDescription("訊息字體大小（視窗標題列的 A- / A+ 也會改這個值）",
                new AcceptableValueRange<int>(ChatWindow.MinFontSize, ChatWindow.MaxFontSize)));
            _opacity = Bind("UI", "BackgroundOpacity", 0.75f, new ConfigDescription("視窗背景不透明度（視窗標題列的滑桿也會改這個值）",
                new AcceptableValueRange<float>(0.1f, 1f)));
            _fadeDelay = Bind("UI", "FadeDelaySeconds", 3f, new ConfigDescription("滑鼠離開視窗幾秒後自動變淡（0 = 不變淡）",
                new AcceptableValueRange<float>(0f, 60f)));
            _fadedOpacity = Bind("UI", "FadedOpacity", 0.3f, new ConfigDescription("變淡後整個視窗的透明度",
                new AcceptableValueRange<float>(0f, 1f)));
            _badgeCorner = Bind("UI", "BadgeCorner", BadgeCorner.TopRight, "未讀徽章顯示在畫面哪個角落（TopLeft / TopRight / BottomLeft / BottomRight）");
            _badgeOffsetX = Bind("UI", "BadgeOffsetX", 16, "未讀徽章離畫面邊緣的水平距離（像素）");
            _badgeOffsetY = Bind("UI", "BadgeOffsetY", 16, "未讀徽章離畫面邊緣的垂直距離（像素）");
            _maxMessages = Bind("Log", "MaxMessagesInMemory", 5000, "記憶體中最多保留幾則訊息（0 = 不限制）");
            _writeToFile = Bind("Log", "WriteToFile", false, "同步寫入 BepInEx/logs/ChatHistory_yyyyMMdd.txt");
            _applyGameLanguageFilter = Bind("Log", "ApplyGameLanguageFilter", true, "遊戲設定開啟髒話過濾時，紀錄也套用同一個過濾");
            _mergeJoinSeconds = Bind("Log", "MergeJoinSeconds", 5f, new ConfigDescription("幾秒內連續出現多筆「加入房間」時只保留最後一筆（0 = 不合併）",
                new AcceptableValueRange<float>(0f, 60f)));
            _debugEnabled = Bind("Debug", "Enabled", false,
                "開啟 Debug 工具：Ctrl+F10 面板（假訊息、診斷資訊）與 BepInEx/logs/ChatLogDebug_yyyyMMdd.log");

            _busCallback = OnChatReceived;

            // 插件物件由 BepInEx 建立並跨場景保留，視窗掛在它底下
            _window = gameObject.AddComponent<ChatWindow>();
            _window.MaxLines = _maxMessages.Value;
            _window.GetAllText = () => string.Join(Environment.NewLine, _entries.Select(x => x.ToString()).ToArray());
            _window.OnClear = () => _entries.Clear();
            _window.OnLayoutChanged = MarkLayoutDirty;
            _window.OnFontSizeChanged = _ => MarkLayoutDirty();
            _window.OnOpacityChanged = _ => MarkLayoutDirty();
            _window.OnBadgeClicked = () => SetWindowVisible(true);
            _window.Build(_opacity.Value, new Vector2(_windowX.Value, _windowY.Value),
                new Vector2(Mathf.Max(260, _windowW.Value), Mathf.Max(160, _windowH.Value)), _fontSize.Value);
            ApplyFadeSettings();
            ApplyBadgeSettings();
            _window.Visible = _showOnStart.Value || _windowVisible.Value;

            _opacity.SettingChanged += (_, __) => _window.SetOpacity(_opacity.Value);
            _fontSize.SettingChanged += (_, __) => _window.FontSize = _fontSize.Value;
            _fadeDelay.SettingChanged += (_, __) => ApplyFadeSettings();
            _fadedOpacity.SettingChanged += (_, __) => ApplyFadeSettings();
            _badgeCorner.SettingChanged += (_, __) => ApplyBadgeSettings();
            _badgeOffsetX.SettingChanged += (_, __) => ApplyBadgeSettings();
            _badgeOffsetY.SettingChanged += (_, __) => ApplyBadgeSettings();
            _debugEnabled.SettingChanged += (_, __) => ApplyDebugEnabled();
            UpdateTitle();

            new Harmony(Guid).PatchAll(typeof(Patches));
            ApplyDebugEnabled();
            Log.LogInfo($"{Name} {Version} loaded. Toggle: {_toggleKey.Value}" + (_debugEnabled.Value ? "  Debug: Ctrl+F10" : ""));
        }

        // ---------------- 快捷鍵 ----------------

        // 遊戲自己會處理的按鍵。F8 = MainScreenSetting.ToggleForward()（把視窗移到下一個螢幕，
        // 其他人的貓貓位置會被重設），F12 = Steam 截圖。
        // Ctrl 只用在 ScreenshotHelper.IsCopyModifierHeld（Ctrl+C）；F10 遊戲沒有用到，所以 Ctrl+F10 不衝突。
        private static readonly HashSet<KeyCode> GameKeys = new HashSet<KeyCode>
        {
            KeyCode.F1, KeyCode.F2, KeyCode.F3, KeyCode.F4, KeyCode.F6, KeyCode.F8, KeyCode.F12,
            KeyCode.Return, KeyCode.KeypadEnter, KeyCode.Escape, KeyCode.C, KeyCode.F, KeyCode.M, KeyCode.R,
        };

        private static readonly HashSet<KeyCode> GameModifiers = new HashSet<KeyCode>
        {
            KeyCode.LeftControl, KeyCode.RightControl, KeyCode.LeftShift, KeyCode.RightShift,
            KeyCode.LeftWindows, KeyCode.RightWindows, KeyCode.LeftCommand, KeyCode.RightCommand,
        };

        private void MigrateToggleKey()
        {
            var key = _toggleKey.Value;
            // v0.1.1 以前的預設值是 F8，和遊戲的換螢幕快捷鍵衝突 → 自動改成 F9
            if (key.MainKey == KeyCode.F8 && !key.Modifiers.Any())
            {
                _toggleKey.Value = new KeyboardShortcut(KeyCode.F9);
                Log.LogInfo("ToggleKey 原本是 F8（遊戲用來切換螢幕，會讓其他人的貓貓位置重設），已自動改成 F9。");
                return;
            }

            var conflicts = new List<string>();
            if (GameKeys.Contains(key.MainKey)) conflicts.Add(key.MainKey.ToString());
            conflicts.AddRange(key.Modifiers.Where(GameModifiers.Contains).Select(m => m.ToString()));
            if (conflicts.Count > 0)
                Log.LogWarning($"ToggleKey = {key} 和遊戲的快捷鍵衝突（{string.Join(", ", conflicts.ToArray())}），按下時遊戲也會有反應。建議改用 F9。");
        }

        private static bool DebugPanelKeyDown() =>
            Input.GetKeyDown(KeyCode.F10) && (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl));

        // ---------------- 生命週期 ----------------

        private void OnDestroy()
        {
            FlushUnwrittenJoin();
            SaveLayout();
            Unhook();
            DebugLog.SetEnabled(false);
        }

        private void OnApplicationQuit() => SaveLayout();

        private void Update()
        {
            // SteamMultiplayer 是場景物件，可能晚於插件建立，也可能在換場景時被重建
            var mp = SteamMultiplayer.Instance;
            if (mp != _hookedInstance)
            {
                Unhook();
                if (mp != null) Hook(mp);
            }

            TrackLobbyChanges();

            if (_unwrittenJoin.HasValue && (DateTime.Now - _unwrittenJoin.Value.Time).TotalSeconds > _mergeJoinSeconds.Value)
                FlushUnwrittenJoin();

            if (_toggleKey.Value.IsDown()) SetWindowVisible(!_window.Visible);
            if (_debugEnabled.Value && _debugPanel != null && DebugPanelKeyDown()) _debugPanel.Visible = !_debugPanel.Visible;

            if (_saveLayoutAt > 0 && Time.unscaledTime >= _saveLayoutAt) SaveLayout();
        }

        private void UpdateTitle() =>
            _window?.SetTitle($"聊天紀錄 ({_entries.Count}) · {_toggleKey.Value}");

        // ---------------- 視窗狀態 ----------------

        private void SetWindowVisible(bool visible)
        {
            _window.Visible = visible;
            if (visible)
            {
                _unread = 0;
                _window.SetUnread(0);
            }
            MarkLayoutDirty();
        }

        private void ApplyFadeSettings()
        {
            _window.FadeDelay = _fadeDelay.Value;
            _window.FadedAlpha = _fadedOpacity.Value;
        }

        private void ApplyBadgeSettings() =>
            _window.PlaceBadge(_badgeCorner.Value, new Vector2(_badgeOffsetX.Value, _badgeOffsetY.Value));

        private void MarkLayoutDirty() => _saveLayoutAt = Time.unscaledTime + 0.5f;

        // 位置、大小、顯示狀態、字體、透明度一起寫回設定檔（延遲 0.5 秒合併成一次存檔）
        private void SaveLayout()
        {
            _saveLayoutAt = 0;
            if (_window == null) return;
            bool saveOnSet = Config.SaveOnConfigSet;
            try
            {
                Config.SaveOnConfigSet = false;
                var p = _window.Position; var s = _window.Size;
                _windowX.Value = Mathf.RoundToInt(p.x);
                _windowY.Value = Mathf.RoundToInt(p.y);
                _windowW.Value = Mathf.RoundToInt(s.x);
                _windowH.Value = Mathf.RoundToInt(s.y);
                _windowVisible.Value = _window.Visible;
                _fontSize.Value = _window.FontSize;
                _opacity.Value = Mathf.Round(_window.Opacity * 100f) / 100f;
                Config.Save();
            }
            catch (Exception e)
            {
                Log.LogWarning($"儲存視窗設定失敗: {e.Message}");
                DebugLog.Error($"儲存視窗設定失敗: {e}");
            }
            finally
            {
                Config.SaveOnConfigSet = saveOnSet;
            }
        }

        // ---------------- Debug ----------------

        private void ApplyDebugEnabled()
        {
            bool on = _debugEnabled.Value;
            DebugLog.SetEnabled(on);
            if (on && _debugPanel == null)
            {
                _debugPanel = gameObject.AddComponent<DebugPanel>();
                _debugPanel.FakeOther = () => AddFakeOther();
                _debugPanel.FakeOwn = () => AddFakeOwn();
                _debugPanel.FakeStress = AddFakeStress;
                _debugPanel.FakeJoins = AddFakeJoins;
                _debugPanel.GetDiagnostics = BuildDiagnostics;
                _debugPanel.Build();
            }
            if (!on && _debugPanel != null) _debugPanel.Visible = false;
        }

        private static readonly string[] FakeNames = { "小花", "Mochi", "Neko_42", "橘子貓", "Bean", "しろ", "Pudding", "Tofu", "阿肥", "Kiwi" };
        private static readonly string[] FakeTexts =
        {
            "哈囉～", "有人要一起刷寶箱嗎", "gg", "這隻貓好可愛 😺🐟", "<b>這裡不應該變粗體</b>",
            "<color=red>這裡不應該變紅色</color> a<b>c", "1 < 2 > 0", "等等再來",
            "這是一則很長很長的測試訊息，用來確認自動換行、視窗寬度改變時的排版，還有捲動是否正常，" +
            "內容重複一次：這是一則很長很長的測試訊息，用來確認自動換行。",
            "wwww", "おはよう", "👍",
        };

        private ulong FakeSteamId() => 76561190000000000UL + (ulong)_rng.Next(1, 99999999);

        // 假訊息只在本機：直接走 AddEntry → Append，不呼叫遊戲的 Bus 或 SendSpeech
        private void AddFakeOther(string text = null)
        {
            int i = _rng.Next(FakeNames.Length);
            // 同一個假名稱固定同一個假 SteamID，名字顏色才會一致
            ulong id = 76561190000000000UL + (ulong)(i * 7919 + 13);
            AddEntry(id, "[TEST] " + FakeNames[i], text ?? FakeTexts[_rng.Next(FakeTexts.Length)], false);
        }

        private void AddFakeOwn(string text = null)
        {
            ulong id = 0; string name = "我";
            try { var me = UserData.Me; id = me.id.m_SteamID; if (!string.IsNullOrEmpty(me.Name)) name = me.Name; } catch { }
            AddEntry(id, "[TEST] " + name, text ?? FakeTexts[_rng.Next(FakeTexts.Length)], true);
        }

        private void AddFakeStress()
        {
            for (int i = 0; i < 20; i++)
            {
                string text = FakeTexts[i % FakeTexts.Length] + $"  (#{i + 1})";
                if (i % 5 == 4) AddFakeOwn(text); else AddFakeOther(text);
            }
            DebugLog.Write("TEST", "加入 20 則壓力測試假訊息");
        }

        private void AddFakeJoins()
        {
            for (int i = 0; i < 3; i++)
                Append(new ChatEntry { Time = DateTime.Now, Text = $"[TEST] 加入房間 {FakeSteamId()}", IsSystem = true, IsLobbyJoin = true });
            DebugLog.Write("TEST", "加入 3 筆假的「加入房間」（應合併成 1 筆）");
        }

        private string BuildDiagnostics()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"插件：{Name} {Version}");
            sb.AppendLine($"Unity：{UnityVersion()}");

            var corlib = typeof(object).Assembly;
            string corlibVer = "?";
            try
            {
                var f = typeof(Environment).GetField("mono_corlib_version", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                if (f != null) corlibVer = Convert.ToString(f.GetValue(null));
            }
            catch (Exception e) { corlibVer = "讀取失敗 " + e.GetType().Name; }
            string corlibPath = SafeLocation(corlib);
            bool fromUnstripped = corlibPath.IndexOf("unstripped_corlib", StringComparison.OrdinalIgnoreCase) >= 0;
            sb.AppendLine($"mscorlib：mono_corlib_version={corlibVer}");
            sb.AppendLine($"  路徑：{corlibPath}（{(fromUnstripped ? "來自 unstripped_corlib" : "不是 unstripped_corlib")}）");
            var nj = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Newtonsoft.Json");
            sb.AppendLine($"Newtonsoft.Json：{(nj == null ? "尚未載入" : SafeLocation(nj))}");

            bool busHooked = false;
            try
            {
                if (_hookedInstance != null)
                {
                    var field = typeof(SteamMultiplayer.Bus<string>).GetField("_globalCallbacks", BindingFlags.Instance | BindingFlags.NonPublic);
                    var list = field?.GetValue(_hookedInstance.OnChatReceived) as List<Action<CSteamID, string>>;
                    busHooked = list != null && list.Contains(_busCallback);
                }
            }
            catch { }
            sb.AppendLine($"聊天掛鉤（Bus._globalCallbacks）：{(busHooked ? "已掛上" : "未掛上")}" +
                          $"（SteamMultiplayer：{(SteamMultiplayer.Instance != null ? "存在" : "不存在")}）");

            string patch = "未套用";
            try
            {
                var info = Harmony.GetPatchInfo(AccessTools.Method(typeof(SteamMultiplayer), nameof(SteamMultiplayer.SendSpeech)));
                int n = info?.Postfixes.Count(p => p.owner == Guid) ?? 0;
                if (n > 0) patch = $"已套用（Postfix ×{n}）";
            }
            catch (Exception e) { patch = "讀取失敗 " + e.GetType().Name; }
            sb.AppendLine($"SendSpeech Harmony patch：{patch}");
            sb.AppendLine($"Events.OnLobbyChatMsg（Debug 紀錄）：{(DebugLog.LobbyMsgHooked ? "已掛上" : "未掛上")}，收到 {DebugLog.LobbyMsgCount} 則");

            try
            {
                var lobby = LobbyData.Current;
                if (lobby.IsValid) sb.AppendLine($"房間：{lobby.SteamId.m_SteamID}，人數 {lobby.MemberCount}/{lobby.MaxMembers}");
                else sb.AppendLine("房間：不在房間裡");
            }
            catch (Exception e) { sb.AppendLine("房間：讀取失敗 " + e.GetType().Name); }

            sb.AppendLine($"entries：{_entries.Count}（畫面 {_window.LineCount} 行），未讀 {_unread}");
            if (!string.IsNullOrEmpty(DebugLog.LastError)) sb.AppendLine($"最後錯誤：{DebugLog.LastError}");
            sb.AppendLine($"Debug 紀錄檔：{DebugLog.CurrentPath}");
            sb.AppendLine("設定值：");
            foreach (var e in _allConfig)
                sb.AppendLine($"  [{e.Definition.Section}] {e.Definition.Key} = {e.BoxedValue}");
            return sb.ToString();
        }

        // Application.unityVersion 被精簡掉了；改讀遊戲資料夾 UnityPlayer.dll 的檔案版本
        private static string UnityVersion()
        {
            try
            {
                var path = Path.Combine(Paths.GameRootPath, "UnityPlayer.dll");
                return File.Exists(path) ? System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileVersion : "(找不到 UnityPlayer.dll)";
            }
            catch (Exception e) { return "讀取失敗 " + e.GetType().Name; }
        }

        private static string SafeLocation(Assembly a)
        {
            try { return string.IsNullOrEmpty(a.Location) ? "(無路徑)" : a.Location; } catch { return "(讀取失敗)"; }
        }

        // ---------------- 訊息攔截 ----------------

        // SteamMultiplayer.Bus<T> 有一個私有的 _globalCallbacks，Invoke 時會對每個發話者呼叫。
        // 直接把我們的 callback 加進去，就能收到所有玩家（含自己回傳）的聊天，不需要改遊戲邏輯。
        private void Hook(SteamMultiplayer mp)
        {
            try
            {
                var field = typeof(SteamMultiplayer.Bus<string>).GetField("_globalCallbacks", BindingFlags.Instance | BindingFlags.NonPublic);
                var list = field?.GetValue(mp.OnChatReceived) as List<Action<CSteamID, string>>;
                if (list == null)
                {
                    Log.LogError("找不到 Bus<string>._globalCallbacks，遊戲可能已更新，請回報。");
                    DebugLog.Error("掛鉤失敗：找不到 Bus<string>._globalCallbacks");
                    return;
                }
                if (!list.Contains(_busCallback)) list.Add(_busCallback);
                _hookedInstance = mp;
                Log.LogInfo("已掛上聊天事件 (SteamMultiplayer.OnChatReceived)");
                DebugLog.Write("INFO", "已掛上聊天事件 (SteamMultiplayer.OnChatReceived)");
            }
            catch (Exception e)
            {
                Log.LogError($"掛鉤失敗: {e}");
                DebugLog.Error($"掛鉤失敗: {e}");
            }
        }

        private void Unhook()
        {
            if (_hookedInstance == null) return;
            try
            {
                var field = typeof(SteamMultiplayer.Bus<string>).GetField("_globalCallbacks", BindingFlags.Instance | BindingFlags.NonPublic);
                (field?.GetValue(_hookedInstance.OnChatReceived) as List<Action<CSteamID, string>>)?.Remove(_busCallback);
            }
            catch { /* 物件已銷毀時忽略 */ }
            _hookedInstance = null;
            DebugLog.Write("INFO", "已卸下聊天事件");
        }

        private void OnChatReceived(CSteamID sender, string text)
        {
            try
            {
                if (string.IsNullOrEmpty(text)) return;

                // 自己送出的訊息在 SendSpeech 時已先記錄；Steam 回傳的同一則就略過，避免重複
                bool me = IsMe(sender);
                if (me && ConsumePendingOwn(text)) return;

                AddEntry(sender.m_SteamID, GetName(sender), text, me);
            }
            catch (Exception e)
            {
                Log.LogError($"處理聊天訊息失敗: {e}");
                DebugLog.Error($"處理聊天訊息失敗: {e}");
            }
        }

        internal void OnOwnSpeechSent(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            try
            {
                var me = UserData.Me;
                _pendingOwn.Add(new PendingOwn { Text = text, At = Time.realtimeSinceStartup });
                AddEntry(me.id.m_SteamID, me.Name, text, true);
            }
            catch (Exception e)
            {
                Log.LogError($"記錄自己的訊息失敗: {e}");
                DebugLog.Error($"記錄自己的訊息失敗: {e}");
            }
        }

        private bool ConsumePendingOwn(string text)
        {
            float now = Time.realtimeSinceStartup;
            _pendingOwn.RemoveAll(p => now - p.At > 10f);
            int idx = _pendingOwn.FindIndex(p => p.Text == text);
            if (idx < 0) return false;
            _pendingOwn.RemoveAt(idx);
            return true;
        }

        private static bool IsMe(CSteamID id)
        {
            try { return UserData.Me.id.m_SteamID == id.m_SteamID; } catch { return false; }
        }

        private static string GetName(CSteamID id)
        {
            try
            {
                var name = UserData.Get(id).Name;
                if (!string.IsNullOrEmpty(name)) return name;
            }
            catch { }
            return id.m_SteamID.ToString();
        }

        private void TrackLobbyChanges()
        {
            ulong current = 0;
            int members = 0;
            try
            {
                var lobby = LobbyData.Current;
                if (lobby.IsValid) { current = lobby.SteamId.m_SteamID; members = lobby.MemberCount; }
            }
            catch { }

            if (current == _lastLobbyId) return;
            if (current != 0)
            {
                Append(new ChatEntry { Time = DateTime.Now, Text = $"加入房間 {current}", IsSystem = true, IsLobbyJoin = true });
                DebugLog.Write("LOBBY", $"加入房間 {current}（人數 {members}）");
            }
            else if (_lastLobbyId != 0)
            {
                AddSystem("離開房間");
                DebugLog.Write("LOBBY", $"離開房間 {_lastLobbyId}");
            }
            _lastLobbyId = current;
        }

        private void AddSystem(string text) =>
            Append(new ChatEntry { Time = DateTime.Now, Text = text, IsSystem = true });

        // 上一筆也是「加入房間」且在合併時間內 → 新的這筆取代它（只保留最後一筆）
        private bool ShouldReplaceLastJoin(ChatEntry e)
        {
            if (!e.IsLobbyJoin || _entries.Count == 0) return false;
            float window = _mergeJoinSeconds.Value;
            if (window <= 0) return false;
            var last = _entries[_entries.Count - 1];
            return last.IsLobbyJoin && (e.Time - last.Time).TotalSeconds <= window;
        }

        private void AddEntry(ulong senderId, string sender, string text, bool isOwn)
        {
            if (_applyGameLanguageFilter.Value)
            {
                try { text = Helper.StringHelp.ApplyLanguageFilter(text); } catch { }
            }
            Append(new ChatEntry { Time = DateTime.Now, Sender = sender, SenderId = senderId, Text = text, IsOwn = isOwn });
        }

        private void Append(ChatEntry e)
        {
            if (ShouldReplaceLastJoin(e))
            {
                _entries.RemoveAt(_entries.Count - 1);
                _window?.RemoveLastLine();
                _unwrittenJoin = null; // 被取代的那筆不寫檔
            }
            else
            {
                FlushUnwrittenJoin();
            }

            _entries.Add(e);
            int max = _maxMessages.Value;
            if (max > 0 && _entries.Count > max) _entries.RemoveRange(0, _entries.Count - max);
            _window?.AddLine(ChatFormat.Rich(e.Time, e.Sender, e.SenderId, e.Text, e.IsSystem, e.IsOwn), e.ToString());
            UpdateTitle();

            // 視窗隱藏時收到聊天（不含系統訊息）→ 未讀徽章
            if (!e.IsSystem && _window != null && !_window.Visible)
            {
                _unread++;
                _window.SetUnread(_unread);
            }

            if (e.IsLobbyJoin && _mergeJoinSeconds.Value > 0) _unwrittenJoin = e;
            else WriteToFile(e);
        }

        private void FlushUnwrittenJoin()
        {
            if (!_unwrittenJoin.HasValue) return;
            var e = _unwrittenJoin.Value;
            _unwrittenJoin = null;
            WriteToFile(e);
        }

        private void WriteToFile(ChatEntry e)
        {
            if (!_writeToFile.Value) return;
            try
            {
                var path = Path.Combine(Paths.BepInExRootPath, "logs", $"ChatHistory_{e.Time:yyyyMMdd}.txt");
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.AppendAllText(path, e + Environment.NewLine, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                Log.LogWarning($"寫入紀錄檔失敗: {ex.Message}");
                DebugLog.Error($"寫入紀錄檔失敗: {ex.Message}");
            }
        }
    }

    [HarmonyPatch]
    internal static class Patches
    {
        // 自己送出的聊天：遊戲呼叫 SteamMultiplayer.SendSpeech(text) 廣播到房間
        [HarmonyPostfix]
        [HarmonyPatch(typeof(SteamMultiplayer), nameof(SteamMultiplayer.SendSpeech))]
        private static void AfterSendSpeech(string text)
        {
            Plugin.Instance?.OnOwnSpeechSent(text);
        }
    }
}
