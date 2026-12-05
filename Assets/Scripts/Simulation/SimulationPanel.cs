using System;
using System.Collections.Generic;
using System.Linq;
using Protobot.Tools;
using UnityEngine;
using UnityEngine.UI;

namespace Protobot.Simulation {
    /// <summary>Small runtime canvas; all controls participate in normal UI pointer arbitration.</summary>
    internal sealed class SimulationPanel : IDisposable {
        private readonly SimulationTool tool;
        private readonly GameObject canvasObject;
        private readonly CanvasGroup inputGroup;
        private readonly RectTransform panel, controls, content;
        private readonly RectTransform interferenceMarker;
        private readonly Text interferenceLabel;
        private readonly Text status, help, clock, playLabel, speedLabel, pawlLabel;
        private readonly Slider timeline, speed;
        private readonly Button play, reset, commit, ropeRoute, pawl, clutch, clearance, direction;
        private readonly List<(MechanismSimulation.Track track, Text text, RectTransform marker)> rows = new();
        private bool updating;
        private readonly Button jointsButton;
        internal JointPanel Joints { get; }
        private readonly Button inputButton;
        internal SimulationInputPanel InputPositions { get; }
        internal RopeMaterialPanel RopeMaterial { get; }
        private readonly Button ropeMaterialButton, dynamicsButton;
        internal DynamicsPanel Dynamics { get; }
        private readonly Color accent = new(.18f, .67f, 1f, 1);
        public bool ContainsPointer => canvasObject != null && canvasObject.activeSelf && RectTransformUtility.RectangleContainsScreenPoint(panel, MouseInput.Position);

        public SimulationPanel(SimulationTool tool) {
            this.tool = tool;
            canvasObject = new GameObject("Simulation Controls", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            var canvas = canvasObject.GetComponent<Canvas>();
            inputGroup = canvasObject.AddComponent<CanvasGroup>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 110;
            var scaler = canvasObject.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1600, 900);
            scaler.matchWidthOrHeight = .5f;
            panel = Rect("Simulation Panel", canvasObject.transform, new Vector2(.5f, 0), new Vector2(.5f, 0), new Vector2(0, 64), new Vector2(730, 70));
            Background(panel, new Color(.055f, .065f, .08f, .97f));
            status = Label(panel, "Status", "", 14, new Vector2(14, -8), new Vector2(-28, 24));
            help = Label(panel, "Help", "", 12, new Vector2(14, -33), new Vector2(-28, 22));
            help.horizontalOverflow = HorizontalWrapMode.Wrap;
            ropeRoute = Button(panel, "Rope Route", "Rope route…", -128, -33, 114, tool.EditRopeRoute);
            jointsButton = Button(panel, "Edit Joints", "Joints…", -220, -33, 84, tool.ToggleJoints);
            var jointsRect = (RectTransform)jointsButton.transform;
            jointsRect.anchorMin = jointsRect.anchorMax = Vector2.one;
            jointsRect.anchoredPosition = new Vector2(-220, -33);
            Joints = new JointPanel(tool, panel);
            InputPositions = new SimulationInputPanel(tool, panel);
            RopeMaterial = new RopeMaterialPanel(tool, panel);
            Dynamics = new DynamicsPanel(tool, panel);
            dynamicsButton = Button(panel, "Kinematics or Dynamics", "Dynamics…", -400, -33, 84, tool.ToggleDynamicsPanel);
            var dynamicsRect = (RectTransform)dynamicsButton.transform;
            dynamicsRect.anchorMin = dynamicsRect.anchorMax = Vector2.one;
            dynamicsRect.anchoredPosition = new Vector2(-400, -33);
            inputButton = Button(panel, "Additional Inputs", "Inputs…", -310, -33, 84, tool.ToggleInputPositions);
            var inputRect = (RectTransform)inputButton.transform;
            inputRect.anchorMin = inputRect.anchorMax = Vector2.one;
            inputRect.anchoredPosition = new Vector2(-310, -33);
            var ropeRect = (RectTransform)ropeRoute.transform;
            ropeRect.anchorMin = ropeRect.anchorMax = Vector2.one;
            ropeRect.anchoredPosition = new Vector2(-128, -33);
            pawl = Button(panel, "Winch Pawl", "Pawl engaged", -438, -33, 122, tool.TogglePawl);
            var pawlRect = (RectTransform)pawl.transform;
            pawlRect.anchorMin = pawlRect.anchorMax = Vector2.one;
            pawlRect.anchoredPosition = new Vector2(-438, -33);
            pawlLabel = pawl.GetComponentInChildren<Text>();
            clutch = Button(panel, "Clutch", "Engage clutch", -348, -33, 122, tool.ToggleClutch);
            var clutchRect = (RectTransform)clutch.transform;
            clutchRect.anchorMin = clutchRect.anchorMax = Vector2.one;
            clutchRect.anchoredPosition = new Vector2(-348, -33);
            controls = Rect("Animation", panel, new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, -62), new Vector2(730, 210));
            play = Button(controls, "Play Pause", "Play", 14, 0, 66, tool.TogglePlayback);
            playLabel = play.GetComponentInChildren<Text>();
            reset = Button(controls, "Reset", "Reset", 86, 0, 64, tool.ResetMotion);
            commit = Button(controls, "Set Pose", "Set pose", 156, 0, 78, tool.Commit);
            Button(controls, "Revert", "Revert", 240, 0, 68, tool.Cancel);
            direction = Button(controls, "Playback Direction", "Forward", 314, 0, 82, tool.TogglePlaybackDirection);
            speedLabel = Label(controls, "Speed Label", "1×", 13, new Vector2(404, 0), new Vector2(47, 28), false);
            speed = Slider(controls, "Speed", new Vector2(451, -9), new Vector2(79, 12), .1f, 4);
            speed.onValueChanged.AddListener(value => { if (!updating) tool.SetSpeed(value); });
            Button(controls, "Chain Route", "Chain route…", 550, 0, 156, tool.EditChainRoute);
            clock = Label(controls, "Clock", "", 12, new Vector2(14, -34), new Vector2(-202, 24));
            ropeMaterialButton = Button(controls, "Rope Material Settings", "Rope material…", 406, -33, 136, tool.ToggleRopeMaterial);
            clearance = Button(controls, "Check Interference", "Check interference", 548, -33, 158, tool.ToggleInterference);
            timeline = Slider(controls, "Timeline", new Vector2(14, -66), new Vector2(700, 10), 0, 1);
            timeline.onValueChanged.AddListener(value => {
                var model = tool.Current;
                if (!updating && model != null) tool.Seek(model.TimelineStart + value * (model.TimelineEnd - model.TimelineStart));
            });

