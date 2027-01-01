// Debug 面板（Ctrl+F10，[Debug] Enabled = true 時才有）：
//   假訊息：只在本機產生，走插件內部的 Append 流程，不會呼叫遊戲的 Bus 或 SendSpeech
//   診斷：診斷資訊、複製、收集所有 log、取消自動重新加入
//   自動測試：一鍵跑完 9 項檢查，結果也寫進 Debug 紀錄檔的 [SELFTEST]
using System;
using UnityEngine;
using UnityEngine.UI;
using static BongoCatChatLog.UiKit;

namespace BongoCatChatLog
{
    internal class DebugPanel : MonoBehaviour
    {
        public Action FakeOther, FakeOwn, FakeStress, FakeJoins, FakeRepeat;
        public Func<string> GetDiagnostics;
        public Func<string> CollectLogs;
        public Action<Action<string>> RunSelfTest; // 參數：進度回呼（目前的結果全文）
        public Action CancelRejoin;

        private Canvas _canvas;
        private RectTransform _panel;
        private RectTransform _pageFake, _pageDiag, _pageTest;
        private Text _diagText, _collectText, _testText, _status;
        private float _nextRefresh, _statusUntil;

        public bool Visible
        {
            get => _panel != null && _panel.gameObject.activeSelf;
            set
            {
                if (_panel == null) return;
                _panel.gameObject.SetActive(value);
                if (value) _nextRefresh = 0;
            }
        }

        public void Build()
        {
            EnsureEventSystem();
            _canvas = NewCanvas("ChatLogDebugCanvas", transform, 32001);

            _panel = NewRect("DebugPanel", _canvas.transform);
            _panel.anchorMin = _panel.anchorMax = _panel.pivot = new Vector2(0, 1);
            _panel.anchoredPosition = new Vector2(480, -40);
            _panel.sizeDelta = new Vector2(480, 560);
            _panel.gameObject.AddComponent<Image>().color = new Color(0.12f, 0.06f, 0.06f, 0.92f);

            var titleBar = NewRect("TitleBar", _panel);
            Stretch(titleBar, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, -24), Vector2.zero);
            titleBar.gameObject.AddComponent<Image>().color = new Color(1, 0.4f, 0.4f, 0.25f);
            titleBar.gameObject.AddComponent<DragHandle>().Target = _panel;
            var title = NewText("Title", titleBar, "Chat Log Debug（Ctrl+F10 關閉）", TextAnchor.MiddleLeft, 13);
            Stretch(title.rectTransform, Vector2.zero, Vector2.one, new Vector2(8, 0), new Vector2(-8, 0));
            title.raycastTarget = false;

            // 分頁按鈕
            var tabs = NewRect("Tabs", _panel);
            Stretch(tabs, new Vector2(0, 1), new Vector2(1, 1), new Vector2(4, -50), new Vector2(-4, -26));
            var th = tabs.gameObject.AddComponent<HorizontalLayoutGroup>();
            th.spacing = 4; th.childControlWidth = true; th.childControlHeight = true;
            th.childForceExpandWidth = false; th.childForceExpandHeight = true;
            NewButton(tabs, "假訊息", 72, () => ShowPage(_pageFake), 13);
            NewButton(tabs, "診斷", 64, () => ShowPage(_pageDiag), 13);
            NewButton(tabs, "自動測試", 80, () => ShowPage(_pageTest), 13);
            _status = NewText("Status", tabs, "", TextAnchor.MiddleRight, 12);
            _status.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1;
            _status.raycastTarget = false;

            BuildFakePage();
            BuildDiagPage();
            BuildTestPage();

            ShowPage(_pageFake);
            Visible = false;
        }

        private RectTransform NewPage(string name)
        {
            var page = NewRect(name, _panel);
            Stretch(page, Vector2.zero, Vector2.one, new Vector2(8, 8), new Vector2(-8, -56));
            return page;
        }

        private void BuildFakePage()
        {
            _pageFake = NewPage("PageFake");
            var v = _pageFake.gameObject.AddComponent<VerticalLayoutGroup>();
            v.spacing = 6; v.childControlWidth = true; v.childControlHeight = true;
            v.childForceExpandWidth = true; v.childForceExpandHeight = false;
            AddRowButton(_pageFake, "+1 則別人的訊息", () => FakeOther?.Invoke());
            AddRowButton(_pageFake, "+1 則自己的訊息", () => FakeOwn?.Invoke());
            AddRowButton(_pageFake, "+20 則壓力測試", () => FakeStress?.Invoke());
            AddRowButton(_pageFake, "+加入房間 ×3（測試合併）", () => FakeJoins?.Invoke());
            AddRowButton(_pageFake, "+5 則相同的訊息（測試合併）", () => FakeRepeat?.Invoke());
            var note = NewText("Note", _pageFake,
                "假訊息只存在本機，名稱前面有 [TEST]，不會送到網路上，也不會寫進 ChatHistory。\n" +
                "壓力測試包含很長的訊息和 <b>標記</b> 字串（應該原樣顯示）。",
                TextAnchor.UpperLeft, 12);
            note.color = new Color(1, 1, 1, 0.7f);
            note.horizontalOverflow = HorizontalWrapMode.Wrap;
            note.raycastTarget = false;
        }

