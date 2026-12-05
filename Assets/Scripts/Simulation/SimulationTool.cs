using System;
using System.Collections.Generic;
using System.Linq;
using Protobot.InputEvents;
using Protobot.SelectionSystem;
using Protobot.StateSystems;
using Protobot.Tools;
using Protobot.Collaboration;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.UI;
using InputEvent = Protobot.InputEvents.InputEvent;

namespace Protobot.Simulation {
    /// <summary>Tool 5 owns transient poses. Only Commit creates an edit/undo state.</summary>
    public sealed class SimulationTool : MonoBehaviour {
        [SerializeField] private Toggle toolbarToggle;
        [SerializeField] private SelectionManager selectionManager;
        [SerializeField] private MouseCast mouseCast;
        [SerializeField] private Placement placement;
        [SerializeField] private Camera refCamera;
        [SerializeField] private InputEvent activateInput, animationInput, playInput, resetInput, fasterInput, slowerInput, commitInput, cancelInput, chainInput;
        [SerializeField] private Material chainMaterial;

        private static SimulationTool instance;
        private static int consumedFrame = -1;
        private readonly List<(InputEvent input, Action action)> subscriptions = new();
        private readonly TransformNumericInput numericInput = new();
        private MechanismSimulation simulation;
        private SimulationPanel panel;
        public ChainRoutingPanel RouteEditor { get; private set; }
        private bool active, animation, playing;
        internal bool ReversePlayback { get; private set; }
        internal double DynamicsRunDuration { get; private set; } = 5;
        internal double DynamicsPlaybackRate { get; private set; } = 1;
        private double nextDynamicsRefresh;
        private int beganFrame;
        private Vector2 lastPointer;
        private float speed = 1;
        private string status;
        private long previewRevision;
        private VersionRef[] previewVersions;
        private int previewGeneration;
        private bool committing;

        public static bool IsActive => instance != null && instance.active;
        public static bool HasPreview => instance != null && instance.simulation != null;
        public static bool IsRouting => instance?.RouteEditor != null;
        internal static bool HasPendingRoutePick => instance?.RouteEditor?.HasPendingPick == true;
        internal static bool IsRouteBackdrop(GameObject hit) => instance?.RouteEditor?.Backdrop == hit;
        public static bool CapturesSelection => IsRouting || IsActive || consumedFrame == Time.frameCount;
        public static bool BlocksCamera => consumedFrame == Time.frameCount || IsActive && instance.simulation != null &&
            (!instance.animation || instance.IsTypingRotation || instance.simulation.DriverRotates && MoveRotation.SlashPressed(Keyboard.current));
        public static bool OverPanel => instance != null && instance.panel != null && instance.panel.ContainsPointer;
        public MechanismSimulation Current => simulation;
        public bool IsPlaying => playing;
        public bool AnimationVisible => animation;
        public bool IsTypingRotation => numericInput.IsOpen;
        public bool IsCommitting => committing;
        public bool CanSetPose => simulation != null && !simulation.HasConflict && !simulation.ResolvingDynamicsContact && !IsTypingRotation && !committing && CollaborationSession.CanEdit;
        public float Speed => speed;
        internal Camera ViewCamera => refCamera;

        private void Awake() {
            instance = this;
            toolbarToggle.onValueChanged.AddListener(SetActive);
            Bind(activateInput, Activate);
            Bind(animationInput, ToggleAnimation);
            Bind(playInput, TogglePlayback);
            Bind(resetInput, ResetMotion);
            Bind(fasterInput, () => SetSpeed(speed * 1.25f));
            Bind(slowerInput, () => SetSpeed(speed / 1.25f));
            Bind(commitInput, Commit);
            Bind(cancelInput, Cancel);
            Bind(chainInput, ChainSelected);
            ChainLoop.MaterialTemplate = chainMaterial;
            panel = new SimulationPanel(this);
        }

        private void Bind(InputEvent input, Action action) {
            if (input == null) return;
            input.performed += action;
            subscriptions.Add((input, action));
        }