            var viewport = Rect("Tracks", controls, Vector2.up, Vector2.up, new Vector2(14, -86), new Vector2(700, 112));
            Background(viewport, new Color(0, 0, 0, .08f));
            viewport.gameObject.AddComponent<RectMask2D>();
            content = Rect("Track Content", viewport, Vector2.up, Vector2.up, Vector2.zero, new Vector2(700, 0));
            var scroll = viewport.gameObject.AddComponent<ScrollRect>();
            scroll.viewport = viewport; scroll.content = content; scroll.horizontal = false; scroll.movementType = ScrollRect.MovementType.Clamped;

            var center = new Vector2(.5f, .5f);
            interferenceMarker = Rect("Interference Marker", canvasObject.transform, center, center, Vector2.zero, Vector2.zero);
            var markerColor = new Color(1f, .43f, .23f);
            void Tick(Vector2 position, Vector2 size) {
                var image = Background(Rect("Reticle", interferenceMarker, center, center, position, size), markerColor);
                image.raycastTarget = false;
                image.gameObject.AddComponent<Outline>().effectDistance = new Vector2(1, -1);
            }
            Tick(new Vector2(-9, 0), new Vector2(8, 2));
            Tick(new Vector2(9, 0), new Vector2(8, 2));
            Tick(new Vector2(0, -9), new Vector2(2, 8));
            Tick(new Vector2(0, 9), new Vector2(2, 8));
            Tick(Vector2.zero, new Vector2(3, 3));
            interferenceLabel = Label(interferenceMarker, "Location Label", "", 14, new Vector2(17, 11), new Vector2(152, 22), false);
            interferenceLabel.gameObject.AddComponent<Outline>().effectDistance = new Vector2(1, -1);
            interferenceMarker.gameObject.SetActive(false);
            canvasObject.SetActive(false);
        }

