// uGUI 建構小工具（聊天室視窗和 Debug 面板共用）。
// 遊戲把 IMGUI 精簡掉了，所以所有 UI 都在執行期用 uGUI 元件組出來。
using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace BongoCatChatLog
{
    internal static class UiKit
    {
        private static Font _font;

        public static Font Font
        {
            get
            {
                if (_font != null) return _font;
                try
                {
                    // 後面的 Segoe UI Emoji / Symbol 當作 fallback，讓 💬 之類的符號有字形可用
                    _font = Font.CreateDynamicFontFromOSFont(new[]
                    {
                        "Microsoft JhengHei UI", "Microsoft JhengHei", "Microsoft YaHei UI", "PingFang TC",
                        "Noto Sans CJK TC", "Segoe UI", "Segoe UI Emoji", "Segoe UI Symbol", "Arial",
                    }, 14);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"建立字型失敗: {e.Message}");
                }
                return _font;
            }
        }

        public static void EnsureEventSystem()
        {
            if (EventSystem.current != null) return;
            var go = new GameObject("ChatLogEventSystem", typeof(EventSystem), typeof(StandaloneInputModule));
            UnityEngine.Object.DontDestroyOnLoad(go);
        }

        public static Canvas NewCanvas(string name, Transform parent, int sortingOrder)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = sortingOrder;
            go.AddComponent<CanvasScaler>().uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
            go.AddComponent<GraphicRaycaster>();
            return canvas;
        }

        public static RectTransform NewRect(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            return (RectTransform)go.transform;
        }

        public static void Stretch(RectTransform rt, Vector2 aMin, Vector2 aMax, Vector2 offMin, Vector2 offMax)
        {
            // 遊戲把 offsetMin/offsetMax 的 setter 精簡掉了，改用 sizeDelta + anchoredPosition 換算
            rt.anchorMin = aMin; rt.anchorMax = aMax;
            var size = offMax - offMin;
            rt.sizeDelta = size;
            rt.anchoredPosition = offMin + Vector2.Scale(size, rt.pivot);
        }

        public static Text NewText(string name, Transform parent, string s, TextAnchor anchor, int fontSize = 14)
        {
            var rt = NewRect(name, parent);
            var t = rt.gameObject.AddComponent<Text>();
            t.font = Font;
            t.fontSize = fontSize;
            t.color = Color.white;
            t.alignment = anchor;
            t.text = s;
            t.supportRichText = false;
            return t;
        }

        public static Text NewButton(Transform parent, string label, float width, Action onClick, int fontSize = 14)
        {
            var rt = NewRect("Button", parent);
            var img = rt.gameObject.AddComponent<Image>();
            img.color = new Color(1, 1, 1, 0.15f);
            var b = rt.gameObject.AddComponent<Button>();
            b.targetGraphic = img;
            b.onClick.AddListener(() => onClick());
            var le = rt.gameObject.AddComponent<LayoutElement>();
            le.preferredWidth = width; le.minWidth = width;
            var t = NewText("Label", rt, label, TextAnchor.MiddleCenter, fontSize);
            Stretch(t.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            t.raycastTarget = false;
            return t;
        }

        public static Slider NewSlider(Transform parent, float width, float min, float max, float value, Action<float> onChange)
        {
            var rt = NewRect("Slider", parent);
            var le = rt.gameObject.AddComponent<LayoutElement>();
            le.preferredWidth = width; le.minWidth = width;

            var bg = NewRect("Background", rt);
            Stretch(bg, new Vector2(0, 0.5f), new Vector2(1, 0.5f), new Vector2(0, -3), new Vector2(0, 3));
            bg.gameObject.AddComponent<Image>().color = new Color(1, 1, 1, 0.2f);

            var fillArea = NewRect("Fill Area", rt);
            Stretch(fillArea, new Vector2(0, 0.5f), new Vector2(1, 0.5f), new Vector2(0, -3), new Vector2(0, 3));
            var fill = NewRect("Fill", fillArea);
            Stretch(fill, Vector2.zero, new Vector2(0, 1), Vector2.zero, Vector2.zero);
            fill.gameObject.AddComponent<Image>().color = new Color(1, 1, 1, 0.45f);

            var handleArea = NewRect("Handle Slide Area", rt);
            Stretch(handleArea, Vector2.zero, Vector2.one, new Vector2(5, 0), new Vector2(-5, 0));
            var handle = NewRect("Handle", handleArea);
            handle.anchorMin = new Vector2(0, 0); handle.anchorMax = new Vector2(0, 1);
            handle.sizeDelta = new Vector2(10, 0);
            var hImg = handle.gameObject.AddComponent<Image>();
            hImg.color = new Color(1, 1, 1, 0.85f);

            var s = rt.gameObject.AddComponent<Slider>();
            s.fillRect = fill;
            s.handleRect = handle;
            s.targetGraphic = hImg;
            s.direction = Slider.Direction.LeftToRight;
            s.minValue = min; s.maxValue = max;
            s.SetValueWithoutNotify(value);
            s.onValueChanged.AddListener(v => onChange(v));
            return s;
        }
    }

    internal class DragHandle : MonoBehaviour, IDragHandler, IEndDragHandler
    {
        public RectTransform Target;
        public Action OnEnd;
        public void OnDrag(PointerEventData e)
        {
            if (Target != null) Target.anchoredPosition += e.delta;
        }
        public void OnEndDrag(PointerEventData e) => OnEnd?.Invoke();
    }

    internal class ResizeHandle : MonoBehaviour, IDragHandler, IEndDragHandler
    {
        public RectTransform Target;
        public Vector2 MinSize = new Vector2(260, 160);
        public Action OnEnd;
        public void OnDrag(PointerEventData e)
        {
            if (Target == null) return;
            var s = Target.sizeDelta + new Vector2(e.delta.x, -e.delta.y);
            Target.sizeDelta = new Vector2(Mathf.Max(MinSize.x, s.x), Mathf.Max(MinSize.y, s.y));
        }
        public void OnEndDrag(PointerEventData e) => OnEnd?.Invoke();
    }
}
