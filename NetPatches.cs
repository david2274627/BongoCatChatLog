// 遊戲的離開／加入房間流程上的 Harmony patch。全部只「記錄」或「判斷是不是自願」，
// 不改參數、不改回傳值、不跳過原方法（prefix 一律回傳 void）。
// 個別套用，某個方法在遊戲更新後不見了也不會影響其他 patch。
using System;
using System.Collections.Generic;
using HarmonyLib;
using Heathen.SteamworksIntegration;

namespace BongoCatChatLog
{
    internal static class NetPatches
    {
        public static string Summary { get; private set; } = "未套用";

        private static AutoRejoin Rejoin => SteamEvents.Rejoin;

        public static void Apply(Harmony harmony)
        {
            var ok = new List<string>();
            var failed = new List<string>();
            // 斷線診斷
            TryPatch(harmony, "BongoCat.Multiplayer.MultiplayerLobby", "AskedToLeave", nameof(BeforeAskedToLeave), true, ok, failed);
            TryPatch(harmony, "BongoCat.Multiplayer.MultiplayerLobby", "OnLobbyEntered", nameof(BeforeLobbyEntered), true, ok, failed);
            TryPatch(harmony, "BongoCat.Multiplayer.MultiplayerLobby", "OnLobbyEntered", nameof(AfterLobbyEntered), false, ok, failed);
            // RejoinCurrentLobby 一開始就 Leave()，所以要用 prefix 才記得到原本的房間
            TryPatch(harmony, "BongoCat.Multiplayer.LastLobbyJoin", "RejoinCurrentLobby", nameof(BeforeRejoin), true, ok, failed);
            TryPatch(harmony, "BongoCat.Multiplayer.LastLobbyJoin", "RequestRejoinLobbyData", nameof(BeforeRequestRejoinData), true, ok, failed);
            // 自願離開：離開按鈕、遊戲模式結束時離開
            TryPatch(harmony, "BongoCat.Multiplayer.LeaveLobby", "Leave", nameof(BeforeLeaveButton), true, ok, failed);
            TryPatch(harmony, "BattleRoyale", "EliminateSelf", nameof(BeforeModeLeave), true, ok, failed);
            TryPatch(harmony, "BattleRoyale", "BattleWon", nameof(BeforeModeLeave), true, ok, failed);
            // 使用者自己加入／建立房間
            TryPatch(harmony, "BongoCat.Multiplayer.FriendListEntry", "Join", nameof(BeforeFriendJoin), true, ok, failed);
            TryPatch(harmony, "BongoCat.Multiplayer.JoinRequestJoiner", "OnJoinRequest", nameof(BeforeSteamJoinRequest), true, ok, failed);
            TryPatch(harmony, "BongoCat.Multiplayer.LobbyIdJoin", "JoinLobby", nameof(BeforeLobbyCodeJoin), true, ok, failed);
            TryPatch(harmony, "BongoCat.Multiplayer.LobbyIdJoin", "TryJoinRandom", nameof(BeforeRandomJoin), true, ok, failed);
            TryPatch(harmony, "BongoCat.DiscordHelper.DiscordManager", "JoinLobby", nameof(BeforeDiscordJoin), true, ok, failed);
            TryPatch(harmony, "BongoCat.Multiplayer.MultiplayerLobby", "Create", nameof(BeforeCreate), true, ok, failed);
            Summary = $"已套用 {ok.Count} 個" + (failed.Count > 0 ? $"，失敗：{string.Join(", ", failed.ToArray())}" : "");
            if (failed.Count > 0) DebugLog.Error("房間流程 patch 失敗：" + string.Join(", ", failed.ToArray()));
        }

        private static void TryPatch(Harmony harmony, string typeName, string method, string handler, bool prefix, List<string> ok, List<string> failed)
        {
            string label = typeName.Substring(typeName.LastIndexOf('.') + 1) + "." + method + (prefix ? "" : "（後）");
            try
            {
                var type = AccessTools.TypeByName(typeName);
                var target = type == null ? null : AccessTools.Method(type, method);
                if (target == null) { failed.Add(label + "（找不到）"); return; }
                var hm = new HarmonyMethod(typeof(NetPatches), handler);
                if (prefix) harmony.Patch(target, prefix: hm);
                else harmony.Patch(target, postfix: hm);
                ok.Add(label);
            }
            catch (Exception e) { failed.Add($"{label}（{e.GetType().Name}）"); }
        }

