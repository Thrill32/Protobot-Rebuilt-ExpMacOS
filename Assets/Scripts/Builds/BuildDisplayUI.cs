using UnityEngine;
using UnityEngine.EventSystems;
using Protobot.Builds;
using TMPro;

namespace Protobot.UI {
    public class BuildDisplayUI : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler {
        public BuildsManager buildsManager;
        public TMP_Text buildNameText;
        public string buildPath;
        private TooltipUI tooltip;
        private RectTransform row => (RectTransform)transform;

        public void UpdateUI(string path, BuildsManager manager, string label, TooltipUI pathTooltip) {
            buildPath = path;
            buildsManager = manager;
            tooltip = pathTooltip;
            buildNameText.richText = false;
            buildNameText.textWrappingMode = TextWrappingModes.NoWrap;
            buildNameText.overflowMode = TextOverflowModes.Ellipsis;
            buildNameText.text = label;
        }

        public async void LoadBuild() {
            if (buildsManager.IsFileOperationInProgress || NativeFileDialogs.IsOpen) return;
            if (!await buildsManager.OpenPathAsync(buildPath) && this != null)
                InteractionFeedback.Notify("Could not open " + BuildsManager.PathToFileName(buildPath));
        }

        public void OnPointerEnter(PointerEventData eventData) => tooltip?.ShowTooltip(buildPath, row, TooltipUI.Direction.Down);
        public void OnPointerExit(PointerEventData eventData) => tooltip?.HideToolTip(row);
        private void OnDisable() => tooltip?.HideToolTip(row);
    }
}