        public void ChainSelected() {
            if (IsTypingRotation || RebindAction.Rebinding || KeyboardTransformTool.IsCapturingInput || KeyboardTransformTool.IsEditingText() || placement.placing || InputEvent.IsNoclipMovementCaptured) return;
            if (RouteEditor != null) return;
            var keyboard = Keyboard.current;
            // Keep an existing Shift-containing Chain binding a quick-chain
            // command. The panel button remains available for route editing.
            if (keyboard?.shiftKey.isPressed == true && !chainInput.UsesControl(keyboard.leftShiftKey) && !chainInput.UsesControl(keyboard.rightShiftKey)) {
                if (SelectedSprockets().Count == 0 &&
                    RouteSelection().Any(body => body.GetComponent<SavedObject>()?.id == Builds.RopeRouteData.DrumId))
                    EditRopeRoute();
                else EditChainRoute();
                return;
            }
            var sprockets = SelectedSprockets();
            ExitForEdit();
            if (CollaborationSession.IsShared) { CollaborationSession.ToggleChain(sprockets); return; }
            ChainLoop.Toggle(sprockets, out var message);
            Protobot.UI.InteractionFeedback.Notify(message);
        }

        public void EditChainRoute() {
            if (!CanEditRoute()) return;
            var sprockets = SelectedSprockets();
            ExitForEdit();
            if (!ChainRouteGeometry.CompatiblePlane(sprockets, out var reason)) { Protobot.UI.InteractionFeedback.Notify(reason); return; }
            if (CollaborationSession.IsShared) {
                var ids = sprockets.Select(part => part.GetComponent<SavedObject>().ConnectionId).ToArray();
                if (!CollaborationSession.CheckEditBudget(ids.Length, 1, addedRoutes: ChainLoop.Find(ids) == null ? 1 : 0)) return;
            }
            RouteEditor = new ChainRoutingPanel(sprockets, RouteClosed);
        }

        public void EditRopeRoute() {
            if (!CanEditRoute()) return;
            var selected = RouteSelection().Select(body => body.GetComponent<SavedObject>()).Where(body => body != null).Distinct().ToArray();
            var drums = selected.Where(body => body.id == Builds.RopeRouteData.DrumId).ToArray();
            if (drums.Length != 1) { UI.InteractionFeedback.Notify("Select one Winch Drum to route a rope."); return; }
            var pulleys = selected.Where(body => body.id == Builds.RopeRouteData.PulleyId).ToArray();
            bool newRoute = RopeRoute.Find(drums[0].ConnectionId) == null;
            if (newRoute && pulleys.Length > Builds.RopeRouteData.MaxPulleys) {
                UI.InteractionFeedback.Notify($"The rope selection has {pulleys.Length} pulleys. The route limit is {Builds.RopeRouteData.MaxPulleys}.");
                return;
            }
            if (newRoute && !CollaborationSession.CheckEditBudget(0, 1, addedRoutes: 1)) return;
            ExitForEdit();
            RouteEditor = new ChainRoutingPanel(new RopeRoutingDraft(drums[0], pulleys), RouteClosed);
        }

        private bool CanEditRoute() => RouteEditor == null && CollaborationSession.CanEdit && !CollaborationSession.HasReservation &&
            !IsTypingRotation && !RebindAction.Rebinding && !KeyboardTransformTool.IsCapturingInput && !KeyboardTransformTool.IsEditingText() && !placement.placing;

        private IEnumerable<GameObject> RouteSelection() {
            var selection = selectionManager.current;
            var selected = selection is MultiSelection multi ? multi.objs : new List<GameObject> { selection is HoleSelection hole ? hole.holeData?.part : selection?.gameObject };
            return selected.Where(body => body != null);
        }

        private List<SimulationPart> SelectedSprockets() => RouteSelection().SelectMany(body => body.GetComponentsInChildren<SimulationPart>())
            .Where(part => part.kind == DriveKind.Sprocket).Distinct().ToList();

        private void RouteClosed() { RouteEditor = null; consumedFrame = Time.frameCount; }

        public static bool CancelRouting() {
            if (!IsRouting) return false;
            instance.RouteEditor.Dispose(); return true;
        }
        public void Activate() {
            if (IsTypingRotation || RebindAction.Rebinding || KeyboardTransformTool.IsCapturingInput || KeyboardTransformTool.IsEditingText() ||
                placement.placing || InputEvent.IsNoclipMovementCaptured) return;
            if (active) ToggleAnimation();
            else toolbarToggle.isOn = true;
        }

