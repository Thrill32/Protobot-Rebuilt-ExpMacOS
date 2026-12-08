using UnityEngine;
using UnityEngine.EventSystems;

namespace Protobot.UI {
    [RequireComponent(typeof(RectTransform))]
    public class Tooltip : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler {
        private RectTransform rect;
        [SerializeField] private TooltipUI.Direction dir;
        [SerializeField] private TooltipUI tooltipRef;
        public string text;

        private void Awake() => rect = (RectTransform)transform;

        public void OnPointerEnter(PointerEventData eventData) => tooltipRef?.ShowTooltip(text, rect, dir);

        public void OnPointerExit(PointerEventData eventData) => tooltipRef?.HideToolTip(rect);

        private void OnDisable() => tooltipRef?.HideToolTip(rect);
    }
}
