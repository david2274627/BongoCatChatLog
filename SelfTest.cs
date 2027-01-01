// 一鍵自動測試（Debug 面板「自動測試」分頁）。
// 測試訊息全部帶 [TEST]，不寫進 ChatHistory，測完自動移除；視窗顯示狀態、位置、字體測完還原。
// 結果顯示在面板上，也寫進 Debug 紀錄檔的 [SELFTEST] 行。
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.UI;

namespace BongoCatChatLog
{
    public partial class Plugin
    {
        private bool _selfTestRunning;

        private static readonly string[] VisualChecks =
        {
            "名字顏色在深色背景上是否好讀，不同玩家是否容易分辨",
            "未讀徽章是否在主貓的右上方、沒有擋住貓，文字「未讀 N」顯示正常",
            "自動變淡後的透明度是否合適",
            "視窗和 Debug 面板的中文字型是否正常",
        };

        private void StartSelfTest(Action<string> progress)
        {
            if (_selfTestRunning) { progress?.Invoke("自動測試已經在執行中"); return; }
            StartCoroutine(SelfTestRoutine(progress));
        }

        private sealed class TestLog
        {
            public readonly StringBuilder Text = new StringBuilder();
            public int Pass, Fail;
            public void Add(int n, string name, bool ok, string detail)
            {
                if (ok) Pass++; else Fail++;
                Text.AppendLine($"<color={(ok ? "#7CFC8A" : "#FF6B6B")}>{(ok ? "通過" : "失敗")}</color> {n}. {name}：{detail}");
                DebugLog.Write("SELFTEST", $"{(ok ? "✅" : "❌")} {n}. {name}：{detail}");
            }
        }

