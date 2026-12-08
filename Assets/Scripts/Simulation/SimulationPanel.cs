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
        private readonly RectTransform panel, actions, body, controls, content;
        private readonly RectTransform interferenceMarker;
        private readonly Text interferenceLabel;
        private readonly Text status, help, clock, playLabel, speedLabel, pawlLabel;
        private readonly Slider timeline, speed;
        private readonly Button play, reset, commit, ropeRoute, pawl, clutch, clearance, direction;
        private readonly Button chainRoute;
        private readonly Button[] actionButtons;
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
            panel = Rect("Simulation Panel", canvasObject.transform, new Vector2(.5f, 0), new Vector2(.5f, 0), new Vector2(0, 64), new Vector2(730, 96));
            Background(panel, new Color(.055f, .065f, .08f, .97f));
            status = Label(panel, "Status", "", 14, new Vector2(14, -8), new Vector2(-28, 24));
            status.horizontalOverflow = HorizontalWrapMode.Wrap;
            help = Label(panel, "Help", "", 12, new Vector2(14, -36), new Vector2(-28, 28));
            help.horizontalOverflow = HorizontalWrapMode.Wrap;
            help.color = new Color(.77f, .82f, .88f);
            actions = Rect("Mechanism Actions", panel, Vector2.up, Vector2.up, Vector2.zero, Vector2.zero);
            jointsButton = Button(actions, "Edit Joints", "Joints…", 0, 0, 86, tool.ToggleJoints);
            inputButton = Button(actions, "Additional Inputs", "Inputs…", 0, 0, 88, tool.ToggleInputPositions);
            dynamicsButton = Button(actions, "Kinematics or Dynamics", "Dynamics…", 0, 0, 90, tool.ToggleDynamicsPanel);
            ropeRoute = Button(actions, "Rope Route", "Rope route…", 0, 0, 102, tool.EditRopeRoute);
            chainRoute = Button(actions, "Chain Route", "Chain route…", 0, 0, 102, tool.EditChainRoute);
            ropeMaterialButton = Button(actions, "Rope Material Settings", "Rope material…", 0, 0, 108, tool.ToggleRopeMaterial);
            pawl = Button(actions, "Winch Pawl", "Pawl engaged", 0, 0, 116, tool.TogglePawl);
            pawlLabel = pawl.GetComponentInChildren<Text>();
            clutch = Button(actions, "Clutch", "Engage clutch", 0, 0, 116, tool.ToggleClutch);
            clearance = Button(actions, "Check Interference", "Check interference", 0, 0, 126, tool.ToggleInterference);
            actionButtons = new[] { jointsButton, inputButton, dynamicsButton, ropeRoute, chainRoute, ropeMaterialButton, pawl, clutch, clearance };

            body = Rect("Simulation Content", panel, Vector2.up, Vector2.up, Vector2.zero, Vector2.zero);
            Joints = new JointPanel(tool, body);
            InputPositions = new SimulationInputPanel(tool, body);
            RopeMaterial = new RopeMaterialPanel(tool, body);
            Dynamics = new DynamicsPanel(tool, body);
            controls = Rect("Animation", body, Vector2.up, Vector2.up, new Vector2(0, -66), new Vector2(730, 209));
            play = Button(controls, "Play Pause", "Play", 14, 0, 78, tool.TogglePlayback);
            playLabel = play.GetComponentInChildren<Text>();
            direction = Button(controls, "Playback Direction", "Forward", 100, 0, 88, tool.TogglePlaybackDirection);
            reset = Button(controls, "Reset", "Reset", 196, 0, 72, tool.ResetMotion);
            Button(controls, "Revert", "Cancel", 276, 0, 78, tool.Cancel);
            commit = Button(controls, "Set Pose", "Set pose", 362, 0, 90, tool.Commit);
            commit.targetGraphic.color = new Color(.16f, .32f, .46f);
            speedLabel = Label(controls, "Speed Label", "Speed 1×", 13, new Vector2(506, 0), new Vector2(80, 28), false);
            speed = Slider(controls, "Speed", new Vector2(600, -8), new Vector2(111, 12), .1f, 4);
            speed.onValueChanged.AddListener(value => { if (!updating) tool.SetSpeed(value); });
            clock = Label(controls, "Clock", "", 12, new Vector2(14, -37), new Vector2(-28, 23));
            timeline = Slider(controls, "Timeline", new Vector2(14, -67), new Vector2(702, 10), 0, 1);
            timeline.onValueChanged.AddListener(value => {
                var model = tool.Current;
                if (!updating && model != null) tool.Seek(model.TimelineStart + value * (model.TimelineEnd - model.TimelineStart));
            });

            var viewport = Rect("Tracks", controls, Vector2.up, Vector2.up, new Vector2(14, -87), new Vector2(702, 112));
            Background(viewport, new Color(0, 0, 0, .08f));
            viewport.gameObject.AddComponent<RectMask2D>();
            content = Rect("Track Content", viewport, Vector2.up, Vector2.up, Vector2.zero, new Vector2(700, 0));
            var scroll = viewport.gameObject.AddComponent<ScrollRect>();
            scroll.viewport = viewport; scroll.content = content; scroll.horizontal = false; scroll.movementType = ScrollRect.MovementType.Clamped;

            interferenceMarker = CreateInterferenceMarker(canvasObject.transform, "Interference Marker");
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
            var model = tool.Current;
            if (model == null) { InputPositions.Open(false); RopeMaterial.Open(false); Dynamics.Open(false); }
            bool inspecting = Joints.Visible || InputPositions.Visible || RopeMaterial.Visible || Dynamics.Visible;
            bool animating = tool.AnimationVisible && !inspecting;
            bool manual = !tool.AnimationVisible && !inspecting;
            ropeRoute.gameObject.SetActive(CollaborationSession.CanEdit && !inspecting);
            chainRoute.gameObject.SetActive(CollaborationSession.CanEdit && animating);
            jointsButton.gameObject.SetActive(!Dynamics.Visible);
            jointsButton.interactable = CollaborationSession.CanPreview;
            jointsButton.GetComponentInChildren<Text>().text = Joints.Visible ? "Close joints" : "Joints…";
            inputButton.gameObject.SetActive((model?.Inputs.Count ?? 0) > 0 && !Joints.Visible && !Dynamics.Visible);
            inputButton.GetComponentInChildren<Text>().text = InputPositions.Visible ? "Close inputs" : "Inputs…";
            dynamicsButton.gameObject.SetActive(model?.DriverRotates == true && !Joints.Visible && !InputPositions.Visible && !RopeMaterial.Visible);
            dynamicsButton.GetComponentInChildren<Text>().text = Dynamics.Visible ? "Kinematics" : "Dynamics…";
            pawl.gameObject.SetActive(model?.HasWinchPawl == true && !inspecting);
            pawlLabel.text = model?.PawlEngaged == true ? "Pawl engaged" : "Pawl disengaged";
            clutch.gameObject.SetActive(model?.HasClutch == true && !inspecting);
            clutch.GetComponentInChildren<Text>().text = model?.ClutchEngaged == true ? "Release clutch" : "Engage clutch";
            ropeMaterialButton.gameObject.SetActive(model?.MaterialRopeCount > 0 && (animating || RopeMaterial.Visible));
            ropeMaterialButton.GetComponentInChildren<Text>().text = RopeMaterial.Visible ? "Close material" : "Rope material…";
            clearance.gameObject.SetActive(animating);

            float width = Mathf.Clamp(((RectTransform)canvasObject.transform).rect.width - 36, 240, 730);
            float bodyTop = LayoutActions(width, manual ? 69 : 37);
            float bodyHeight = Dynamics.Visible ? Dynamics.Running ? 228 : 354 : Joints.Visible ? 174 :
                InputPositions.Visible ? 149 : RopeMaterial.Visible ? 123 : animating ? 209 : 0;
            float scale = width / 730;
            body.anchoredPosition = new Vector2(0, 66 - bodyTop);
            controls.localScale = Vector3.one * scale;
            panel.sizeDelta = new Vector2(width, bodyTop + bodyHeight * scale + 5);
            Joints.Resize(width);
            InputPositions.Resize(width);
            InputPositions.Refresh();
            RopeMaterial.Resize(width);
            RopeMaterial.Refresh();
            Dynamics.Resize(width);
            Dynamics.Refresh();
            controls.gameObject.SetActive(animating);
            status.text = Dynamics.Visible ? $"Dynamics · {MechanismSimulation.PartLabel(model?.Driver)}" :
                "Simulation · " + tool.Status + (model?.DriverRotates == true
                    ? $" · {model.DriverDegrees:0.##}° relative / {model.GlobalDriverDegrees:0.##}° global" : "");
            if (model?.HasWinch == true && !Dynamics.Visible) status.text += $" · {RopeTravel(model.RopeTravel)}";
            help.gameObject.SetActive(manual);
            if (manual) help.text = tool.ControlsText;
            play.interactable = reset.interactable = model != null && !tool.IsCommitting;
            commit.interactable = tool.CanSetPose;
            playLabel.text = tool.IsPlaying ? "Pause" : "Play";
            direction.interactable = model != null && !tool.IsCommitting;
            direction.GetComponentInChildren<Text>().text = tool.ReversePlayback ? "Reverse" : "Forward";
            speedLabel.text = $"Speed {tool.Speed:0.##}×";
            double start = model?.TimelineStart ?? 0;
            double duration = (model?.TimelineEnd ?? 4) - start;
            double time = model?.Time ?? 0;
            double progress = duration <= 0 ? 0 : model?.HasWinch == true || model?.HasAuthoredJoints == true ? (time - start) / duration : ((time % duration) + duration) % duration / duration;
            timeline.interactable = model != null && duration > 0;
            clearance.interactable = model != null;
            clearance.GetComponentInChildren<Text>().text = model?.ChecksInterference == true ? "Interference on" : "Check interference";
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

        // Keep action labels at full size even when the timeline has to scale down.
        private float LayoutActions(float width, float top) {
            const float padding = 14, gap = 8, rowHeight = 36;
            actions.anchoredPosition = new Vector2(padding, -top);
            float x = 0, y = 0;
            foreach (var button in actionButtons) {
                if (!button.gameObject.activeSelf) continue;
                var rect = (RectTransform)button.transform;
                if (x > 0 && x + rect.sizeDelta.x > width - 2 * padding) {
                    x = 0;
                    y -= rowHeight;
                }
                rect.anchoredPosition = new Vector2(x, y);
                x += rect.sizeDelta.x + gap;
            }
            return top - y + rowHeight + 3;
        }

        internal void UpdateInterferenceMarker() {
            if (canvasObject.activeSelf && tool.Current?.InterferenceMarker is { } location &&
                PlaceInterferenceMarker(interferenceMarker, tool.ViewCamera, location.Position)) {
                var canvasRect = (RectTransform)canvasObject.transform;
                var local = interferenceMarker.localPosition;
                string caption = location.Estimated ? "Estimated interference" : "Interference";
                if (interferenceLabel.text != caption) interferenceLabel.text = caption;
                bool alignRight = local.x + 169 > canvasRect.rect.xMax;
                interferenceLabel.alignment = alignRight ? TextAnchor.MiddleRight : TextAnchor.MiddleLeft;
                interferenceLabel.rectTransform.anchoredPosition = new Vector2(alignRight ? -169 : 17,
                    local.y + 11 > canvasRect.rect.yMax ? -17 : 11);
                return;
            }
            if (interferenceMarker.gameObject.activeSelf) interferenceMarker.gameObject.SetActive(false);
        }

        internal static readonly Color InterferenceColor = new(1f, .43f, .23f);

        internal static RectTransform CreateInterferenceMarker(Transform canvas, string name) {
            var center = new Vector2(.5f, .5f);
            var marker = Rect(name, canvas, center, center, Vector2.zero, Vector2.zero);
            Tick(new Vector2(-9, 0), new Vector2(8, 2));
            Tick(new Vector2(9, 0), new Vector2(8, 2));
            Tick(new Vector2(0, -9), new Vector2(2, 8));
            Tick(new Vector2(0, 9), new Vector2(2, 8));
            Tick(Vector2.zero, new Vector2(3, 3));
            return marker;

            void Tick(Vector2 position, Vector2 size) {
                var image = Background(Rect("Reticle", marker, center, center, position, size), InterferenceColor);
                image.raycastTarget = false;
                image.gameObject.AddComponent<Outline>().effectDistance = new Vector2(1, -1);
            }
        }

        internal static bool PlaceInterferenceMarker(RectTransform marker, Camera camera, Vector3 world) {
            if (camera != null) {
                var point = camera.WorldToScreenPoint(world);
                if (point.z >= camera.nearClipPlane && point.z <= camera.farClipPlane && camera.pixelRect.Contains(point) &&
                    RectTransformUtility.ScreenPointToLocalPointInRectangle((RectTransform)marker.parent, point, null, out var local)) {
                    marker.localPosition = local;
                    marker.gameObject.SetActive(true);
                    return true;
                }
            }
            marker.gameObject.SetActive(false);
            return false;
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