        public void SetActive(bool value) {
            if (value && (!CollaborationSession.CanPreview || CollaborationSession.HasReservation)) {
                toolbarToggle.SetIsOnWithoutNotify(false); return;
            }
            if (value) CustomModelTool.CancelActive();
            if (value && (placement.placing || KeyboardTransformTool.IsCapturingInput)) {
                toolbarToggle.SetIsOnWithoutNotify(false);
                return;
            }
            if (active == value) return;
            active = value;
            if (value) {
                animation = playing = false;
                status = "Select a motor, gear or shaft";
                var selection = selectionManager.current;
                var selected = selection is HoleSelection hole ? hole.holeData?.part : selection?.gameObject;
                if (selection is MultiSelection multi)
                    selected = multi.objs.FirstOrDefault(MechanismSimulation.IsDriver);
                Begin(selected);
            }
            else {
                RestorePreview();
                animation = false;
            }
            panel?.Refresh();
        }

        public bool Begin(GameObject driver) => Begin(driver, null);

        internal bool Begin(GameObject driver, string jointId) {
            if (committing || !CollaborationSession.CanPreview || CollaborationSession.HasReservation) return false;
            if (!MechanismSimulation.IsDriver(driver)) return false;
            RestorePreview();
            var candidate = MechanismSimulation.Create(driver, jointId);
            if (candidate == null) return false;
            if (candidate.HasConflict) { status = candidate.ConflictStatus; panel?.Refresh(); return false; }
            if (!candidate.HasMotion) {
                status = candidate.WinchStatus ?? "Attach a shaft to this motor to preview its output";
                panel?.Refresh();
                return false;
            }
            if (CollaborationSession.IsShared && CollaborationSession.CanEdit) {
                int count = candidate.tracks.Where(track => track.rotates).Select(track => track.body.GetComponent<SavedObject>().ConnectionId).Distinct().Count();
                if (!CollaborationSession.CheckEditBudget(count, count)) return false;
            }
            simulation = candidate;
            previewRevision = CollaborationSession.CommittedRevision;
            previewVersions = CollaborationSession.Versions(candidate.tracks.Select(t => t.body.GetComponent<SavedObject>().ConnectionId));
            playing = false;
            beganFrame = Time.frameCount;
            lastPointer = Mouse.current != null ? Mouse.current.position.ReadValue() : default;
            status = MechanismSimulation.PartLabel(driver);
            panel?.RebuildTracks();
            return true;
        }

        internal void ToggleJoints() {
            if (!active || IsTypingRotation || committing || !CollaborationSession.CanPreview) return;
            var selected = RouteSelection().Select(body => body.GetComponent<SavedObject>()).FirstOrDefault();
            bool open = !panel.Joints.Visible;
            RestorePreview();
            panel.InputPositions.Open(false);
            panel.RopeMaterial.Open(false);
            panel.Dynamics.Open(false);
            panel.Joints.SetVisible(open, selected);
            consumedFrame = Time.frameCount;
            panel.Refresh();
        }

        public void ToggleAnimation() {
            if (!active || panel.Joints.Visible || panel.Dynamics.Visible || IsTypingRotation || committing) return;
            animation = !animation;
            playing = false;
            simulation?.ClearInterferenceMarker();
            lastPointer = Mouse.current != null ? Mouse.current.position.ReadValue() : default;
            beganFrame = Time.frameCount;
            panel.Refresh();
        }

        public void TogglePlayback() {
            if (!active || simulation == null || IsTypingRotation || committing || panel.Dynamics.Visible && !simulation.IsDynamics) return;
            animation = true;
            playing = !playing;
            if (playing) simulation.ClearInterferenceMarker();
            if (simulation.IsDynamics) {
                if (!playing) simulation.PauseDynamics();
                else if (simulation.DynamicsElapsed >= DynamicsRunDuration - 1e-8) simulation.ResetDynamics();
                nextDynamicsRefresh = 0;
            }
            panel.Refresh();
        }

