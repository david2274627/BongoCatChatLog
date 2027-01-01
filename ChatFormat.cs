// 訊息顯示格式：名字依 SteamID 上色，內容先跳脫再交給 uGUI rich text。
using System;

namespace BongoCatChatLog
{
    internal static class ChatFormat
    {
        // 深色底上容易閱讀的 9 種顏色（不含自己用的黃色和系統用的灰色）
        private static readonly string[] Palette =
        {
            "#FF8A80", // 紅
            "#FFB74D", // 橘
            "#AED581", // 綠
            "#4DD0E1", // 青
            "#64B5F6", // 藍
            "#B39DDB", // 紫
            "#F48FB1", // 粉
            "#80CBC4", // 藍綠
            "#E6EE9C", // 淡黃綠
        };

        public const string OwnColor = "#FFE066";
        public const string SystemColor = "#9E9E9E";
        public const string TimeColor = "#8A8F98";

        public static string NameColor(ulong steamId)
        {
            // 固定的整數雜湊（每次啟動結果都一樣），同一個人永遠是同一個顏色
            ulong x = steamId;
            x ^= x >> 33; x *= 0xff51afd7ed558ccdUL;
            x ^= x >> 33; x *= 0xc4ceb9fe1a85ec53UL;
            x ^= x >> 33;
            return Palette[(int)(x % (ulong)Palette.Length)];
        }

        // uGUI Text 沒有 <noparse>。在每個 '<' 後面插入一個空的透明色標記，
        // '<' 就不會和後面的字組成標記（例如 "<b>" 會原樣顯示），也不需要額外的字形。
        public static string Escape(string s) =>
            string.IsNullOrEmpty(s) ? "" : s.Replace("<", "<<color=#00000000></color>");

        public static string TimeRange(DateTime first, DateTime last, int count) =>
            count > 1 ? $"{first:HH:mm:ss} ~ {last:HH:mm:ss}" : $"{first:HH:mm:ss}";

        public static string RepeatSuffix(int count) => count > 1 ? $"（共 {count:N0} 次）" : "";

        public static string Rich(DateTime time, DateTime lastTime, int count, string sender, ulong senderId, string text, bool isSystem, bool isOwn)
        {
            string t = $"<color={TimeColor}>[{TimeRange(time, lastTime, count)}]</color> ";
            if (isSystem) return t + $"<color={SystemColor}>--- {Escape(text)} ---</color>";
            string color = isOwn ? OwnColor : NameColor(senderId);
            return t + $"<color={color}>{Escape(sender)}</color>: {Escape(text)}" +
                   (count > 1 ? $"<color={TimeColor}>{RepeatSuffix(count)}</color>" : "");
        }
    }
}