        public void RebuildTracks() {
            if (canvasObject == null) return;
            rows.Clear();
            foreach (Transform child in content) { child.gameObject.SetActive(false); UnityEngine.Object.Destroy(child.gameObject); }
            var model = tool.Current;
            if (model == null) { content.sizeDelta = new Vector2(700, 0); Refresh(); return; }
            int index = 0;
            foreach (var track in model.tracks.Where(t => t.rotates && t.showInTimeline)) {
                var row = Rect("Movement " + index, content, Vector2.up, Vector2.up, new Vector2(0, -index * 29), new Vector2(700, 27));
                var text = Label(row, "Part and Period", "", 11, new Vector2(0, 0), new Vector2(235, 26), false);
                var line = Rect("Loop Track", row, Vector2.up, Vector2.up, new Vector2(244, -12), new Vector2(450, 2));
                Background(line, new Color(.35f, .4f, .46f, 1));
                double start = model.TimelineStart, duration = model.TimelineEnd - start;
                double first = track.linear ? 0 : Math.Ceiling(start / track.Period);
                double last = track.linear ? 0 : Math.Floor(model.TimelineEnd / track.Period);
                double stride = Math.Max(1, Math.Ceiling((last - first) / 64));
                for (double tick = first; !track.linear && duration > 0 && tick <= last; tick += stride) {
                    var mark = Rect("Loop Boundary", line, Vector2.zero, Vector2.zero,
                        new Vector2(450f * (float)((tick * track.Period - start) / duration), 4), new Vector2(1, 10));
                    Background(mark, new Color(.4f, .48f, .58f, 1));
                }
                var marker = Rect("Playhead", line, Vector2.zero, Vector2.zero, new Vector2(0, 7), new Vector2(2, 16));
                Background(marker, accent);
                rows.Add((track, text, marker));
                index++;
            }
            content.sizeDelta = new Vector2(700, index * 29);
            content.anchoredPosition = Vector2.zero;
            Refresh();
        }