        internal void CycleDynamicsRate() {
            if (simulation?.IsDynamics != true || committing) return;
            DynamicsPlaybackRate = DynamicsPlaybackRate switch { 1 => .5, .5 => .25, _ => 1 };
            simulation.PauseDynamics();
            panel.Dynamics.RefreshDisplay();
        }

        public void TogglePlaybackDirection() {
            if (simulation == null || IsTypingRotation || committing) return;
            if (simulation.IsDynamics) simulation.ReverseDynamicsCommand();
            else ReversePlayback = !ReversePlayback;
            panel?.Refresh();
        }

        public void SetSpeed(float value) { if (IsTypingRotation || committing) return; speed = Mathf.Clamp(value, .1f, 4); panel?.Refresh(); }
        public void Seek(double seconds) { if (simulation == null || simulation.IsDynamics || IsTypingRotation || committing) return; playing = false; simulation.Evaluate(seconds); panel?.Refresh(); }
        public void ResetMotion() {
            if (!active || simulation == null || IsTypingRotation || committing) return;
            playing = false;
            if (simulation.IsDynamics) simulation.ResetDynamics();
            else {
                simulation.Restore();
                simulation.Evaluate(0);
            }
            panel?.Refresh();
        }
        internal void ToggleInputPositions() {
            if (simulation == null || committing || IsTypingRotation) return;
            playing = false;
            beganFrame = Time.frameCount;
            lastPointer = Mouse.current != null ? Mouse.current.position.ReadValue() : default;
            panel.RopeMaterial.Open(false);
            panel.InputPositions.Open(!panel.InputPositions.Visible);
            panel.Refresh();
        }

        public bool SetInput(string id, MechanismInputMode mode, double position = 0) {
            if (simulation == null || simulation.IsDynamics || committing || IsTypingRotation) return false;
            playing = false;
            bool success = simulation.SetInput(id, mode, position);
            panel.Refresh();
            return success;
        }

        internal bool SetInputs(IEnumerable<(string id, MechanismInputMode mode, double position)> changes, double? primary) {
            if (simulation == null || simulation.IsDynamics || committing || IsTypingRotation) return false;
            playing = false;
            bool success = simulation.SetInputs(changes, primary);
            panel.Refresh();
            return success;
        }

        internal void ToggleRopeMaterial() {
            if (simulation?.MaterialRopeCount is not > 0 || committing || IsTypingRotation) return;
            playing = false;
            beganFrame = Time.frameCount;
            lastPointer = Mouse.current != null ? Mouse.current.position.ReadValue() : default;
            panel.InputPositions.Open(false);
            panel.RopeMaterial.Open(!panel.RopeMaterial.Visible);
            panel.Refresh();
        }

        public bool SetRopeMaterial(int route, RopeMaterial material) {
            if (simulation == null || simulation.IsDynamics || committing || IsTypingRotation) return false;
            playing = false;
            bool applied = simulation.SetRopeMaterial(route, material);
            panel.Refresh();
            return applied;
        }

        internal void ToggleDynamicsPanel() {
            if (simulation?.DriverRotates != true || committing || IsTypingRotation) return;
            playing = false;
            if (panel.Dynamics.Visible && simulation.IsDynamics) {
                simulation.ExitDynamics();
                simulation.Restore();
                simulation.Evaluate(0);
            }
            animation = true;
            panel.InputPositions.Open(false);
            panel.RopeMaterial.Open(false);
            panel.Dynamics.Open(!panel.Dynamics.Visible);
            panel.Refresh();
        }

        public bool BeginDynamics(DynamicsSettings settings, double duration = 5, bool checkInterference = true) {
            if (simulation == null || simulation.IsDynamics || committing || IsTypingRotation ||
                !double.IsFinite(duration) || duration < .1 || duration > 120) return false;
            playing = false;
            if (!simulation.BeginDynamics(settings, checkInterference)) { panel.Refresh(); return false; }
            DynamicsRunDuration = duration;
            DynamicsPlaybackRate = 1;
            animation = true;
            if (!panel.Dynamics.Visible) panel.Dynamics.Open(true);
            panel.Refresh();
            return true;
        }

        public void ToggleInterference() {
            if (simulation == null || IsTypingRotation || committing) return;
            playing = false;
            simulation.SetInterferenceCheck(!simulation.ChecksInterference);
            panel?.Refresh();
        }

