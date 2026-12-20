// 自動重新加入的「決策」部分：全部是純函式，不碰 Steam，自動測試第 8、9 項直接用假資料測。
using System;
using System.Collections.Generic;
using Steamworks;

namespace BongoCatChatLog
{
    internal enum RejoinTrigger
    {
        SelfDisconnected,   // 自己的 OnLobbyChatUpdate 是掉線（Disconnected）
        GameRejoinFailed,   // 遊戲的 LastLobbyJoin 重新加入失敗（OnLobbyEnterFailed）
        ServersReconnected, // Steam 伺服器斷線後恢復，人不在房間裡
    }

    internal struct StartContext
    {
        public bool Enabled;          // [Network] AutoRejoin
        public bool InLobby;          // 目前已經在房間裡
        public bool NoRejoin;         // 使用者自己離開、AskedToLeave、使用者加入別的房間…
        public string NoRejoinReason;
        public bool HasOriginal;      // 有快取到原本的房間
        public int StateChange;       // SelfDisconnected 時的 EChatMemberStateChange
        public bool OutOfLobbyAtServerDisconnect; // ServersReconnected：Steam 斷線當下就不在房間裡
        public float OriginalAgeSeconds;          // 原房間快取多久沒更新（= 離開房間多久）
    }

    // 原成員目前所在的房間（從好友的遊戲資訊讀到）
    internal struct MemberLobby
    {
        public ulong Member;
        public string MemberName;
        public ulong Lobby;
        public uint AppId;
    }

    internal sealed class RejoinChoice
    {
        public ulong Lobby;
        public int OriginalMembers;   // 這個房間裡有幾位原成員
        public string ViaName;        // 用來顯示「加入 X 所在的房間」
        public bool OwnerIsOriginal;
    }

    internal static class RejoinPlanner
    {
        public const int Entered = 1, Left = 2, Disconnected = 4, Kicked = 8, Banned = 16;

        public const float GameRetryWait = 5f;      // 先等遊戲自己的 LastLobbyJoin
        public const float GiveUpAfter = 30 * 60f;  // 最多試 30 分鐘
        public const int MaxJoinsPerMinute = 3;
        public const float OriginalStaleAfter = 10 * 60f; // 原房間快取超過 10 分鐘沒更新就過期

        // 是否要啟動自動重新加入；不啟動時 reason 說明原因
        public static bool ShouldStart(RejoinTrigger trigger, StartContext c, out string reason)
        {
            if (!c.Enabled) { reason = "AutoRejoin 已關閉"; return false; }
            if (c.InLobby) { reason = "已經在房間裡"; return false; }
            if (c.NoRejoin) { reason = string.IsNullOrEmpty(c.NoRejoinReason) ? "自願離開" : c.NoRejoinReason; return false; }
            if (!c.HasOriginal) { reason = "沒有原本房間的資料"; return false; }
            if (trigger == RejoinTrigger.ServersReconnected && c.OutOfLobbyAtServerDisconnect)
            { reason = "斷線時不在房間裡"; return false; }
            if (c.OriginalAgeSeconds > OriginalStaleAfter)
            { reason = $"原房間快取已過期（{c.OriginalAgeSeconds / 60f:0} 分鐘沒更新，超過 {OriginalStaleAfter / 60f:0} 分鐘）"; return false; }
            if (trigger == RejoinTrigger.SelfDisconnected)
            {
                if ((c.StateChange & (Kicked | Banned)) != 0) { reason = "被踢出或封鎖"; return false; }
                if ((c.StateChange & Disconnected) == 0) { reason = "不是掉線（" + Short(c.StateChange) + "）"; return false; }
            }
            reason = trigger == RejoinTrigger.SelfDisconnected ? "自己的連線中斷（Disconnected）"
                   : trigger == RejoinTrigger.GameRejoinFailed ? "遊戲重新加入失敗"
                   : "Steam 伺服器恢復連線，但不在房間裡";
            return true;
        }