        private void BuildDiagPage()
        {
            _pageDiag = NewPage("PageDiag");
            var row = NewRect("ButtonRow", _pageDiag);
            Stretch(row, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, -24), Vector2.zero);
            var h = row.gameObject.AddComponent<HorizontalLayoutGroup>();
            h.spacing = 6; h.childControlWidth = true; h.childControlHeight = true;
            h.childForceExpandWidth = false; h.childForceExpandHeight = true;
            NewButton(row, "複製診斷資訊", 120, () =>
            {
                GUIUtility.systemCopyBuffer = SafeDiagnostics();
                ShowStatus("已複製診斷資訊");
            }, 13);
            NewButton(row, "收集所有 log", 120, () =>
            {
                string r;
                try { r = CollectLogs?.Invoke() ?? ""; }
                catch (Exception e) { r = "收集 log 失敗: " + e.Message; }
                _collectText.text = r;
                ShowStatus("已收集 log");
            }, 13);
            NewButton(row, "取消自動重新加入", 140, () =>
            {
                CancelRejoin?.Invoke();
                _nextRefresh = 0;
                ShowStatus("已取消自動重新加入");
            }, 13);

            _collectText = NewText("Collect", _pageDiag, "", TextAnchor.UpperLeft, 11);
            Stretch(_collectText.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, -70), new Vector2(0, -28));
            _collectText.color = new Color(0.7f, 1f, 0.7f, 0.9f);
            _collectText.horizontalOverflow = HorizontalWrapMode.Wrap;
            _collectText.raycastTarget = false;

            _diagText = NewText("Diag", _pageDiag, "", TextAnchor.UpperLeft, 11);
            Stretch(_diagText.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, new Vector2(0, -72));
            _diagText.horizontalOverflow = HorizontalWrapMode.Wrap;
            _diagText.verticalOverflow = VerticalWrapMode.Truncate;
            _diagText.raycastTarget = false;
        }

        private void BuildTestPage()
        {
            _pageTest = NewPage("PageTest");
            var row = NewRect("ButtonRow", _pageTest);
            Stretch(row, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, -28), Vector2.zero);
            var h = row.gameObject.AddComponent<HorizontalLayoutGroup>();
            h.childControlWidth = true; h.childControlHeight = true;
            h.childForceExpandWidth = false; h.childForceExpandHeight = true;
            NewButton(row, "全部執行", 120, () =>
            {
                _testText.text = "執行中…";
                RunSelfTest?.Invoke(s => { if (_testText != null) _testText.text = s; });
            }, 14);

            _testText = NewText("Result", _pageTest,
                "按「全部執行」會依序自動檢查：假訊息、跳脫、加入房間合併、未讀、自動變淡、視窗拉回、設定儲存、" +
                "自動重新加入的選房間和啟動條件（只用假資料，不會真的加入房間）。\n" +
                "測試訊息帶 [TEST]，測完自動移除，不寫進 ChatHistory。測試期間視窗會短暫顯示或隱藏。",
                TextAnchor.UpperLeft, 12);
            _testText.supportRichText = true;
            Stretch(_testText.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, new Vector2(0, -34));
            _testText.horizontalOverflow = HorizontalWrapMode.Wrap;
            _testText.verticalOverflow = VerticalWrapMode.Truncate;
            _testText.raycastTarget = false;
        }

        private static void AddRowButton(Transform parent, string label, Action onClick)
        {
            var t = NewButton(parent, label, 0, onClick, 14);
            var le = t.transform.parent.GetComponent<LayoutElement>();
            le.minWidth = 0; le.preferredWidth = -1; le.preferredHeight = 30; le.minHeight = 30;
        }

        private void ShowPage(RectTransform page)
        {
            _pageFake.gameObject.SetActive(page == _pageFake);
            _pageDiag.gameObject.SetActive(page == _pageDiag);
            _pageTest.gameObject.SetActive(page == _pageTest);
            _nextRefresh = 0;
        }

        public void ShowStatus(string s)
        {
            if (_status == null) return;
            _status.text = s;
            _statusUntil = Time.unscaledTime + 1.5f;
        }

        private string SafeDiagnostics()
        {
            try { return GetDiagnostics?.Invoke() ?? ""; }
            catch (Exception e) { return "診斷資訊取得失敗: " + e; }
        }

        private void Update()
        {
            if (!Visible) return;
            if (_pageDiag.gameObject.activeSelf && Time.unscaledTime >= _nextRefresh)
            {
                _diagText.text = SafeDiagnostics();
                _nextRefresh = Time.unscaledTime + 1f;
            }
            if (_statusUntil > 0 && Time.unscaledTime > _statusUntil)
            {
                _status.text = "";
                _statusUntil = 0;
            }
        }
    }
}