        public void ToggleClutch() {
            if (simulation?.HasClutch != true || IsTypingRotation || committing) return;
            playing = false;
            simulation.SetClutchEngaged(!simulation.ClutchEngaged);
            panel?.RebuildTracks();
        }

        public void TogglePawl() {
            if (simulation?.HasWinchPawl != true || IsTypingRotation || committing) return;
            playing = false;
            simulation.SetPawlEngaged(!simulation.PawlEngaged);
            panel?.RebuildTracks();
        }

        public void Commit() {
            if (simulation == null || simulation.HasConflict || simulation.ResolvingDynamicsContact || IsTypingRotation || committing) return;
            if (CollaborationSession.IsShared && !CanSetPose) { status = "Cannot set pose while shared editing is unavailable"; panel?.Refresh(); return; }
            playing = false;
            var changed = simulation.tracks.Where(t => t.rotates && t.body != null &&
                (Vector3.Distance(t.body.transform.position, t.start.position) > .00001f || Quaternion.Angle(t.body.transform.rotation, t.start.rotation) > .0001f)).ToList();
            if (changed.Count > 0) {
                if (CollaborationSession.IsShared) {
                    // Capture actual evaluated transforms; ordinary capture/save deliberately returns the starting poses.
                    var writes = changed.Select(t => CollaborationScene.CaptureLive(t.body)).ToArray();
                    CommitShared(writes, previewVersions, previewRevision);
                    return;
                }
                foreach (var track in changed)
                    StateSystem.AddElement(new ObjectElement(track.body) { position = track.start.position, rotation = track.start.rotation });
                StateSystem.AddEmptyState();
                ObjectElement.AddObjectElements(changed.Select(t => t.body).ToList());
            }
            simulation.ClearRopePreviews();
            simulation = null;
            RefreshConnections();
            consumedFrame = Time.frameCount;
            status = "Pose set · select another motor, gear or shaft";
            panel?.RebuildTracks();
        }

        private async void CommitShared(Part[] writes, VersionRef[] dependencies, long revision) {
            int request = previewGeneration;
            committing = true;
            status = "Setting pose…";
            panel?.Refresh();
            bool accepted = await CollaborationSession.CommitResolvedPosesAsync(writes, dependencies, revision);
            if (request != previewGeneration) return;
            RestorePreview();
            consumedFrame = Time.frameCount;
            status = accepted ? "Pose set · select another motor, gear or shaft" : "Pose was not set · preview reverted";
            panel?.Refresh();
        }

        // Mechanism discovery depends on the complete shared scene. Restore before applying a new
        // revision so an old preview can never restore over another participant's accepted transforms.
        public static void BeforeSharedEdit(bool ownEdit, Transaction transaction = null) {
            if (!ownEdit || instance?.RouteEditor?.AcceptsAlignment(transaction) != true) CancelRouting();
            if (instance == null || instance.simulation == null) return;
            bool confirmed = ownEdit && instance.committing;
            instance.RestorePreview();
            consumedFrame = Time.frameCount;
            instance.status = confirmed ? "Pose set · select another motor, gear or shaft" : "Shared build changed · preview reset";
            instance.panel?.Refresh();
        }

        public void Cancel() {
            if (committing) return; // Confirmation has already submitted a reliable edit.
            RestorePreview();
            consumedFrame = Time.frameCount;
            status = "Preview reverted · select a motor, gear or shaft";
            panel?.RebuildTracks();
        }

        private void RestorePreview() {
            previewGeneration++;
            committing = false;
            numericInput.Close();
            playing = false;
            if (simulation == null) return;
            simulation.Restore();
            simulation = null;
            RefreshConnections();
            panel?.RebuildTracks();
        }

        private static void RefreshConnections() {
            Physics.SyncTransforms();
            foreach (var detector in FindObjectsByType<HoleDetector>(FindObjectsSortMode.None)) detector.RefreshOverlaps();
        }

        public static void ExitForEdit() {
            CancelRouting();
            if (instance == null || !instance.active) return;
            instance.toolbarToggle.isOn = false;
        }

