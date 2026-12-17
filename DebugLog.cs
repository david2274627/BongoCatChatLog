// Debug 紀錄檔：BepInEx/logs/ChatLogDebug_yyyyMMdd.log（只在 [Debug] Enabled = true 時寫入）。
// 房間訊息和 Steam 事件只讀取、不修改；聊天（Channel 3）只記長度，不記內容。
// 事件訂閱在 SteamEvents.cs（Debug 關掉時自動重新加入也需要它們）。
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx;
using Heathen.SteamworksIntegration;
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
                Write("INFO", "Debug 紀錄停止");
                Enabled = false;
            }
        }

        // Plugin.Update 每幀呼叫
        public static void Tick()
        {
            if (!Enabled) return;
            float now = Time.unscaledTime;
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

        private static float _nextStat;

        // ---------------- 房間訊息統計 ----------------

        private sealed class ChStat
        {
            public int Count, Logged, Skipped;
            public long Bytes;
        }

        private static readonly SortedDictionary<string, ChStat> _stats = new SortedDictionary<string, ChStat>(StringComparer.Ordinal);
        private static string _lastStatLine = "";

        private static ulong _statLobby; // 最近一次統計時所在的房間

        // 不在房間裡（或已換到別的房間）時不顯示舊的統計
        public static string LastStatLine
        {
            get
            {
                ulong cur = CurrentLobbyId();
                if (cur == 0) return "不在房間裡";
                if (_lastStatLine.Length == 0 || cur != _statLobby) return "（這個房間還沒有統計，每 60 秒更新一次）";
                return _lastStatLine;
            }
        }

        internal static ulong CurrentLobbyId()
        {
            try { return LobbyData.Current.IsValid ? LobbyData.Current.SteamId.m_SteamID : 0; } catch { return 0; }
        }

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
            _statLobby = CurrentLobbyId();
            Write("STAT", $"過去 {StatInterval:0} 秒：" + string.Join("；", parts.ToArray()));
            _stats.Clear();
        }

        internal static void OnLobbyChatMsg(LobbyChatMsg msg)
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

        internal static void Net(string message) => Write("NET", message);
    }
}
