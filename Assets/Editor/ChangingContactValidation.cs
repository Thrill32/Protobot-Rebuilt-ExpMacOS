using System;
using System.IO;
using System.Linq;
using System.Reflection;
using DG.Tweening;
using Protobot;
using Protobot.Builds;
using Protobot.Simulation;
using Protobot.StateSystems;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace ProtobotEditorTools {
    public static class ChangingContactValidation {
        private const string Key = "Protobot.ChangingContactValidation";
        private static int frames;

        public static void Smoke() {
            EditorSceneManager.OpenScene("Assets/Scenes/Main.unity");
            SessionState.SetBool(Key, true);
            EditorApplication.EnterPlaymode();
        }

        [InitializeOnLoadMethod] private static void Resume() {
            if (SessionState.GetBool(Key, false)) EditorApplication.update += Tick;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)] private static void Devices() {
            if (!SessionState.GetBool(Key, false)) return;
            if (Mouse.current == null) InputSystem.AddDevice<Mouse>();
            if (Keyboard.current == null) InputSystem.AddDevice<Keyboard>();
        }

        private static void Tick() {
            if (!EditorApplication.isPlaying || ++frames < 20) return;
            EditorApplication.update -= Tick;
            SessionState.SetBool(Key, false);
            try {
                GameObject.Find("Launch Canvas")?.SetActive(false);
                GameObject.Find("Splash Screen")?.SetActive(false);
                Rack();
                SceneBuild.GenerateBuild(SceneBuild.DefaultBuild);
                KeyedGuide();
                SceneBuild.GenerateBuild(SceneBuild.DefaultBuild);
                var tool = Object.FindFirstObjectByType<SimulationTool>();
                Clutch(tool);
                SceneBuild.GenerateBuild(SceneBuild.DefaultBuild);
                Sweep(tool, mesh: false);
                SceneBuild.GenerateBuild(SceneBuild.DefaultBuild);
                Sweep(tool, mesh: true);
                SceneBuild.GenerateBuild(SceneBuild.DefaultBuild);
                Sweep(tool, mesh: false, unreadable: true);
                SceneBuild.GenerateBuild(SceneBuild.DefaultBuild);
                ClearanceBroadPhase();
                Debug.Log("Changing-contact smoke passed: keyed slide and torque, rack departure and reverse re-engagement, clutch phase and release, travel stop, swept interference and viewport marker, accepted save, cancel and single-edit undo/redo.");
                EditorApplication.Exit(0);
            }
            catch (Exception ex) { Debug.LogException(ex); EditorApplication.Exit(1); }
        }

        private static void Rack() {
            var pinion = Part("GEAR-Normal-36T", Vector3.zero).GetComponent<SimulationPart>();
            var rack = Part("MCMS-Rack", Vector3.right * 6).GetComponent<SimulationPart>();
            var ray = new Ray(pinion.Center + Vector3.up * pinion.Radius - pinion.Axis * 10, pinion.Axis);
            Physics.SyncTransforms();
            Require(GearSnapping.TrySnap(ray, new GearSnapping.Source(rack), PoseOf(rack.gameObject),
                transform => transform == rack.transform || transform.IsChildOf(rack.transform), out var snap, out _), "Could not seat the rack.");
            rack.transform.SetPositionAndRotation(snap.position, snap.rotation);
            Require(GearSnapping.TryTransmission(pinion, rack, out double rate), "Rack is not initially meshed.");
            var reference = PoseOf(rack.gameObject);
            Vector3 axis = rack.Travel;
            float offset = Vector3.Dot(pinion.Center - rack.ContactCenter, axis);
            double edge = offset + Math.Sign(rate) * (rack.span + pinion.Radius);
            double eventTime = edge / (90 * rate);
            var model = MechanismSimulation.Create(pinion.gameObject);
            model.Evaluate(eventTime * .5);
            Require(!model.HasConflict && model.ContactStatus == null, model.ConflictStatus ?? "Rack detached early.");
            Near(rack.transform.position, reference.position + axis * (float)(edge * .5), "rack in mesh");
            model.Evaluate(eventTime + 1);
            Require(!model.HasConflict && model.ContactStatus == "Rack out of mesh", model.ConflictStatus ?? "Rack did not disengage.");
            Near(rack.transform.position, reference.position + axis * (float)edge, "rack at end of mesh");
            model.Evaluate(eventTime + 2);
            Near(rack.transform.position, reference.position + axis * (float)edge, "rack after further pinion turns");
            model.Evaluate(eventTime + 1.8);
            Require(!model.HasConflict && model.ContactStatus == null, model.ConflictStatus ?? "Rack did not re-engage on reverse.");
            Near(rack.transform.position, reference.position + axis * (float)(edge - 18 * rate), "reversed rack");
            model.Restore();
            Near(rack.transform.position, reference.position, "rack reset");
        }

        private static void KeyedGuide() {
            var shaft = Part("SHFT-Normal-6", Vector3.zero);
            var gear = Part("GEAR-Normal-12T", Vector3.zero).GetComponent<SimulationPart>();
            gear.transform.rotation = Quaternion.FromToRotation(gear.Axis, shaft.transform.forward) * gear.transform.rotation;
            gear.transform.position += shaft.transform.position - gear.Center;
            var guide = MechanismJointData.At(MechanismJointKind.Slider, shaft.GetComponent<SavedObject>(),
                gear.GetComponent<SavedObject>(), new Pose(gear.Center, shaft.transform.rotation), true, -1, 1);
            Require(MechanismJoints.Add(guide), "Could not author axial travel for the keyed hub.");
            var gearStart = PoseOf(gear.gameObject);
            var shaftStart = PoseOf(shaft);
            var model = MechanismSimulation.Create(gear.gameObject);
            Require(model?.HasMotion == true && !model.DriverRotates, model?.ConflictStatus ?? "The keyed hub was locked axially.");
            foreach (float position in new[] { .65f, -.6f, 1.4f, .35f }) {
                model.Evaluate(position);
                Require(!model.HasConflict, model.ConflictStatus);
                Near(gear.transform.position, gearStart.position + shaft.transform.forward * Mathf.Clamp(position, -1, 1), "keyed hub axial travel");
                Near(shaft.transform.position, shaftStart.position, "shaft remains seated");
                SameAngle(gear.transform.rotation, gearStart.rotation, "keyed guide preserves phase");
            }
            model.Restore();
            model = MechanismSimulation.Create(shaft);
            Require(model?.HasMotion == true, model?.ConflictStatus ?? "The shaft was undriven.");
            model.Evaluate(-.7);
            Require(!model.HasConflict, model.ConflictStatus);
            var relative = Quaternion.AngleAxis(-63, shaft.transform.forward);
            SameAngle(gear.transform.rotation, relative * gearStart.rotation, "shaft transmits torque to its sliding hub");
            model.Restore();
        }

        private static void Clutch(SimulationTool tool) {
            var input = Part("SHFT-Normal-2", Vector3.back * 2);
            var output = Part("SHFT-Normal-2", Vector3.forward * 2);
            Require(MechanismJoints.Add(MechanismJointData.At(MechanismJointKind.Clutch, input.GetComponent<SavedObject>(),
                output.GetComponent<SavedObject>(), new Pose(Vector3.zero, Quaternion.identity))), "Could not author the clutch.");
            var baseline = PoseOf(output);
            tool.Activate();
            Require(tool.Begin(input) && tool.Current.HasClutch, "Could not start the clutch preview.");
            tool.Seek(.4);
            SameAngle(output.transform.rotation, baseline.rotation, "an open clutch leaves the output free");
            tool.ToggleClutch();
            Require(tool.Current.ClutchEngaged, tool.Current.ConflictStatus ?? "Clutch did not lock.");
            tool.Seek(.85);
            SameAngle(output.transform.rotation, Quaternion.AngleAxis(40.5f, Vector3.forward) * baseline.rotation, "engaged output");
            tool.Seek(.65);
            var reverse = PoseOf(output);
            SameAngle(reverse.rotation, Quaternion.AngleAxis(22.5f, Vector3.forward) * baseline.rotation, "engaged reverse phase");
            tool.ToggleClutch();
            tool.Seek(-.6);
            SameAngle(output.transform.rotation, reverse.rotation, "released output retains position");
            string outputId = output.GetComponent<SavedObject>().ConnectionId;
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".pbb");
            try {
                using (var stream = File.Create(path)) new System.Runtime.Serialization.Formatters.Binary.BinaryFormatter().Serialize(stream, SceneBuild.ToBuildData());
                var saved = BuildsManager.ParsePath(path);
                SameAngle(saved.parts.Single(part => part.connectionId == outputId).GetRot(), baseline.rotation, "private clutch pose entered the save");
            }
            finally { File.Delete(path); }
            int history = StateSystem.curIndex;
            tool.Cancel();
            SameAngle(output.transform.rotation, baseline.rotation, "cancel restores the output");
            SameAngle(input.transform.rotation, Quaternion.identity, "cancel restores the input");
            Require(StateSystem.curIndex == history, "Cancelling clutch movement added history.");
            Require(tool.Begin(input), "Could not restart the clutch.");
            tool.ToggleClutch();
            tool.Seek(.5);
            tool.Commit();
            Require(StateSystem.curIndex == history + 1, "Clutch pose must be one edit.");
            StateSystem.instance.Undo();
            input.transform.DOComplete(); output.transform.DOComplete();
            SameAngle(output.transform.rotation, baseline.rotation, "undo clutch pose");
            StateSystem.instance.Redo();
            input.transform.DOComplete(); output.transform.DOComplete();
            SameAngle(output.transform.rotation, Quaternion.AngleAxis(45, Vector3.forward) * baseline.rotation, "redo clutch pose");
        }

        private static void Sweep(SimulationTool tool, bool mesh, bool unreadable = false) {
            var carriage = Part("CCHL-1x2-5", Vector3.zero);
            var stop = Part("CCHL-1x2-5", new Vector3(1, .028f, .031f));
            stop.transform.rotation = Quaternion.Euler(20, 9, 12);
            var otherStop = Part("CCHL-1x2-5", new Vector3(-1, -.021f, -.019f));
            otherStop.transform.rotation = Quaternion.Euler(-12, 16, 2);
            ProxyBox(carriage, mesh);
            ProxyBox(stop, mesh || unreadable, unreadable);
            ProxyBox(otherStop, mesh);
            var frame = new Pose(Vector3.zero, Quaternion.Euler(0, 90, 0));
            Require(MechanismJoints.Add(MechanismJointData.At(MechanismJointKind.Slider, null,
                carriage.GetComponent<SavedObject>(), frame)), "Could not create the collision test slider.");
            tool.SetActive(true);
            Require(tool.Begin(carriage), "Could not start the collision preview.");
            tool.ToggleAnimation();
            var model = tool.Current;
            tool.Seek(2);
            Require(!model.HasConflict, "The unchecked end pose should be attainable.");
            Near(carriage.transform.position, Vector3.right * 2, "unchecked endpoint");
            tool.ResetMotion();

            var camera = (Camera)typeof(SimulationTool).GetField("refCamera", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(tool);
            var cameraPose = PoseOf(camera.gameObject);
            camera.transform.SetPositionAndRotation(Vector3.back * 10, Quaternion.identity);
            var glyph = GameObject.Find("Simulation Controls").transform.Find("Interference Marker");
            tool.ToggleInterference();
            tool.Seek(.25);
            tool.Seek(2);
            var first = Collision(model, stop, estimated: unreadable);
            RequireMarker(glyph, camera, first);
            Require(glyph.GetComponentsInChildren<Graphic>().All(graphic => !graphic.raycastTarget), "The interference marker captures pointer input.");
            Near(carriage.transform.position, Vector3.right * .25f, "blocked sweep preserves the previous pose");
            var saved = SceneBuild.ToBuildData().parts.Single(part => part.connectionId == carriage.GetComponent<SavedObject>().ConnectionId);
            Near(saved.GetPos(), Vector3.zero, "save during a blocked sweep keeps the accepted pose");

            camera.transform.position += Vector3.up * .35f;
            typeof(SimulationTool).GetMethod("LateUpdate", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(tool, null);
            RequireMarker(glyph, camera, first);
            tool.Seek(-2);
            var second = Collision(model, otherStop);
            RequireMarker(glyph, camera, second);
            tool.Seek(-.5);
            Cleared("clear reverse check");
            Near(carriage.transform.position, Vector3.left * .5f, "reverse away from the obstacle");

            tool.Seek(2);
            tool.TogglePlayback();
            Cleared("playback restart");
            tool.Seek(2);
            tool.ToggleInterference();
            Cleared("disabling interference");
            tool.ToggleInterference();
            tool.Seek(2);
            tool.ResetMotion();
            Cleared("reset");
            tool.Seek(2);
            int history = StateSystem.curIndex;
            tool.Cancel();
            Cleared("cancel");
            Require(StateSystem.curIndex == history, "The marker entered pose history.");
            Near(carriage.transform.position, Vector3.zero, "cancel restores the carriage");

            Require(tool.Begin(carriage), "Could not restart the collision preview.");
            tool.ToggleInterference();
            tool.Seek(2);
            var previous = tool.Current;
            Require(tool.Begin(carriage) && !previous.InterferenceMarker.HasValue, "Replacing the preview retained its marker.");
            Require(!glyph.gameObject.activeInHierarchy, "Replacing the preview left the marker visible.");
            tool.ToggleInterference();
            tool.Seek(2);
            RequireMarker(glyph, camera, Collision(tool.Current, stop, estimated: unreadable));
            tool.SetActive(false);
            Require(!glyph.gameObject.activeInHierarchy, "Leaving Tool 5 left the marker visible.");
            camera.transform.SetPositionAndRotation(cameraPose.position, cameraPose.rotation);

            void Cleared(string action) => Require(!model.InterferenceMarker.HasValue && !glyph.gameObject.activeInHierarchy,
                $"The interference marker survived {action}.");
        }

        private static MechanismSimulation.InterferenceLocation Collision(MechanismSimulation model, GameObject stop, bool estimated = false) {
            Require(model.HasConflict && model.ConflictStatus.Contains("Interference"), "The sweep missed interference between clear endpoints.");
            Require(model.InterferenceMarker is { } && model.InterferenceMarker.Value.Estimated == estimated,
                $"The interference marker was missing or its estimated flag differed from {estimated}.");
            var marker = model.InterferenceMarker.Value;
            var local = stop.transform.InverseTransformPoint(marker.Position);
            float extent = Mathf.Max(Mathf.Abs(local.x), Mathf.Abs(local.y), Mathf.Abs(local.z));
            if (!estimated) Require(Mathf.Abs(extent - .125f) < .002f, $"Marker {local:F4} missed the obstacle surface.");
            else Require(extent < .16f, $"Estimated marker {local:F4} missed the overlap region.");
            return marker;
        }

        internal static void RequireMarker(Transform glyph, Camera camera, MechanismSimulation.InterferenceLocation location) {
            Require(glyph.gameObject.activeInHierarchy, "The interference marker is hidden.");
            var expected = (Vector2)camera.WorldToScreenPoint(location.Position);
            var actual = RectTransformUtility.WorldToScreenPoint(null, glyph.position);
            Require(Vector2.Distance(expected, actual) < 1, $"The marker is at {actual}, expected {expected}.");
            Require(glyph.GetComponentInChildren<Text>().text == (location.Estimated ? "Estimated interference" : "Interference"),
                "The interference marker label does not reflect its accuracy.");
        }

        private static void ClearanceBroadPhase() {
            var carriage = ClearanceBody("Moving carriage", Vector3.zero);
            for (int i = 1; i < 160; i++) {
                var follower = ClearanceBody("Carried shape", Vector3.up * (i * .75f));
                follower.transform.SetParent(carriage.transform, true);
            }
            for (int i = 0; i < 800; i++)
                ClearanceBody("Distant shape", new Vector3(40 + i % 20, i / 20, i % 4));
            var frame = new Pose(Vector3.zero, Quaternion.Euler(0, 90, 0));
            Require(MechanismJoints.Add(MechanismJointData.At(MechanismJointKind.Slider, null,
                carriage.GetComponent<SavedObject>(), frame)), "Could not configure a broad-phase fixture.");
            var model = MechanismSimulation.Create(carriage);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            model.SetInterferenceCheck(true);
            double setup = watch.Elapsed.TotalMilliseconds;
            watch.Restart();
            for (int i = 1; i <= 20; i++) {
                model.Evaluate(.04 * i);
                Require(!model.HasConflict, model.ConflictStatus);
            }
            Near(carriage.transform.position, Vector3.right * .8f, "broad-phase clear motion");
            Debug.Log($"Interference broad phase: 160 moving and 800 stationary colliders, setup {setup:F2} ms, 20 scrub requests {watch.Elapsed.TotalMilliseconds:F2} ms.");
            model.Restore();
        }

        private static GameObject ClearanceBody(string name, Vector3 position) {
            var body = new GameObject(name);
            body.AddComponent<SavedObject>().id = "CCHL-1x2-5";
            body.transform.position = position;
            body.AddComponent<BoxCollider>().size = Vector3.one * .25f;
            return body;
        }

        private static void ProxyBox(GameObject body, bool mesh, bool unreadable = false) {
            foreach (var collider in body.GetComponentsInChildren<Collider>()) collider.enabled = false;
            if (!mesh) {
                var box = body.AddComponent<BoxCollider>();
                box.center = Vector3.zero;
                box.size = Vector3.one * .25f;
                return;
            }
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var shape = cube.GetComponent<MeshFilter>().sharedMesh;
            Require(shape.isReadable, "Fixture mesh must be readable.");
            var colliderBody = new GameObject("Clearance fixture body");
            colliderBody.transform.SetParent(body.transform, false);
            colliderBody.transform.localScale = Vector3.one * .25f;
            var meshCollider = colliderBody.AddComponent<MeshCollider>();
            if (unreadable) {
                shape = Object.Instantiate(shape);
                meshCollider.sharedMesh = shape;
                shape.UploadMeshData(true);
            } else meshCollider.sharedMesh = shape;
            cube.SetActive(false);
            Object.Destroy(cube);
        }

        private static GameObject Part(string id, Vector3 position) => PartsManager.GeneratePart(id, position, Quaternion.identity);
        private static Pose PoseOf(GameObject body) => new(body.transform.position, body.transform.rotation);
        private static void SameAngle(Quaternion actual, Quaternion expected, string label) =>
            Require(Quaternion.Angle(actual, expected) < .1f, label + " has the wrong rotation.");
        private static void Near(Vector3 actual, Vector3 expected, string label) =>
            Require(Vector3.Distance(actual, expected) < .003f, $"{label}: expected {expected:F4}, got {actual:F4}");
        private static void Require(bool condition, string message) {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