        public static Pose SavedPose(GameObject body) => instance != null && instance.simulation != null &&
            instance.simulation.TryGetOriginal(body, out var pose) ? pose : new Pose(body.transform.position, body.transform.rotation);

        // Resolve ownership before the existing InputEvent dispatch. Tool changes and edits restore first.
        public static bool AllowsInput(InputEvent input) {
            if (IsRouting) return input.name == "Orbit" || input.name == "Pan" || input.name == "Noclip Camera";
            if (consumedFrame == Time.frameCount) return false;
            if (!IsActive) return true;
            if (instance.IsTypingRotation || !instance.panel.Dynamics.Visible && instance.simulation?.DriverRotates == true && MoveRotation.SlashPressed(Keyboard.current)) return false;
            if (input.name.StartsWith("Simulation ", StringComparison.Ordinal) || input == instance.activateInput) return true;
            if (input.name == "Grouping Bypass" || input.name == "Snap Bypass") return true;
            if (KeyboardTransformTool.IsEditingText()) return false;
            if (input.name == "Select Object" || input.name == "Select" || input.name.Contains("Select") || input.name == "Place") return false;
            if (input.name == "Orbit" || input.name == "Pan" || input.name == "Noclip Camera") return !BlocksCamera;
            // Selection mouse clicks belong to this tool, regardless of the user's binding names.
            if (Mouse.current != null && (input.UsesControl(Mouse.current.leftButton) || input.UsesControl(Mouse.current.rightButton))) return false;
            ExitForEdit();
            return true;
        }

        private void LateUpdate() {
            if (RouteEditor != null) {
                if (!Application.isFocused) CancelRouting(); else RouteEditor.UpdateAfterCamera();
                return;
            }
            if (!active) return;
            if (simulation != null && !simulation.IsValid) Cancel();
            var mouse = Mouse.current;
            if (!committing && !CollaborationSession.BlocksUIInput && CollaborationSession.CanPreview &&
                !RebindAction.Rebinding && !KeyboardTransformTool.IsEditingText() && Application.isFocused && mouse != null)
                ReadInput(mouse, Keyboard.current);
            panel.UpdateInterferenceMarker();
        }

        private void ReadInput(Mouse mouse, Keyboard keyboard) {
            if (committing || CollaborationSession.BlocksUIInput || !CollaborationSession.CanPreview) return;
            if (panel.Dynamics.Visible) {
                if (keyboard?.escapeKey.wasPressedThisFrame == true) { Cancel(); return; }
                if (playing && simulation?.IsDynamics == true) {
                    playing = simulation.AdvanceDynamicsFrame(Time.unscaledDeltaTime * DynamicsPlaybackRate, DynamicsRunDuration);
                    double now = Time.unscaledTimeAsDouble;
                    if (!playing || now >= nextDynamicsRefresh) {
                        nextDynamicsRefresh = now + .1;
                        panel.Dynamics.RefreshDisplay();
                    }
                }
                return;
            }
            if (panel.RopeMaterial.Visible) {
                if (keyboard?.escapeKey.wasPressedThisFrame == true) ToggleRopeMaterial();
                return;
            }
            if (panel.InputPositions.Visible) {
                if (keyboard?.escapeKey.wasPressedThisFrame == true) ToggleInputPositions();
                return;
            }
            if (panel.Joints.Visible) {
                if (keyboard?.escapeKey.wasPressedThisFrame == true) ToggleJoints();
                else if (mouse.leftButton.wasPressedThisFrame && !OverPanel && !MouseInput.overUI &&
                    !InputEvent.IsNoclipMovementCaptured && consumedFrame != Time.frameCount) panel.Joints.Pick(mouseCast.hit);
                return;
            }
            if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame) {
                if (!EscapeDeselect.TryHandleEscape()) Cancel();
                return;
            }
            if ((!animation || IsTypingRotation) && mouse.rightButton.wasPressedThisFrame && !OverPanel) { Cancel(); return; }
            var pointer = mouse.position.ReadValue();
            if (simulation?.DriverRotates == true && MoveRotation.SlashPressed(keyboard)) {
                playing = false;
                numericInput.Cycle(false);
                ResumePointer(pointer);
                panel.Refresh();
                return;
            }
            if (IsTypingRotation) {
                if (keyboard != null) {
                    numericInput.Edit(keyboard);
                    if (keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame) SubmitNumeric(pointer);
                }
                return;
            }
            if (playing && simulation != null) playing = simulation.Advance(UnityEngine.Time.unscaledDeltaTime * speed, ReversePlayback);
            bool overUI = OverPanel || MouseInput.overUI;
            if (simulation != null && !animation && Time.frameCount != beganFrame) {
                if (!OverPanel) {
                    if (pointer.x != lastPointer.x)
                        simulation.Evaluate(simulation.Time + (pointer.x - lastPointer.x) / 90.0);
                    var viewport = refCamera.pixelRect;
                    viewport = Rect.MinMaxRect(Mathf.Max(0, viewport.xMin), Mathf.Max(0, viewport.yMin),
                        Mathf.Min(Screen.width, viewport.xMax), Mathf.Min(Screen.height, viewport.yMax));
                    // Horizontal wrapping only; vertical movement does not drive the simulation.
                    if (TransformCursor.TryWrap(pointer, viewport, out var wrapped, vertical: false) && CursorWarp.Warp(mouse, wrapped)) {
                        pointer = wrapped;
                    }
                    if (mouse.leftButton.wasPressedThisFrame && !overUI) Commit();
                }
            }
            else if (mouse.leftButton.wasPressedThisFrame && !overUI && !InputEvent.IsNoclipMovementCaptured) {
                var hit = mouseCast.hit;
                var body = hit.collider != null ? hit.collider.GetComponentInParent<SavedObject>()?.gameObject : null;
                if (body != null && Begin(body)) {
                    selectionManager.SetCurrent(new ObjectSelection { gameObject = body, individual = GroupingBypassInput.IsHeld }, true);
                }
            }
            lastPointer = pointer;
            panel.Refresh();
        }

