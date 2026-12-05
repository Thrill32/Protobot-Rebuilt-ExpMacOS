using System;
using System.IO;
using System.Linq;
using DG.Tweening;
using Protobot;
using Protobot.Builds;
using Protobot.Simulation;
using Protobot.StateSystems;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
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
                Clutch(Object.FindFirstObjectByType<SimulationTool>());
                SceneBuild.GenerateBuild(SceneBuild.DefaultBuild);
                Sweep(false);
                SceneBuild.GenerateBuild(SceneBuild.DefaultBuild);
                Sweep(true);
                SceneBuild.GenerateBuild(SceneBuild.DefaultBuild);
                ClearanceBroadPhase();
                Debug.Log("Changing-contact smoke passed: keyed slide and torque, rack departure and reverse re-engagement, clutch phase and release, travel stop, swept body interference, accepted save, cancel and single-edit undo/redo.");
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

        private static void Sweep(bool mesh) {
            var carriage = Part("CCHL-1x2-5", Vector3.zero);
            var stop = Part("CCHL-1x2-5", Vector3.right);
            stop.transform.position += new Vector3(0, .028f, .031f);
            stop.transform.rotation = Quaternion.Euler(20, 9, 12);
            ProxyBox(carriage, mesh);
            ProxyBox(stop, mesh);
            var frame = new Pose(Vector3.zero, Quaternion.Euler(0, 90, 0));
            Require(MechanismJoints.Add(MechanismJointData.At(MechanismJointKind.Slider, null,
                carriage.GetComponent<SavedObject>(), frame)), "Could not create the collision test slider.");
            var model = MechanismSimulation.Create(carriage);
            model.Evaluate(2);
            Require(!model.HasConflict, "The unchecked end pose should be attainable.");
            Near(carriage.transform.position, Vector3.right * 2, "unchecked endpoint");
            model.Restore();
            model.SetInterferenceCheck(true);
            model.Evaluate(2);
            Require(model.HasConflict && model.ConflictStatus.Contains("Interference"), $"The {(mesh ? "mesh" : "primitive")} sweep missed a collision between clear endpoints.");
            Near(carriage.transform.position, Vector3.zero, "blocked sweep preserves the previous pose");
            model.Evaluate(-.5);
            Require(!model.HasConflict, model.ConflictStatus);
            Near(carriage.transform.position, Vector3.left * .5f, "reverse away from the obstacle");
            model.Restore();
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

        private static void ProxyBox(GameObject body, bool mesh) {
            foreach (var collider in body.GetComponentsInChildren<Collider>()) collider.enabled = false;
            if (!mesh) {
                body.AddComponent<BoxCollider>().size = Vector3.one * .25f;
                return;
            }
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var shape = cube.GetComponent<MeshFilter>().sharedMesh;
            Require(shape.isReadable, "Fixture mesh must be readable.");
            var colliderBody = new GameObject("Clearance fixture body");
            colliderBody.transform.SetParent(body.transform, false);
            colliderBody.transform.localScale = Vector3.one * .25f;
            colliderBody.AddComponent<MeshCollider>().sharedMesh = shape;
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