        // 從原成員目前所在的房間中挑一個：
        // 原成員最多的優先；同樣多時選房主是原成員的；再同樣時選房間 ID 較小的（結果固定）。
        // 只考慮同一款遊戲（appId）、不在黑名單、不是 0 的房間。
        public static RejoinChoice Choose(ICollection<ulong> originalMembers, IList<MemberLobby> seen, uint appId,
            ICollection<ulong> blacklist, Func<ulong, ulong> ownerOf)
        {
            var byLobby = new Dictionary<ulong, List<MemberLobby>>();
            foreach (var m in seen)
            {
                if (m.Lobby == 0 || m.AppId != appId) continue;
                if (!originalMembers.Contains(m.Member)) continue;
                if (blacklist != null && blacklist.Contains(m.Lobby)) continue;
                if (!byLobby.TryGetValue(m.Lobby, out var list)) byLobby[m.Lobby] = list = new List<MemberLobby>();
                if (!list.Exists(x => x.Member == m.Member)) list.Add(m);
            }

            RejoinChoice best = null;
            foreach (var kv in byLobby)
            {
                ulong owner = 0;
                try { owner = ownerOf != null ? ownerOf(kv.Key) : 0; } catch { }
                var c = new RejoinChoice
                {
                    Lobby = kv.Key,
                    OriginalMembers = kv.Value.Count,
                    OwnerIsOriginal = owner != 0 && originalMembers.Contains(owner),
                };
                var via = kv.Value.Find(x => x.Member == owner);
                c.ViaName = (via.Member != 0 ? via : kv.Value[0]).MemberName;
                if (best == null || Better(c, best)) best = c;
            }
            return best;
        }

        private static bool Better(RejoinChoice a, RejoinChoice b)
        {
            if (a.OriginalMembers != b.OriginalMembers) return a.OriginalMembers > b.OriginalMembers;
            if (a.OwnerIsOriginal != b.OwnerIsOriginal) return a.OwnerIsOriginal;
            return a.Lobby < b.Lobby;
        }

        // 第 n 次找不到（從 0 開始）之後要等幾秒：10、30、60、120，之後每 5 分鐘
        public static float BackoffSeconds(int failures)
        {
            switch (failures)
            {
                case 0: return 10f;
                case 1: return 30f;
                case 2: return 60f;
                case 3: return 120f;
                default: return 300f;
            }
        }

        // 每分鐘最多 3 次加入嘗試
        public static bool JoinAllowed(List<float> joinTimes, float now)
        {
            joinTimes.RemoveAll(t => now - t >= 60f);
            return joinTimes.Count < MaxJoinsPerMinute;
        }

        public static string Short(int stateChange)
        {
            var parts = new List<string>();
            if ((stateChange & Entered) != 0) parts.Add("Entered");
            if ((stateChange & Left) != 0) parts.Add("Left");
            if ((stateChange & Disconnected) != 0) parts.Add("Disconnected");
            if ((stateChange & Kicked) != 0) parts.Add("Kicked");
            if ((stateChange & Banned) != 0) parts.Add("Banned");
            return parts.Count == 0 ? stateChange.ToString() : string.Join("|", parts.ToArray());
        }

        public static string Short(EChatMemberStateChange c) => Short((int)c);

        public static string Short(EChatRoomEnterResponse r)
        {
            switch ((int)r)
            {
                case 1: return "Success";
                case 2: return "DoesntExist";
                case 3: return "NotAllowed";
                case 4: return "Full";
                case 5: return "Error";
                case 6: return "Banned";
                case 7: return "Limited";
                case 8: return "ClanDisabled";
                case 9: return "CommunityBan";
                case 10: return "MemberBlockedYou";
                case 11: return "YouBlockedMember";
                case 15: return "RatelimitExceeded";
                default: return ((int)r).ToString();
            }
        }

        public static string Describe(EChatRoomEnterResponse r)
        {
            switch ((int)r)
            {
                case 2: return "房間已不存在（DoesntExist）";
                case 3: return "不允許加入（NotAllowed）";
                case 4: return "房間已滿（Full）";
                case 6: return "被這個房間封鎖（Banned）";
                case 15: return "加入太頻繁（RatelimitExceeded）";
                default: return $"加入失敗（{Short(r)}）";
            }
        }

        // 這些回應代表這個房間不會讓我們進去 → 列入黑名單
        public static bool BlacklistOn(EChatRoomEnterResponse r)
        {
            int v = (int)r;
            return v == 3 || v == 6 || v == 7 || v == 8 || v == 9 || v == 10 || v == 11;
        }
    }
}
