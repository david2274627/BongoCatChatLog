// Debug 紀錄檔：BepInEx/logs/ChatLogDebug_yyyyMMdd.log（只在 [Debug] Enabled = true 時寫入）。
// 房間訊息只讀取、不修改；聊天（Channel 3）只記長度，不記內容。
using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx;
using Heathen.SteamworksIntegration;
using SteamTools;

namespace BongoCatChatLog
{
    internal static class DebugLog
    {
        public static bool Enabled { get; private set; }
        public static bool LobbyMsgHooked { get; private set; }
        public static int LobbyMsgCount { get; private set; }
        public static string LastError { get; private set; } = "";

        private static readonly Regex ChannelRx = new Regex("\"Channel\"\\s*:\\s*(-?\\d+)", RegexOptions.Compiled);

        public static string CurrentPath =>
            Path.Combine(Path.Combine(Paths.BepInExRootPath, "logs"), $"ChatLogDebug_{DateTime.Now:yyyyMMdd}.log");

        public static void SetEnabled(bool on)
        {
            if (on == Enabled) return;
            if (on)
            {
                Enabled = true;
                Write("INFO", $"Debug 紀錄開始（{Plugin.Name} {Plugin.Version}）");
                HookLobbyMsg();
            }
            else
            {
                Write("INFO", "Debug 紀錄停止");
                UnhookLobbyMsg();
                Enabled = false;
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

        // ---- 房間訊息（只讀取） ----

        private static void HookLobbyMsg()
        {
            if (LobbyMsgHooked) return;
            try
            {
                Events.OnLobbyChatMsg += OnLobbyChatMsg;
                LobbyMsgHooked = true;
                Write("INFO", "已掛上 Events.OnLobbyChatMsg（只讀取）");
            }
            catch (Exception e)
            {
                Error($"掛上 Events.OnLobbyChatMsg 失敗: {e}");
            }
        }

        private static void UnhookLobbyMsg()
        {
            if (!LobbyMsgHooked) return;
            try { Events.OnLobbyChatMsg -= OnLobbyChatMsg; } catch { }
            LobbyMsgHooked = false;
        }

        private static void OnLobbyChatMsg(LobbyChatMsg msg)
        {
            try
            {
                LobbyMsgCount++;
                string raw = msg.Message ?? "";
                var m = ChannelRx.Match(raw);
                string channel = m.Success ? m.Groups[1].Value : "?";
                ulong sender = 0;
                try { sender = msg.sender.id.m_SteamID; } catch { }
                int length = msg.data != null ? msg.data.Length : raw.Length;
                ulong lobby = 0;
                try { lobby = msg.lobby.SteamId.m_SteamID; } catch { }

                var sb = new StringBuilder();
                sb.Append($"lobby={lobby} channel={channel} sender={sender} bytes={length}");
                if (channel != "3") sb.Append(" raw=").Append(raw.Replace("\r", "\\r").Replace("\n", "\\n"));
                Write("MSG", sb.ToString());
            }
            catch (Exception e)
            {
                Error($"記錄房間訊息失敗: {e.Message}");
            }
        }
    }
}
