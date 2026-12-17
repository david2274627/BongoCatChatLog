// Debug 紀錄檔：BepInEx/logs/ChatLogDebug_yyyyMMdd.log（只在 [Debug] Enabled = true 時寫入）。
// 房間訊息和 Steam 事件只讀取、不修改；聊天（Channel 3）只記長度，不記內容。
//
// 為什麼要等遊戲就緒才訂閱：Heathen 的 SteamTools.Events.Init 帶 [RuntimeInitializeOnLoadMethod]，
// 在第一個場景載入後執行，會把所有靜態事件（OnLobbyChatMsg 等）設成 null。插件比它早啟動，
// 早訂閱的會被清掉。所以等 SteamMultiplayer.Instance 出現後才訂閱，之後每 2 秒用反射檢查
// 訂閱還在不在，不在就重新掛上並寫一行 WARN。
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx;
using Heathen.SteamworksIntegration;
using Steamworks;
using SteamTools;
using UnityEngine;

namespace BongoCatChatLog
{
    internal static class DebugLog
    {
        public static bool Enabled { get; private set; }
        public static int LobbyMsgCount { get; private set; }
        public static string LastError { get; private set; } = "";

        private static readonly Regex ChannelRx = new Regex("\"Channel\"\\s*:\\s*(-?\\d+)", RegexOptions.Compiled);

        // 非 3 的 channel 每分鐘最多逐則記錄幾則（channel 2 = 點擊數，只統計不逐則記錄）
        private const int MaxPerChannelPerMinute = 20;
        private const float StatInterval = 60f;

        public static string CurrentPath =>
            Path.Combine(Path.Combine(Paths.BepInExRootPath, "logs"), $"ChatLogDebug_{DateTime.Now:yyyyMMdd}.log");

        public static void SetEnabled(bool on)
        {
            if (on == Enabled) return;
            if (on)
            {
                Enabled = true;
                _nextStat = Time.unscaledTime + StatInterval;
                Write("INFO", $"Debug 紀錄開始（{Plugin.Name} {Plugin.Version}）；房間事件等遊戲就緒（SteamMultiplayer 出現）後才訂閱");
            }
            else
            {
                FlushStats();
                UnhookAll();
                Write("INFO", "Debug 紀錄停止");
                Enabled = false;
            }
        }

        // Plugin.Update 每幀呼叫。gameReady = SteamMultiplayer.Instance 已存在
        public static void Tick(bool gameReady)
        {
            if (!Enabled) return;
            float now = Time.unscaledTime;
            if (gameReady && now >= _nextHookCheck)
            {
                _nextHookCheck = now + 2f;
                EnsureHooks();
            }
            if (now >= _nextStat)
            {
                _nextStat = now + StatInterval;
                FlushStats();
            }
        }

        public static void Write(string kind, string message)
        {
            if (!Enabled) return;
            try
            {
                var path = CurrentPath;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} [{kind}] {message}{Environment.NewLine}", Encoding.UTF8);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"寫入 Debug 紀錄檔失敗: {e.Message}");
            }
        }

        public static void Error(string message)
        {
            LastError = $"{DateTime.Now:HH:mm:ss} {message}";
            Write("ERROR", message);
        }

        // ---------------- 訂閱（只讀取） ----------------

        private sealed class Sub
        {
            public string Name;
            public Delegate Handler;
            public Action Add, Remove;
            public bool Ever;      // 曾經訂閱成功過
            public int Resubscribed;
        }

        private static readonly SteamLobbyChatMsgDelegate HChat = OnLobbyChatMsg;
        private static readonly EResultDelegate HDisconnected = OnServersDisconnected;
        private static readonly Action HConnected = OnServersConnected;
        private static readonly SteamServerConnectFailureDelegate HConnectFailure = OnServerConnectFailure;
        private static readonly SteamLobbyChatUpdateDelegate HChatUpdate = OnLobbyChatUpdate;
        private static readonly SteamLobbyDataDelegate HAskedToLeave = OnAskedToLeaveLobby;
        private static readonly SteamLobbyEnterFailedDelegate HEnterFailed = OnLobbyEnterFailed;