        private IEnumerator SelfTestRoutine(Action<string> progress)
        {
            _selfTestRunning = true;
            var log = new TestLog();
            bool visBefore = _window.Visible;
            int unreadBefore = _unread;
            DebugLog.Write("SELFTEST", "開始自動測試");
            Action show = () => progress?.Invoke(log.Text + "\n執行中…");

            // 1. 假訊息與名字顏色
            Run(log, 1, "假訊息與名字顏色", TestFakeMessages);
            show(); yield return null;

            // 2. 跳脫
            Run(log, 2, "跳脫 rich text", TestEscaping);
            show(); yield return null;

            // 3. 加入房間合併
            Run(log, 3, "加入房間 ×3 合併", TestJoinMerge);
            show(); yield return null;

            // 4. 未讀
            Run(log, 4, "未讀數", TestUnread);
            show(); yield return null;

            // 5. 自動變淡（需要等 LateUpdate 跑過）
            SetWindowVisible(true, false);
            float delay = _window.FadeDelay, fadedTarget = Mathf.Clamp01(_window.FadedAlpha);
            float notYet = 1f, faded = 1f, back = 0f;
            _window.HoverOverride = false;
            if (delay > 0)
            {
                // 剛離開（還沒到 FadeDelay）→ 不變淡
                _window.SetLastHover(Time.unscaledTime - Mathf.Max(0, delay - 1f));
                yield return null; yield return null;
                notYet = _window.CurrentAlpha;
                // 已經超過 FadeDelay → 變淡
                _window.SetLastHover(Time.unscaledTime - delay - 0.5f);
                yield return null; yield return null;
                faded = _window.CurrentAlpha;
            }
            else
            {
                _window.SetLastHover(Time.unscaledTime - 100f);
                yield return null; yield return null;
                faded = _window.CurrentAlpha;
            }
            _window.HoverOverride = true;
            yield return null; yield return null;
            back = _window.CurrentAlpha;
            _window.HoverOverride = null;
            if (delay > 0)
                log.Add(5, "自動變淡",
                    Mathf.Abs(notYet - 1f) < 0.001f && Mathf.Abs(faded - fadedTarget) < 0.01f && Mathf.Abs(back - 1f) < 0.001f,
                    $"未滿 {delay:0.#} 秒 alpha={notYet:0.00}（應為 1）；超過後 alpha={faded:0.00}（應為 {fadedTarget:0.00}）；滑鼠回來 alpha={back:0.00}（應為 1）");
            else
                log.Add(5, "自動變淡", Mathf.Abs(faded - 1f) < 0.001f && Mathf.Abs(back - 1f) < 0.001f,
                    $"FadeDelaySeconds = 0（關閉），閒置後 alpha={faded:0.00}、滑鼠回來 alpha={back:0.00}（都應為 1）");
            show(); yield return null;

            // 6. 視窗拉回
            Run(log, 6, "視窗拉回畫面內", TestClamp);
            show(); yield return null;

            // 7. 設定儲存（和按 A+/A- 同一條路，等 debounce 後讀設定檔）
            string cfg = Config.ConfigFilePath;
            int f0 = _window.FontSize;
            int delta = f0 >= ChatWindow.MaxFontSize ? -1 : 1;
            _window.ChangeFontSize(delta);
            yield return new WaitForSecondsRealtime(1.2f);
            int saved = ReadConfigInt(cfg, "FontSize");
            _window.ChangeFontSize(-delta);
            yield return new WaitForSecondsRealtime(1.2f);
            int restored = ReadConfigInt(cfg, "FontSize");
            log.Add(7, "設定儲存", saved == f0 + delta && restored == f0,
                $"字體 {f0} → {f0 + delta}，0.5 秒後設定檔 FontSize={saved}（應為 {f0 + delta}）；還原後 FontSize={restored}（應為 {f0}）");
            show(); yield return null;

            // 8、9. 自動重新加入：只測純函式，用假的成員和房間資料，不會真的加入房間
            Run(log, 8, "自動重新加入：選房間", TestRejoinChoose);
            Run(log, 9, "自動重新加入：啟動條件與重試間隔", TestRejoinStart);

            // 10. 重複訊息合併
            Run(log, 10, "重複訊息合併", TestRepeatMerge);

            // 收尾：移除測試訊息、還原視窗狀態
            int removed = RemoveSelfTestEntries();
            SetWindowVisible(visBefore, false);
            if (!visBefore)
            {
                _unread = unreadBefore;
                _window.SetUnread(_unread);
            }
            _selfTestRunning = false;

            log.Text.AppendLine();
            log.Text.AppendLine($"結果：通過 {log.Pass} 項，失敗 {log.Fail} 項（已移除 {removed} 則測試訊息）");
            log.Text.AppendLine("請目視確認：");
            foreach (var v in VisualChecks) log.Text.AppendLine("・" + v);
            DebugLog.Write("SELFTEST", $"結束：通過 {log.Pass}，失敗 {log.Fail}，移除 {removed} 則測試訊息");
            progress?.Invoke(log.Text.ToString());
        }

        // 同步的測試：回傳是否通過，說明由 detail 帶回
        private delegate bool SyncTest(out string detail);

        private static void Run(TestLog log, int n, string name, SyncTest test)
        {
            bool ok; string detail;
            try { ok = test(out detail); }
            catch (Exception e) { ok = false; detail = "例外：" + e.Message; }
            log.Add(n, name, ok, detail);
        }

