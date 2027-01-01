// 用 uGUI 在執行期建立聊天室視窗。
// 遊戲出貨時 IMGUI (GUILayout / GUI.Window) 被精簡掉，所以不能用 OnGUI。
// 好處：遊戲的透明視窗是用 EventSystem.RaycastAll 判斷滑鼠是否在 UI 上來決定要不要點穿，
// 因此這個 Canvas 加上 GraphicRaycaster 後，滑鼠移到視窗上就能正常點擊、拖曳、捲動。
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using static BongoCatChatLog.UiKit;

namespace BongoCatChatLog
{
    internal enum BadgeCorner { TopLeft, TopRight, BottomLeft, BottomRight }

    // 未讀徽章跟著主貓（Cat）或固定在畫面角落（Corner）
    internal enum BadgeAnchor { Cat, Corner }

    internal class ChatWindow : MonoBehaviour
    {
        public const int MinFontSize = 10;
        public const int MaxFontSize = 24;

        public Func<string> GetAllText;
        public Action OnClear;
        public Action OnLayoutChanged;          // 拖曳／縮放結束
        public Action<int> OnFontSizeChanged;   // A- / A+
        public Action<float> OnOpacityChanged;  // 透明度滑桿
        public Action OnBadgeClicked;

        // 自動變淡：滑鼠離開視窗 FadeDelay 秒後，整個視窗的透明度降到 FadedAlpha（0 = 關閉）
        public float FadeDelay = 3f;
        public float FadedAlpha = 0.3f;

        // 顯示時是否把視窗拉回畫面內。啟動時先關閉，等畫面大小穩定後才開（遊戲的透明視窗啟動後會改變大小）
        public bool ClampOnShow = true;

        // 自動測試用：強制「滑鼠在／不在視窗上」（null = 依實際滑鼠位置）
        internal bool? HoverOverride;

        private Canvas _canvas;
        private RectTransform _panel;
        private CanvasGroup _group;
        private Image _panelBg;
        private ScrollRect _scroll;
        private RectTransform _content;
        private Text _title;
        private Text _status;
        private Text _autoLabel;
        private Slider _opacitySlider;
        private RectTransform _badge;
        private Text _badgeText;
        private bool _stickToBottom = true;
        private float _statusUntil;
        private float _lastHover;
        private int _fontSize = 14;
        private readonly List<GameObject> _lines = new List<GameObject>();

        public int MaxLines = 1000;

        public bool Visible
        {
            get => _panel != null && _panel.gameObject.activeSelf;
            set
            {
                if (_panel == null) return;
                _panel.gameObject.SetActive(value);
                if (value)
                {
                    if (ClampOnShow) ClampToScreen();
                    _lastHover = Time.unscaledTime;
                    if (_group != null) _group.alpha = 1f;
                }
            }
        }

        // 左上角為原點：x 往右、y 往下（和設定檔 WindowX/WindowY 相同）
        public Vector2 Position => _panel == null ? Vector2.zero : new Vector2(_panel.anchoredPosition.x, -_panel.anchoredPosition.y);
        public Vector2 Size => _panel == null ? Vector2.zero : _panel.sizeDelta;
        public float Opacity => _panelBg == null ? 0.75f : _panelBg.color.a;

        // 整個視窗目前的透明度（自動變淡後會小於 1）
        internal float CurrentAlpha => _group == null ? 1f : _group.alpha;

        internal void SetLastHover(float t) => _lastHover = t;

        public void SetLayout(Vector2 position, Vector2 size)
        {
            if (_panel == null) return;
            _panel.sizeDelta = size;
            _panel.anchoredPosition = new Vector2(position.x, -position.y);
        }

        public int FontSize
        {
            get => _fontSize;
            set
            {
                _fontSize = Mathf.Clamp(value, MinFontSize, MaxFontSize);
                foreach (var go in _lines)
                {
                    var t = go != null ? go.GetComponent<Text>() : null;
                    if (t != null) t.fontSize = _fontSize;
                }
            }
        }