        public void Refresh() {
            if (canvasObject == null) return;
            canvasObject.SetActive(SimulationTool.IsActive);
            UpdateInterferenceMarker();
            if (!canvasObject.activeSelf) { Joints.SetVisible(false); InputPositions.Open(false); RopeMaterial.Open(false); Dynamics.Open(false); return; }
            inputGroup.interactable = !tool.IsTypingRotation && !tool.IsCommitting;
            ropeRoute.gameObject.SetActive(CollaborationSession.CanEdit && !Joints.Visible && !Dynamics.Visible);
            jointsButton.gameObject.SetActive(!Dynamics.Visible);
            jointsButton.interactable = CollaborationSession.CanPreview;
            jointsButton.GetComponentInChildren<Text>().text = Joints.Visible ? "Close joints" : "Joints…";
            var model = tool.Current;
            if (model == null) { InputPositions.Open(false); RopeMaterial.Open(false); Dynamics.Open(false); }
            inputButton.gameObject.SetActive((model?.Inputs.Count ?? 0) > 0 && !Joints.Visible && !Dynamics.Visible);
            inputButton.GetComponentInChildren<Text>().text = InputPositions.Visible ? "Close inputs" : "Inputs…";
            bool dynamicsAvailable = model?.DriverRotates == true && !Joints.Visible && !InputPositions.Visible && !RopeMaterial.Visible;
            dynamicsButton.gameObject.SetActive(dynamicsAvailable);
            ((RectTransform)dynamicsButton.transform).anchoredPosition = new Vector2(
                Dynamics.Visible ? -102 : inputButton.gameObject.activeSelf ? -400 : -310, -33);
            dynamicsButton.GetComponentInChildren<Text>().text = Dynamics.Visible ? "Kinematics" : "Dynamics…";
            pawl.gameObject.SetActive(model?.HasWinchPawl == true && !Joints.Visible && !Dynamics.Visible);
            pawlLabel.text = model?.PawlEngaged == true ? "Pawl engaged" : "Pawl disengaged";
            clutch.gameObject.SetActive(model?.HasClutch == true && !Joints.Visible && !Dynamics.Visible);
            clutch.GetComponentInChildren<Text>().text = model?.ClutchEngaged == true ? "Release clutch" : "Engage clutch";
            int contactOffset = inputButton.gameObject.activeSelf ? -438 : -348;
            if (dynamicsAvailable) contactOffset -= 90;
            ((RectTransform)pawl.transform).anchoredPosition = new Vector2(contactOffset, -33);
            ((RectTransform)clutch.transform).anchoredPosition = new Vector2(pawl.gameObject.activeSelf ? contactOffset - 130 : contactOffset, -33);
            int reservedWidth = inputButton.gameObject.activeSelf ? 320 : 230;
            if (dynamicsAvailable) reservedWidth += 90;
            if (pawl.gameObject.activeSelf) reservedWidth += 130;
            if (clutch.gameObject.activeSelf) reservedWidth += 130;
            help.rectTransform.sizeDelta = new Vector2(-reservedWidth, 22);
            float width = Mathf.Clamp(((RectTransform)canvasObject.transform).rect.width - 150, 260, 730);
            panel.sizeDelta = new Vector2(width, Dynamics.Visible ? Dynamics.Running ? 294 : 420 : Joints.Visible ? 236 : InputPositions.Visible ? 215 : RopeMaterial.Visible ? 196 : tool.AnimationVisible ? 280 : 64);
            // Scale just the animation interior on narrower windows; the status remains readable.
            controls.localScale = Vector3.one * Mathf.Min(1, width / 730);
            Joints.Resize(width);
            InputPositions.Resize(width);
            InputPositions.Refresh();
            RopeMaterial.Resize(width);
            RopeMaterial.Refresh();
            ropeMaterialButton.gameObject.SetActive(model?.MaterialRopeCount > 0);
            Dynamics.Resize(width);
            Dynamics.Refresh();
            controls.gameObject.SetActive(tool.AnimationVisible && !Joints.Visible && !InputPositions.Visible && !RopeMaterial.Visible && !Dynamics.Visible);
            status.text = Dynamics.Visible ? $"Dynamics · {MechanismSimulation.PartLabel(model?.Driver)}" :
                "Simulation · " + tool.Status + (model?.DriverRotates == true
                    ? $" · {model.DriverDegrees:0.##}° relative / {model.GlobalDriverDegrees:0.##}° global" : "");
            if (model?.HasWinch == true && !Dynamics.Visible) status.text += $" · {RopeTravel(model.RopeTravel)}";
            help.text = Joints.Visible || InputPositions.Visible || RopeMaterial.Visible || Dynamics.Visible ? "" : tool.ControlsText;
            play.interactable = reset.interactable = model != null && !tool.IsCommitting;
            commit.interactable = tool.CanSetPose;
            playLabel.text = tool.IsPlaying ? "Pause" : "Play";
            direction.interactable = model != null && !tool.IsCommitting;
            direction.GetComponentInChildren<Text>().text = tool.ReversePlayback ? "Reverse" : "Forward";
            speedLabel.text = $"{tool.Speed:0.##}×";
            double start = model?.TimelineStart ?? 0;
            double duration = (model?.TimelineEnd ?? 4) - start;
            double time = model?.Time ?? 0;
            double progress = duration <= 0 ? 0 : model?.HasWinch == true || model?.HasAuthoredJoints == true ? (time - start) / duration : ((time % duration) + duration) % duration / duration;
            timeline.interactable = model != null && duration > 0;
            clearance.interactable = model != null;
            clearance.GetComponentInChildren<Text>().text = model?.ChecksInterference == true ? "Interference check on" : "Check interference";
            clock.text = model == null ? "Select a motor, gear or shaft to animate" : model.HasWinch ?
                $"Load axis  {model.WinchTravelAxis.ToString("F2")}   ·   {start * 90:0.##}° to {model.TimelineEnd * 90:0.##}°" :
                $"{time / tool.Speed:0.00}s   /   {duration / tool.Speed:0.##}s {(model.HasFiniteLoop ? "loop" : "window")}    ·    ticks mark complete turns";
            updating = true;
            timeline.SetValueWithoutNotify((float)progress);
            speed.SetValueWithoutNotify(tool.Speed);
            updating = false;
            foreach (var row in rows) {
                row.text.text = row.track.linear ? $"{row.track.Label} · {row.track.LinearSpeed * tool.Speed:0.##} in/s" : $"{row.track.Label} · {row.track.Period / tool.Speed:0.##}s / turn";
                row.marker.anchoredPosition = new Vector2((float)progress * 450, 7);
            }
        }

