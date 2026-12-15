// Debug 面板（Ctrl+F10，[Debug] Enabled = true 時才有）：第一頁產生假訊息，第二頁顯示診斷資訊。
// 假訊息只在本機產生，走插件內部的 Append 流程，不會呼叫遊戲的 Bus 或 SendSpeech。
using System;
using UnityEngine;
using UnityEngine.UI;
using static BongoCatChatLog.UiKit;

namespace BongoCatChatLog
{
    internal class DebugPanel : MonoBehaviour
    {
        public Action FakeOther, FakeOwn, FakeStress, FakeJoins;
        public Func<string> GetDiagnostics;

        private Canvas _canvas;
        private RectTransform _panel;
        private RectTransform _pageFake, _pageDiag;
        private Text _diagText, _status;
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
            _panel.sizeDelta = new Vector2(420, 380);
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
            NewButton(tabs, "假訊息", 80, () => ShowPage(false), 13);
            NewButton(tabs, "診斷", 80, () => ShowPage(true), 13);
            _status = NewText("Status", tabs, "", TextAnchor.MiddleRight, 12);
            _status.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1;
            _status.raycastTarget = false;

            // 第一頁：假訊息
            _pageFake = NewRect("PageFake", _panel);
            Stretch(_pageFake, Vector2.zero, Vector2.one, new Vector2(8, 8), new Vector2(-8, -56));
            var v = _pageFake.gameObject.AddComponent<VerticalLayoutGroup>();
            v.spacing = 6; v.childControlWidth = true; v.childControlHeight = true;
            v.childForceExpandWidth = true; v.childForceExpandHeight = false;
            AddRowButton(_pageFake, "+1 則別人的訊息", () => FakeOther?.Invoke());
            AddRowButton(_pageFake, "+1 則自己的訊息", () => FakeOwn?.Invoke());
            AddRowButton(_pageFake, "+20 則壓力測試", () => FakeStress?.Invoke());
            AddRowButton(_pageFake, "+加入房間 ×3（測試合併）", () => FakeJoins?.Invoke());
            var note = NewText("Note", _pageFake,
                "假訊息只存在本機，名稱前面有 [TEST]，不會送到網路上。\n壓力測試包含很長的訊息、emoji 和 <b>標記</b> 字串（應該原樣顯示）。",
                TextAnchor.UpperLeft, 12);
            note.color = new Color(1, 1, 1, 0.7f);
            note.horizontalOverflow = HorizontalWrapMode.Wrap;
            note.raycastTarget = false;

            // 第二頁：診斷
            _pageDiag = NewRect("PageDiag", _panel);
            Stretch(_pageDiag, Vector2.zero, Vector2.one, new Vector2(8, 8), new Vector2(-8, -56));
            var copyRow = NewRect("CopyRow", _pageDiag);
            Stretch(copyRow, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, -24), Vector2.zero);
            var ch = copyRow.gameObject.AddComponent<HorizontalLayoutGroup>();
            ch.childControlWidth = true; ch.childControlHeight = true;
            ch.childForceExpandWidth = false; ch.childForceExpandHeight = true;
            NewButton(copyRow, "複製診斷資訊", 120, () =>
            {
                GUIUtility.systemCopyBuffer = SafeDiagnostics();
                ShowStatus("已複製診斷資訊");
            }, 13);
            _diagText = NewText("Diag", _pageDiag, "", TextAnchor.UpperLeft, 12);
            Stretch(_diagText.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, new Vector2(0, -30));
            _diagText.horizontalOverflow = HorizontalWrapMode.Wrap;
            _diagText.verticalOverflow = VerticalWrapMode.Truncate;
            _diagText.raycastTarget = false;

            ShowPage(false);
            Visible = false;
        }

        private static void AddRowButton(Transform parent, string label, Action onClick)
        {
            var t = NewButton(parent, label, 0, onClick, 14);
            var le = t.transform.parent.GetComponent<LayoutElement>();
            le.minWidth = 0; le.preferredWidth = -1; le.preferredHeight = 30; le.minHeight = 30;
        }

        private void ShowPage(bool diag)
        {
            _pageFake.gameObject.SetActive(!diag);
            _pageDiag.gameObject.SetActive(diag);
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