        public void Build(float opacity, Vector2 position, Vector2 size, int fontSize)
        {
            _fontSize = Mathf.Clamp(fontSize, MinFontSize, MaxFontSize);
            EnsureEventSystem();

            _canvas = NewCanvas("ChatLogCanvas", transform, 32000);
            var root = _canvas.transform;

            // 主面板（左上角錨點）
            _panel = NewRect("Panel", root);
            _panel.anchorMin = _panel.anchorMax = new Vector2(0, 1);
            _panel.pivot = new Vector2(0, 1);
            _panel.anchoredPosition = new Vector2(position.x, -position.y);
            _panel.sizeDelta = size;
            _panelBg = _panel.gameObject.AddComponent<Image>();
            _group = _panel.gameObject.AddComponent<CanvasGroup>();

            // 標題列（可拖曳）；右側是 A- / A+ / 透明度滑桿
            var titleBar = NewRect("TitleBar", _panel);
            Stretch(titleBar, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, -24), new Vector2(0, 0));
            titleBar.gameObject.AddComponent<Image>().color = new Color(1, 1, 1, 0.08f);
            var drag = titleBar.gameObject.AddComponent<DragHandle>();
            drag.Target = _panel;
            drag.OnEnd = () => { ClampToScreen(); OnLayoutChanged?.Invoke(); };
            _title = NewText("Title", titleBar, "聊天紀錄", TextAnchor.MiddleLeft);
            Stretch(_title.rectTransform, Vector2.zero, Vector2.one, new Vector2(8, 0), new Vector2(-160, 0));
            _title.raycastTarget = false;
            _title.horizontalOverflow = HorizontalWrapMode.Overflow;

            var titleTools = NewRect("TitleTools", titleBar);
            Stretch(titleTools, new Vector2(1, 0), new Vector2(1, 1), new Vector2(-156, 2), new Vector2(-4, -2));
            var th = titleTools.gameObject.AddComponent<HorizontalLayoutGroup>();
            th.spacing = 4; th.childControlWidth = true; th.childControlHeight = true;
            th.childForceExpandWidth = false; th.childForceExpandHeight = true;
            th.childAlignment = TextAnchor.MiddleRight;
            NewButton(titleTools, "A-", 26, () => ChangeFontSize(-1), 12);
            NewButton(titleTools, "A+", 26, () => ChangeFontSize(+1), 12);
            _opacitySlider = NewSlider(titleTools, 88, 0.1f, 1f, opacity, v =>
            {
                SetOpacity(v);
                OnOpacityChanged?.Invoke(v);
            });

            // 工具列
            var toolbar = NewRect("Toolbar", _panel);
            Stretch(toolbar, new Vector2(0, 1), new Vector2(1, 1), new Vector2(4, -50), new Vector2(-4, -26));
            var h = toolbar.gameObject.AddComponent<HorizontalLayoutGroup>();
            h.spacing = 4; h.childControlWidth = true; h.childControlHeight = true;
            h.childForceExpandWidth = false; h.childForceExpandHeight = true;
            NewButton(toolbar, "複製全部", 72, () =>
            {
                GUIUtility.systemCopyBuffer = GetAllText?.Invoke() ?? "";
                ShowStatus("已複製全部");
            });
            NewButton(toolbar, "清空", 48, () => { OnClear?.Invoke(); ClearLines(); ShowStatus("已清空"); });
            _autoLabel = NewButton(toolbar, "", 96, () => SetStick(!_stickToBottom));
            _status = NewText("Status", toolbar, "", TextAnchor.MiddleRight);
            _status.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1;
            _status.raycastTarget = false;
            UpdateAutoLabel();

            // 捲動區
            var scrollGo = NewRect("Scroll", _panel);
            Stretch(scrollGo, Vector2.zero, Vector2.one, new Vector2(4, 4), new Vector2(-16, -54));
            scrollGo.gameObject.AddComponent<Image>().color = new Color(0, 0, 0, 0.15f);
            scrollGo.gameObject.AddComponent<RectMask2D>();
            _scroll = scrollGo.gameObject.AddComponent<ScrollRect>();
            _scroll.horizontal = false;
            _scroll.movementType = ScrollRect.MovementType.Clamped;
            _scroll.scrollSensitivity = 24;
            _scroll.viewport = scrollGo;

            _content = NewRect("Content", scrollGo);
            _content.anchorMin = new Vector2(0, 1); _content.anchorMax = new Vector2(1, 1);
            _content.pivot = new Vector2(0.5f, 1);
            _content.sizeDelta = Vector2.zero;
            var v = _content.gameObject.AddComponent<VerticalLayoutGroup>();
            v.padding = new RectOffset(4, 4, 2, 2); v.spacing = 2;
            v.childControlWidth = true; v.childControlHeight = true;
            v.childForceExpandWidth = true; v.childForceExpandHeight = false;
            _content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            _scroll.content = _content;