        // ---- 10. 重複訊息合併 ----
        private bool TestRepeatMerge(out string detail)
        {
            var fails = new List<string>();

            // 純邏輯：用假時間測結束條件
            var t0 = new DateTime(2026, 1, 1, 12, 0, 0);
            RepeatMerger<RepeatRun> Merger(DateTime at)
            {
                var m = new RepeatMerger<RepeatRun>();
                m.Start(new RepeatRun { Time = at, SenderId = 1, Text = "hi" });
                return m;
            }
            var rm = Merger(t0);
            if (rm.Hit(2, "hi", false, t0) != null) fails.Add("不同人被合併");
            if (rm.Hit(1, "hi!", false, t0) != null) fails.Add("不同句子被合併");
            if (rm.Hit(1, "hi", true, t0) != null) fails.Add("假訊息和真訊息被合併");
            if (rm.TakeEnded(t0.AddSeconds(300), 300).Count != 0) fails.Add("剛好 300 秒就結束");
            var run = rm.Hit(1, "hi", false, t0.AddSeconds(300));
            if (run == null || run.Count != 2 || run.LastTime != t0.AddSeconds(300)) fails.Add("次數或結束時間不對");
            if (rm.TakeEnded(t0.AddSeconds(600), 300).Count != 0) fails.Add("間隔應從最後一次算起");
            if (rm.TakeEnded(t0.AddSeconds(601), 300).Count != 1 || rm.TakeAll().Count != 0) fails.Add("超過 300 秒沒有結束");
            if (Merger(t0.Date.AddSeconds(-1)).TakeEnded(t0.Date, 300).Count != 1) fails.Add("跨日沒有結束");

            // 視窗：中間有別人說話也照樣合併
            if (_mergeRepeatSeconds.Value > 0)
            {
                int entries0 = _entries.Count, lines0 = _window.LineCount;
                AddFakeOther("selftest repeat", 2);
                var e = _entries[_entries.Count - 1];
                AddFakeOther("selftest other", 3);
                AddFakeOther("selftest repeat", 2);
                AddFakeOther("selftest repeat", 2);
                int de = _entries.Count - entries0, dl = _window.LineCount - lines0;
                if (de != 2 || dl != 2) fails.Add($"entries +{de}、畫面 +{dl} 行（都應為 +2）");
                if (e.Count != 3 || !LineText(e.Line).Contains("共 3 次") || !e.ToString().EndsWith("selftest repeat（共 3 次）", StringComparison.Ordinal))
                    fails.Add($"次數 {e.Count}（應為 3），純文字「{e}」");
            }

            detail = fails.Count == 0 ? "同人同句合併、不同人／不同句不合併、停超過間隔和跨日會結束，畫面只佔一行並顯示次數" : string.Join("；", fails.ToArray());
            return fails.Count == 0;
        }

        // ---- 8. 選房間（假資料）----
        private static bool TestRejoinChoose(out string detail)
        {
            const uint App = 100, OtherApp = 200;
            var orig = new HashSet<ulong> { 1, 2, 3, 4, 5 };
            Func<ulong, ulong> noOwner = _ => 0;
            var fails = new List<string>();
            MemberLobby M(ulong member, ulong lobby, uint app = App) =>
                new MemberLobby { Member = member, MemberName = "成員" + member, Lobby = lobby, AppId = app };

            // a. 原成員最多的房間優先（9 不是原成員，不算）
            var seen = new List<MemberLobby> { M(1, 1000), M(2, 2000), M(3, 2000), M(9, 1000), M(4, 0) };
            var c = RejoinPlanner.Choose(orig, seen, App, null, noOwner);
            if (c == null || c.Lobby != 2000 || c.OriginalMembers != 2) fails.Add($"a 最多原成員：得到 {c?.Lobby}（應為 2000）");

            // b. 同樣多時選房主是原成員的
            seen = new List<MemberLobby> { M(1, 1000), M(2, 3000) };
            c = RejoinPlanner.Choose(orig, seen, App, null, id => id == 3000 ? 2UL : 99UL);
            if (c == null || c.Lobby != 3000 || !c.OwnerIsOriginal || c.ViaName != "成員2") fails.Add($"b 同分選房主是原成員：得到 {c?.Lobby}（應為 3000）");

            // c. 同分且房主都不是原成員 → 房間 ID 較小的（結果固定）
            c = RejoinPlanner.Choose(orig, seen, App, null, noOwner);
            if (c == null || c.Lobby != 1000) fails.Add($"c 同分固定順序：得到 {c?.Lobby}（應為 1000）");

            // d. 黑名單排除；別的遊戲排除；全被排除時回傳 null
            seen = new List<MemberLobby> { M(1, 1000), M(2, 1000), M(3, 2000), M(4, 4000, OtherApp), M(5, 4000, OtherApp) };
            c = RejoinPlanner.Choose(orig, seen, App, new HashSet<ulong> { 1000 }, noOwner);
            if (c == null || c.Lobby != 2000) fails.Add($"d 黑名單／別的遊戲：得到 {c?.Lobby}（應為 2000）");
            c = RejoinPlanner.Choose(orig, seen, App, new HashSet<ulong> { 1000, 2000 }, noOwner);
            if (c != null) fails.Add($"d 全部排除：得到 {c.Lobby}（應為沒有）");

            // e. 同一位成員重複出現只算一次
            seen = new List<MemberLobby> { M(1, 1000), M(1, 1000), M(2, 2000), M(3, 2000) };
            c = RejoinPlanner.Choose(orig, seen, App, null, noOwner);
            if (c == null || c.Lobby != 2000) fails.Add($"e 重複成員：得到 {c?.Lobby}（應為 2000）");

            detail = fails.Count == 0 ? "最多原成員、同分選房主、固定順序、黑名單、別的遊戲、重複成員共 6 種情況都正確" : string.Join("；", fails.ToArray());
            return fails.Count == 0;
        }

