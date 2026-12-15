// 用 uGUI 在執行期建立聊天室視窗。
// 遊戲出貨時 IMGUI (GUILayout / GUI.Window) 被精簡掉，所以不能用 OnGUI。
// 好處：遊戲的透明視窗是用 EventSystem.RaycastAll 判斷滑鼠是否在 UI 上來決定要不要點穿，
// 因此這個 Canvas 加上 GraphicRaycaster 後，滑鼠移到視窗上就能正常點擊、拖曳、捲動。
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace BongoCatChatLog
{
    internal class ChatWindow : MonoBehaviour
    {
        public Func<string> GetAllText;
        public Action OnClear;

        private Canvas _canvas;
        private RectTransform _panel;
        private Image _panelBg;
        private ScrollRect _scroll;
        private RectTransform _content;
        private Text _title;
        private Text _status;
        private Text _autoLabel;
        private Font _font;
        private bool _stickToBottom = true;
        private float _statusUntil;
        private int _count;
        private readonly List<GameObject> _lines = new List<GameObject>();

        public int MaxLines = 1000;
        public int FontSize = 14;

        public bool Visible
        {
            get => _canvas != null && _canvas.gameObject.activeSelf;
            set { if (_canvas != null) _canvas.gameObject.SetActive(value); }
        }

        public void Build(float opacity, Vector2 position, Vector2 size)
        {
            _font = CreateFont();
            EnsureEventSystem();

            var canvasGo = new GameObject("ChatLogCanvas", typeof(RectTransform));
            canvasGo.transform.SetParent(transform, false);
            _canvas = canvasGo.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 32000;
            var scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
            canvasGo.AddComponent<GraphicRaycaster>();

            // 主面板（左上角錨點）
            _panel = NewRect("Panel", canvasGo.transform);
            _panel.anchorMin = _panel.anchorMax = new Vector2(0, 1);
            _panel.pivot = new Vector2(0, 1);
            _panel.anchoredPosition = new Vector2(position.x, -position.y);
            _panel.sizeDelta = size;
            _panelBg = _panel.gameObject.AddComponent<Image>();
            SetOpacity(opacity);

            // 標題列（可拖曳）
            var titleBar = NewRect("TitleBar", _panel);
            Stretch(titleBar, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, -24), new Vector2(0, 0));
            titleBar.gameObject.AddComponent<Image>().color = new Color(1, 1, 1, 0.08f);
            titleBar.gameObject.AddComponent<DragHandle>().Target = _panel;
            _title = NewText("Title", titleBar, "聊天紀錄", TextAnchor.MiddleLeft);
            Stretch(_title.rectTransform, Vector2.zero, Vector2.one, new Vector2(8, 0), new Vector2(-8, 0));
            _title.raycastTarget = false;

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
            grip.gameObject.AddComponent<ResizeHandle>().Target = _panel;

            Visible = false;
        }

        public void SetOpacity(float a)
        {
            if (_panelBg != null) _panelBg.color = new Color(0.08f, 0.08f, 0.1f, a);
        }

        public void SetTitle(string s)
        {
            if (_title != null) _title.text = s;
        }

        public void AddLine(string text)
        {
            if (_content == null) return;
            var t = NewText("Line", _content, text, TextAnchor.UpperLeft);
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            // 點一下單則訊息就複製
            var btn = t.gameObject.AddComponent<Button>();
            btn.transition = Selectable.Transition.None;
            string copy = text;
            btn.onClick.AddListener(() => { GUIUtility.systemCopyBuffer = copy; ShowStatus("已複製這則"); });

            _lines.Add(t.gameObject);
            if (MaxLines > 0 && _lines.Count > MaxLines)
            {
                int extra = _lines.Count - MaxLines;
                for (int i = 0; i < extra; i++) Destroy(_lines[i]);
                _lines.RemoveRange(0, extra);
            }
            _count++;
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

        private void LateUpdate()
        {
            if (!Visible) return;

            // 滑鼠滾輪往上（且游標在面板上）→ 暫停自動跟隨
            if (Input.mouseScrollDelta.y > 0 && RectTransformUtility.RectangleContainsScreenPoint(_panel, Input.mousePosition, null))
                SetStick(false);

            if (_stickToBottom) _scroll.verticalNormalizedPosition = 0f;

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

        private void ShowStatus(string s)
        {
            if (_status == null) return;
            _status.text = s;
            _statusUntil = Time.unscaledTime + 1.5f;
        }

        // ---------- 建構小工具 ----------

        private static Font CreateFont()
        {
            try
            {
                return Font.CreateDynamicFontFromOSFont(new[] { "Microsoft JhengHei UI", "Microsoft JhengHei", "Microsoft YaHei UI", "PingFang TC", "Noto Sans CJK TC", "Arial" }, 14);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"建立字型失敗: {e.Message}");
                return null;
            }
        }

        private static void EnsureEventSystem()
        {
            if (EventSystem.current != null) return;
            var go = new GameObject("ChatLogEventSystem", typeof(EventSystem), typeof(StandaloneInputModule));
            DontDestroyOnLoad(go);
        }

        private static RectTransform NewRect(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            return (RectTransform)go.transform;
        }

        private static void Stretch(RectTransform rt, Vector2 aMin, Vector2 aMax, Vector2 offMin, Vector2 offMax)
        {
            // 遊戲把 offsetMin/offsetMax 的 setter 精簡掉了，改用 sizeDelta + anchoredPosition 換算
            rt.anchorMin = aMin; rt.anchorMax = aMax;
            var size = offMax - offMin;
            rt.sizeDelta = size;
            rt.anchoredPosition = offMin + Vector2.Scale(size, rt.pivot);
        }

        private Text NewText(string name, Transform parent, string s, TextAnchor anchor)
        {
            var rt = NewRect(name, parent);
            var t = rt.gameObject.AddComponent<Text>();
            t.font = _font;
            t.fontSize = FontSize;
            t.color = Color.white;
            t.alignment = anchor;
            t.text = s;
            t.supportRichText = false;
            return t;
        }

        private Text NewButton(Transform parent, string label, float width, Action onClick)
        {
            var rt = NewRect("Button", parent);
            var img = rt.gameObject.AddComponent<Image>();
            img.color = new Color(1, 1, 1, 0.15f);
            var b = rt.gameObject.AddComponent<Button>();
            b.targetGraphic = img;
            b.onClick.AddListener(() => onClick());
            var le = rt.gameObject.AddComponent<LayoutElement>();
            le.preferredWidth = width; le.minWidth = width;
            var t = NewText("Label", rt, label, TextAnchor.MiddleCenter);
            Stretch(t.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            t.raycastTarget = false;
            return t;
        }
    }

    internal class DragHandle : MonoBehaviour, IDragHandler
    {
        public RectTransform Target;
        public void OnDrag(PointerEventData e)
        {
            if (Target != null) Target.anchoredPosition += e.delta;
        }
    }

    internal class ResizeHandle : MonoBehaviour, IDragHandler
    {
        public RectTransform Target;
        public void OnDrag(PointerEventData e)
        {
            if (Target == null) return;
            var s = Target.sizeDelta + new Vector2(e.delta.x, -e.delta.y);
            Target.sizeDelta = new Vector2(Mathf.Max(260, s.x), Mathf.Max(160, s.y));
        }
    }
}
