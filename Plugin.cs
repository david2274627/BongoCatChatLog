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
    public partial class Plugin : BaseUnityPlugin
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
        private ConfigEntry<BadgeAnchor> _badgeAnchor;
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
        private readonly System.Random _rng = new System.Random();

        // ---- 版面快取 ----
        // 每次 UI 變動時就把值存在這裡；存檔只寫這些值，不在關閉時讀取可能已被銷毀的 UI 物件。
        private Vector2 _layPos, _laySize;
        private bool _layVisible;
        private int _layFont;
        private float _layOpacity;
        private bool _layoutDirty;
        private string _dirtyReason = "";
        private float _saveLayoutAt;
        private bool _exitHandled;
        // 啟動時等畫面大小連續 1 秒沒變化才拉回視窗（拉回不寫回設定檔）
        private bool _startupClampDone;
        private int _lastScreenW, _lastScreenH;
        private float _screenStableSince;

        // ---- UI ----
        private ChatWindow _window;
        private DebugPanel _debugPanel;
        private Rect _lastCatRect;
        private bool _catRectLogged;

        private struct ChatEntry
        {
            public DateTime Time;
            public string Sender;
            public ulong SenderId;
            public string Text;
            public bool IsSystem;
            public bool IsOwn;
            public bool IsLobbyJoin;
            public bool IsTest;      // [TEST] 假訊息：只顯示，不寫檔
            public bool IsSelfTest;  // 自動測試產生的訊息：測完移除
            public GameObject Line;  // 視窗裡對應的那一行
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
            _badgeAnchor = Bind("UI", "BadgeAnchor", BadgeAnchor.Cat,
                "未讀徽章的位置：Cat = 跟著主貓（貓的右上方），Corner = 畫面角落（BadgeCorner）。找不到貓時自動改用角落");
            _badgeCorner = Bind("UI", "BadgeCorner", BadgeCorner.TopRight, "BadgeAnchor = Corner 時，未讀徽章顯示在畫面哪個角落（TopLeft / TopRight / BottomLeft / BottomRight）");
            _badgeOffsetX = Bind("UI", "BadgeOffsetX", 16, "未讀徽章的水平偏移（像素）。Cat：離貓右上角往右的距離（可為負數）；Corner：離畫面邊緣的距離");
            _badgeOffsetY = Bind("UI", "BadgeOffsetY", 16, "未讀徽章的垂直偏移（像素）。Cat：離貓右上角往上的距離（可為負數）；Corner：離畫面邊緣的距離");
            _maxMessages = Bind("Log", "MaxMessagesInMemory", 5000, "記憶體中最多保留幾則訊息（0 = 不限制）");
            _writeToFile = Bind("Log", "WriteToFile", false, "同步寫入 BepInEx/logs/ChatHistory_yyyyMMdd.txt（[TEST] 假訊息不寫入）");
            _applyGameLanguageFilter = Bind("Log", "ApplyGameLanguageFilter", true, "遊戲設定開啟髒話過濾時，紀錄也套用同一個過濾");
            _mergeJoinSeconds = Bind("Log", "MergeJoinSeconds", 5f, new ConfigDescription("幾秒內連續出現多筆「加入房間」時只保留最後一筆（0 = 不合併）",
                new AcceptableValueRange<float>(0f, 60f)));
            _debugEnabled = Bind("Debug", "Enabled", false,
                "開啟 Debug 工具：Ctrl+F10 面板（假訊息、診斷、自動測試、收集 log）與 BepInEx/logs/ChatLogDebug_yyyyMMdd.log");

            // Debug 紀錄檔先開（只寫檔）；房間事件等遊戲就緒後才訂閱（見 DebugLog）
            DebugLog.SetEnabled(_debugEnabled.Value);
            LogCollector.ArchivePreviousPlayerLog();

            _busCallback = OnChatReceived;

            // 版面快取 = 設定檔的值
            _layPos = new Vector2(_windowX.Value, _windowY.Value);
            _laySize = new Vector2(Mathf.Max(260, _windowW.Value), Mathf.Max(160, _windowH.Value));
            _layVisible = _showOnStart.Value || _windowVisible.Value;
            _layFont = _fontSize.Value;
            _layOpacity = _opacity.Value;
            LayoutLog($"啟動時讀到設定檔：X={_windowX.Value} Y={_windowY.Value} W={_windowW.Value} H={_windowH.Value} " +
                      $"WindowVisible={_windowVisible.Value} ShowOnStart={_showOnStart.Value} FontSize={_fontSize.Value} " +
                      $"BackgroundOpacity={_opacity.Value:0.00}，畫面 {Screen.width}x{Screen.height}");

            // 插件物件由 BepInEx 建立並跨場景保留，視窗掛在它底下
            _window = gameObject.AddComponent<ChatWindow>();
            _window.MaxLines = _maxMessages.Value;
            _window.ClampOnShow = false; // 等畫面大小穩定後才開
            _window.GetAllText = () => string.Join(Environment.NewLine, _entries.Select(x => x.ToString()).ToArray());
            _window.OnClear = () => _entries.Clear();
            _window.OnLayoutChanged = () =>
            {
                _layPos = _window.Position;
                _laySize = _window.Size;
                MarkLayoutDirty("拖曳／縮放視窗");
            };
            _window.OnFontSizeChanged = v => { _layFont = v; MarkLayoutDirty("A- / A+"); };
            _window.OnOpacityChanged = v => { _layOpacity = Mathf.Round(v * 100f) / 100f; MarkLayoutDirty("透明度滑桿"); };
            _window.OnBadgeClicked = () => SetWindowVisible(true);
            _window.Build(_layOpacity, _layPos, _laySize, _layFont);
            ApplyFadeSettings();
            ApplyBadgeSettings();
            _window.Visible = _layVisible;
            LayoutLog($"套用後的實際值：{DescribeWindow()}");

            // 在遊戲裡改設定檔（例如用設定管理工具）時同步到視窗與快取
            _opacity.SettingChanged += (_, __) => { _layOpacity = _opacity.Value; if (_window != null) _window.SetOpacity(_opacity.Value); };
            _fontSize.SettingChanged += (_, __) => { _layFont = _fontSize.Value; if (_window != null) _window.FontSize = _fontSize.Value; };
            _fadeDelay.SettingChanged += (_, __) => ApplyFadeSettings();
            _fadedOpacity.SettingChanged += (_, __) => ApplyFadeSettings();
            _badgeAnchor.SettingChanged += (_, __) => ApplyBadgeSettings();
            _badgeCorner.SettingChanged += (_, __) => ApplyBadgeSettings();
            _badgeOffsetX.SettingChanged += (_, __) => ApplyBadgeSettings();
            _badgeOffsetY.SettingChanged += (_, __) => ApplyBadgeSettings();
            _debugEnabled.SettingChanged += (_, __) => ApplyDebugEnabled();
            UpdateTitle();

            var harmony = new Harmony(Guid);
            harmony.PatchAll(typeof(Patches));
            NetPatches.Apply(harmony);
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

        // 關閉遊戲時只寫快取值，不讀 UI（Canvas 和面板可能已經先被銷毀）
        private void OnApplicationQuit() => SaveOnExit("OnApplicationQuit");

        private void OnDestroy()
        {
            FlushUnwrittenJoin();
            SaveOnExit("OnDestroy");
            Unhook();
            DebugLog.SetEnabled(false);
        }

        private void SaveOnExit(string when)
        {
            if (_layoutDirty) SaveLayout($"關閉遊戲（{when}），有未存的變動");
            else if (!_exitHandled) LayoutLog($"關閉遊戲（{when}）：沒有未存的變動，略過存檔");
            _exitHandled = true;
        }

        private void Update()
        {
            // SteamMultiplayer 是場景物件，可能晚於插件建立，也可能在換場景時被重建
            var mp = SteamMultiplayer.Instance;
            if (mp != _hookedInstance)
            {
                Unhook();
                if (mp != null) Hook(mp);
            }
            DebugLog.Tick(mp != null);

            StartupClampTick();
            TrackLobbyChanges();

            if (_unwrittenJoin.HasValue && (DateTime.Now - _unwrittenJoin.Value.Time).TotalSeconds > _mergeJoinSeconds.Value)
                FlushUnwrittenJoin();

            if (_toggleKey.Value.IsDown()) SetWindowVisible(!_window.Visible);
            if (_debugEnabled.Value && _debugPanel != null && DebugPanelKeyDown()) _debugPanel.Visible = !_debugPanel.Visible;

            UpdateBadgePosition();

            if (_saveLayoutAt > 0 && Time.unscaledTime >= _saveLayoutAt) SaveLayout(_dirtyReason);
        }

        private void UpdateTitle() =>
            _window?.SetTitle($"聊天紀錄 ({_entries.Count}) · {_toggleKey.Value}");

        // ---------------- 視窗狀態 ----------------

        // persist = false：自動測試暫時切換，不記進設定檔
        private void SetWindowVisible(bool visible, bool persist = true)
        {
            _window.Visible = visible;
            if (visible)
            {
                _unread = 0;
                _window.SetUnread(0);
            }
            if (persist)
            {
                _layVisible = visible;
                MarkLayoutDirty(visible ? "顯示視窗" : "隱藏視窗");
            }
        }

        private void ApplyFadeSettings()
        {
            _window.FadeDelay = _fadeDelay.Value;
            _window.FadedAlpha = _fadedOpacity.Value;
        }

        private void ApplyBadgeSettings()
        {
            _catRectLogged = false;
            _window.PlaceBadge(_badgeCorner.Value, new Vector2(_badgeOffsetX.Value, _badgeOffsetY.Value));
            UpdateBadgePosition();
        }

        // 啟動後畫面大小連續 1 秒沒變化，才把視窗拉回畫面內。
        // 遊戲的透明視窗啟動後才會改變大小；太早拉回會用到錯誤的畫面大小，把視窗推到奇怪的位置。
        // 拉回只影響畫面，不寫回設定檔（使用者之後自己移動視窗才會寫）。
        private void StartupClampTick()
        {
            if (_startupClampDone) return;
            // Vector2Int 的 == / != 被精簡掉了，直接比較整數
            int w = Screen.width, h = Screen.height;
            if (w != _lastScreenW || h != _lastScreenH)
            {
                if (_lastScreenW != 0) LayoutLog($"畫面大小改變：{_lastScreenW}x{_lastScreenH} → {w}x{h}");
                _lastScreenW = w; _lastScreenH = h;
                _screenStableSince = Time.unscaledTime;
                return;
            }
            if (Time.unscaledTime - _screenStableSince < 1f) return;

            _startupClampDone = true;
            _window.ClampOnShow = true;
            if (_window.Visible)
            {
                string before = DescribeWindow();
                _window.ClampToScreen();
                string after = DescribeWindow();
                LayoutLog(before == after
                    ? $"畫面大小穩定（{w}x{h}），視窗在畫面內，不需要拉回"
                    : $"畫面大小穩定（{w}x{h}），拉回視窗（不寫回設定檔）：{before} → {after}");
            }
            else LayoutLog($"畫面大小穩定（{w}x{h}），視窗隱藏中，顯示時才拉回");
        }

        private void MarkLayoutDirty(string reason)
        {
            _layoutDirty = true;
            _dirtyReason = reason;
            _saveLayoutAt = Time.unscaledTime + 0.5f;
        }

        // 位置、大小、顯示狀態、字體、透明度一起寫回設定檔（延遲 0.5 秒合併成一次存檔）。
        // 只寫快取值，不讀 UI。
        private void SaveLayout(string reason)
        {
            _saveLayoutAt = 0;
            if (!_layoutDirty) return;
            _layoutDirty = false;
            bool saveOnSet = Config.SaveOnConfigSet;
            try
            {
                Config.SaveOnConfigSet = false;
                _windowX.Value = Mathf.RoundToInt(_layPos.x);
                _windowY.Value = Mathf.RoundToInt(_layPos.y);
                _windowW.Value = Mathf.RoundToInt(_laySize.x);
                _windowH.Value = Mathf.RoundToInt(_laySize.y);
                _windowVisible.Value = _layVisible;
                _fontSize.Value = _layFont;
                _opacity.Value = _layOpacity;
                Config.Save();
                LayoutLog($"存檔（{reason}）：{DescribeCache()}，畫面 {Screen.width}x{Screen.height}");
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

        private string DescribeCache() =>
            $"X={Mathf.RoundToInt(_layPos.x)} Y={Mathf.RoundToInt(_layPos.y)} W={Mathf.RoundToInt(_laySize.x)} H={Mathf.RoundToInt(_laySize.y)} " +
            $"顯示={_layVisible} 字體={_layFont} 透明度={_layOpacity:0.00}";

        private string DescribeWindow()
        {
            if (_window == null) return "(沒有視窗)";
            var p = _window.Position; var s = _window.Size;
            return $"X={Mathf.RoundToInt(p.x)} Y={Mathf.RoundToInt(p.y)} W={Mathf.RoundToInt(s.x)} H={Mathf.RoundToInt(s.y)} " +
                   $"顯示={_window.Visible} 字體={_window.FontSize} 透明度={_window.Opacity:0.00}，畫面 {Screen.width}x{Screen.height}";
        }

        private static void LayoutLog(string message) => DebugLog.Write("LAYOUT", message);

        // ---------------- 未讀徽章跟著主貓 ----------------

        private static FieldInfo _mainCatDraggableField, _draggableRectField;

        private void UpdateBadgePosition()
        {
            if (_window == null || !_window.BadgeVisible) return;
            var off = new Vector2(_badgeOffsetX.Value, _badgeOffsetY.Value);
            if (_badgeAnchor.Value == BadgeAnchor.Cat && TryGetMainCatScreenRect(out var r))
            {
                _lastCatRect = r;
                // 徽章左下角放在貓的右上角，再加上偏移
                _window.PlaceBadgeAtScreen(new Vector2(r.xMax + off.x, r.yMax + off.y));
                if (!_catRectLogged)
                {
                    _catRectLogged = true;
                    LayoutLog($"未讀徽章跟著主貓：貓的螢幕範圍 x={r.xMin:0}~{r.xMax:0} y={r.yMin:0}~{r.yMax:0}（原點左下），" +
                              $"徽章左下角 {_window.BadgeScreenPosition}，畫面 {Screen.width}x{Screen.height}");
                }
            }
            else _window.PlaceBadge(_badgeCorner.Value, off);
        }

        // 主貓是 UI 物件（BongoCat.Draggable 帶 RectTransform）。換算成螢幕座標（原點在左下）。
        private static bool TryGetMainCatScreenRect(out Rect rect)
        {
            rect = default;
            try
            {
                var cat = BongoCat.MainCat.Instance;
                if (cat == null || !cat.isActiveAndEnabled) return false;

                RectTransform rt = null;
                if (_mainCatDraggableField == null)
                    _mainCatDraggableField = typeof(BongoCat.MainCat).GetField("_draggable", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                var drag = _mainCatDraggableField?.GetValue(cat) as Component;
                if (drag != null)
                {
                    if (_draggableRectField == null)
                        _draggableRectField = drag.GetType().GetField("_rectTransform", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                    rt = (_draggableRectField?.GetValue(drag) as RectTransform) ?? drag.transform as RectTransform;
                }
                if (rt == null) rt = cat.transform as RectTransform;

                if (rt != null)
                {
                    Camera cam = null;
                    var canvas = rt.GetComponentInParent<Canvas>();
                    if (canvas != null)
                    {
                        canvas = canvas.rootCanvas;
                        if (canvas.renderMode != RenderMode.ScreenSpaceOverlay)
                            cam = canvas.worldCamera != null ? canvas.worldCamera : Camera.main;
                    }
                    var c = new Vector3[4];
                    rt.GetWorldCorners(c);
                    float xMin = float.MaxValue, yMin = float.MaxValue, xMax = float.MinValue, yMax = float.MinValue;
                    foreach (var w in c)
                    {
                        var p = RectTransformUtility.WorldToScreenPoint(cam, w);
                        xMin = Mathf.Min(xMin, p.x); yMin = Mathf.Min(yMin, p.y);
                        xMax = Mathf.Max(xMax, p.x); yMax = Mathf.Max(yMax, p.y);
                    }
                    rect = Rect.MinMaxRect(xMin, yMin, xMax, yMax);
                }
                else
                {
                    var cam = Camera.main;
                    if (cam == null) return false;
                    var p = cam.WorldToScreenPoint(cat.transform.position);
                    if (p.z < 0) return false;
                    rect = new Rect(p.x, p.y, 0, 0);
                }
                // 貓完全在畫面外就當作找不到
                return rect.xMax >= 0 && rect.yMax >= 0 && rect.xMin <= Screen.width && rect.yMin <= Screen.height;
            }
            catch { return false; }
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
                _debugPanel.CollectLogs = () => LogCollector.CollectAll(BuildDiagnostics(), Config.ConfigFilePath);
                _debugPanel.RunSelfTest = StartSelfTest;
                _debugPanel.Build();
            }
            if (!on && _debugPanel != null) _debugPanel.Visible = false;
        }

        private static readonly string[] FakeNames = { "小花", "Mochi", "Neko_42", "橘子貓", "Bean", "しろ", "Pudding", "Tofu", "阿肥", "Kiwi" };
        private static readonly string[] FakeTexts =
        {
            "哈囉～", "有人要一起刷寶箱嗎", "gg", "這隻貓好可愛", "<b>這裡不應該變粗體</b>",
            "<color=red>這裡不應該變紅色</color> a<b>c", "1 < 2 > 0", "等等再來",
            "這是一則很長很長的測試訊息，用來確認自動換行、視窗寬度改變時的排版，還有捲動是否正常，" +
            "內容重複一次：這是一則很長很長的測試訊息，用來確認自動換行。",
            "wwww", "おはよう", "+1",
        };

        private ulong FakeSteamId() => 76561190000000000UL + (ulong)_rng.Next(1, 99999999);

        // 同一個假名稱固定同一個假 SteamID，名字顏色才會一致
        private static ulong FakeIdFor(int nameIndex) => 76561190000000000UL + (ulong)(nameIndex * 7919 + 13);

        // 假訊息只在本機：直接走 AddEntry → Append，不呼叫遊戲的 Bus 或 SendSpeech；不寫進 ChatHistory
        private void AddFakeOther(string text = null, int nameIndex = -1)
        {
            int i = nameIndex >= 0 ? nameIndex % FakeNames.Length : _rng.Next(FakeNames.Length);
            AddEntry(FakeIdFor(i), "[TEST] " + FakeNames[i], text ?? FakeTexts[_rng.Next(FakeTexts.Length)], false, true);
        }

        private void AddFakeOwn(string text = null)
        {
            ulong id = 0; string name = "我";
            try { var me = UserData.Me; id = me.id.m_SteamID; if (!string.IsNullOrEmpty(me.Name)) name = me.Name; } catch { }
            AddEntry(id, "[TEST] " + name, text ?? FakeTexts[_rng.Next(FakeTexts.Length)], true, true);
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
                Append(new ChatEntry { Time = DateTime.Now, Text = $"[TEST] 加入房間 {FakeSteamId()}", IsSystem = true, IsLobbyJoin = true, IsTest = true });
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
            sb.AppendLine($"斷線診斷 Harmony patch：{NetPatches.Summary}");
            sb.AppendLine($"房間訊息（Events.OnLobbyChatMsg）：收到 {DebugLog.LobbyMsgCount} 則");
            sb.Append(DebugLog.HookSummary());
            if (!string.IsNullOrEmpty(DebugLog.LastStatLine)) sb.AppendLine($"最近一分鐘統計：{DebugLog.LastStatLine}");
            sb.AppendLine($"房間：{DebugLog.CurrentLobbyInfo()}");

            sb.AppendLine($"entries：{_entries.Count}（畫面 {_window.LineCount} 行），未讀 {_unread}");
            sb.AppendLine($"視窗：{DescribeWindow()}");
            sb.AppendLine($"版面快取：{DescribeCache()}（{(_layoutDirty ? "有未存的變動" : "已存檔")}）");
            sb.AppendLine($"未讀徽章：{_badgeAnchor.Value}，" + (TryGetMainCatScreenRect(out var r)
                ? $"主貓螢幕範圍 x={r.xMin:0}~{r.xMax:0} y={r.yMin:0}~{r.yMax:0}"
                : "找不到主貓（改用角落）"));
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

        private void AddEntry(ulong senderId, string sender, string text, bool isOwn, bool isTest = false)
        {
            if (_applyGameLanguageFilter.Value)
            {
                try { text = Helper.StringHelp.ApplyLanguageFilter(text); } catch { }
            }
            Append(new ChatEntry { Time = DateTime.Now, Sender = sender, SenderId = senderId, Text = text, IsOwn = isOwn, IsTest = isTest });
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

            e.IsSelfTest = e.IsTest && _selfTestRunning;
            e.Line = _window?.AddLine(ChatFormat.Rich(e.Time, e.Sender, e.SenderId, e.Text, e.IsSystem, e.IsOwn), e.ToString());
            _entries.Add(e);
            int max = _maxMessages.Value;
            if (max > 0 && _entries.Count > max) _entries.RemoveRange(0, _entries.Count - max);
            UpdateTitle();

            // 視窗隱藏時收到聊天（不含系統訊息）→ 未讀徽章
            if (!e.IsSystem && _window != null && !_window.Visible)
            {
                _unread++;
                _window.SetUnread(_unread);
                UpdateBadgePosition();
            }

            // [TEST] 假訊息只顯示在視窗，不寫進 ChatHistory
            if (e.IsTest) return;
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
            if (!_writeToFile.Value || e.IsTest) return;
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

    // 斷線診斷：記錄遊戲自己處理離開／重新加入房間的時機。全部是 Postfix，只記錄，不改參數也不改行為。
    // 個別套用，某個方法在遊戲更新後不見了也不會影響其他 patch。
    internal static class NetPatches
    {
        public static string Summary { get; private set; } = "未套用";

        public static void Apply(Harmony harmony)
        {
            var ok = new List<string>();
            var failed = new List<string>();
            TryPatch(harmony, "BongoCat.Multiplayer.MultiplayerLobby", "AskedToLeave", nameof(AfterAskedToLeave), ok, failed);
            TryPatch(harmony, "BongoCat.Multiplayer.MultiplayerLobby", "OnLobbyEntered", nameof(AfterLobbyEntered), ok, failed);
            TryPatch(harmony, "BongoCat.Multiplayer.LastLobbyJoin", "RejoinCurrentLobby", nameof(AfterRejoin), ok, failed);
            Summary = $"已套用 {ok.Count} 個" + (failed.Count > 0 ? $"，失敗：{string.Join(", ", failed.ToArray())}" : "");
            if (failed.Count > 0) DebugLog.Error("斷線診斷 patch 失敗：" + string.Join(", ", failed.ToArray()));
        }

        private static void TryPatch(Harmony harmony, string typeName, string method, string postfix, List<string> ok, List<string> failed)
        {
            string label = typeName.Substring(typeName.LastIndexOf('.') + 1) + "." + method;
            try
            {
                var type = AccessTools.TypeByName(typeName);
                var target = type == null ? null : AccessTools.Method(type, method);
                if (target == null) { failed.Add(label + "（找不到）"); return; }
                harmony.Patch(target, postfix: new HarmonyMethod(typeof(NetPatches), postfix));
                ok.Add(label);
            }
            catch (Exception e) { failed.Add($"{label}（{e.GetType().Name}）"); }
        }

        private static void AfterAskedToLeave(LobbyData __0) =>
            DebugLog.Write("NET", $"遊戲 MultiplayerLobby.AskedToLeave {DebugLog.LobbyInfo(__0)}");

        // 遊戲在這裡會因為 kick list 或房間已關閉而離開；記下處理後目前的房間狀態
        private static void AfterLobbyEntered(LobbyData __0) =>
            DebugLog.Write("NET", $"遊戲 MultiplayerLobby.OnLobbyEntered {DebugLog.LobbyInfo(__0)}；處理後目前 {DebugLog.CurrentLobbyInfo()}");

        private static void AfterRejoin() =>
            DebugLog.Write("NET", $"遊戲 LastLobbyJoin.RejoinCurrentLobby（重新加入目前房間） {DebugLog.CurrentLobbyInfo()}");
    }
}