        // ---- 9. 啟動條件與重試間隔（假資料）----
        private static bool TestRejoinStart(out string detail)
        {
            var fails = new List<string>();
            StartContext Ctx(bool noRejoin = false, bool inLobby = false, bool enabled = true, int change = RejoinPlanner.Disconnected, bool hasOriginal = true,
                             bool outAtDisconnect = false, float ageSeconds = 3f) =>
                new StartContext { Enabled = enabled, InLobby = inLobby, NoRejoin = noRejoin, NoRejoinReason = noRejoin ? "使用者自己離開房間" : "", HasOriginal = hasOriginal, StateChange = change,
                                   OutOfLobbyAtServerDisconnect = outAtDisconnect, OriginalAgeSeconds = ageSeconds };
            void Expect(string name, RejoinTrigger t, StartContext ctx, bool want)
            {
                bool got = RejoinPlanner.ShouldStart(t, ctx, out var why);
                if (got != want) fails.Add($"{name}：得到 {(got ? "啟動" : "不啟動")}（{why}）");
            }

            Expect("掉線 Disconnected", RejoinTrigger.SelfDisconnected, Ctx(), true);
            Expect("遊戲重新加入失敗", RejoinTrigger.GameRejoinFailed, Ctx(change: 0), true);
            Expect("Steam 恢復但不在房間", RejoinTrigger.ServersReconnected, Ctx(change: 0), true);
            Expect("自願離開", RejoinTrigger.SelfDisconnected, Ctx(noRejoin: true), false);
            Expect("自願離開後遊戲重新加入失敗", RejoinTrigger.GameRejoinFailed, Ctx(noRejoin: true, change: 0), false);
            Expect("被踢 Kicked", RejoinTrigger.SelfDisconnected, Ctx(change: RejoinPlanner.Kicked), false);
            Expect("被封鎖 Banned", RejoinTrigger.SelfDisconnected, Ctx(change: RejoinPlanner.Banned | RejoinPlanner.Disconnected), false);
            Expect("Left 不是掉線", RejoinTrigger.SelfDisconnected, Ctx(change: RejoinPlanner.Left), false);
            Expect("已經在別的房間", RejoinTrigger.SelfDisconnected, Ctx(inLobby: true), false);
            Expect("AutoRejoin 關閉", RejoinTrigger.SelfDisconnected, Ctx(enabled: false), false);
            Expect("沒有原房間資料", RejoinTrigger.ServersReconnected, Ctx(hasOriginal: false, change: 0), false);
            Expect("Steam 斷線時不在房間", RejoinTrigger.ServersReconnected, Ctx(change: 0, outAtDisconnect: true), false);
            Expect("原房間快取過期（11 分鐘）", RejoinTrigger.ServersReconnected, Ctx(change: 0, ageSeconds: 11 * 60f), false);
            Expect("原房間快取過期後遊戲重新加入失敗", RejoinTrigger.GameRejoinFailed, Ctx(change: 0, ageSeconds: 11 * 60f), false);
            Expect("快取 9 分鐘仍可用", RejoinTrigger.ServersReconnected, Ctx(change: 0, ageSeconds: 9 * 60f), true);

            var wantDelays = new[] { 10f, 30f, 60f, 120f, 300f, 300f };
            for (int i = 0; i < wantDelays.Length; i++)
                if (RejoinPlanner.BackoffSeconds(i) != wantDelays[i]) fails.Add($"第 {i + 1} 次重試間隔 {RejoinPlanner.BackoffSeconds(i)}（應為 {wantDelays[i]}）");

            var times = new List<float> { 100f, 110f, 120f };
            if (RejoinPlanner.JoinAllowed(times, 130f)) fails.Add("1 分鐘內第 4 次加入應該被擋下");
            if (!RejoinPlanner.JoinAllowed(times, 161f)) fails.Add("超過 1 分鐘後應該可以再加入");

            detail = fails.Count == 0 ? "15 種啟動條件（含斷線時不在房間、快取過期）、重試間隔 10/30/60/120/300 秒、每分鐘最多 3 次都正確" : string.Join("；", fails.ToArray());
            return fails.Count == 0;
        }