        private static void Safe(string what, Action a)
        {
            try { a(); }
            catch (Exception e) { DebugLog.Error($"{what} 處理失敗: {e.Message}"); }
        }

        // ---------------- 斷線診斷 ----------------

        private static void BeforeAskedToLeave(LobbyData __0) => Safe("AskedToLeave", () =>
        {
            DebugLog.Net($"遊戲 MultiplayerLobby.AskedToLeave {DebugLog.LobbyInfo(__0)}");
            Rejoin?.MarkNoRejoin("被要求離開房間（AskedToLeave）", SteamEvents.SafeId(__0));
        });

        // 遊戲在 OnLobbyEntered 裡會因為 kick list 或房間已關閉而離開：先判斷，列入黑名單
        private static void BeforeLobbyEntered(LobbyData __0) => Safe("OnLobbyEntered", () =>
        {
            bool kick = false, closed = false;
            try { kick = __0.KickListContains(UserData.Me); } catch { }
            try { closed = __0.IsClosedLobby; } catch { }
            if (kick || closed)
            {
                string why = kick ? "自己在 kick list 裡" : "房間已關閉";
                DebugLog.Net($"遊戲 MultiplayerLobby.OnLobbyEntered：{why}，遊戲會離開 {DebugLog.LobbyInfo(__0)}");
                Rejoin?.OnRejectedByLobby(SteamEvents.SafeId(__0), why);
            }
        });

        private static void AfterLobbyEntered(LobbyData __0) =>
            DebugLog.Net($"遊戲 MultiplayerLobby.OnLobbyEntered {DebugLog.LobbyInfo(__0)}；處理後目前 {DebugLog.CurrentLobbyInfo()}");

        private static void BeforeRejoin(object __instance) => Safe("RejoinCurrentLobby", () =>
        {
            AutoRejoin.GameRejoiner = __instance as UnityEngine.Object;
            DebugLog.Net($"遊戲 LastLobbyJoin.RejoinCurrentLobby（重新加入目前房間），離開前 {DebugLog.CurrentLobbyInfo()}");
        });

        private static void BeforeRequestRejoinData(object __instance) =>
            AutoRejoin.GameRejoiner = __instance as UnityEngine.Object;

        // ---------------- 自願離開 ----------------

        private static void BeforeLeaveButton() => Safe("LeaveLobby.Leave", () =>
        {
            DebugLog.Net($"使用者按離開房間 {DebugLog.CurrentLobbyInfo()}");
            Rejoin?.MarkNoRejoin("使用者自己離開房間", DebugLog.CurrentLobbyId());
        });

        private static void BeforeModeLeave() => Safe("ModeLeave", () =>
        {
            DebugLog.Net($"遊戲模式結束，遊戲讓自己離開房間 {DebugLog.CurrentLobbyInfo()}");
            Rejoin?.MarkNoRejoin("遊戲模式結束時離開房間", DebugLog.CurrentLobbyId());
        });

        // ---------------- 使用者自己加入／建立房間 ----------------

        private static void UserJoin(string what) => Safe(what, () =>
        {
            DebugLog.Net($"使用者自己加入／建立房間（{what}） {DebugLog.CurrentLobbyInfo()}");
            Rejoin?.OnUserJoinAction(what);
        });

        private static void BeforeFriendJoin() => UserJoin("好友清單的加入");
        private static void BeforeSteamJoinRequest() => UserJoin("Steam 的加入遊戲");
        private static void BeforeLobbyCodeJoin() => UserJoin("房間代碼");
        private static void BeforeRandomJoin() => UserJoin("隨機房間");
        private static void BeforeDiscordJoin() => UserJoin("Discord 邀請");
        private static void BeforeCreate() => UserJoin("建立房間");
    }
}