            // 垂直捲軸
            var bar = NewRect("Scrollbar", _panel);
            Stretch(bar, new Vector2(1, 0), new Vector2(1, 1), new Vector2(-14, 4), new Vector2(-4, -54));
            bar.gameObject.AddComponent<Image>().color = new Color(1, 1, 1, 0.08f);
            var sb = bar.gameObject.AddComponent<Scrollbar>();
            sb.direction = Scrollbar.Direction.BottomToTop;
            var area = NewRect("Area", bar);
            Stretch(area, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            var handle = NewRect("Handle", area);
            Stretch(handle, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            var hImg = handle.gameObject.AddComponent<Image>();
            hImg.color = new Color(1, 1, 1, 0.35f);
            sb.handleRect = handle; sb.targetGraphic = hImg;
            _scroll.verticalScrollbar = sb;
            _scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.Permanent;
            _scroll.onValueChanged.AddListener(OnScrolled);

            // 右下角調整大小
            var grip = NewRect("Resize", _panel);
            grip.anchorMin = grip.anchorMax = new Vector2(1, 0);
            grip.pivot = new Vector2(1, 0);
            grip.sizeDelta = new Vector2(14, 14);
            grip.anchoredPosition = Vector2.zero;
            grip.gameObject.AddComponent<Image>().color = new Color(1, 1, 1, 0.4f);
            var resize = grip.gameObject.AddComponent<ResizeHandle>();
            resize.Target = _panel;
            resize.OnEnd = () => { ClampToScreen(); OnLayoutChanged?.Invoke(); };

            BuildBadge(root);
            SetOpacity(opacity);
            Visible = false;
        }

        // ---------- 未讀徽章 ----------

        private void BuildBadge(Transform root)
        {
            _badge = NewRect("UnreadBadge", root);
            _badge.sizeDelta = new Vector2(64, 28);
            var img = _badge.gameObject.AddComponent<Image>();
            img.color = new Color(0.08f, 0.08f, 0.1f, 0.85f);
            var btn = _badge.gameObject.AddComponent<Button>();
            btn.targetGraphic = img;
            btn.onClick.AddListener(() => OnBadgeClicked?.Invoke());
            _badgeText = NewText("Label", _badge, "", TextAnchor.MiddleCenter, 15);
            Stretch(_badgeText.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            _badgeText.raycastTarget = false;
            _badge.gameObject.SetActive(false);
        }

        public bool BadgeVisible => _badge != null && _badge.gameObject.activeSelf;

        // 徽章目前的螢幕位置（左下角，像素），給診斷頁用
        public Vector2 BadgeScreenPosition
        {
            get
            {
                if (_badge == null) return Vector2.zero;
                var c = new Vector3[4];
                _badge.GetWorldCorners(c);
                return new Vector2(c[0].x, c[0].y);
            }
        }

        public void PlaceBadge(BadgeCorner corner, Vector2 offset)
        {
            if (_badge == null) return;
            bool right = corner == BadgeCorner.TopRight || corner == BadgeCorner.BottomRight;
            bool top = corner == BadgeCorner.TopLeft || corner == BadgeCorner.TopRight;
            var a = new Vector2(right ? 1 : 0, top ? 1 : 0);
            _badge.anchorMin = _badge.anchorMax = _badge.pivot = a;
            _badge.anchoredPosition = new Vector2(right ? -offset.x : offset.x, top ? -offset.y : offset.y);
        }

        // 把徽章的左下角放在螢幕座標 p（原點在左下），並保持整個徽章在畫面內
        public void PlaceBadgeAtScreen(Vector2 p)
        {
            if (_badge == null) return;
            _badge.anchorMin = _badge.anchorMax = _badge.pivot = Vector2.zero;
            var size = _badge.sizeDelta;
            p.x = Mathf.Clamp(p.x, 0, Mathf.Max(0, Screen.width - size.x));
            p.y = Mathf.Clamp(p.y, 0, Mathf.Max(0, Screen.height - size.y));
            _badge.anchoredPosition = p;
        }

        public void SetUnread(int count)
        {
            if (_badge == null) return;
            if (count <= 0) { _badge.gameObject.SetActive(false); return; }
            // uGUI 的字型 fallback 沒辦法顯示 emoji，只用一般字元
            _badgeText.text = "未讀 " + (count > 999 ? "999+" : count.ToString());
            _badge.sizeDelta = new Vector2(Mathf.Max(48, _badgeText.preferredWidth + 18), 28);
            _badge.gameObject.SetActive(true);
        }

        // ---------- 外觀 ----------

        public void SetOpacity(float a)
        {
            if (_panelBg != null) _panelBg.color = new Color(0.08f, 0.08f, 0.1f, a);
            if (_opacitySlider != null && Mathf.Abs(_opacitySlider.value - a) > 0.001f) _opacitySlider.SetValueWithoutNotify(a);
        }

        public void SetTitle(string s)
        {
            if (_title != null) _title.text = s;
        }

        // A- / A+ 按鈕（自動測試也走這條路）
        public void ChangeFontSize(int delta)
        {
            int before = _fontSize;
            FontSize = _fontSize + delta;
            if (_fontSize != before) OnFontSizeChanged?.Invoke(_fontSize);
            ShowStatus($"字體 {_fontSize}");
        }

        // 視窗超出目前畫面時拉回來（換螢幕、解析度改變後重新開啟時）
        public void ClampToScreen()
        {
            if (_panel == null) return;
            float sw = Mathf.Max(1, Screen.width), sh = Mathf.Max(1, Screen.height);
            var size = _panel.sizeDelta;
            size = new Vector2(Mathf.Min(size.x, sw), Mathf.Min(size.y, sh));
            _panel.sizeDelta = size;
            var p = Position;
            p.x = Mathf.Clamp(p.x, 0, sw - size.x);
            p.y = Mathf.Clamp(p.y, 0, sh - size.y);
            _panel.anchoredPosition = new Vector2(p.x, -p.y);
        }

        // ---------- 訊息列 ----------

        // richText 給畫面顯示（名字上色，內容已跳脫）；plainText 給點擊複製
        public GameObject AddLine(string richText, string plainText)
        {
            if (_content == null) return null;
            var t = NewText("Line", _content, richText, TextAnchor.UpperLeft, _fontSize);
            t.supportRichText = true;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            // 點一下單則訊息就複製（純文字）
            var btn = t.gameObject.AddComponent<Button>();
            btn.transition = Selectable.Transition.None;
            SetCopyText(btn, plainText);

            _lines.Add(t.gameObject);
            if (MaxLines > 0 && _lines.Count > MaxLines)
            {
                int extra = _lines.Count - MaxLines;
                for (int i = 0; i < extra; i++) Destroy(_lines[i]);
                _lines.RemoveRange(0, extra);
            }
            return t.gameObject;
        }

        private void SetCopyText(Button btn, string plainText)
        {
            btn.onClick.RemoveAllListeners();
            btn.onClick.AddListener(() => { GUIUtility.systemCopyBuffer = plainText; ShowStatus("已複製這則"); });
        }

        // 更新既有的一行（重複訊息的起訖時間和次數）
        public void UpdateLine(GameObject go, string richText, string plainText)
        {
            go.GetComponent<Text>().text = richText;
            SetCopyText(go.GetComponent<Button>(), plainText);
        }

        // 移除指定的一行（自動測試結束後清掉測試訊息）
        public void RemoveLine(GameObject go)
        {
            if (go == null) return;
            _lines.Remove(go);
            go.SetActive(false);
            Destroy(go);
        }

        // 移除最後一行（用來把連續的「加入房間」合併成最後一筆）
        public void RemoveLastLine()
        {
            if (_lines.Count == 0) return;
            int last = _lines.Count - 1;
            var go = _lines[last];
            _lines.RemoveAt(last);
            // Destroy 會延到影格結束，先移出版面，避免同一影格內和新的一行同時參與排版
            go.SetActive(false);
            Destroy(go);
        }

        public void ClearLines()
        {
            foreach (var go in _lines) Destroy(go);
            _lines.Clear();
        }

        public int LineCount => _lines.Count;

        private void LateUpdate()
        {
            if (!Visible) return;

            bool hover = HoverOverride ?? RectTransformUtility.RectangleContainsScreenPoint(_panel, Input.mousePosition, null);

            // 滑鼠滾輪往上（且游標在面板上）→ 暫停自動跟隨
            if (Input.mouseScrollDelta.y > 0 && hover) SetStick(false);

            if (_stickToBottom) _scroll.verticalNormalizedPosition = 0f;

            // 自動變淡：滑鼠在視窗上就重新計時（拖曳、縮放時滑鼠也在視窗上）
            if (hover) _lastHover = Time.unscaledTime;
            if (_group != null)
            {
                bool faded = FadeDelay > 0 && !hover && Time.unscaledTime - _lastHover > FadeDelay;
                _group.alpha = faded ? Mathf.Clamp01(FadedAlpha) : 1f;
            }

            if (_status != null && _statusUntil > 0 && Time.unscaledTime > _statusUntil)
            {
                _status.text = "";
                _statusUntil = 0;
            }
        }

        private void OnScrolled(Vector2 pos)
        {
            // 用捲軸或拖曳往上 → 暫停；捲回最底 → 恢復
            if (Input.GetMouseButton(0) && pos.y > 0.01f) SetStick(false);
            else if (!_stickToBottom && pos.y <= 0.001f) SetStick(true);
        }

        private void SetStick(bool v)
        {
            if (_stickToBottom == v) return;
            _stickToBottom = v;
            UpdateAutoLabel();
        }

        private void UpdateAutoLabel()
        {
            if (_autoLabel != null) _autoLabel.text = _stickToBottom ? "自動捲動：開" : "自動捲動：關";
        }

        public void ShowStatus(string s)
        {
            if (_status == null) return;
            _status.text = s;
            _statusUntil = Time.unscaledTime + 1.5f;
        }
    }
}
