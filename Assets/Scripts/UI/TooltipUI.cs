using UnityEngine;
using UnityEngine.UI;

namespace Protobot.UI {
    [RequireComponent(typeof(Image))]
    public class TooltipUI : MonoBehaviour {
        public enum Direction { Up, Down, Left, Right }

        [SerializeField] private Text toolTipText;
        [SerializeField] private float waitDuration;

        private const float Margin = 4f;
        private const float Gap = 5f;
        private const float MaxWidth = 360f;
        private RectTransform rectTransform;
        private RectTransform parent;
        private RectTransform canvasRect;
        private Image image;
        private readonly Vector3[] corners = new Vector3[4];
        private RectTransform target;
        private Direction side;
        private float showAt;

        private void Awake() {
            rectTransform = (RectTransform)transform;
            parent = (RectTransform)rectTransform.parent;
            image = GetComponent<Image>();
            canvasRect = (RectTransform)GetComponentInParent<Canvas>().rootCanvas.transform;
            image.raycastTarget = false;
            toolTipText.raycastTarget = false;
            toolTipText.supportRichText = false;
            toolTipText.horizontalOverflow = HorizontalWrapMode.Wrap;
            toolTipText.rectTransform.offsetMin = new Vector2(Margin, Margin);
            toolTipText.rectTransform.offsetMax = new Vector2(-Margin, -Margin);
            HideToolTip();
        }

        private void LateUpdate() {
            if (target == null || !target.gameObject.activeInHierarchy) {
                if (image.enabled) HideToolTip();
                return;
            }
            if (Time.unscaledTime < showAt) return;

            var viewport = BoundsInParent(canvasRect);
            viewport = Rect.MinMaxRect(viewport.xMin + Margin, viewport.yMin + Margin,
                viewport.xMax - Margin, viewport.yMax - Margin);
            if (viewport.width <= 2 * Margin || viewport.height <= 2 * Margin) {
                image.enabled = toolTipText.enabled = false;
                return;
            }
            float width = Mathf.Min(MaxWidth, viewport.width, toolTipText.preferredWidth + 2 * Margin);
            rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
            float height = Mathf.Min(viewport.height, toolTipText.preferredHeight + 2 * Margin);
            rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);

            var center = Place(BoundsInParent(target), viewport, new Vector2(width, height), side);
            var offset = Vector2.Scale(rectTransform.pivot - Vector2.one * .5f, new Vector2(width, height));
            rectTransform.localPosition = center + offset;
            image.enabled = toolTipText.enabled = true;
        }

        private Rect BoundsInParent(RectTransform rect) {
            rect.GetWorldCorners(corners);
            var min = (Vector2)parent.InverseTransformPoint(corners[0]);
            var max = min;
            for (int i = 1; i < corners.Length; i++) {
                var point = (Vector2)parent.InverseTransformPoint(corners[i]);
                min = Vector2.Min(min, point);
                max = Vector2.Max(max, point);
            }
            return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        }

        private static Vector2 Place(Rect source, Rect viewport, Vector2 size, Direction side) {
            var half = size * .5f;
            var center = source.center;
            if (side == Direction.Up || side == Direction.Down) {
                bool above = ChooseSide(side == Direction.Up, viewport.yMax - source.yMax,
                    source.yMin - viewport.yMin, size.y);
                center.y = above ? source.yMax + Gap + half.y : source.yMin - Gap - half.y;
            } else {
                bool right = ChooseSide(side == Direction.Right, viewport.xMax - source.xMax,
                    source.xMin - viewport.xMin, size.x);
                center.x = right ? source.xMax + Gap + half.x : source.xMin - Gap - half.x;
            }
            center.x = Mathf.Clamp(center.x, viewport.xMin + half.x, viewport.xMax - half.x);
            center.y = Mathf.Clamp(center.y, viewport.yMin + half.y, viewport.yMax - half.y);
            return center;
        }

        private static bool ChooseSide(bool preferPositive, float positiveRoom, float negativeRoom, float length) {
            float preferred = preferPositive ? positiveRoom : negativeRoom;
            float opposite = preferPositive ? negativeRoom : positiveRoom;
            return preferred >= Gap + length || preferred >= opposite ? preferPositive : !preferPositive;
        }

        public void ShowTooltip(string text, RectTransform source, Direction direction) {
            if (!isActiveAndEnabled || source == null || string.IsNullOrWhiteSpace(text)) return;
            HideToolTip();
            toolTipText.text = text;
            target = source;
            side = direction;
            showAt = Time.unscaledTime + waitDuration;
        }

        public void HideToolTip(RectTransform source) {
            if (target == source) HideToolTip();
        }

        public void HideToolTip() {
            target = null;
            if (image != null) image.enabled = false;
            if (toolTipText != null) toolTipText.enabled = false;
        }

        private void OnDisable() => HideToolTip();
    }
}