        private static string LineText(GameObject line)
        {
            var t = line != null ? line.GetComponent<Text>() : null;
            return t != null ? t.text : "";
        }

        private bool TestFakeMessages(out string detail)
        {
            int before = _entries.Count;
            AddFakeOther("selftest A", 2);
            bool otherAdded = _entries.Count == before + 1;
            AddFakeOther("selftest B", 2);
            AddFakeOwn("selftest C");
            bool allAdded = _entries.Count == before + 3;
            if (!allAdded)
            {
                detail = $"entries 應該 +3，實際 +{_entries.Count - before}";
                return false;
            }
            var a = _entries[_entries.Count - 3];
            var b = _entries[_entries.Count - 2];
            var c = _entries[_entries.Count - 1];
            string colorA = ChatFormat.NameColor(a.SenderId);
            bool sameColor = a.SenderId == b.SenderId && colorA == ChatFormat.NameColor(b.SenderId)
                             && LineText(a.Line).Contains($"<color={colorA}>") && LineText(b.Line).Contains($"<color={colorA}>");
            bool ownColor = c.IsOwn && LineText(c.Line).Contains($"<color={ChatFormat.OwnColor}>");
            detail = $"別人 +1：{(otherAdded ? "是" : "否")}，自己 +1：是；同一假名稱兩次顏色 {colorA}：{(sameColor ? "相同" : "不同")}；" +
                     $"自己的顏色是 OwnColor {ChatFormat.OwnColor}：{(ownColor ? "是" : "否")}";
            return otherAdded && sameColor && ownColor;
        }