        private void ResumePointer(Vector2 pointer) {
            lastPointer = pointer;
            beganFrame = Time.frameCount;
            consumedFrame = Time.frameCount;
        }

        private void SubmitNumeric(Vector2 pointer) {
            bool global = numericInput.Mode == TransformNumericInput.InputMode.Global;
            string text = numericInput.Text;
            numericInput.Close();
            ResumePointer(pointer);
            if (simulation != null && simulation.TrySetDriverRotation(text, global)) Commit();
            panel.Refresh();
        }

        private void OnGUI() {
            if (!active || simulation == null || !IsTypingRotation) return;
            bool global = numericInput.Mode == TransformNumericInput.InputMode.Global;
            string next = global ? "/: mouse control" : "/: global value";
            string reference = global ? $"Zero: world {simulation.GlobalAngleReference} in the drive plane" : "From the preview's starting pose; full turns retained";
            TransformFeedback.DrawNumeric($"{(global ? "Global" : "Relative")} drive rotation (degrees)", numericInput.DisplayText,
                $"Enter: set pose · Esc: revert\n{reference}\n{next}    Invalid input: mouse control");
        }

        internal string Status => simulation?.ConflictStatus ?? simulation?.DynamicsStatus ?? simulation?.ContactStatus ?? simulation?.MobilityStatus ?? status;
        private string RotationHint => simulation?.DriverRotates == true ? " · /: rotation" : "";
        internal string ControlsText => animation
            ? $"Timeline: scrub · Set pose: keep changes{RotationHint} · Esc: revert · {activateInput.GetCurrentKeybind()}: manual"
            : $"Drag left/right · Click: set pose{RotationHint} · Esc: revert · {activateInput.GetCurrentKeybind()}: animation";
        private void OnApplicationFocus(bool focused) { if (!focused && active) Cancel(); }
        private void OnApplicationPause(bool paused) { if (paused && active) Cancel(); }
        private void OnDisable() { RouteEditor?.Dispose(); if (active) SetActive(false); }
        private void OnDestroy() {
            RouteEditor?.Dispose();
            RestorePreview();
            foreach (var subscription in subscriptions) subscription.input.performed -= subscription.action;
            if (toolbarToggle != null) toolbarToggle.onValueChanged.RemoveListener(SetActive);
            panel?.Dispose();
            if (instance == this) instance = null;
        }
    }
}
