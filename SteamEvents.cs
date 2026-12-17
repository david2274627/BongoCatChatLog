// Steam／Heathen 事件訂閱（只讀取）：給 Debug 紀錄檔和自動重新加入共用。
//
// 為什麼要等遊戲就緒才訂閱：Heathen 的 SteamTools.Events.Init 帶 [RuntimeInitializeOnLoadMethod]，
// 在第一個場景載入後執行，會把所有靜態事件（OnLobbyChatMsg 等）設成 null。插件比它早啟動，
// 早訂閱的會被清掉。所以等 SteamMultiplayer.Instance 出現後才訂閱，之後每 2 秒用反射檢查
// 訂閱還在不在，不在就重新掛上並寫一行 WARN。
//
// 另外直接掛 Steamworks 的 LobbyDataUpdate_t：Heathen 的 OnLobbyDataUpdate 不會傳 m_bSuccess，
// 自動重新加入需要用它判斷「房間還在不在」。
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using Heathen.SteamworksIntegration;
using Steamworks;
using SteamTools;
using UnityEngine;

namespace BongoCatChatLog
{
    internal static class SteamEvents
    {
        public static AutoRejoin Rejoin; // 由 Plugin 設定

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
        private static readonly SteamLobbyEnterSuccessDelegate HEnterSuccess = OnLobbyEnterSuccess;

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
            new Sub { Name = "OnLobbyEnterSuccess", Handler = HEnterSuccess, Add = () => Events.OnLobbyEnterSuccess += HEnterSuccess, Remove = () => Events.OnLobbyEnterSuccess -= HEnterSuccess },
        });

        private static float _nextHookCheck;
        private static Callback<LobbyDataUpdate_t> _rawLobbyData;
        private static string _rawLobbyDataError;

        // Plugin.Update 每幀呼叫。gameReady = SteamMultiplayer.Instance 已存在
        public static void Tick(bool gameReady)
        {
            if (!gameReady || Time.unscaledTime < _nextHookCheck) return;
            _nextHookCheck = Time.unscaledTime + 2f;
            EnsureHooks();
            if (_rawLobbyData == null && _rawLobbyDataError == null)
            {
                try
                {
                    _rawLobbyData = Callback<LobbyDataUpdate_t>.Create(OnRawLobbyDataUpdate);
                    DebugLog.Write("INFO", "已掛上 Steamworks LobbyDataUpdate_t（只讀取，用來確認房間是否存在）");
                }
                catch (Exception e)
                {
                    _rawLobbyDataError = e.Message;
                    DebugLog.Error($"掛上 LobbyDataUpdate_t 失敗: {e.Message}");
                }
            }
        }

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
                        DebugLog.Write("WARN", $"Events.{s.Name} 的訂閱被清掉了，已重新掛上（第 {s.Resubscribed} 次）");
                    }
                    else DebugLog.Write("INFO", $"已掛上 Events.{s.Name}（只讀取）");
                    s.Ever = true;
                }
                catch (Exception e)
                {
                    DebugLog.Error($"掛上 Events.{s.Name} 失敗: {e.Message}");
                }
            }
        }

        public static void UnhookAll()
        {
            foreach (var s in Subs)
            {
                if (!s.Ever) continue;
                try { s.Remove(); } catch { }
                s.Ever = false;
            }
            try { _rawLobbyData?.Dispose(); } catch { }
            _rawLobbyData = null;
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
            sb.AppendLine($"  Steamworks LobbyDataUpdate_t：{(_rawLobbyData != null ? "已掛上" : _rawLobbyDataError != null ? "失敗 " + _rawLobbyDataError : "未掛上")}");
            return sb.ToString();
        }

        // ---------------- 事件轉發 ----------------
        // 每個 handler 都包 try/catch，插件的錯誤不能影響遊戲自己的事件處理

        private static void Safe(string what, Action a)
        {
            try { a(); }
            catch (Exception e) { DebugLog.Error($"處理 {what} 失敗: {e.Message}"); }
        }

        // 房間訊息只有 Debug 紀錄檔要用；Debug 關閉時不解析（channel 2 點擊時每幀都有）
        private static void OnLobbyChatMsg(LobbyChatMsg msg)
        {
            if (!DebugLog.Enabled) return;
            Safe("OnLobbyChatMsg", () => DebugLog.OnLobbyChatMsg(msg));
        }

        private static void OnServersDisconnected(EResult result) => Safe("OnSteamServersDisconnected", () =>
        {
            DebugLog.Net($"Steam 伺服器斷線 result={result}({(int)result}) {DebugLog.CurrentLobbyInfo()}");
            Rejoin?.OnServersDisconnected();
        });

        private static void OnServersConnected() => Safe("OnSteamServersConnected", () =>
        {
            DebugLog.Net($"Steam 伺服器已連線 {DebugLog.CurrentLobbyInfo()}");
            Rejoin?.OnServersConnected();
        });

        private static void OnServerConnectFailure(EResult result, bool retrying) => Safe("OnSteamServerConnectFailure", () =>
            DebugLog.Net($"Steam 伺服器連線失敗 result={result}({(int)result}) retrying={retrying} {DebugLog.CurrentLobbyInfo()}"));

        // 別人的進出留到 v0.3.0；這裡只處理和自己有關的狀態變化（Left、Disconnected、Kicked、Banned…）
        private static void OnLobbyChatUpdate(LobbyData lobby, UserData user, EChatMemberStateChange changes) => Safe("OnLobbyChatUpdate", () =>
        {
            if (user.id.m_SteamID != UserData.Me.id.m_SteamID) return;
            DebugLog.Net($"自己的房間狀態變化：{RejoinPlanner.Short(changes)}({(int)changes}) {DebugLog.LobbyInfo(lobby)}");
            Rejoin?.OnSelfStateChange(lobby, changes);
        });

        private static void OnAskedToLeaveLobby(LobbyData lobby) => Safe("OnAskedToLeaveLobby", () =>
        {
            DebugLog.Net($"被要求離開房間（Events.OnAskedToLeaveLobby） {DebugLog.LobbyInfo(lobby)}");
            Rejoin?.MarkNoRejoin("被要求離開房間（AskedToLeave）", SafeId(lobby));
        });

        private static void OnLobbyEnterFailed(LobbyData lobby, EChatRoomEnterResponse response) => Safe("OnLobbyEnterFailed", () =>
        {
            DebugLog.Net($"進入房間失敗：{RejoinPlanner.Short(response)}({(int)response}) {DebugLog.LobbyInfo(lobby)}");
            Rejoin?.OnEnterFailed(SafeId(lobby), response);
        });

        private static void OnLobbyEnterSuccess(LobbyData lobby) => Safe("OnLobbyEnterSuccess", () =>
            Rejoin?.OnEnterSuccess(SafeId(lobby)));

        private static void OnRawLobbyDataUpdate(LobbyDataUpdate_t p) => Safe("LobbyDataUpdate_t", () =>
            Rejoin?.OnLobbyDataUpdate(p.m_ulSteamIDLobby, p.m_ulSteamIDMember, p.m_bSuccess != 0));

        internal static ulong SafeId(LobbyData lobby)
        {
            try { return lobby.SteamId.m_SteamID; } catch { return 0; }
        }
    }
}
