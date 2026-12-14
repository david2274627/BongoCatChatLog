// BongoCatChatLog — 把 Bongo Cat 多人連線的聊天訊息留存成可捲動的聊天室視窗。
// 純唯讀：只監聽聊天（channel 3）事件，不修改任何遊戲數值、物品或網路封包。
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
        public const string Version = "0.1.1";

        internal static Plugin Instance;
        internal static ManualLogSource Log;

        // ---- 設定 ----
        private ConfigEntry<KeyboardShortcut> _toggleKey;
        private ConfigEntry<bool> _showOnStart;
        private ConfigEntry<bool> _writeToFile;
        private ConfigEntry<bool> _applyGameLanguageFilter;
        private ConfigEntry<float> _opacity;
        private ConfigEntry<int> _maxMessages;
        private ConfigEntry<float> _mergeJoinSeconds;

        // ---- 狀態 ----
        private readonly List<ChatEntry> _entries = new List<ChatEntry>();
        private readonly List<PendingOwn> _pendingOwn = new List<PendingOwn>();
        private SteamMultiplayer _hookedInstance;
        private Action<CSteamID, string> _busCallback;
        private ulong _lastLobbyId;
        // 「加入房間」先不寫檔，等確定不會被下一筆合併掉（或逾時）才寫
        private ChatEntry? _unwrittenJoin;

        // ---- UI ----
        private ChatWindow _window;

        private struct ChatEntry
        {
            public DateTime Time;
            public string Sender;
            public ulong SenderId;
            public string Text;
            public bool IsSystem;
            public bool IsLobbyJoin;
            public override string ToString() =>
                IsSystem ? $"[{Time:HH:mm:ss}] --- {Text} ---" : $"[{Time:HH:mm:ss}] {Sender}: {Text}";
        }

        private struct PendingOwn
        {
            public string Text;
            public float At;
        }

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            _toggleKey = Config.Bind("UI", "ToggleKey", new KeyboardShortcut(KeyCode.F8), "顯示/隱藏聊天紀錄視窗的快捷鍵");
            _showOnStart = Config.Bind("UI", "ShowOnStart", false, "遊戲啟動時是否直接顯示視窗");
            _opacity = Config.Bind("UI", "BackgroundOpacity", 0.75f, new ConfigDescription("視窗背景不透明度", new AcceptableValueRange<float>(0.1f, 1f)));
            _maxMessages = Config.Bind("Log", "MaxMessagesInMemory", 5000, "記憶體中最多保留幾則訊息（0 = 不限制）");
            _writeToFile = Config.Bind("Log", "WriteToFile", false, "同步寫入 BepInEx/logs/ChatHistory_yyyyMMdd.txt");
            _applyGameLanguageFilter = Config.Bind("Log", "ApplyGameLanguageFilter", true, "遊戲設定開啟髒話過濾時，紀錄也套用同一個過濾");
            _mergeJoinSeconds = Config.Bind("Log", "MergeJoinSeconds", 5f, new ConfigDescription("幾秒內連續出現多筆「加入房間」時只保留最後一筆（0 = 不合併）", new AcceptableValueRange<float>(0f, 60f)));

            _busCallback = OnChatReceived;

            // 插件物件由 BepInEx 建立並跨場景保留，視窗掛在它底下
            _window = gameObject.AddComponent<ChatWindow>();
            _window.MaxLines = _maxMessages.Value;
            _window.GetAllText = () => string.Join(Environment.NewLine, _entries.Select(x => x.ToString()).ToArray());
            _window.OnClear = () => _entries.Clear();
            _window.Build(_opacity.Value, new Vector2(40, 40), new Vector2(420, 320));
            _window.Visible = _showOnStart.Value;
            _opacity.SettingChanged += (_, __) => _window.SetOpacity(_opacity.Value);
            UpdateTitle();

            new Harmony(Guid).PatchAll(typeof(Patches));
            Log.LogInfo($"{Name} {Version} loaded. Toggle: {_toggleKey.Value}");
        }

        private void OnDestroy()
        {
            FlushUnwrittenJoin();
            Unhook();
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

            TrackLobbyChanges();

            if (_unwrittenJoin.HasValue && (DateTime.Now - _unwrittenJoin.Value.Time).TotalSeconds > _mergeJoinSeconds.Value)
                FlushUnwrittenJoin();

            if (_toggleKey.Value.IsDown()) _window.Visible = !_window.Visible;
        }

        private void UpdateTitle() =>
            _window?.SetTitle($"聊天紀錄 ({_entries.Count})    {_toggleKey.Value} 顯示/隱藏");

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
                    return;
                }
                if (!list.Contains(_busCallback)) list.Add(_busCallback);
                _hookedInstance = mp;
                Log.LogInfo("已掛上聊天事件 (SteamMultiplayer.OnChatReceived)");
            }
            catch (Exception e)
            {
                Log.LogError($"掛鉤失敗: {e}");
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
        }

        private void OnChatReceived(CSteamID sender, string text)
        {
            try
            {
                if (string.IsNullOrEmpty(text)) return;

                // 自己送出的訊息在 SendSpeech 時已先記錄；Steam 回傳的同一則就略過，避免重複
                if (IsMe(sender) && ConsumePendingOwn(text)) return;

                AddEntry(sender.m_SteamID, GetName(sender), text);
            }
            catch (Exception e)
            {
                Log.LogError($"處理聊天訊息失敗: {e}");
            }
        }

        internal void OnOwnSpeechSent(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            try
            {
                var me = UserData.Me;
                _pendingOwn.Add(new PendingOwn { Text = text, At = Time.realtimeSinceStartup });
                AddEntry(me.id.m_SteamID, me.Name, text);
            }
            catch (Exception e)
            {
                Log.LogError($"記錄自己的訊息失敗: {e}");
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
            try
            {
                var lobby = LobbyData.Current;
                if (lobby.IsValid) current = lobby.SteamId.m_SteamID;
            }
            catch { }

            if (current == _lastLobbyId) return;
            if (current != 0) Append(new ChatEntry { Time = DateTime.Now, Text = $"加入房間 {current}", IsSystem = true, IsLobbyJoin = true });
            else if (_lastLobbyId != 0) AddSystem("離開房間");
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

        private void AddEntry(ulong senderId, string sender, string text)
        {
            if (_applyGameLanguageFilter.Value)
            {
                try { text = Helper.StringHelp.ApplyLanguageFilter(text); } catch { }
            }
            Append(new ChatEntry { Time = DateTime.Now, Sender = sender, SenderId = senderId, Text = text });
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
            _window?.AddLine(e.ToString());
            UpdateTitle();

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