        private static List<Sub> _subs;
        private static List<Sub> Subs => _subs ?? (_subs = new List<Sub>
        {
            new Sub { Name = "OnLobbyChatMsg", Handler = HChat, Add = () => Events.OnLobbyChatMsg += HChat, Remove = () => Events.OnLobbyChatMsg -= HChat },
            new Sub { Name = "OnSteamServersDisconnected", Handler = HDisconnected, Add = () => Events.OnSteamServersDisconnected += HDisconnected, Remove = () => Events.OnSteamServersDisconnected -= HDisconnected },
            new Sub { Name = "OnSteamServersConnected", Handler = HConnected, Add = () => Events.OnSteamServersConnected += HConnected, Remove = () => Events.OnSteamServersConnected -= HConnected },
            new Sub { Name = "OnSteamServerConnectFailure", Handler = HConnectFailure, Add = () => Events.OnSteamServerConnectFailure += HConnectFailure, Remove = () => Events.OnSteamServerConnectFailure -= HConnectFailure },
            new Sub { Name = "OnLobbyChatUpdate", Handler = HChatUpdate, Add = () => Events.OnLobbyChatUpdate += HChatUpdate, Remove = () => Events.OnLobbyChatUpdate -= HChatUpdate },
            new Sub { Name = "OnAskedToLeaveLobby", Handler = HAskedToLeave, Add = () => Events.OnAskedToLeaveLobby += HAskedToLeave, Remove = () => Events.OnAskedToLeaveLobby -= HAskedToLeave },
            new Sub { Name = "OnLobbyEnterFailed", Handler = HEnterFailed, Add = () => Events.OnLobbyEnterFailed += HEnterFailed, Remove = () => Events.OnLobbyEnterFailed -= HEnterFailed },
        });

        private static float _nextHookCheck, _nextStat;

