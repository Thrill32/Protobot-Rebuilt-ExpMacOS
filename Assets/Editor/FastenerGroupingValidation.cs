using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using DG.Tweening;
using Protobot;
using Protobot.Builds;
using Protobot.InputEvents;
using Protobot.SelectionSystem;
using Protobot.Simulation;
using Protobot.StateSystems;
using Protobot.Tools;
using Protobot.Transformations;
using Protobot.UI;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.UI;
using InputEvent = Protobot.InputEvents.InputEvent;
using Object = UnityEngine.Object;

namespace ProtobotEditorTools {
    public static class FastenerGroupingValidation {
        private const string RetentionSmoke = "Protobot.ShaftRetentionSmoke";
        private static int frames;

        public static void ShaftRetentionSmoke() {
            EditorSceneManager.OpenScene("Assets/Scenes/Main.unity", OpenSceneMode.Single);
            SessionState.SetBool(RetentionSmoke, true);
            EditorApplication.EnterPlaymode();
        }

        [InitializeOnLoadMethod]
        private static void Resume() {
            if (SessionState.GetBool(RetentionSmoke, false)) EditorApplication.update += Tick;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Devices() {
            if (!SessionState.GetBool(RetentionSmoke, false)) return;
            if (Mouse.current == null) InputSystem.AddDevice<Mouse>();
            if (Keyboard.current == null) InputSystem.AddDevice<Keyboard>();
        }

        private static async void Tick() {
            if (!EditorApplication.isPlaying || EditorApplication.isCompiling || ++frames < 20) return;
            EditorApplication.update -= Tick;
            SessionState.SetBool(RetentionSmoke, false);
            try {
                GameObject.Find("Splash Screen")?.SetActive(false);
                GameObject.Find("Launch Canvas")?.SetActive(false);
                GameObject.Find("Add Parts Menu")?.SetActive(false);
                await CheckChannelMotorRetention();
                await CheckShaftRetention();
                await CheckMotorShaftRetention();
                await CheckHighStrengthCollarDrive();
                await CheckPlateClearance();
                await CheckStructuralClearances();
                EditorApplication.Exit(0);
            }
            catch (Exception exception) {
                Debug.LogException(exception);
                EditorApplication.Exit(1);
            }
        }

        public static void ValidateRelated() {
            KeyboardTransformValidation.Validate();
            TransformEntryValidation.Validate();
            InteractionUpdatesValidation.Validate();
        }

        private static async Task CheckShaftRetention() {
            var oldSimulation = Physics.simulationMode;
            var builds = Object.FindFirstObjectByType<BuildsManager>();
            var path = Path.Combine(Path.GetTempPath(), $"protobot-shaft-retention-{Guid.NewGuid():N}.pbb");
            var rotation = Quaternion.Euler(17, 32, 11);
            var axis = rotation * Vector3.forward;
            var center = new Vector3(75, 80, 85);
            var placement = Object.FindFirstObjectByType<Placement>();
            var shaftSnap = placement.GetComponent<ShaftAxisPlaceDisplacement>();
            var cast = Get<MouseCast>(shaftSnap, "mouseCast");
            var camera = cast.GetComponent<Camera>();
            var cameraPose = new Pose(camera.transform.position, camera.transform.rotation);
            try {
                Physics.simulationMode = SimulationMode.Script;
                foreach (var (strength, leftVariant, rightVariant) in new[] {
                    ("Normal", "CLMP-Normal-Normal", "CLMP-Clamping-Normal"),
                    ("High Strength", "CLMP-Clamping-Low Profile HS", "CLMP-Clamping-High Strength")
                }) {
                    SceneBuild.GenerateBuild(SceneBuild.DefaultBuild);
                    await StepPhysics();
                    var shaft = Generate($"SHFT-{strength}-6", center).GetComponent<Shaft>();
                    var framePosition = center + rotation * Vector3.right * .5f;
                    var frame = Generate("SNDF-1.00in", framePosition);
                    var (leftWall, leftBore, leftScrew) = Wall(-1);
                    var (rightWall, rightBore, rightScrew) = Wall(1);
                    var (leftCollar, leftClamp) = Collar(leftVariant, leftBore, -1);
                    var (rightCollar, rightClamp) = Collar(rightVariant, rightBore, 1);
                    var rotating = new[] { shaft.gameObject, leftCollar, rightCollar };
                    var stationary = new[] { frame, leftWall, rightWall, leftScrew, rightScrew };
                    var detector = shaft.holeDetector;
                    await StepPhysics();
                    var bores = new[] { leftBore, leftClamp, rightClamp, rightBore };
                    shaft.gameObject.TryGetGroup(out List<GameObject> group);
                    Debug.Log($"Shaft retention {strength}: " + string.Join(" → ", bores.Select(hole =>
                        $"{hole.holeData.part.GetComponent<SavedObject>().id} ({hole.holeType}, " +
                        $"detected={detector.holes.Contains(hole)}, owned={hole.IsOccupiedBy(detector)})")) +
                        $"; Shaft.CanFormConnection={shaft.CanFormConnection}; Shaft.GetAttachedParts=" +
                        PartIds(shaft.GetAttachedParts()) + "; GroupManager=" + PartIds(group));
                    Require(bores.All(hole => detector.holes.Contains(hole) && hole.IsOccupiedBy(detector)) && shaft.CanFormConnection,
                        "The real shaft detector missed a catalog clamp or wall bore: " + strength);
                    Require(leftScrew.GetComponent<Screw>().CanFormConnection && rightScrew.GetComponent<Screw>().CanFormConnection,
                        "Both walls must be screwed to the same frame.");
                    var all = rotating.Concat(stationary).ToArray();
                    Members(shaft.gameObject, all);
                    Members(frame, all);

                    var simulation = Object.FindFirstObjectByType<SimulationTool>();
                    var baseline = all.ToDictionary(part => part, part => new Pose(part.transform.position, part.transform.rotation));
                    Require(simulation.Begin(shaft.gameObject), "Tool 5 could not start the retained shaft.");
                    simulation.Seek(1);
                    foreach (var part in rotating)
                        Require(Quaternion.Angle(baseline[part].rotation, part.transform.rotation) > 1f &&
                            Vector3.Distance(part.transform.position, center + (Quaternion.AngleAxis(90, axis) *
                                (baseline[part].position - center))) < .001f, "Tool 5 did not rotate the shaft and collar about the bore axis.");
                    foreach (var part in stationary)
                        Require(Vector3.Distance(part.transform.position, baseline[part].position) < .001f &&
                            Quaternion.Angle(part.transform.rotation, baseline[part].rotation) < .01f, "Tool 5 moved the frame or a wall.");
                    simulation.Cancel();

                    if (strength == "Normal") {
                        // Reproduce the old snap pose with the part origin on the shaft axis.
                        leftCollar.transform.position += Vector3.ProjectOnPlane(leftClamp.transform.position - leftCollar.transform.position, axis);
                        CheckRepair(shaft, leftCollar, leftClamp, leftBore);
                        await StepPhysics();
                        Members(frame, all);
                        baseline[leftCollar] = new Pose(leftCollar.transform.position, leftCollar.transform.rotation);

                        leftCollar.SetActive(false);
                        await StepPhysics();
                        Require(!shaft.gameObject.TryGetGroup(out List<GameObject> _), "A single collar retained the shaft.");
                        Members(frame, stationary);
                        leftCollar.SetActive(true);
                        await StepPhysics();
                        Members(frame, all);

                        leftCollar.transform.position += axis * .025f;
                        await StepPhysics();
                        Require(bores.All(detector.holes.Contains), "The gap must preserve all shaft overlaps.");
                        Members(shaft.gameObject, rotating);
                        Members(frame, stationary);
                        leftCollar.transform.position = baseline[leftCollar].position;
                        Members(frame, all);

                        // Offset the actual wall bore while leaving the wall bolted in place.
                        var borePosition = leftBore.transform.position;
                        leftBore.transform.position += rotation * Vector3.right * .025f;
                        await StepPhysics();
                        Require(detector.holes.Contains(leftBore), "The offset must still overlap to test seating alignment.");
                        Members(shaft.gameObject, rotating);
                        Members(frame, stationary);
                        leftBore.transform.position = borePosition;
                        Members(frame, all);

                        leftScrew.SetActive(false);
                        Require(detector.holes.Contains(leftBore), "Unbolting a wall unexpectedly removed its shaft overlap.");
                        Members(shaft.gameObject, rotating);
                        Members(frame, frame, rightWall, rightScrew);
                        leftScrew.SetActive(true);
                        await StepPhysics();
                        Members(frame, all);
                    } else {
                        var ui = Object.FindFirstObjectByType<AddPropertiesUI>();
                        var manager = Get<SelectionManager>(ui, "selectionManager");
                        StateSystem.instance.ResetStates();
                        manager.SetCurrent(new ObjectSelection { gameObject = rightCollar, individual = true }, true);
                        Invoke(ui, "ObserveSelection");
                        ui.UpdateParam2("Low Profile HS");
                        var replacement = manager.current.gameObject;
                        var replacementClamp = NearestHole(replacement, center, HoleCollider.HoleType.Clamp);
                        Require(replacement != rightCollar && replacement.GetComponent<SavedObject>().id == "CLMP-Clamping-Low Profile HS" &&
                            detector.holes.Contains(replacementClamp),
                            "Variant regeneration did not replace and detect the compatible collar.");
                        var editedRotating = new[] { shaft.gameObject, leftCollar, replacement };
                        Members(shaft.gameObject, editedRotating);
                        Members(frame, stationary);

                        var editedPosition = replacement.transform.position;
                        replacement.transform.position += SeatCenter(rightBore, replacementClamp, 1) - replacementClamp.transform.position;
                        Members(frame, editedRotating.Concat(stationary).ToArray());
                        replacement.transform.position = editedPosition;
                        StateSystem.instance.Undo();
                        Members(frame, all);

                        var ids = all.Select(part => part.GetComponent<SavedObject>().ConnectionId).ToHashSet();
                        builds.buildPath = path;
                        Require(await (Task<bool>)Invoke(builds, "SaveAsync", false) && await builds.OpenPathAsync(path),
                            "The retained shaft build could not be saved and reopened.");
                        await StepPhysics();
                        var loaded = PartsManager.FindLoadedObjects();
                        Require(loaded.Count == all.Length && loaded.All(part => !all.Contains(part) &&
                            ids.Contains(part.GetComponent<SavedObject>().ConnectionId)), "Opening the build did not regenerate the saved assembly.");
                        var loadedFrame = loaded.Single(part => part.GetComponent<SavedObject>().id == "SNDF-1.00in");
                        Members(loadedFrame, loaded.ToArray());
                    }

                    (GameObject, HoleCollider, GameObject) Wall(int side) {
                        var wall = Generate($"BRNG-{strength}", center, side < 0 ? rotation * Quaternion.Euler(180, 0, 0) : rotation);
                        var mount = NearestHole(wall, framePosition);
                        var bore = NearestHole(wall, center);
                        var mountCenter = framePosition + axis * (side * (.5f + mount.holeData.depth * .5f));
                        wall.transform.position += mountCenter - mount.transform.position;
                        var screw = Generate("SCRW-1/2in", mountCenter + axis * (side * mount.holeData.depth * .5f),
                            Quaternion.LookRotation(axis * side, rotation * Vector3.up));
                        return (wall, bore, screw);
                    }

                    (GameObject, HoleCollider) Collar(string id, HoleCollider wall, int side) {
                        var generator = PartsManager.GetPartType(id).GetComponent<PartGenerator>();
                        PartParameterEditing.Load(generator, id);
                        var data = new PartPlacementData(generator, generator.GetComponent<PartType>(), placement.transform);
                        var before = PartsManager.FindLoadedObjects();
                        placement.StartPlacing(data);
                        var barePoint = center + axis * 2.25f;
                        AimAtShaft(shaft, barePoint);
                        Invoke(placement, "UpdatePosition");
                        var barePreview = Get<Displacement>(placement, "currentDisplacement");
                        AimAtShaft(shaft, SeatPointer(wall, side));
                        Set(placement, "attachmentTwist", side * 37f);
                        Invoke(placement, "UpdatePosition");
                        var preview = Get<Displacement>(placement, "currentDisplacement");
                        Invoke(placement, "Place");
                        placement.CancelPlacement();
                        var collar = PartsManager.FindLoadedObjects().Single(part => !before.Contains(part));
                        var clamp = NearestHole(collar, wall.transform.position, HoleCollider.HoleType.Clamp);
                        Require(Vector3.Distance(collar.transform.position, preview.translation.Position) < .001f &&
                            Quaternion.Angle(collar.transform.rotation, preview.rotation.Orientation) < .03f,
                            "Catalog collar commit differed from its preview: " + id);
                        var boreOffset = Quaternion.Inverse(collar.transform.rotation) * (clamp.transform.position - collar.transform.position);
                        Require(Vector3.Distance(barePreview.translation.Position + barePreview.rotation.Orientation * boreOffset, barePoint) < .001f,
                            "Catalog collar did not align with the bare shaft: " + id);
                        Require(Quaternion.Angle(preview.rotation.Orientation, barePreview.rotation.Orientation) > 36f,
                            "The shaft placement preview did not apply a collar twist: " + id);
                        CheckSeat(clamp, wall, side);
                        return (collar, clamp);
                    }
                }
                Debug.Log("Shaft retention passed: all four catalog collars through shaft-hover preview, twist and commit, Move repair, shared frame, single stop, gap, offset bore, unbolted wall, Tool 5 rotation, variant replacement, undo and file reopen.");
            }
            finally {
                placement.CancelPlacement();
                camera.transform.SetPositionAndRotation(cameraPose.position, cameraPose.rotation);
                Physics.simulationMode = oldSimulation;
                if (File.Exists(path)) File.Delete(path);
            }

            GameObject Generate(string id, Vector3 position, Quaternion? orientation = null) =>
                PartsManager.GeneratePart(id, position, orientation ?? rotation);
            Vector3 SeatCenter(HoleCollider wall, HoleCollider clamp, int side) =>
                wall.transform.position - axis * (side * (wall.holeData.depth + clamp.holeData.depth) * .5f);
            Vector3 SeatPointer(HoleCollider wall, int side, float distance = .28f) =>
                wall.transform.position - axis * (side * (wall.holeData.depth * .5f + distance));
            void AimAtShaft(Shaft shaft, Vector3 point) {
                camera.transform.SetPositionAndRotation(point - shaft.transform.right * 5,
                    Quaternion.LookRotation(shaft.transform.right, shaft.transform.up));
                InputSystem.Update();
                InputState.Change(Mouse.current.position, (Vector2)camera.WorldToScreenPoint(point));
                Physics.SyncTransforms();
                Require(cast.gameObject == shaft.gameObject && !MouseInput.overUI,
                    $"Placement pointer did not reach the shaft: hit={cast.gameObject}, overUI={MouseInput.overUI}.");
            }
            void CheckRepair(Shaft shaft, GameObject collar, HoleCollider clamp, HoleCollider wall) {
                Require(!shaft.gameObject.GetConnectedObjects().Contains(wall.holeData.part), "The legacy off-axis pose still grouped with the frame.");
                var keyboard = Object.FindFirstObjectByType<KeyboardTransformTool>();
                var manager = Get<SelectionManager>(keyboard, "selectionManager");
                var move = Get<MoveToolManager>(keyboard, "moveToolManager");
                manager.SetCurrent(new ObjectSelection { gameObject = collar, individual = true }, true, true);
                move.StartMoving();
                Require(placement.placing, "Move did not start on the legacy collar.");
                AimAtShaft(shaft, SeatPointer(wall, -1, .20f));
                Invoke(placement, "UpdatePosition");
                Invoke(placement, "Place");
                var movement = Get<MovementManager>(placement, "movementManager");
                Get<Pivot>(movement, "movementPivot").transform.DOComplete();
                Invoke(movement, "Update");
                placement.CancelPlacement();
                CheckSeat(clamp, wall, -1);
                manager.ClearCurrent(false, true, true);
            }
            void CheckSeat(HoleCollider clamp, HoleCollider wall, int side) {
                var expected = SeatCenter(wall, clamp, side);
                Require(Vector3.Distance(clamp.transform.position, expected) < .001f &&
                    Mathf.Abs(Vector3.Dot(clamp.transform.forward, axis)) > .9999f,
                    $"Shaft hover missed the collar bore seat on side {side} for {clamp.holeData.part.GetComponent<SavedObject>().id}. " +
                    $"Bore displacement from seat: {(clamp.transform.position - expected):F5} in.");
            }
        }

        private static string PartIds(List<GameObject> parts) => parts == null ? "" :
            string.Join(", ", parts.Select(part => part.GetComponent<SavedObject>().id));

        private static async Task CheckChannelMotorRetention() {
            var oldSimulation = Physics.simulationMode;
            var placement = Object.FindFirstObjectByType<Placement>();
            var shaftRule = placement.GetComponent<ShaftPlaceDisplacement>();
            var cast = Get<MouseCast>(shaftRule, "mouseCast");
            var face = Get<HoleFace>(shaftRule, "currentHoleFace");
            var hover = GameObject.Find("Hover Hole Selection Manager").GetComponent<HoverSelector>();
            var camera = cast.GetComponent<Camera>();
            var cameraPose = new Pose(camera.transform.position, camera.transform.rotation);
            var rotation = Quaternion.Euler(18, 42, 11);
            var center = new Vector3(130, 80, 85);
            try {
                Physics.simulationMode = SimulationMode.Script;
                SceneBuild.GenerateBuild(SceneBuild.DefaultBuild);
                await StepPhysics();
                var channel = PartsManager.GeneratePart("CCHL-1x5-5", center, rotation);
                var outerNormal = channel.transform.up;
                var shaftAxis = -outerNormal;
                var mount = NearestHole(channel, channel.transform.TransformPoint(new Vector3(0, 1.22f, -.25f)));
                Aim(mount.transform.position, outerNormal, mount.transform.up);
                Require(face.gameObject.activeInHierarchy && face.hole == mount.holeData, "The motor preview did not target the channel mount.");
                var motor = Place("MOTR-11W").GetComponent<Motor>();
                var socket = motor.ShaftHole;
                var mountHoles = motor.GetComponentsInChildren<HoleCollider>().Where(hole => hole.holeType == HoleCollider.HoleType.Threaded);
                var screws = new List<GameObject>();
                foreach (var motorMount in mountHoles) {
                    var hole = NearestHole(channel, motorMount.transform.position);
                    Aim(hole.transform.position, shaftAxis, hole.transform.up, .6f);
                    Require(face.gameObject.activeInHierarchy && face.hole == hole.holeData, "The mounting screw did not target the channel inside face.");
                    screws.Add(Place("SCRW-1/2in"));
                }

                await StepPhysics();
                var wallBores = channel.GetComponentsInChildren<HoleCollider>()
                    .Where(hole => Mathf.Abs(Vector3.Dot(hole.transform.forward, shaftAxis)) > .9999f &&
                        Vector3.ProjectOnPlane(hole.transform.position - socket.transform.position, shaftAxis).magnitude < .001f)
                    .OrderBy(hole => Vector3.Dot(hole.transform.position - socket.transform.position, shaftAxis)).ToArray();
                Require(wallBores.Length == 2, "The shaft should pass through both channel walls.");
                var near = wallBores[0];
                var far = wallBores[1];
                Aim(near.transform.position, shaftAxis, near.transform.up, .6f);
                Require(face.gameObject.activeInHierarchy && face.hole == near.holeData, "The shaft preview did not target the channel bore.");
                var inserted = motor.GetShaftDisplacement(4, false);
                Require(inserted != null, "The motor shaft bore must be free after mounting the motor.");

                var shaftGenerator = PartsManager.GetPartType("SHFT").GetComponent<PartGenerator>();
                PartParameterEditing.Load(shaftGenerator, "SHFT-Normal-4");
                var shaftData = new PartPlacementData(shaftGenerator, shaftGenerator.GetComponent<PartType>(), placement.transform);
                Require(shaftRule.TryGetDisplacement(shaftData, out var nearInsertion) &&
                    Vector3.Distance(nearInsertion.translation.Position, inserted.translation.Position) < .001f,
                    "The near wall bore did not target its mounted motor.");
                Aim(far.transform.position, shaftAxis, far.transform.up);
                Require(face.gameObject.activeInHierarchy && face.hole == far.holeData, "The shaft preview did not target the far wall bore.");
                var shaft = Place("SHFT-Normal-4").GetComponent<Shaft>();
                Require(Vector3.Distance(shaft.transform.position, inserted.translation.Position) < .001f,
                    "Catalog placement through the far wall missed the seated position in the motor.");
                Aim(far.transform.position - shaftAxis * (far.holeData.depth * .5f + .23f), -channel.transform.forward, outerNormal);
                Require(cast.gameObject == shaft.gameObject, "Collar placement did not hit the shaft.");
                var collar = Place("CLMP-Normal-Normal");
                var clamp = NearestHole(collar, far.transform.position, HoleCollider.HoleType.Clamp);
                var all = screws.Concat(new[] { channel, motor.gameObject, shaft.gameObject, collar }).ToArray();
                await StepPhysics();
                var detector = shaft.holeDetector;
                var seatError = clamp.transform.position + shaftAxis * ((clamp.holeData.depth + far.holeData.depth) * .5f) - far.transform.position;
                Debug.Log($"Channel motor retention: socket={detector.holes.Contains(socket)}, " +
                    $"near wall={detector.holes.Contains(wallBores[0])}, far wall={detector.holes.Contains(far)}, " +
                    $"clamp={detector.holes.Contains(clamp)}, seat error={seatError:F5}, " +
                    $"screws={string.Join(" / ", screws.Select(screw => PartIds(screw.GetComponent<Screw>().GetAttachedParts())))}.");
                Require(seatError.magnitude < .001f, "The catalog collar did not seat against the far channel wall.");
                Members(channel, all);
                Members(shaft.gameObject, all);
                Members(collar, all);

                // Match the saved examples: the collar is seated while the shaft has been pushed too far into the motor.
                shaft.transform.rotation *= Quaternion.Euler(0, 180, 90);
                shaft.transform.position -= shaftAxis * .1635f;
                await StepPhysics();
                Require(socket.IsOccupiedBy(shaft.holeDetector), "The over-inserted shaft must still own its motor socket.");
                Require(!shaft.gameObject.TryGetGroup(out List<GameObject> _) && motor.GetShaftDisplacement(4, false) == null,
                    "The over-inserted shaft grouped or its motor accepted another shaft.");
                var beforeReseat = new Pose(shaft.transform.position, shaft.transform.rotation);
                StateSystem.instance.ResetStates();
                CompleteShaftMove(shaft, placement, inserted.translation.Position, beforeReseat.rotation,
                    () => Aim(near.transform.position, shaftAxis, near.transform.up, .6f));
                await StepPhysics();
                Members(shaft.gameObject, all);
                var beforeUndo = StateSystem.curIndex;
                StateSystem.instance.Undo();
                shaft.transform.DOComplete();
                await StepPhysics();
                Require(StateSystem.curIndex == beforeUndo - 1 &&
                    Vector3.Distance(shaft.transform.position, beforeReseat.position) < .001f &&
                    !shaft.gameObject.TryGetGroup(out List<GameObject> _), "Undo did not restore the unseated shaft.");
                StateSystem.instance.Redo();
                shaft.transform.DOComplete();
                await StepPhysics();
                Members(collar, all);

                var ui = Object.FindFirstObjectByType<AddPropertiesUI>();
                var manager = Get<SelectionManager>(ui, "selectionManager");
                manager.SetCurrent(new ObjectSelection { gameObject = shaft.gameObject, individual = true }, true, true);
                Invoke(ui, "ObserveSelection");
                ui.UpdateParam2("4.5");
                var resized = manager.current.gameObject.GetComponent<Shaft>();
                Require(resized != shaft && Mathf.Abs(resized.ShaftLength - 4.5f) < .001f &&
                    Vector3.Distance(resized.transform.position, inserted.translation.Position + shaftAxis * .25f) < .001f &&
                    Quaternion.Angle(resized.transform.rotation, beforeReseat.rotation) < .03f, "Resizing moved the motor end or changed the shaft roll.");
                Members(collar, all.Select(part => part == shaft.gameObject ? resized.gameObject : part).ToArray());
                StateSystem.instance.Undo();
                Members(collar, all);

                Invoke(ui, "ObserveSelection");
                ui.UpdateParam2("3");
                var shortened = manager.current.gameObject.GetComponent<Shaft>();
                Require(shortened != shaft && Mathf.Abs(shortened.ShaftLength - 3f) < .001f &&
                    Vector3.Distance(shortened.transform.position, inserted.translation.Position - shaftAxis * .5f) < .001f &&
                    !shortened.gameObject.TryGetGroup(out List<GameObject> _), "Shortening must keep the socket end seated and release an out-of-reach collar.");
                StateSystem.instance.Undo();
                Members(collar, all);
                Debug.Log("Channel motor retention passed: catalog placement through both walls, both mounting screws, over-insertion rejection, Move into the owned socket with original roll, and socket-anchored lengthening and shortening with undo.");
                await CheckMotorRetainedStack(shaft, motor, near, clamp, all);
            }
            finally {
                placement.CancelPlacement();
                camera.transform.SetPositionAndRotation(cameraPose.position, cameraPose.rotation);
                Physics.simulationMode = oldSimulation;
            }

            void Aim(Vector3 point, Vector3 normal, Vector3 up, float distance = 4) {
                camera.transform.SetPositionAndRotation(point + normal * distance, Quaternion.LookRotation(-normal, up));
                InputSystem.Update();
                InputState.Change(Mouse.current.position, (Vector2)camera.WorldToScreenPoint(point));
                Physics.SyncTransforms();
                hover.Update();
            }

            GameObject Place(string id) {
                var generator = PartsManager.GetPartType(id).GetComponent<PartGenerator>();
                PartParameterEditing.Load(generator, id);
                var before = PartsManager.FindLoadedObjects();
                placement.StartPlacing(new PartPlacementData(generator, generator.GetComponent<PartType>(), placement.transform));
                Invoke(placement, "UpdatePosition");
                Invoke(placement, "Place");
                placement.CancelPlacement();
                return PartsManager.FindLoadedObjects().Single(part => !before.Contains(part));
            }
        }

        private static async Task CheckMotorRetainedStack(Shaft shaft, Motor motor, HoleCollider wall, HoleCollider farStop, GameObject[] assembly) {
            var motorBody = motor.gameObject;
            var shaftBody = shaft.gameObject;
            var axis = motor.ShaftHole.transform.forward;
            var rotation = Quaternion.LookRotation(axis, wall.transform.up);
            var wallFace = wall.transform.position + axis * wall.holeData.depth * .5f;
            var spacer = Add("SPCR-Nylon-1/4in", wallFace);
            var gear = Add("GEAR-High Strength v2-36T", Face(spacer) + axis * .05f);
            var lockBar = Add("LKBR-Metal", Face(gear));
            var innerStop = Add("CLMP-Normal-Normal", Face(lockBar));
            var gearBody = gear.holeData.part;
            var innerCollar = innerStop.holeData.part;
            var all = assembly.Concat(new[] { spacer.holeData.part, gearBody, lockBar.holeData.part, innerCollar }).ToArray();
            await StepPhysics();
            Require(new[] { wall, spacer, gear, lockBar, innerStop, farStop }.All(shaft.holeDetector.holes.Contains) &&
                !shaft.GetAttachedParts().Contains(gearBody), "The gear stack must be detected outside the between-collars group.");
            Members(gearBody, all);
            Members(shaftBody, all);
            Members(motorBody, all);

            var tool = Object.FindFirstObjectByType<SimulationTool>();
            var startingGear = gearBody.transform.rotation;
            var startingWall = wall.holeData.part.transform.rotation;
            Require(tool.Begin(motorBody), "The motor could not drive the captured gear stack in Tool 5.");
            tool.Seek(1);
            Require(Quaternion.Angle(startingGear, gearBody.transform.rotation) > 1f &&
                Quaternion.Angle(startingWall, wall.holeData.part.transform.rotation) < .01f, "Tool 5 must spin the gear within its stationary wall.");
            tool.Cancel();

            var innerPosition = innerCollar.transform.position;
            innerCollar.transform.position += axis * .025f;
            Require(!InShaftGroup(), "Excess total endplay retained the gear stack.");
            innerCollar.transform.position = innerPosition;
            var spacerPosition = spacer.transform.position;
            spacer.transform.position += rotation * Vector3.right * .025f;
            Require(!InShaftGroup(), "An offset spacer bore retained the gear stack.");
            spacer.transform.position = spacerPosition;
            innerCollar.SetActive(false);
            await StepPhysics();
            Require(!InShaftGroup(), "Removing the inner stop retained the gear stack.");
            innerCollar.SetActive(true);
            await StepPhysics();
            var farCollar = farStop.holeData.part;
            var farPosition = farCollar.transform.position;
            farCollar.transform.position -= axis * .025f;
            Require(!InShaftGroup(), "A gap at the far wall let the motor retain the gear stack.");
            farCollar.transform.position = farPosition;
            Members(gearBody, all);

            var ui = Object.FindFirstObjectByType<AddPropertiesUI>();
            var selection = Get<SelectionManager>(ui, "selectionManager");
            StateSystem.instance.ResetStates();
            selection.SetCurrent(new ObjectSelection { gameObject = innerCollar, individual = true }, true, true);
            Invoke(ui, "ObserveSelection");
            ui.UpdateParam1("Clamping");
            var changed = selection.current.gameObject;
            var changedClamp = NearestHole(changed, Face(lockBar), HoleCollider.HoleType.Clamp);
            Require(changed != innerCollar && changed.GetComponent<SavedObject>().id == "CLMP-Clamping-Normal",
                "The inner collar did not change to the clamping variant.");
            changed.transform.position += Face(lockBar) + axis * changedClamp.holeData.depth * .5f - changedClamp.transform.position;
            await StepPhysics();
            Members(gearBody, all.Select(part => part == innerCollar ? changed : part).ToArray());
            StateSystem.instance.Undo();
            await StepPhysics();
            Members(gearBody, all);

            var builds = Object.FindFirstObjectByType<BuildsManager>();
            var path = Path.Combine(Path.GetTempPath(), $"protobot-motor-stack-{Guid.NewGuid():N}.pbb");
            try {
                builds.buildPath = path;
                Require(await (Task<bool>)Invoke(builds, "SaveAsync", false) && await builds.OpenPathAsync(path),
                    "The motor-retained gear stack could not be saved and reopened.");
                await StepPhysics();
                var loaded = PartsManager.FindLoadedObjects();
                Require(loaded.Count == all.Length && !loaded.Contains(gearBody), "The gear stack build did not reopen.");
                Members(loaded.Single(part => part.GetComponent<SavedObject>().id == "GEAR-High Strength v2-36T"), loaded.ToArray());
            }
            finally {
                if (File.Exists(path)) File.Delete(path);
            }
            Debug.Log("Motor-retained gear stack passed: catalog spacer, 36T gear and lock bar with .050 in of endplay, both stops, offset bore, Tool 5, collar variant, undo and reopen.");

            HoleCollider Add(string id, Vector3 face) {
                var part = PartsManager.GeneratePart(id, face, rotation);
                var hole = NearestHole(part, face, id.StartsWith("CLMP-") ? HoleCollider.HoleType.Clamp : HoleCollider.HoleType.Normal);
                part.transform.position += face + axis * hole.holeData.depth * .5f - hole.transform.position;
                return hole;
            }

            Vector3 Face(HoleCollider hole) => hole.transform.position + axis * hole.holeData.depth * .5f;
            bool InShaftGroup() => gearBody.TryGetGroup(out List<GameObject> group) && group.Contains(shaftBody);
        }

        private static void CompleteShaftMove(Shaft shaft, Placement placement, Vector3 expectedPosition, Quaternion expectedRotation, Action aim) {
            var keyboard = Object.FindFirstObjectByType<KeyboardTransformTool>();
            var manager = Get<SelectionManager>(keyboard, "selectionManager");
            var move = Get<MoveToolManager>(keyboard, "moveToolManager");
            manager.SetCurrent(new ObjectSelection { gameObject = shaft.gameObject, individual = true }, true, true);
            move.StartMoving();
            Require(placement.placing, "Move did not start on the shaft.");
            aim();
            Invoke(placement, "UpdatePosition");
            var preview = Get<Displacement>(placement, "currentDisplacement");
            Require(Vector3.Distance(preview.translation.Position, expectedPosition) < .001f &&
                Quaternion.Angle(preview.rotation.Orientation, expectedRotation) < .03f, "Move preview missed the shaft seat or changed its roll.");
            Invoke(placement, "Place");
            var movement = Get<MovementManager>(placement, "movementManager");
            Get<Pivot>(movement, "movementPivot").transform.DOComplete();
            Invoke(movement, "Update");
            placement.CancelPlacement();
            manager.ClearCurrent(false, true, true);
            Require(Vector3.Distance(shaft.transform.position, expectedPosition) < .001f &&
                Quaternion.Angle(shaft.transform.rotation, expectedRotation) < .03f, "Move commit changed the seated shaft pose.");
        }

        private static async Task CheckMotorShaftRetention() {
            var oldSimulation = Physics.simulationMode;
            var builds = Object.FindFirstObjectByType<BuildsManager>();
            var path = Path.Combine(Path.GetTempPath(), $"protobot-motor-shaft-{Guid.NewGuid():N}.pbb");
            var rotation = Quaternion.Euler(18, 42, 11);
            var axis = rotation * Vector3.forward;
            var center = new Vector3(95, 80, 85);
            try {
                Physics.simulationMode = SimulationMode.Script;
                foreach (var (wattage, strength, variant, flipped) in new[] {
                    ("11W", "Normal", "CLMP-Normal-Normal", false),
                    ("5.5W", "Normal", "CLMP-Clamping-Normal", true),
                    ("11W", "High Strength", "CLMP-Clamping-Low Profile HS", false),
                    ("5.5W", "High Strength", "CLMP-Clamping-High Strength", true)
                }) {
                    SceneBuild.GenerateBuild(SceneBuild.DefaultBuild);
                    await StepPhysics();
                    var motor = Generate("MOTR-" + wattage, center).GetComponent<Motor>();
                    var socket = motor.ShaftHole;
                    var motorMount = NearestHole(motor.gameObject, socket.transform.position, HoleCollider.HoleType.Threaded);
                    var motorFace = motorMount.transform.position + axis * motorMount.holeData.depth * .5f;
                    var spacerA = Generate("SPCR-Nylon-1/2in", motorFace + axis * .25f);
                    var spacerB = Generate("SPCR-Nylon-1/2in", motorFace + axis * .75f);
                    var wall = Generate("BRNG-" + strength, socket.transform.position);
                    var wallBore = NearestHole(wall, socket.transform.position);
                    var wallMount = NearestHole(wall, motorFace);
                    wall.transform.position += Vector3.ProjectOnPlane(socket.transform.position - wallBore.transform.position, axis) +
                        Vector3.Project(motorFace + axis * (1f + wallMount.holeData.depth * .5f) - wallMount.transform.position, axis);
                    var screw = Generate("SCRW-1.50in", wallMount.transform.position + axis * wallMount.holeData.depth * .5f);
                    var insertion = motor.GetShaftDisplacement(4, strength == "High Strength");
                    Require(insertion != null, "The motor socket must be open before inserting the shaft.");
                    var shaftBody = PartsManager.GeneratePart($"SHFT-{strength}-4", insertion.translation.Position,
                        flipped ? rotation * Quaternion.Euler(0, 180, 0) : rotation);
                    var shaft = shaftBody.GetComponent<Shaft>();
                    var collar = Generate(variant, wallBore.transform.position);
                    var clamp = NearestHole(collar, wallBore.transform.position, HoleCollider.HoleType.Clamp);
                    var seatedCenter = wallBore.transform.position - axis * ((wallBore.holeData.depth + clamp.holeData.depth) * .5f);
                    collar.transform.position += seatedCenter - clamp.transform.position;
                    var fixedParts = new[] { motor.gameObject, wall, spacerA, spacerB, screw };
                    var all = fixedParts.Append(shaftBody).Append(collar).ToArray();
                    await StepPhysics();
                    Debug.Log($"Motor shaft retention {wattage}/{strength}: socket={shaft.holeDetector.holes.Contains(socket)}, " +
                        $"wall={shaft.holeDetector.holes.Contains(wallBore)}, clamp={shaft.holeDetector.holes.Contains(clamp)}; " +
                        $"fixed screw attachments: {PartIds(screw.GetComponent<Screw>().GetAttachedParts())}.");
                    bool compatible = wattage != "5.5W" || strength != "High Strength";
                    Require(shaft.holeDetector.holes.Contains(socket) == compatible && shaft.holeDetector.holes.Contains(wallBore) &&
                        shaft.holeDetector.holes.Contains(clamp) &&
                        new HashSet<GameObject>(screw.GetComponent<Screw>().GetAttachedParts() ?? new List<GameObject>()).SetEquals(fixedParts.Where(part => part != screw)),
                        "The catalog fixture must detect its socket, collar and wall, with the wall rigidly fastened to the motor.");
                    if (!compatible) {
                        Members(shaftBody, shaftBody, collar);
                        Members(collar, shaftBody, collar);
                        Members(motor.gameObject, fixedParts);
                        Require(!Object.FindFirstObjectByType<SimulationTool>().Begin(motor.gameObject),
                            "The 5.5 W motor's standard bore drove a high-strength shaft.");
                        continue;
                    }
                    Members(motor.gameObject, all);
                    Members(shaftBody, all);
                    Members(collar, all);

                    var tool = Object.FindFirstObjectByType<SimulationTool>();
                    var poses = all.ToDictionary(part => part, part => new Pose(part.transform.position, part.transform.rotation));
                    Require(tool.Begin(motor.gameObject), "The retained shaft did not pick up the motor drive in Tool 5.");
                    tool.Seek(1);
                    foreach (var part in new[] { shaftBody, collar })
                        Require(Quaternion.Angle(poses[part].rotation, part.transform.rotation) > 1f, "Tool 5 did not turn: " + part.name);
                    foreach (var part in fixedParts)
                        Require(Vector3.Distance(part.transform.position, poses[part].position) < .001f &&
                            Quaternion.Angle(part.transform.rotation, poses[part].rotation) < .01f, "Tool 5 moved a fixed part: " + part.name);
                    tool.Cancel();

                    if (wattage != "11W" || strength != "Normal") continue;
                    shaftBody.transform.position += axis * .025f;
                    Disconnected("A shaft short of the bottom of the socket grouped with the frame.");
                    shaftBody.transform.position -= axis * .05f;
                    Disconnected("A shaft extending past the socket floor grouped with the frame.");
                    shaftBody.transform.position = poses[shaftBody].position;
                    Members(motor.gameObject, all);

                    var socketPosition = socket.transform.position;
                    socket.transform.position += rotation * Vector3.up * .02f;
                    Disconnected("An off-axis motor socket retained the shaft.");
                    socket.transform.position = socketPosition;
                    Members(collar, all);

                    collar.transform.position -= axis * .025f;
                    Disconnected("A collar with a gap at the wall grouped with the frame.");
                    collar.transform.position = poses[collar].position + axis * (wallBore.holeData.depth + clamp.holeData.depth);
                    await StepPhysics();
                    Require(shaft.holeDetector.holes.Contains(clamp), "The wrong-face collar must still grip the shaft.");
                    Disconnected("A collar on the far face of the wall grouped with the frame.");
                    collar.transform.position = poses[collar].position;
                    await StepPhysics();
                    Members(collar, all);

                    screw.SetActive(false);
                    Disconnected("A motor and wall on separate frames retained the shaft.");
                    screw.SetActive(true);
                    await StepPhysics();
                    Members(collar, all);
                    collar.SetActive(false);
                    Disconnected("The motor socket alone retained the shaft.");
                    collar.SetActive(true);
                    await StepPhysics();
                    Members(collar, all);

                    var ids = all.Select(part => part.GetComponent<SavedObject>().ConnectionId).ToHashSet();
                    builds.buildPath = path;
                    Require(await (Task<bool>)Invoke(builds, "SaveAsync", false) && await builds.OpenPathAsync(path),
                        "Could not reopen a motor-retained shaft assembly.");
                    await StepPhysics();
                    var loaded = PartsManager.FindLoadedObjects();
                    Require(loaded.Count == all.Length && loaded.All(part => !all.Contains(part) &&
                        ids.Contains(part.GetComponent<SavedObject>().ConnectionId)), "Opening the build did not restore the saved motor assembly.");
                    Members(loaded.Single(part => part.TryGetComponent<Motor>(out _)), loaded.ToArray());

                    void Disconnected(string message) {
                        Require(!shaftBody.TryGetGroup(out List<GameObject> _) && !collar.TryGetGroup(out List<GameObject> _), message);
                    }
                }
                Debug.Log("Motor shaft retention passed: catalog motor mounts, both shaft orientations, normal and high-strength shafts, socket fit and depth, collar seating and direction, shared frame, single stop, Tool 5, and file reopen.");
            }
            finally {
                Physics.simulationMode = oldSimulation;
                if (File.Exists(path)) File.Delete(path);
            }

            GameObject Generate(string id, Vector3 position) => PartsManager.GeneratePart(id, position, rotation);
        }

        private static async Task StepPhysics() {
            for (int i = 0; i < 4; i++) {
                Physics.SyncTransforms();
                Physics.Simulate(.02f);
                int frame = Time.frameCount;
                while (Time.frameCount == frame) await Task.Yield();
            }
        }

        private static async Task CheckHighStrengthCollarDrive() {
            var placement = Object.FindFirstObjectByType<Placement>();
            var cast = Get<MouseCast>(placement.GetComponent<ShaftAxisPlaceDisplacement>(), "mouseCast");
            var camera = cast.GetComponent<Camera>();
            var cameraPose = new Pose(camera.transform.position, camera.transform.rotation);
            var hover = GameObject.Find("Hover Hole Selection Manager").GetComponent<HoverSelector>();
            var tool = Object.FindFirstObjectByType<SimulationTool>();
            var builds = Object.FindFirstObjectByType<BuildsManager>();
            var path = Path.Combine(Path.GetTempPath(), $"protobot-end-collar-{Guid.NewGuid():N}.pbb");
            var properties = Object.FindFirstObjectByType<AddPropertiesUI>();
            var selection = Get<SelectionManager>(properties, "selectionManager");
            var oldSimulation = Physics.simulationMode;
            var rotation = Quaternion.Euler(19, 34, 12);
            var axis = rotation * Vector3.forward;
            var up = rotation * Vector3.up;
            var right = rotation * Vector3.right;
            var center = new Vector3(85, 83, 90);
            try {
                Physics.simulationMode = SimulationMode.Script;
                foreach (var (variant, depth) in new[] { ("High Strength", .5f), ("Low Profile HS", .25f) }) {
                    SceneBuild.GenerateBuild(SceneBuild.DefaultBuild);
                    await StepPhysics();
                    var initial = PartsManager.GeneratePart("SHFT-High Strength-4", center + axis * .7f, rotation);
                    var collarCenter = center + axis * 2.06f;
                    Aim(collarCenter, -right, up);
                    Require(cast.gameObject == initial, "The collar placement pointer missed the high-strength shaft.");
                    var collar = Place("CLMP-Clamping-" + variant);
                    var clamp = NearestHole(collar, collarCenter, HoleCollider.HoleType.Clamp);
                    Require(Vector3.Distance(clamp.transform.position, collarCenter) < .001f && Mathf.Abs(clamp.holeData.depth - depth) < .001f,
                        "Catalog placement missed the variant's authored clamp bore: " + variant);
                    Object.Destroy(initial);
                    await StepPhysics();

                    var motor = PartsManager.GeneratePart("MOTR-11W", center - axis * 2, rotation).GetComponent<Motor>();
                    var socket = motor.ShaftHole;
                    motor.transform.rotation = Quaternion.FromToRotation(socket.transform.forward, axis) * motor.transform.rotation;
                    motor.transform.position += center - motor.GetShaftDisplacement(4, true).translation.Position;
                    Aim(socket.transform.position, axis, up);
                    var shaft = Place("SHFT-High Strength-4").GetComponent<Shaft>();
                    Require(Vector3.Distance(shaft.transform.position, center) < .001f, "Catalog shaft placement missed the 11 W motor seat.");
                    await StepPhysics();
                    Require(clamp.IsOccupiedBy(shaft.holeDetector) && socket.IsOccupiedBy(shaft.holeDetector),
                        "The motor socket and partially engaged collar must both detect the shaft.");
                    Debug.Log($"High-strength end collar {variant}: bore center is .060 inch beyond the tip, with {depth * .5f - .06f:F3} inch of engagement.");
                    var wall = PartsManager.GeneratePart("BRNG-High Strength", collarCenter, rotation);
                    var wallBore = NearestHole(wall, collarCenter, HoleCollider.HoleType.Normal);
                    wall.transform.position += collarCenter - wallBore.transform.position - axis * ((depth + wallBore.holeData.depth) * .5f);
                    var stationary = new[] { motor.gameObject, wall };
                    await StepPhysics();
                    Require(wallBore.IsOccupiedBy(shaft.holeDetector), "The flush bearing must detect the shaft.");
                    CheckRotation(shaft.gameObject, shaft, new[] { shaft.gameObject, collar }, stationary);
                    CheckRotation(motor.gameObject, shaft, new[] { shaft.gameObject, collar }, stationary);
                    Members(shaft.gameObject, shaft.gameObject, collar);
                    Members(collar, shaft.gameObject, collar);
                    Require(!motor.gameObject.TryGetGroup(out List<GameObject> _) && !wall.TryGetGroup(out List<GameObject> _),
                        "An unfastened wall and the socket retained the shaft.");

                    var motorPose = motor.transform.position;
                    motor.transform.position -= axis * .025f;
                    Require(!tool.Begin(motor.gameObject), "A motor socket short of its shaft seat transmitted torque.");
                    motor.transform.position = motorPose;

                    var collarPose = collar.transform.position;
                    collar.transform.position += right * .012f;
                    CheckRotation(shaft.gameObject, shaft, new[] { shaft.gameObject }, stationary.Append(collar).ToArray());
                    Require(!shaft.gameObject.TryGetGroup(out List<GameObject> _) && !collar.TryGetGroup(out List<GameObject> _),
                        "A radially misaligned collar gripped the shaft.");
                    collar.transform.position = collarPose + axis * (depth * .5f - .06f);
                    CheckRotation(shaft.gameObject, shaft, new[] { shaft.gameObject }, stationary.Append(collar).ToArray());
                    collar.transform.position = collarPose;
                    await StepPhysics();

                    StateSystem.instance.ResetStates();
                    selection.SetCurrent(new ObjectSelection { gameObject = collar, individual = true }, true, true);
                    Invoke(properties, "ObserveSelection");
                    var other = variant == "High Strength" ? "Low Profile HS" : "High Strength";
                    properties.UpdateParam2(other);
                    var replacement = selection.current.gameObject;
                    Require(replacement != collar && replacement.GetComponent<SavedObject>().id == "CLMP-Clamping-" + other,
                        "The collar variant was not replaced through the property editor.");
                    Members(shaft.gameObject, shaft.gameObject, replacement);
                    Members(replacement, shaft.gameObject, replacement);
                    CheckRotation(motor.gameObject, shaft, new[] { shaft.gameObject, replacement }, stationary);
                    StateSystem.instance.Undo();
                    Members(collar, shaft.gameObject, collar);

                    var moving = new[] { shaft.gameObject, collar };
                    await CheckRoundCollarInOpening(shaft, clamp, moving, stationary);
                    if (variant == "High Strength") {
                        var thread = NearestHole(collar, collarCenter, HoleCollider.HoleType.Threaded);
                        var boltAxis = thread.transform.forward;
                        var entry = collar.GetComponentsInChildren<HoleCollider>().Single(hole => hole.holeType == HoleCollider.HoleType.Normal);
                        var face = entry.transform.position + boltAxis * (entry.holeData.depth * .5f);
                        var collarSurface = collar.GetComponent<MeshCollider>();
                        Require(collarSurface.Raycast(new Ray(face + axis * .09f + boltAxis, -boltAxis), out var skin, 2f) &&
                            Mathf.Abs(Vector3.Dot(skin.point - face, boltAxis)) < .001f,
                            "The clamping screw entry must open on the collar's exterior CAD face.");

                        var clippedScrew = PartsManager.GeneratePart("SCRW-1/2in", face - boltAxis * .09616f,
                            Quaternion.LookRotation(boltAxis, axis));
                        await StepPhysics();
                        Require(!clippedScrew.GetComponent<Screw>().CanFormConnection,
                            "A screw embedded at the old collar origin still formed a joint.");
                        Object.Destroy(clippedScrew);
                        await StepPhysics();
                        Aim(face, boltAxis, axis);
                        var seatedScrew = Place("SCRW-1/2in");
                        await StepPhysics();
                        Require(Vector3.Distance(seatedScrew.transform.position, face) < .001f &&
                            seatedScrew.GetComponent<Screw>().GetAttachedParts()?.Contains(collar) == true,
                            "Normal screw placement did not seat at the outside of the catalog collar.");
                        Object.Destroy(seatedScrew);
                        await StepPhysics();

                        var spacer = MakeCollarSleeve(face, Quaternion.LookRotation(boltAxis, axis));
                        var spacerBore = NearestHole(spacer, face);
                        var shoulder = face + boltAxis * spacerBore.holeData.depth;
                        var plate = PartsManager.GeneratePart("PLTE-3-3", face, Quaternion.LookRotation(boltAxis, axis));
                        var plateBore = NearestHole(plate, face);
                        plate.transform.rotation = Quaternion.FromToRotation(plateBore.transform.forward, boltAxis) * plate.transform.rotation;
                        plate.transform.position += shoulder + boltAxis * (plateBore.holeData.depth * .5f) - plateBore.transform.position;
                        var outermost = collar.GetComponent<MeshFilter>().sharedMesh.vertices.Max(vertex =>
                            Vector3.Dot(collar.transform.TransformPoint(vertex) - face, boltAxis));
                        Require(Vector3.Dot(shoulder - face, boltAxis) > outermost, "The plate crosses the collar's outer envelope.");
                        var screw = PartsManager.GeneratePart("SCRW-5/8in", shoulder + boltAxis * plateBore.holeData.depth,
                            Quaternion.LookRotation(boltAxis, axis));
                        await StepPhysics();
                        Require(screw.GetComponent<Screw>().GetAttachedParts()?.ToHashSet().SetEquals(new[] { plate, spacer, collar }) == true,
                            "The follower plate and sleeve must be fastened to the collar's threaded bore.");
                        spacer.SetActive(false);
                        await StepPhysics();
                        Require(!plate.TryGetGroup(out List<GameObject> _), "A plate followed the screw across an unsupported gap.");
                        spacer.SetActive(true);
                        await StepPhysics();
                        moving = moving.Append(plate).Append(spacer).Append(screw).ToArray();
                        Members(plate, moving);
                        Members(shaft.gameObject, moving);
                        CheckRotation(collar, shaft, moving, stationary);
                        CheckRotation(motor.gameObject, shaft, moving, stationary);
                    }

                    var movingIds = moving.Select(part => part.GetComponent<SavedObject>().ConnectionId).ToHashSet();
                    builds.buildPath = path;
                    Require(await (Task<bool>)Invoke(builds, "SaveAsync", false) && await builds.OpenPathAsync(path),
                        "The end-mounted collar build could not be saved and reopened.");
                    await StepPhysics();
                    var loaded = PartsManager.FindLoadedObjects();
                    moving = loaded.Where(part => movingIds.Contains(part.GetComponent<SavedObject>().ConnectionId)).ToArray();
                    var loadedShaft = moving.Single(part => part.TryGetComponent<Shaft>(out _)).GetComponent<Shaft>();
                    var loadedMotor = loaded.Single(part => part.TryGetComponent<Motor>(out _));
                    Require(moving.Length == movingIds.Count && loaded.Count == moving.Length + stationary.Length, "Reopen lost an assembly member.");
                    foreach (var member in moving) Members(member, moving);
                    CheckRotation(loadedMotor, loadedShaft, moving, loaded.Except(moving).ToArray());
                }
                Debug.Log("High-strength end collars passed: both catalog depths, shaft and motor drive, flush bearing, offset and zero grip, variant replacement, bolted follower, undo and file reopen.");
            }
            finally {
                tool.Cancel();
                placement.CancelPlacement();
                camera.transform.SetPositionAndRotation(cameraPose.position, cameraPose.rotation);
                Physics.simulationMode = oldSimulation;
                if (File.Exists(path)) File.Delete(path);
            }

            void Aim(Vector3 point, Vector3 normal, Vector3 screenUp) {
                camera.transform.SetPositionAndRotation(point + normal * .8f, Quaternion.LookRotation(-normal, screenUp));
                InputSystem.Update();
                InputState.Change(Mouse.current.position, (Vector2)camera.WorldToScreenPoint(point));
                Physics.SyncTransforms();
                hover.Update();
            }
            GameObject Place(string id) {
                var type = PartsManager.GetPartType(id);
                var generator = type.GetComponent<PartGenerator>();
                PartParameterEditing.Load(generator, id);
                var before = PartsManager.FindLoadedObjects();
                placement.StartPlacing(new PartPlacementData(generator, type, placement.transform));
                Invoke(placement, "UpdatePosition");
                Invoke(placement, "Place");
                placement.CancelPlacement();
                return PartsManager.FindLoadedObjects().Single(part => !before.Contains(part));
            }
            async Task CheckRoundCollarInOpening(Shaft shaft, HoleCollider clamp, GameObject[] moving, GameObject[] stationary) {
                var mesh = clamp.holeData.part.GetComponent<MeshFilter>();
                var square = HoleShapes.instance.GetShapeMesh("square");
                var depth = clamp.holeData.depth;
                var frame = clamp.transform;
                var points = mesh.sharedMesh.vertices.Select(vertex => {
                    var offset = mesh.transform.TransformPoint(vertex) - frame.position;
                    return new Vector2(Vector3.Dot(offset, frame.right), Vector3.Dot(offset, frame.up));
                }).ToArray();
                var halfSize = new Vector2(points.Max(point => Mathf.Abs(point.x)), points.Max(point => Mathf.Abs(point.y)));
                var openingBody = new GameObject("Rectangular opening fixture");
                openingBody.AddComponent<SavedObject>().id = "ValidationOpening";
                openingBody.transform.SetPositionAndRotation(frame.position, frame.rotation);
                var marker = new GameObject("Opening", typeof(MeshCollider));
                marker.layer = HoleCollider.HOLE_COLLISIONS_LAYER;
                marker.transform.SetParent(openingBody.transform, false);
                marker.GetComponent<MeshCollider>().sharedMesh = square;
                var walls = Enumerable.Range(0, 4).Select(_ => GameObject.CreatePrimitive(PrimitiveType.Cube)).ToArray();
                foreach (var wall in walls) wall.transform.SetParent(openingBody.transform, false);
                SizeOpening(halfSize);
                var opening = marker.AddComponent<HoleCollider>();
                await StepPhysics();
                Require(opening.IsOccupiedBy(shaft.holeDetector) && clamp.IsOccupiedBy(shaft.holeDetector),
                    "A nested opening hid a shaft detector attachment.");
                // The nearly round collar fits closely at both faces but can still turn in the opening.
                CheckFreeOpening();

                // Keep the same axial overlap and leave angular clearance all the way around.
                SizeOpening(halfSize + Vector2.one * .12f);
                CheckFreeOpening();
                Object.Destroy(openingBody);
                await StepPhysics();

                void CheckFreeOpening() {
                    Require(!openingBody.TryGetGroup(out List<GameObject> _), "An opening with rotational clearance joined the shaft group.");
                    Members(shaft.gameObject, moving);
                    CheckRotation(shaft.gameObject, shaft, moving, stationary.Append(openingBody).ToArray());
                }
                void SizeOpening(Vector2 size) {
                    const float thickness = .10f;
                    marker.transform.localScale = new Vector3(size.x / square.bounds.extents.x, size.y / square.bounds.extents.y, depth);
                    for (int i = 0; i < 4; i++) {
                        float side = i % 2 == 0 ? -1 : 1;
                        var wall = walls[i].transform;
                        wall.localPosition = i < 2 ? new Vector3(side * (size.x + thickness * .5f), 0, 0) :
                            new Vector3(0, side * (size.y + thickness * .5f), 0);
                        wall.localScale = i < 2 ? new Vector3(thickness, 2 * (size.y + thickness), depth) : new Vector3(2 * size.x, thickness, depth);
                    }
                }
            }
            void CheckRotation(GameObject driver, Shaft shaft, GameObject[] moving, params GameObject[] stationary) {
                var poses = moving.Concat(stationary).ToDictionary(part => part, part => new Pose(part.transform.position, part.transform.rotation));
                Require(tool.Begin(driver), "Tool 5 could not start the high-strength drivetrain from " + driver.name);
                var centerline = shaft.transform.position;
                var direction = shaft.transform.forward;
                var track = tool.Current.tracks.Single(t => t.body == shaft.gameObject);
                var turn = Quaternion.AngleAxis(90 * Mathf.Sign(Vector3.Dot(track.axis, direction) * (float)track.ratio), direction);
                tool.Seek(1);
                foreach (var part in moving) {
                    var start = poses[part];
                    Require(Quaternion.Angle(turn * start.rotation, part.transform.rotation) < .03f &&
                        Vector3.Distance(centerline + turn * (start.position - centerline), part.transform.position) < .001f,
                        "Tool 5 did not carry the end-mounted collar or its follower about the shaft axis: " + part.name);
                }
                foreach (var part in stationary) {
                    var start = poses[part];
                    Require(!tool.Current.tracks.Any(t => t.body == part) && Quaternion.Angle(start.rotation, part.transform.rotation) < .03f &&
                        Vector3.Distance(start.position, part.transform.position) < .001f, "Tool 5 moved a stationary body: " + part.name);
                }
                tool.Cancel();
            }
        }

        // The catalog collar has a narrow screw-head landing. Use a sleeve whose foot
        // fits that landing and whose length holds the follower clear of the wider body.
        internal static GameObject MakeCollarSleeve(Vector3 face, Quaternion rotation) {
            const int sides = 32;
            const float depth = .25f, inside = .086f, outside = .094f;
            var vertices = new List<float>();
            var triangles = new List<int>();
            for (int ring = 0; ring < 4; ring++) for (int i = 0; i < sides; i++) {
                float angle = i * (2 * Mathf.PI / sides);
                float radius = ring % 2 == 0 ? inside : outside;
                vertices.Add(radius * Mathf.Cos(angle));
                vertices.Add(radius * Mathf.Sin(angle));
                vertices.Add(ring < 2 ? -depth / 2 : depth / 2);
            }
            for (int i = 0; i < sides; i++) {
                int next = (i + 1) % sides;
                Quad(i, next, next + sides, i + sides);
                Quad(i + 2 * sides, i + 3 * sides, next + 3 * sides, next + 2 * sides);
                Quad(i, i + 2 * sides, next + 2 * sides, next);
                Quad(i + sides, next + sides, next + 3 * sides, i + 3 * sides);
            }
            return CustomModel.Create(new CustomModelData { name = "Collar screw spacer sleeve", vertices = vertices.ToArray(),
                triangles = triangles.ToArray(), mounts = new[] { new CustomMountData { qw = 1, diameter = 2 * inside, depth = depth, threaded = false } }
            }, face + rotation * Vector3.forward * (depth * .5f), rotation);

            void Quad(int a, int b, int c, int d) {
                triangles.Add(a); triangles.Add(b); triangles.Add(c);
                triangles.Add(a); triangles.Add(c); triangles.Add(d);
            }
        }

        private static async Task CheckPlateClearance() {
            var oldSimulation = Physics.simulationMode;
            var builds = Object.FindFirstObjectByType<BuildsManager>();
            var properties = Object.FindFirstObjectByType<AddPropertiesUI>();
            var selection = Get<SelectionManager>(properties, "selectionManager");
            var drill = Object.FindObjectsByType<Button>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                .Single(button => button.name == "Drill HS Shaft Clearance Button");
            var path = Path.Combine(Path.GetTempPath(), $"protobot-drilled-plate-{Guid.NewGuid():N}.pbb");
            var marker = new GameObject("Drill validation selection", typeof(MeshFilter), typeof(HoleFace));
            try {
                Physics.simulationMode = SimulationMode.Script;
                SceneBuild.GenerateBuild(SceneBuild.DefaultBuild);
                await StepPhysics();
                var plate = PartsManager.GeneratePart("PLTE-4-4", new Vector3(50, 45, 40), Quaternion.Euler(22, 18, 11));
                var firstPoint = plate.transform.TransformPoint(new Vector3(.25f, .25f, 0));
                var otherPoint = plate.transform.TransformPoint(new Vector3(-.25f, .25f, 0));
                var shaft = PartsManager.GeneratePart("SHFT-High Strength-4", firstPoint, plate.transform.rotation).GetComponent<Shaft>();
                var first = NearestHole(plate, firstPoint);
                var offset = plate.transform.right * .14f;
                var axis = plate.transform.forward;
                await StepPhysics();
                Require(!first.IsOccupiedBy(shaft.holeDetector) && Blocks(plate, firstPoint), "A stock square plate bore accepted a high-strength shaft.");
                StateSystem.instance.ResetStates();
                var stock = SceneBuild.ToBuildData();
                var enlarged = Drill(first);
                Require(!stock.CompareData(SceneBuild.ToBuildData()), "Drilling did not mark the build dirty.");
                Require(Opened(enlarged, firstPoint) && Blocks(enlarged, otherPoint) &&
                    NearestHole(enlarged, firstPoint).IsOccupiedBy(shaft.holeDetector), "The plate bore mesh and detector did not update together.");
                var both = Drill(NearestHole(enlarged, otherPoint));
                Require(Opened(both, firstPoint) && Opened(both, otherPoint), "Drilling a second hole erased the first one.");
                StateSystem.instance.Undo();
                Require(Opened(enlarged, firstPoint) && Blocks(enlarged, otherPoint), "Undo did not restore only the last plate hole.");
                StateSystem.instance.Redo();
                StateSystem.instance.Undo();

                builds.buildPath = path;
                Require(await (Task<bool>)Invoke(builds, "SaveAsync", false) && await builds.OpenPathAsync(path), "Could not reopen the drilled plate.");
                await StepPhysics();
                var loaded = PartsManager.FindLoadedObjects();
                var loadedPlate = loaded.Single(body => body.GetComponent<SavedObject>().id == "PLTE-4-4");
                var loadedShaft = loaded.Single(body => body.TryGetComponent<Shaft>(out _)).GetComponent<Shaft>();
                Require(Opened(loadedPlate, firstPoint) && Blocks(loadedPlate, otherPoint) &&
                    NearestHole(loadedPlate, firstPoint).IsOccupiedBy(loadedShaft.holeDetector), "The drilled plate lost its selected opening on reopen.");
                Debug.Log("Drilled plate clearance passed: Main Edit command, actual circular opening, unchanged neighbor, shaft occupancy, individual hole edits, undo/redo and file reopen.");

                bool Blocks(GameObject body, Vector3 point) => body.GetComponent<MeshCollider>()
                    .Raycast(new Ray(point + offset + axis, -axis), out _, 2f);
                bool Opened(GameObject body, Vector3 point) => !Blocks(body, point) &&
                    NearestHole(body, point).holeData.shape == HoleShapes.instance.GetShapeMesh("circle") &&
                    Mathf.Abs(NearestHole(body, point).holeData.size.x - .375f) < .001f;
                GameObject Drill(HoleCollider hole) {
                    selection.SetCurrent(new HoleSelection { gameObject = marker, holeFace = marker.GetComponent<HoleFace>(),
                        holeData = hole.holeData, faceDirection = axis, individual = true }, true, true);
                    drill.onClick.Invoke();
                    return ((HoleSelection)selection.current).holeData.part;
                }
            }
            finally {
                selection.ClearCurrent(false, true, true);
                Object.Destroy(marker);
                Physics.simulationMode = oldSimulation;
                if (File.Exists(path)) File.Delete(path);
            }
        }

        private static async Task CheckStructuralClearances() {
            var oldSimulation = Physics.simulationMode;
            var builds = Object.FindFirstObjectByType<BuildsManager>();
            var properties = Object.FindFirstObjectByType<AddPropertiesUI>();
            var selection = Get<SelectionManager>(properties, "selectionManager");
            var drill = Object.FindObjectsByType<Button>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                .Single(button => button.name == "Drill HS Shaft Clearance Button");
            var tryAdd = typeof(PartGenerator).Assembly.GetType("Protobot.StructuralClearance").GetMethod("TryAdd", BindingFlags.Static | BindingFlags.NonPublic);
            var path = Path.Combine(Path.GetTempPath(), $"protobot-structural-clearance-{Guid.NewGuid():N}.pbb");
            var marker = new GameObject("Structural clearance selection", typeof(MeshFilter), typeof(HoleFace));
            try {
                Physics.simulationMode = SimulationMode.Script;
                SceneBuild.GenerateBuild(SceneBuild.DefaultBuild);
                await StepPhysics();
                StateSystem.instance.ResetStates();
                var checks = new List<(string part, string shaft, Vector3 point, Vector3 neighbour)>();
                var catalogIds = new[] { "CCHL-1x5-5", "UCHL-2x2-5", "ANGL-1x1-5", "ANGL-2x2-5", "ANGL-3x3-5",
                    "RAIL-Rail-24", "RAILS-2x25", "BSPT", "GSET-45 Degree-Plate" };
                for (int i = 0; i < catalogIds.Length; i++) {
                    var id = catalogIds[i];
                    var stock = PartsManager.GeneratePart(id, new Vector3(i * 25, 7, 9), Quaternion.Euler(17, 32, 11));
                    if (id == "ANGL-2x2-5") Invoke(stock.GetComponent<SavedObject>(), "SetMirrored", true);
                    var holes = stock.GetComponentsInChildren<HoleCollider>();
                    bool paired = id == "UCHL-2x2-5";
                    var selected = holes.OrderBy(hole => Mathf.Abs(hole.transform.localPosition.x))
                        .FirstOrDefault(hole => CanDrill(hole) && (!paired || Opposite(hole) != null));
                    Require(selected != null, "No eligible virtual clearance on " + id);
                    var point = selected.transform.position;
                    var normal = selected.transform.forward;
                    var opposite = paired ? Opposite(selected) : null;
                    var farPoint = opposite != null ? opposite.transform.position : Vector3.zero;
                    var neighbour = holes.Where(hole => hole != selected && Mathf.Abs(Vector3.Dot(hole.transform.forward, normal)) > .999f && Hits(stock, hole, .14f, 1f))
                        .OrderBy(hole => (hole.transform.position - point).sqrMagnitude).First();
                    var neighbourPoint = neighbour.transform.position;
                    var shaft = PartsManager.GeneratePart("SHFT-High Strength-4", point, selected.transform.rotation).GetComponent<Shaft>();
                    await StepPhysics();
                    Require(!selected.IsOccupiedBy(shaft.holeDetector) && Hits(stock, selected, .14f, 1f), "The stock bore already had clearance on " + id);
                    var edited = Drill(selected);
                    Require(edited != stock && edited.GetComponent<SavedObject>().id == id &&
                        edited.GetComponentsInChildren<HoleCollider>().Length == holes.Length, "The Edit command did not retain the catalog part and all bores on " + id);
                    CheckOpening(edited, shaft, point, neighbourPoint);
                    Require(Drill(NearestHole(edited, point)) == edited, "A repeated edit replaced an already enlarged hole on " + id);
                    StateSystem.instance.Undo();
                    Require(stock.activeInHierarchy && !edited.activeInHierarchy && !selected.IsOccupiedBy(shaft.holeDetector), "Undo retained the widened bore on " + id);
                    StateSystem.instance.Redo();
                    CheckOpening(edited, shaft, point, neighbourPoint);
                    checks.Add((PartId(edited), PartId(shaft.gameObject), point, neighbourPoint));

                    if (paired) {
                        var far = NearestHole(edited, farPoint);
                        Require(!far.IsOccupiedBy(shaft.holeDetector) && Hits(edited, far, .14f, 1f), "Editing one U-channel wall altered its opposite bore.");
                        var both = Drill(far);
                        var openFar = NearestHole(both, farPoint);
                        Require(openFar.IsOccupiedBy(shaft.holeDetector) && !Hits(both, openFar, .168f, 1f), "The two U-channel walls did not independently accept the shaft.");
                        CheckOpening(both, shaft, point, neighbourPoint);
                        var copied = BuildTransfer.FromClipboard(BuildTransfer.ToClipboard(SceneBuild.ToBuildData(new[] { both })));
                        Require(copied.parts.Single().states == both.GetComponent<SavedObject>().state, "Clipboard lost the two U-channel clearance edits.");
                        checks.Add((PartId(both), PartId(shaft.gameObject), farPoint, neighbourPoint));
                    }

                    HoleCollider Opposite(HoleCollider bore) => holes.FirstOrDefault(other => other != bore &&
                        Mathf.Abs(Vector3.Dot(other.transform.forward, bore.transform.forward)) > .999f &&
                        Vector3.ProjectOnPlane(other.transform.position - bore.transform.position, bore.transform.forward).sqrMagnitude < .00001f && CanDrill(other));
                }

                var gusset = PartsManager.GeneratePart("GSET-Pack-Angle", Vector3.one * 50, Quaternion.identity);
                var edge = gusset.GetComponentsInChildren<HoleCollider>().First();
                Require(!CanDrill(edge) && Drill(edge) == gusset, "A clearance cut through the edge of a narrow gusset.");
                builds.buildPath = path;
                Require(await (Task<bool>)Invoke(builds, "SaveAsync", false) && await builds.OpenPathAsync(path), "Could not reopen the structural clearances.");
                await StepPhysics();
                var loaded = PartsManager.FindLoadedObjects().ToDictionary(PartId);
                foreach (var (part, shaft, point, neighbour) in checks)
                    CheckOpening(loaded[part], loaded[shaft].GetComponent<Shaft>(), point, neighbour);
                Require(loaded.Values.Single(body => body.GetComponent<SavedObject>().id == "ANGL-2x2-5").GetComponent<SavedObject>().Mirrored,
                    "The edited mirrored angle lost its handedness on reopen.");
                Debug.Log("Structural clearances passed: C and U channels, angles, rails, base plate and gusset, actual circular cut on both faces, intact neighboring hole and rim, shaft occupancy, edge rejection, mirror, undo/redo and file reopen.");
            }
            finally {
                selection.ClearCurrent(false, true, true);
                Object.Destroy(marker);
                Physics.simulationMode = oldSimulation;
                if (File.Exists(path)) File.Delete(path);
            }

            bool CanDrill(HoleCollider hole) => (bool)tryAdd.Invoke(null, new object[] { hole.holeData, null });
            static string PartId(GameObject body) => body.GetComponent<SavedObject>().ConnectionId;
            static bool Hits(GameObject body, HoleCollider hole, float radius, float side) => body.GetComponent<MeshCollider>()
                .Raycast(new Ray(hole.transform.position + radius * hole.transform.right + side * .12f * hole.transform.forward,
                    -side * hole.transform.forward), out _, .24f);
            void CheckOpening(GameObject body, Shaft shaft, Vector3 point, Vector3 neighbour) {
                var opened = NearestHole(body, point);
                Require(opened.IsOccupiedBy(shaft.holeDetector) && Mathf.Abs(opened.holeData.size.x - .375f) < .001f &&
                    !Hits(body, opened, .168f, 1f) && !Hits(body, opened, .168f, -1f) &&
                    Hits(body, opened, .193f, 1f) && Hits(body, opened, .193f, -1f) &&
                    Hits(body, NearestHole(body, neighbour), .14f, 1f), "The clearance mesh or shaft detector disagrees on " + body.GetComponent<SavedObject>().id);
            }
            GameObject Drill(HoleCollider hole) {
                selection.SetCurrent(new HoleSelection { gameObject = marker, holeFace = marker.GetComponent<HoleFace>(),
                    holeData = hole.holeData, faceDirection = hole.transform.forward, individual = true }, true, true);
                drill.onClick.Invoke();
                return ((HoleSelection)selection.current).holeData.part;
            }
        }

        public static void Check(KeyboardTransformTool tool, SelectionManager manager) {
            var objects = new List<GameObject>();
            var oldSelection = manager.current;
            var oldSimulation = Physics.simulationMode;
            try {
                var center = new Vector3(2000, 2000, 2000);
                var generator = PartsManager.GetPartType("SCRW").GetComponent<PartGenerator>();
                PartParameterEditing.Load(generator, "SCRW-1.00in");
                var screwObject = generator.Generate(center, Quaternion.identity); objects.Add(screwObject);
                var screw = screwObject.GetComponent<Screw>();
                var plate = Body(center + Vector3.back * .3f); objects.Add(plate);
                var nut = Body(center + Vector3.back * .7f); objects.Add(nut);
                var replacement = Body(center + Vector3.back * .3f); objects.Add(replacement);
                var outside = Body(center + Vector3.back * .9f); objects.Add(outside);
                var through = Hole(plate, HoleCollider.HoleType.Normal);
                var threaded = Hole(nut, HoleCollider.HoleType.Threaded);
                var newThrough = Hole(replacement, HoleCollider.HoleType.Normal);
                var beyondNut = Hole(outside, HoleCollider.HoleType.Normal);
                replacement.SetActive(false); outside.SetActive(false);
                Physics.simulationMode = SimulationMode.Script;
                Physics.SyncTransforms(); Physics.Simulate(.02f); Physics.Simulate(.02f);
                Require(screw.holeDetector.holes.Contains(through) && screw.holeDetector.holes.Contains(threaded),
                    "Physics did not detect screw through/threaded holes.");
                threaded.twoSided = true;
                for (int i = 0; i < 5; i++) screw.holeDetector.AddHole(threaded);
                Require(screw.holeDetector.TargetHoleCount == 1 && threaded.detectors.Count == 1,
                    "Repeated trigger hits inflated threaded-hole counts.");
                screw.FormConnection();
                Members(plate, screwObject, plate, nut);
                CheckIndividual(tool, manager, plate, nut);

                screw.holeDetector.RemoveHole(through);
                replacement.SetActive(true);
                screw.holeDetector.AddHole(newThrough);
                screw.FormConnection();
                Members(replacement, screwObject, replacement, nut);
                Require(!plate.TryGetGroup(out List<GameObject> _), "Equal-count attachment replacement retained the old plate.");
                outside.SetActive(true); screw.holeDetector.AddHole(beyondNut); screw.FormConnection();
                Require(!outside.TryGetGroup(out List<GameObject> _), "A screw attached a part beyond its last threaded hole.");
                screw.holeDetector.RemoveHole(threaded); screw.holeDetector.RemoveHole(threaded); screw.FormConnection();
                Require(screw.holeDetector.TargetHoleCount == 0 && !replacement.TryGetGroup(out List<GameObject> _),
                    "Removing the nut did not break the screw group.");
                screw.holeDetector.AddHole(threaded); screw.FormConnection();
                new ObjectElement(screwObject).ApplyExistence(false);
                Require(!nut.TryGetGroup(out List<GameObject> _) && threaded.detectors.Count == 0,
                    "Deleting a fastener retained a graph edge or detector ownership.");
                new ObjectElement(screwObject).ApplyExistence(true);
                plate.SetActive(false); outside.SetActive(false);
                Physics.SyncTransforms(); Physics.Simulate(.02f); Physics.Simulate(.02f); screw.FormConnection();
                Members(replacement, screwObject, replacement, nut);

                var shaftGen = PartsManager.GetPartType("SHFT").GetComponent<PartGenerator>();
                PartParameterEditing.Load(shaftGen, "SHFT-Normal-6");
                var shaftObject = shaftGen.Generate(center + Vector3.right * 10, Quaternion.identity); objects.Add(shaftObject);
                var shaft = shaftObject.GetComponent<Shaft>();
                var collarGen = PartsManager.GetPartType("CLMP").GetComponent<PartGenerator>();
                PartParameterEditing.Load(collarGen, "CLMP-Normal-Normal");
                var collarA = collarGen.Generate(shaftObject.transform.position - Vector3.forward, Quaternion.identity); objects.Add(collarA);
                var clampA = collarA.GetComponentsInChildren<HoleCollider>().First(h => h.holeType == HoleCollider.HoleType.Clamp);
                collarA.transform.position += shaftObject.transform.position - Vector3.forward - clampA.transform.position;
                PartParameterEditing.Load(collarGen, "CLMP-Clamping-Normal");
                var collarB = collarGen.Generate(shaftObject.transform.position + Vector3.forward, Quaternion.identity); objects.Add(collarB);
                var clampB = collarB.GetComponentsInChildren<HoleCollider>().First(h => h.holeType == HoleCollider.HoleType.Clamp);
                collarB.transform.position += shaftObject.transform.position + Vector3.forward - clampB.transform.position;
                var inside = Body(shaftObject.transform.position); objects.Add(inside);
                var insideHole = Hole(inside, HoleCollider.HoleType.Normal);
                var beyond = Body(shaftObject.transform.position + Vector3.forward * 2); objects.Add(beyond);
                var beyondHole = Hole(beyond, HoleCollider.HoleType.Normal);
                Physics.SyncTransforms(); Physics.Simulate(.02f); Physics.Simulate(.02f);
                Require(shaft.holeDetector.holes.Contains(clampA) && shaft.holeDetector.holes.Contains(clampB),
                    "Physics did not detect the two shaft collars.");
                shaft.holeDetector.RemoveAll();
                clampA.twoSided = true;
                shaft.holeDetector.AddHole(clampA); shaft.holeDetector.AddHole(clampA);
                Require(shaft.holeDetector.TargetHoleCount == 1 && !shaft.CanFormConnection, "One collar acted like two collars.");
                var extraClamp = Hole(collarA, HoleCollider.HoleType.Clamp);
                extraClamp.transform.localPosition += Vector3.forward * .1f;
                shaft.holeDetector.AddHole(extraClamp);
                Require(!shaft.CanFormConnection, "Two holes on the same collar formed a shaft group.");
                shaft.holeDetector.AddHole(clampB); shaft.holeDetector.AddHole(insideHole); shaft.holeDetector.AddHole(beyondHole);
                shaft.FormConnection();
                Members(inside, shaftObject, collarA, collarB, inside);
                Require(!beyond.TryGetGroup(out List<GameObject> _), "Shaft grouped a part outside the collars.");
                collarB.SetActive(false); shaft.FormConnection();
                Require(!inside.TryGetGroup(out List<GameObject> _), "Removing a collar retained the shaft group.");
                collarB.SetActive(true); shaft.holeDetector.AddHole(clampB); shaft.FormConnection();
                Members(inside, shaftObject, collarA, collarB, inside);

                var occupied = Hole(beyond, HoleCollider.HoleType.Clamp);
                screw.holeDetector.AddHole(occupied);
                shaft.holeDetector.AddHole(occupied);
                Require(!shaft.holeDetector.holes.Contains(occupied), "A detector claimed an occupied hole without ownership.");
                int removals = 0; screw.holeDetector.OnRemoveHole += () => removals++;
                screw.holeDetector.RemoveHole(occupied); screw.holeDetector.RemoveHole(occupied);
                Require(removals == 1, "Removing a hole twice emitted duplicate notifications.");
                var crossBody = Body(shaftObject.transform.position + Vector3.forward * 2.5f); objects.Add(crossBody);
                var crossHole = Hole(crossBody, HoleCollider.HoleType.Normal);
                crossHole.transform.rotation = Quaternion.Euler(0, 90, 0);
                Physics.SyncTransforms();
                Invoke(shaft.holeDetector, "OnTriggerStay", crossHole.GetComponent<Collider>());
                Require(!shaft.holeDetector.holes.Contains(crossHole), "A perpendicular hole formed a false shaft connection.");
                inside.SetActive(false);
                CheckGearEdits(objects, manager, shaft, collarA, collarB);
                CheckOtherPartEdits(objects, manager);
                Debug.Log("Fastener grouping passed: real screw trigger detection, idempotent hits, equal-count replacement, nut/collar removal, disable/re-enable, distinct shaft collars, bounded groups, exclusive occupancy, and Command-click individual movement.");
            }
            finally {
                Invoke(tool, "Finish", false);
                manager.current = oldSelection;
                Physics.simulationMode = oldSimulation;
                foreach (var obj in objects.Where(obj => obj != null)) Object.DestroyImmediate(obj);
            }
        }

        private static void CheckOtherPartEdits(List<GameObject> objects, SelectionManager manager) {
            var ui = Object.FindFirstObjectByType<AddPropertiesUI>();
            var rotation = Quaternion.Euler(17, 32, 11);
            var axis = rotation * Vector3.forward;
            var center = new Vector3(3000, 3000, 3000);
            var shaft = Generate("SHFT-Normal-6", center);
            var collarA = Mount("CLMP-Normal-Normal", center - axis, HoleCollider.HoleType.Clamp);
            var collarB = Mount("CLMP-Clamping-Normal", center + axis, HoleCollider.HoleType.Clamp);
            var shaftMembers = new List<GameObject> { shaft, collarA, collarB };
            foreach (var sample in new[] {
                ("SPKT-Normal-24T", 1, "48T"),
                ("SPKT-High Strength-24T", 0, "Normal"),
                ("TWHL-V1-4.00in", 1, "5.00in"),
                ("TWHL-V1-4.00in", 0, "V2"),
                ("OMNI-V1-4.00in", 0, "V2"),
                ("FWHL-With Adapters-3.00in", 1, "4.00in")
            }) {
                Debug.Log("Checking regenerated shaft part: " + sample.Item1);
                var payload = Mount(sample.Item1, center);
                shaftMembers.Add(payload);
                Detect();
                shaft.GetComponent<Shaft>().FormConnection();
                if (!payload.TryGetGroup(out List<GameObject> _)) {
                    var detector = shaft.GetComponent<Shaft>().holeDetector;
                    foreach (var hole in payload.GetComponentsInChildren<HoleCollider>())
                        Debug.Log($"Unattached hole on {payload.name}: owner={hole.holeData.part.name}, occupied={hole.IsOccupied}, " +
                            $"intersecting={detector.IsHoleIntersecting(hole)}, aligned={Vector3.Dot(hole.transform.forward, detector.transform.up)}, " +
                            $"detected={detector.holes.Contains(hole)}, bounds={hole.GetComponent<Collider>().bounds}");
                }
                Members(payload, shaftMembers.ToArray());
                if (sample.Item1 == "SPKT-Normal-24T") {
                    var overlapping = Mount("SPKT-Normal-24T", center);
                    Detect(); shaft.GetComponent<Shaft>().FormConnection();
                    Require(!overlapping.TryGetGroup(out List<GameObject> _),
                        "Intersecting bores were allowed to share the shaft detector.");
                    Members(payload, shaftMembers.ToArray());
                    overlapping.SetActive(false);
                }
                payload = Edit(payload, sample.Item2, sample.Item3, shaftMembers, true);
                payload.SetActive(false);
                shaftMembers.Remove(payload);
            }
            var sprocket = Mount("SPKT-Normal-24T", center);
            shaftMembers.Add(sprocket); Detect(); shaft.GetComponent<Shaft>().FormConnection();
            collarA = Edit(collarA, 0, "Clamping", shaftMembers, true);
            collarA = Edit(collarA, 1, "High Strength", shaftMembers, true, groupedAfter: false);
            collarB = Edit(collarB, 1, "High Strength", shaftMembers, true, groupedBefore: false, groupedAfter: false);
            sprocket = Edit(sprocket, 0, "High Strength", shaftMembers, true, groupedBefore: false, groupedAfter: false);
            shaft = Edit(shaft, 0, "High Strength", shaftMembers, false, groupedBefore: false);
            shaft = Edit(shaft, 1, "8", shaftMembers, false);
            ShrinkOutOfReach(shaft, "1", shaftMembers);

            // The same replacement path must work on both ends of a screw
            // connection: through parts, threaded targets and the fastener itself.
            center += Vector3.right * 20;
            var screw = Generate("SCRW-1.00in", center);
            var plate = Mount("PLTE-3-3", center - axis * .3f);
            var nut = Mount("NUT-Hex", center - axis * .7f, HoleCollider.HoleType.Threaded);
            var screwMembers = new List<GameObject> { screw, plate, nut };
            Detect(); screw.GetComponent<Screw>().FormConnection();
            Members(plate, screwMembers.ToArray());
            plate = Edit(plate, 0, "4", screwMembers, true);
            plate = Edit(plate, 1, "4", screwMembers, true);
            nut = Edit(nut, 0, "Keps", screwMembers, true);
            screw = Edit(screw, 1, "1.25in", screwMembers, false);
            plate.SetActive(false); screwMembers.Remove(plate);
            var channel = Mount("CCHL-1x2-5", center - axis * .3f);
            screwMembers.Add(channel); Detect(); screw.GetComponent<Screw>().FormConnection();
            Members(channel, screwMembers.ToArray());
            channel = Edit(channel, 1, "6", screwMembers, true);
            channel = Edit(channel, 0, "1x3", screwMembers, true);
            ShrinkOutOfReach(screw, "1/2in", screwMembers);
            Debug.Log("General part regeneration passed: sprocket, traction/omni/flex wheel, collar, shaft, plate, nut, screw and channel edits in rotated assemblies; immediate membership, anchoring, undo/redo and out-of-reach connection removal.");

            GameObject Generate(string id, Vector3 position) {
                var generator = PartsManager.GetPartType(id.Split('-')[0]).GetComponent<PartGenerator>();
                PartParameterEditing.Load(generator, id);
                var part = generator.Generate(position, rotation);
                objects.Add(part);
                return part;
            }
            GameObject Mount(string id, Vector3 position, HoleCollider.HoleType? holeType = null) {
                var part = Generate(id, position);
                var hole = NearestHole(part, position, holeType);
                part.transform.rotation = Quaternion.FromToRotation(hole.transform.forward, axis) * part.transform.rotation;
                part.transform.position += position - hole.transform.position;
                return part;
            }
            void Detect() {
                Physics.SyncTransforms(); Physics.Simulate(.02f); Physics.Simulate(.02f);
            }
            void Select(GameObject part, bool hole) {
                if (hole) {
                    // Keep the actual mating hole anchored when a profile
                    // change adds/removes rows or moves a channel side wall.
                    var source = part.GetComponentsInChildren<HoleCollider>()
                        .OrderByDescending(candidate => candidate.detectors.Count > 0)
                        .ThenBy(candidate => (candidate.transform.position - part.transform.position).sqrMagnitude).First();
                    var marker = new GameObject("Regeneration hole selection", typeof(MeshFilter), typeof(HoleFace));
                    objects.Add(marker);
                    manager.SetCurrent(new HoleSelection {
                        gameObject = marker, holeFace = marker.GetComponent<HoleFace>(), holeData = source.holeData,
                        faceDirection = source.transform.forward, individual = true
                    }, true);
                }
                else manager.SetCurrent(new ObjectSelection { gameObject = part }, true);
                Invoke(ui, "ObserveSelection");
                StateSystem.states = new List<State> { new State(new List<IElement>()) };
                StateSystem.curIndex = 0;
            }
            GameObject EditedPart() => manager.current is HoleSelection hole ? hole.holeData.part : manager.current.gameObject;
            GameObject Edit(GameObject original, int parameter, string value, List<GameObject> members, bool hole,
                bool groupedBefore = true, bool groupedAfter = true) {
                Select(original, hole);
                var anchor = (manager.current as HoleSelection)?.holeData.position;
                int index = members.IndexOf(original);
                if (parameter == 0) ui.UpdateParam1(value); else ui.UpdateParam2(value);
                var edited = EditedPart(); objects.Add(edited);
                Require(edited != original && original.IsDeleted(), "Part was not regenerated: " + original.name);
                members[index] = edited;
                Membership(edited, groupedAfter);
                Require(!original.TryGetGroup(out List<GameObject> _), "Regeneration kept deleted geometry in a group.");
                if (anchor.HasValue) Require(manager.current.individual &&
                    Vector3.Distance(((HoleSelection)manager.current).holeData.position, anchor.Value) < .001f,
                    "Regeneration lost selected-hole anchoring or individual scope: " + original.name);
                else Require(Vector3.Distance(edited.transform.position, original.transform.position) < .001f,
                    "Regeneration moved the fastener: " + original.name);
                StateSystem.instance.Undo();
                members[index] = original; Membership(original, groupedBefore);
                Require(EditedPart() == original, "Undo lost the regenerated part's selection.");
                StateSystem.instance.Redo();
                members[index] = edited; Membership(edited, groupedAfter);
                Require(EditedPart() == edited, "Redo lost the regenerated part's selection.");
                return edited;

                void Membership(GameObject part, bool grouped) {
                    if (grouped) Members(part, members.ToArray());
                    else Require(members.All(member => !member.TryGetGroup(out List<GameObject> _)),
                        "A shaft group survived replacement with incompatible collar bores.");
                }
            }
            void ShrinkOutOfReach(GameObject fastener, string length, List<GameObject> members) {
                Select(fastener, false);
                ui.UpdateParam2(length);
                var shorter = EditedPart(); objects.Add(shorter);
                Require(shorter != fastener, "Fastener shortening did not replace geometry.");
                foreach (var part in members.Where(part => part != fastener).Append(shorter))
                    Require(!part.TryGetGroup(out List<GameObject> _), "Shortened fastener retained an out-of-reach connection.");
                StateSystem.instance.Undo(); Members(fastener, members.ToArray());
                StateSystem.instance.Redo();
                Require(!shorter.TryGetGroup(out List<GameObject> _), "Redo retained an out-of-reach connection.");
            }
        }

        private static HoleCollider NearestHole(GameObject part, Vector3 position, HoleCollider.HoleType? type = null) =>
            part.GetComponentsInChildren<HoleCollider>().Where(hole => !type.HasValue || hole.holeType == type.Value)
                .OrderBy(hole => (hole.transform.position - position).sqrMagnitude).First();

        private static void CheckGearEdits(List<GameObject> objects, SelectionManager manager, Shaft shaft,
            GameObject collarA, GameObject collarB) {
            var ui = Object.FindFirstObjectByType<AddPropertiesUI>();
            var generator = PartsManager.GetPartType("GEAR").GetComponent<PartGenerator>();
            PartParameterEditing.Load(generator, "GEAR-Normal-36T");
            var gear = generator.Generate(shaft.transform.position, shaft.transform.rotation);
            objects.Add(gear);
            var centerHole = gear.GetComponentsInChildren<HoleCollider>()
                .OrderBy(hole => (hole.transform.position - gear.transform.position).sqrMagnitude).First();
            gear.transform.position += shaft.transform.position - centerHole.transform.position;
            Physics.SyncTransforms(); Physics.Simulate(.02f); Physics.Simulate(.02f);
            shaft.FormConnection();
            Members(gear, shaft.gameObject, collarA, collarB, gear);
            manager.SetCurrent(new ObjectSelection { gameObject = gear }, true);
            Invoke(ui, "ObserveSelection");
            var shaftPose = shaft.transform.position;
            var gearPose = gear.transform.position;
            // No physics steps or incidental movement between editing and testing:
            // membership must already be correct when selection is restored.
            ui.UpdateParam2("60T");
            var resized = manager.current.gameObject; objects.Add(resized);
            Require(resized != gear && gear.IsDeleted(), "Gear size edit did not replace geometry.");
            Members(resized, shaft.gameObject, collarA, collarB, resized);
            Require(!gear.TryGetGroup(out List<GameObject> _), "Old gear kept its graph membership.");
            StateSystem.instance.Undo();
            Require(manager.current.gameObject == gear, "Gear edit undo lost selection.");
            Members(gear, shaft.gameObject, collarA, collarB, gear);
            StateSystem.instance.Redo();
            Members(resized, shaft.gameObject, collarA, collarB, resized);
            foreach (var variant in new[] { "High Strength", "High Strength v2", "Normal" }) {
                Invoke(ui, "ObserveSelection");
                ui.UpdateParam1(variant);
                var changed = manager.current.gameObject; objects.Add(changed);
                Members(changed, shaft.gameObject, collarA, collarB, changed);
                Require(Vector3.Distance(changed.transform.position, gearPose) < .001f &&
                    Vector3.Distance(shaft.transform.position, shaftPose) < .001f, "Gear edit moved its assembly.");
            }
            var current = manager.current.gameObject;
            var selectedHole = current.GetComponentsInChildren<HoleCollider>()
                .OrderBy(hole => (hole.transform.position - shaft.transform.position).sqrMagnitude).First();
            var marker = new GameObject("Gear hole selection", typeof(MeshFilter), typeof(HoleFace)); objects.Add(marker);
            manager.SetCurrent(new HoleSelection {
                gameObject = marker, holeFace = marker.GetComponent<HoleFace>(), holeData = selectedHole.holeData,
                faceDirection = selectedHole.transform.forward, individual = true
            }, true);
            var anchor = selectedHole.transform.position;
            Invoke(ui, "ObserveSelection"); ui.UpdateParam2("36T");
            var holeSelection = manager.current as HoleSelection;
            Require(holeSelection != null && holeSelection.individual &&
                Vector3.Distance(holeSelection.holeData.position, anchor) < .001f,
                "Gear resize lost the selected hole, individual scope or its anchor.");
            var holeEdited = holeSelection.holeData.part; objects.Add(holeEdited);
            Members(holeEdited, shaft.gameObject, collarA, collarB, holeEdited);
            StateSystem.instance.Undo();
            Members(current, shaft.gameObject, collarA, collarB, current);
            StateSystem.instance.Redo();
            Members(holeEdited, shaft.gameObject, collarA, collarB, holeEdited);
            // The normal center hole has no inserts; the high-strength hole
            // initializes inserts after synchronous occupancy is established.
            Invoke(ui, "ObserveSelection"); ui.UpdateParam1("High Strength");
            var insertGear = ((HoleSelection)manager.current).holeData.part; objects.Add(insertGear);
            foreach (var insert in insertGear.GetComponentsInChildren<HoleInsert>()) {
                Invoke(insert, "Start");
                var hole = insert.GetComponent<HoleCollider>();
                if (hole.IsOccupiedBy(shaft.holeDetector))
                    Require(Get<GameObject>(insert, "metalInserts").activeSelf, "Early reconnection lost shaft inserts.");
            }
            // Refresh must not blindly copy old graph edges when a clamp disappears.
            collarB.SetActive(false);
            Invoke(ui, "ObserveSelection"); ui.UpdateParam2("60T");
            var unclamped = ((HoleSelection)manager.current).holeData.part; objects.Add(unclamped);
            Require(!unclamped.TryGetGroup(out List<GameObject> _), "Gear edit retained a connection without two clamps.");
            Debug.Log("Gear regeneration passed: stationary size/type edits, immediate shaft membership, old-geometry removal, undo/redo, stable pose and missing-clamp rejection.");
        }

        private static void CheckIndividual(KeyboardTransformTool tool, SelectionManager manager, GameObject plate, GameObject nut) {
            var field = typeof(GroupingBypassInput).GetField("input", BindingFlags.NonPublic | BindingFlags.Static);
            var frame = typeof(KeyboardTransformTool).GetField("finishedFrame", BindingFlags.NonPublic | BindingFlags.Static);
            var oldInput = field.GetValue(null);
            var probe = new GameObject("Command selection probe"); probe.SetActive(false);
            var input = probe.AddComponent<InputEvent>();
            input.defaultAction = new InputAction("Command selection", InputActionType.Button, "<Keyboard>/leftMeta");
            input.defaultAction.Enable(); input.rebindAction = new RebindAction("Group test " + Guid.NewGuid());
            var clickObject = new GameObject("Individual click probe"); clickObject.SetActive(false);
            var click = clickObject.AddComponent<ClickSelector>();
            var cast = Get<MouseCast>(manager.GetComponent<ClickSelector>(), "mouseCast");
            var oldCastCamera = Get<Camera>(cast, "camera");
            Set(click, "mouseCast", cast); Set(click, "input", input);
            ISelection picked = null;
            click.setEvent += selection => picked = selection;
            var camera = Get<Camera>(tool, "refCamera");
            var oldPosition = camera.transform.position;
            var oldRotation = camera.transform.rotation;
            try {
                Set(cast, "camera", camera);
                field.SetValue(null, input); frame.SetValue(null, -1);
                camera.transform.SetPositionAndRotation(plate.transform.position + Vector3.left * 10, Quaternion.LookRotation(Vector3.right));
                InputState.Change(Mouse.current.position, (Vector2)camera.WorldToScreenPoint(plate.transform.position), InputUpdateType.Dynamic);
                InputState.Change(Keyboard.current, new KeyboardState(Key.LeftCtrl), InputUpdateType.Dynamic);
                Physics.SyncTransforms(); Invoke(click, "OnPerformInput");
                Require(picked != null && !picked.individual && picked.gameObject == plate,
                    "Control-click incorrectly bypassed grouping.");
                InputState.Change(Keyboard.current, new KeyboardState(Key.LeftMeta), InputUpdateType.Dynamic);
                Physics.SyncTransforms(); Invoke(click, "OnPerformInput");
                Require(picked != null && picked.individual && picked.gameObject == plate, "Command-click did not select the individual part.");
                InputState.Change(Keyboard.current, new KeyboardState(), InputUpdateType.Dynamic);
                manager.current = picked; Invoke(tool, "BeginSelection", false);
                Require(Get<List<GameObject>>(tool, "bodies").SequenceEqual(new[] { plate }), "Individual selection expanded after releasing Command.");
                var movement = Object.FindFirstObjectByType<MovementManager>();
                Require(movement.GetMovingConnectedObjs().SequenceEqual(new[] { plate }), "Handle movement ignored individual selection.");
                var nutPosition = nut.transform.position;
                Invoke(tool, "SetTarget", Vector3.right, Quaternion.identity);
                Get<Tween>(tool, "smoothingTween")?.Complete();
                Require(Vector3.Distance(nut.transform.position, nutPosition) < .001f, "Moving an individual part moved its assembly.");
                Invoke(tool, "Finish", false);
                manager.current = new ObjectSelection { gameObject = plate };
                Invoke(tool, "BeginSelection", false);
                Require(Get<List<GameObject>>(tool, "bodies").Count == 3, "Ordinary selection no longer moves the assembly.");
                Invoke(tool, "Finish", false);
            }
            finally {
                Set(cast, "camera", oldCastCamera);
                camera.transform.position = oldPosition;
                camera.transform.rotation = oldRotation;
                field.SetValue(null, oldInput);
                input.defaultAction.Dispose(); input.rebindAction.action.Dispose();
                Object.DestroyImmediate(probe); Object.DestroyImmediate(clickObject);
            }
        }

        private static GameObject Body(Vector3 position) {
            var obj = GameObject.CreatePrimitive(PrimitiveType.Cube);
            obj.transform.position = position; obj.transform.localScale = new Vector3(1, 1, .1f);
            obj.AddComponent<SavedObject>(); return obj;
        }
        private static HoleCollider Hole(GameObject body, HoleCollider.HoleType type) {
            var obj = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Object.DestroyImmediate(obj.GetComponent<Collider>());
            obj.transform.SetParent(body.transform); obj.transform.position = body.transform.position;
            obj.transform.localScale = new Vector3(.2f, .2f, .5f);
            obj.layer = HoleCollider.HOLE_COLLISIONS_LAYER;
            obj.AddComponent<MeshCollider>().sharedMesh = obj.GetComponent<MeshFilter>().sharedMesh;
            var hole = obj.AddComponent<HoleCollider>(); hole.holeType = type; return hole;
        }
        private static void Members(GameObject part, params GameObject[] expected) {
            bool grouped = part.TryGetGroup(out List<GameObject> group);
            Require(grouped && new HashSet<GameObject>(group).SetEquals(expected),
                $"Incorrect fastener group for {part.name}. Expected: {string.Join(", ", expected.Select(obj => obj.name))}; " +
                $"actual: {string.Join(", ", (group ?? new List<GameObject>()).Select(obj => obj.name))}");
        }
        private static object Invoke(object obj, string method, params object[] args) => obj.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance).Invoke(obj, args);
        private static T Get<T>(object obj, string name) => (T)obj.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(obj);
        private static void Set(object obj, string name, object value) => obj.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).SetValue(obj, value);
        private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    }
}