        internal void UpdateInterferenceMarker() {
            if (canvasObject.activeSelf && tool.Current?.InterferenceMarker is { } location && tool.ViewCamera != null) {
                var camera = tool.ViewCamera;
                var point = camera.WorldToScreenPoint(location.Position);
                var canvasRect = (RectTransform)canvasObject.transform;
                if (point.z >= camera.nearClipPlane && point.z <= camera.farClipPlane && camera.pixelRect.Contains(point) &&
                    RectTransformUtility.ScreenPointToLocalPointInRectangle(canvasRect, point, null, out var local)) {
                    interferenceMarker.localPosition = local;
                    string caption = location.Estimated ? "Estimated interference" : "Interference";
                    if (interferenceLabel.text != caption) interferenceLabel.text = caption;
                    bool alignRight = local.x + 169 > canvasRect.rect.xMax;
                    interferenceLabel.alignment = alignRight ? TextAnchor.MiddleRight : TextAnchor.MiddleLeft;
                    interferenceLabel.rectTransform.anchoredPosition = new Vector2(alignRight ? -169 : 17,
                        local.y + 11 > canvasRect.rect.yMax ? -17 : 11);
                    interferenceMarker.gameObject.SetActive(true);
                    return;
                }
            }
            if (interferenceMarker.gameObject.activeSelf) interferenceMarker.gameObject.SetActive(false);
        }

        private static string RopeTravel(double value) => value == 0 ? "0.00 in rope travel" :
            $"{Math.Abs(value):0.00} in {(value > 0 ? "payout" : "take-up")}";

        internal static RectTransform Rect(string name, Transform parent, Vector2 anchor, Vector2 pivot, Vector2 pos, Vector2 size) {
            var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
            rect.SetParent(parent, false); rect.anchorMin = rect.anchorMax = anchor; rect.pivot = pivot;
            rect.anchoredPosition = pos; rect.sizeDelta = size;
            return rect;
        }
        internal static Image Background(RectTransform rect, Color color) { var image = rect.gameObject.AddComponent<Image>(); image.color = color; return image; }
        internal static Text Label(Transform parent, string name, string text, int fontSize, Vector2 pos, Vector2 size, bool stretch = true) {
            var rect = Rect(name, parent, Vector2.up, Vector2.up, pos, size);
            if (stretch) rect.anchorMax = Vector2.one;
            var label = rect.gameObject.AddComponent<Text>(); label.font = TransformFeedback.FeedbackFont; label.fontSize = fontSize;
            label.color = Color.white; label.alignment = TextAnchor.MiddleLeft; label.text = text; label.raycastTarget = false;
            label.horizontalOverflow = HorizontalWrapMode.Overflow; label.verticalOverflow = VerticalWrapMode.Truncate;
            return label;
        }
        internal static Button Button(Transform parent, string name, string text, float x, float y, float width, UnityEngine.Events.UnityAction action) {
            var rect = Rect(name, parent, Vector2.up, Vector2.up, new Vector2(x, y), new Vector2(width, 28));
            Background(rect, new Color(.15f, .19f, .24f));
            var button = rect.gameObject.AddComponent<Button>(); button.targetGraphic = rect.GetComponent<Image>();
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            button.onClick.AddListener(action);
            var label = Label(rect, "Label", text, 12, Vector2.zero, Vector2.zero); label.alignment = TextAnchor.MiddleCenter;
            ((RectTransform)label.transform).anchorMin = Vector2.zero;
            return button;
        }
        private Slider Slider(Transform parent, string name, Vector2 pos, Vector2 size, float min, float max) {
            var rect = Rect(name, parent, Vector2.up, Vector2.up, pos, size);
            Background(rect, new Color(.25f, .29f, .34f));
            var slider = rect.gameObject.AddComponent<Slider>();
            slider.navigation = new Navigation { mode = Navigation.Mode.None };
            slider.minValue = min; slider.maxValue = max;
            var handle = Rect("Handle", rect, new Vector2(0, .5f), new Vector2(.5f, .5f), Vector2.zero, new Vector2(9, 18));
            Background(handle, accent);
            slider.handleRect = handle; slider.targetGraphic = handle.GetComponent<Image>();
            return slider;
        }
        public void Dispose() { if (canvasObject != null) UnityEngine.Object.Destroy(canvasObject); }
    }
}