        private bool TestEscaping(out string detail)
        {
            string[] inputs = { "<b>x</b>", "<color=red>y</color>", "1 < 2 > 0" };
            var problems = new List<string>();
            foreach (var input in inputs)
            {
                AddFakeOther(input, 3);
                var e = _entries[_entries.Count - 1];
                string rich = LineText(e.Line);
                string escaped = ChatFormat.Escape(input);
                // (1) 每個原文的 '<' 後面緊接另一個 '<'，不可能組成有效標記
                bool everyLtBlocked = escaped == input.Replace("<", "<<color=#00000000></color>");
                // (2) 拿掉插入的空標記後和原文相同
                bool roundTrip = escaped.Replace("<color=#00000000></color>", "") == input;
                // (3) 畫面上那一行用的是跳脫後的字串
                bool lineUsesEscaped = rich.Contains(escaped) && !rich.Contains(": " + input);
                // (4) 複製用的純文字和原文相同
                bool plainOk = e.ToString().EndsWith(": " + input, StringComparison.Ordinal);
                if (!(everyLtBlocked && roundTrip && lineUsesEscaped && plainOk))
                    problems.Add($"「{input}」(阻擋={everyLtBlocked} 還原={roundTrip} 畫面={lineUsesEscaped} 純文字={plainOk})");
            }
            detail = problems.Count == 0
                ? "3 種輸入都不會形成有效標記，複製出來的純文字和原文相同"
                : "有問題：" + string.Join("；", problems.ToArray());
            return problems.Count == 0;
        }

        private bool TestJoinMerge(out string detail)
        {
            if (_mergeJoinSeconds.Value <= 0)
            {
                detail = "MergeJoinSeconds = 0（不合併），略過";
                return true;
            }
            int entries0 = _entries.Count, lines0 = _window.LineCount;
            AddFakeJoins();
            int de = _entries.Count - entries0, dl = _window.LineCount - lines0;
            detail = $"entries +{de}、畫面 +{dl} 行（都應為 +1）";
            return de == 1 && dl == 1;
        }

        private bool TestUnread(out string detail)
        {
            SetWindowVisible(false, false);
            int u0 = _unread;
            for (int i = 0; i < 3; i++) AddFakeOther($"selftest unread {i + 1}", 4);
            int after3 = _unread - u0;
            bool badge = _window.BadgeVisible;
            AddFakeJoins();
            int afterJoin = _unread - u0;
            SetWindowVisible(true, false);
            int afterOpen = _unread;
            detail = $"隱藏時 +3 則 → 未讀 +{after3}（應為 3），徽章顯示：{(badge ? "是" : "否")}；加入房間後 +{afterJoin}（應為 3）；打開視窗後未讀 {afterOpen}（應為 0）";
            return after3 == 3 && badge && afterJoin == 3 && afterOpen == 0 && !_window.BadgeVisible;
        }

        private bool TestClamp(out string detail)
        {
            var pos0 = _window.Position;
            var size0 = _window.Size;
            bool clampOnShow = _window.ClampOnShow;
            try
            {
                _window.SetLayout(new Vector2(Screen.width + 5000, Screen.height + 5000), size0);
                _window.ClampToScreen();
                var p = _window.Position; var s = _window.Size;
                bool inside = p.x >= 0 && p.y >= 0 && p.x + s.x <= Screen.width + 0.5f && p.y + s.y <= Screen.height + 0.5f;
                detail = $"放到 ({Screen.width + 5000}, {Screen.height + 5000}) 後拉回到 ({p.x:0}, {p.y:0})，大小 {s.x:0}x{s.y:0}，畫面 {Screen.width}x{Screen.height}；已還原原本位置";
                return inside;
            }
            finally
            {
                _window.SetLayout(pos0, size0);
                _window.ClampOnShow = clampOnShow;
            }
        }

        private static int ReadConfigInt(string path, string key)
        {
            try
            {
                var m = Regex.Match(File.ReadAllText(path), $@"(?m)^{Regex.Escape(key)}\s*=\s*(-?\d+)");
                return m.Success ? int.Parse(m.Groups[1].Value) : int.MinValue;
            }
            catch { return int.MinValue; }
        }

        private int RemoveSelfTestEntries()
        {
            int n = 0;
            foreach (var e in _entries)
            {
                if (!e.IsSelfTest) continue;
                _window.RemoveLine(e.Line);
                n++;
            }
            _entries.RemoveAll(e => e.IsSelfTest);
            _repeats.Take(e => e.IsSelfTest); // 不然 5 分鐘內再測一次會合併到已移除的行
            UpdateTitle();
            return n;
        }
    }
}