        // 用反射讀事件的 backing field，確認我們的 handler 真的還在呼叫清單裡
        private static bool IsSubscribed(Sub s)
        {
            try
            {
                var f = typeof(Events).GetField(s.Name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (f == null) return s.Ever; // 讀不到欄位時只能相信自己訂閱過
                var d = f.GetValue(null) as Delegate;
                return d != null && Array.IndexOf(d.GetInvocationList(), s.Handler) >= 0;
            }
            catch { return s.Ever; }
        }

        private static void EnsureHooks()
        {
            foreach (var s in Subs)
            {
                if (IsSubscribed(s)) continue;
                try
                {
                    s.Add();
                    if (s.Ever)
                    {
                        s.Resubscribed++;
                        Write("WARN", $"Events.{s.Name} 的訂閱被清掉了，已重新掛上（第 {s.Resubscribed} 次）");
                    }
                    else Write("INFO", $"已掛上 Events.{s.Name}（只讀取）");
                    s.Ever = true;
                }
                catch (Exception e)
                {
                    Error($"掛上 Events.{s.Name} 失敗: {e.Message}");
                }
            }
        }

        private static void UnhookAll()
        {
            foreach (var s in Subs)
            {
                if (!s.Ever) continue;
                try { s.Remove(); } catch { }
                s.Ever = false;
            }
        }

        public static bool LobbyMsgHooked => Subs[0].Ever && IsSubscribed(Subs[0]);

        public static string HookSummary()
        {
            var sb = new StringBuilder();
            foreach (var s in Subs)
            {
                string state = !s.Ever ? "未掛上" : IsSubscribed(s) ? "已掛上" : "被清掉（2 秒內會重新掛上）";
                sb.Append($"  Events.{s.Name}：{state}");
                if (s.Resubscribed > 0) sb.Append($"（重新掛上 {s.Resubscribed} 次）");
                sb.AppendLine();
            }
            return sb.ToString();
        }

        // ---------------- 房間訊息統計 ----------------

        private sealed class ChStat
        {
            public int Count, Logged, Skipped;
            public long Bytes;
        }

        private static readonly SortedDictionary<string, ChStat> _stats = new SortedDictionary<string, ChStat>(StringComparer.Ordinal);
        private static string _lastStatLine = "";

        public static string LastStatLine => _lastStatLine;

        private static ChStat Stat(string channel)
        {
            if (!_stats.TryGetValue(channel, out var s)) _stats[channel] = s = new ChStat();
            return s;
        }

        private static void FlushStats()
        {
            if (_stats.Count == 0) return;
            var parts = new List<string>();
            foreach (var kv in _stats)
            {
                var s = kv.Value;
                string p = $"ch{kv.Key} {s.Count} 則 / {s.Bytes} bytes";
                if (s.Skipped > 0) p += $"（超過每分鐘 {MaxPerChannelPerMinute} 則，略過 {s.Skipped} 則）";
                parts.Add(p);
            }
            _lastStatLine = $"{DateTime.Now:HH:mm:ss} " + string.Join("；", parts.ToArray());
            Write("STAT", $"過去 {StatInterval:0} 秒：" + string.Join("；", parts.ToArray()));
            _stats.Clear();
        }

        private static void OnLobbyChatMsg(LobbyChatMsg msg)
        {
            try
            {
                LobbyMsgCount++;
                string raw = msg.Message ?? "";
                var m = ChannelRx.Match(raw);
                string channel = m.Success ? m.Groups[1].Value : "?";
                int length = msg.data != null ? msg.data.Length : raw.Length;
                var st = Stat(channel);
                st.Count++;
                st.Bytes += length;

                // channel 2（點擊數）有點擊時每幀都會送，只統計
                if (channel == "2") return;

                if (channel != "3")
                {
                    if (st.Logged >= MaxPerChannelPerMinute) { st.Skipped++; return; }
                    st.Logged++;
                }

                ulong sender = 0;
                try { sender = msg.sender.id.m_SteamID; } catch { }
                ulong lobby = 0;
                try { lobby = msg.lobby.SteamId.m_SteamID; } catch { }

                var sb = new StringBuilder();
                sb.Append($"lobby={lobby} channel={channel} sender={sender} bytes={length}");
                // 聊天（channel 3）不記內容
                if (channel != "3") sb.Append(" raw=").Append(raw.Replace("\r", "\\r").Replace("\n", "\\n"));
                Write("MSG", sb.ToString());
            }
            catch (Exception e)
            {
                Error($"記錄房間訊息失敗: {e.Message}");
            }
        }

        // ---------------- 斷線診斷（只讀取） ----------------

        internal static string LobbyInfo(LobbyData lobby)
        {
            try
            {
                if (!lobby.IsValid) lobby = LobbyData.Current;
                return lobby.IsValid ? $"lobby={lobby.SteamId.m_SteamID} 人數={lobby.MemberCount}/{lobby.MaxMembers}" : "lobby=（不在房間裡）";
            }
            catch (Exception e) { return "lobby=（讀取失敗 " + e.GetType().Name + "）"; }
        }

        internal static string CurrentLobbyInfo()
        {
            try { return LobbyInfo(LobbyData.Current); } catch { return "lobby=（讀取失敗）"; }
        }

        private static void Net(string message) => Write("NET", message);

        private static void OnServersDisconnected(EResult result) =>
            Net($"Steam 伺服器斷線 result={result}({(int)result}) {CurrentLobbyInfo()}");

        private static void OnServersConnected() =>
            Net($"Steam 伺服器已連線 {CurrentLobbyInfo()}");

        private static void OnServerConnectFailure(EResult result, bool retrying) =>
            Net($"Steam 伺服器連線失敗 result={result}({(int)result}) retrying={retrying} {CurrentLobbyInfo()}");

        // 別人的進出留到 v0.3.0；這裡只記和自己有關的狀態變化（Left、Disconnected、Kicked、Banned…）
        private static void OnLobbyChatUpdate(LobbyData lobby, UserData user, EChatMemberStateChange changes)
        {
            try
            {
                if (user.id.m_SteamID != UserData.Me.id.m_SteamID) return;
                Net($"自己的房間狀態變化：{changes}({(int)changes}) {LobbyInfo(lobby)}");
            }
            catch (Exception e) { Error($"記錄 OnLobbyChatUpdate 失敗: {e.Message}"); }
        }

        private static void OnAskedToLeaveLobby(LobbyData lobby) =>
            Net($"被要求離開房間（Events.OnAskedToLeaveLobby） {LobbyInfo(lobby)}");

        private static void OnLobbyEnterFailed(LobbyData lobby, EChatRoomEnterResponse response) =>
            Net($"進入房間失敗：{response}({(int)response}) {LobbyInfo(lobby)}");
    }
}
