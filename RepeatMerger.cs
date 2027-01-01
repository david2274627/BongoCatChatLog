// 合併重複訊息：同一個人的同一句話只記第一次出現，之後只在記憶體計次。
// 純邏輯（不碰 Unity、不寫檔），自動測試直接測這裡。
using System;
using System.Collections.Generic;
using System.Linq;

namespace BongoCatChatLog
{
    internal class RepeatRun
    {
        public DateTime Time;     // 第一次出現
        public DateTime LastTime; // 最後一次出現（Count > 1 才有意義）
        public int Count = 1;
        public ulong SenderId;
        public string Text;
        public bool IsTest;       // [TEST] 假訊息：只顯示，不寫檔
    }

    internal sealed class RepeatMerger<T> where T : RepeatRun
    {
        private readonly Dictionary<string, T> _runs = new Dictionary<string, T>(StringComparer.Ordinal);

        // IsTest 也算在內：自己的假訊息用真的 SteamID，不可以和真的訊息合併
        private static string Key(ulong senderId, string text, bool isTest) => $"{senderId}|{(isTest ? 1 : 0)}|{text}";

        // 正在重複中 → 次數 +1 並回傳那一筆；否則回傳 null。呼叫前先用 TakeEnded 結束過期的
        public T Hit(ulong senderId, string text, bool isTest, DateTime now)
        {
            if (!_runs.TryGetValue(Key(senderId, text, isTest), out var run)) return null;
            run.Count++;
            run.LastTime = now;
            return run;
        }

        public void Start(T run)
        {
            run.LastTime = run.Time;
            _runs[Key(run.SenderId, run.Text, run.IsTest)] = run;
        }

        // 停了超過 gapSeconds，或已經跨日（紀錄檔每天一個）→ 結束並移除
        public List<T> TakeEnded(DateTime now, float gapSeconds) =>
            Take(r => (now - r.LastTime).TotalSeconds > gapSeconds || r.Time.Date != now.Date);

        public List<T> TakeAll() => Take(_ => true);

        public List<T> Take(Func<T, bool> match)
        {
            var ended = new List<T>();
            if (_runs.Count == 0) return ended;
            foreach (var key in _runs.Where(kv => match(kv.Value)).Select(kv => kv.Key).ToList())
            {
                ended.Add(_runs[key]);
                _runs.Remove(key);
            }
            ended.Sort((a, b) => a.LastTime.CompareTo(b.LastTime));
            return ended;
        }
    }
}
