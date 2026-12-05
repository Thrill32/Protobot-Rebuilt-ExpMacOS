using System;
using System.Collections.Generic;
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
    public static class LinkageValidation {
        private const string Key = "Protobot.LinkageValidation";
        private static int frames;
        private static readonly Quaternion Plane = Quaternion.Euler(22, -37, 15);
        private static readonly Vector3 Origin = new(3, -1, 5);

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
                var tool = Object.FindFirstObjectByType<SimulationTool>();
                FourBar(tool);
                SceneBuild.GenerateBuild(SceneBuild.DefaultBuild);
                CrankSlider(tool);
                Debug.Log("Linkage smoke passed: four-bar and crank-slider closure, forward and reverse travel, limits, reset, accepted saves, cancel, undo and redo.");
                EditorApplication.Exit(0);
            }
            catch (Exception ex) { Debug.LogException(ex); EditorApplication.Exit(1); }
        }

        private static void FourBar(SimulationTool tool) {
            var a = Vector2.zero;
            var d = new Vector2(4, 0);
            var b = Rotate(2, 50);
            var c = Intersect(b, 4, d, 2.5f);
            var ground = Part(a); var crank = Part(a); var coupler = Part(b); var rocker = Part(d);
            var disconnected = Part(new Vector2(-10, -6));
            Add(MechanismJointKind.Fixed, null, ground, a);
            Add(MechanismJointKind.Hinge, ground, crank, a);
            Add(MechanismJointKind.Hinge, crank, coupler, b);
            Add(MechanismJointKind.Hinge, rocker, coupler, c);
            Add(MechanismJointKind.Hinge, ground, rocker, d);
            var baseline = Capture();
            tool.Activate();
            Require(tool.Begin(crank.gameObject), "Could not drive the four-bar.");
            foreach (float angle in new[] { 16f, 46, -25, 6, -33 }) {
                tool.Seek(angle / 90);
                Require(!tool.Current.HasConflict, tool.Current.ConflictStatus);
                var nextB = Rotate(2, 50 + angle);
                var nextC = Intersect(nextB, 4, d, 2.5f);
                PoseIs(crank.gameObject, new Pose(World(a), Plane * Quaternion.AngleAxis(angle, Vector3.forward)));
                Near(coupler.transform.position, World(nextB), "four-bar elbow");
                Near(coupler.transform.TransformPoint(IntoLocal(coupler, baseline[coupler.gameObject], World(c))), World(nextC), "four-bar coupler output");
                Near(rocker.transform.TransformPoint(IntoLocal(rocker, baseline[rocker.gameObject], World(c))), World(nextC), "four-bar rocker output");
                PoseIs(disconnected.gameObject, baseline[disconnected.gameObject]);
                PoseIs(ground.gameObject, baseline[ground.gameObject]);
            }

            CheckAcceptedSave(baseline, 5);
            tool.ResetMotion();
            PosesAre(baseline);
            int before = StateSystem.curIndex;
            tool.Seek(.4);
            tool.Cancel();
            PosesAre(baseline);
            Require(StateSystem.curIndex == before, "Cancelling a joint preview recorded history.");
            Require(tool.Begin(crank.gameObject), "Could not restart the four-bar.");
            tool.Seek(.4);
            var confirmed = Capture();
            tool.Commit();
            Require(StateSystem.curIndex == before + 1, "Set Pose must record one history step.");
            StateSystem.instance.Undo();
            foreach (var body in baseline.Keys) body.transform.DOComplete();
            PosesAre(baseline);
            StateSystem.instance.Redo();
            foreach (var body in confirmed.Keys) body.transform.DOComplete();
            PosesAre(confirmed);
            string crankId = crank.ConnectionId;
            var saved = SceneBuild.ToBuildData();
            SceneBuild.GenerateBuild(saved);
            var restoredCrank = PartsManager.FindLoadedObjects().Single(body => body.GetComponent<SavedObject>().ConnectionId == crankId);
            var model = MechanismSimulation.Create(restoredCrank);
            Require(model?.HasMotion == true, model?.ConflictStatus ?? "Reloaded linkage lost its driver.");
            model.Evaluate(-.4);
            Require(!model.HasConflict, model.ConflictStatus);
            Near(restoredCrank.transform.rotation * Vector3.up, baseline[crank.gameObject].rotation * Vector3.up, "reload and reverse");
            model.Restore();
        }

        private static void CrankSlider(SimulationTool tool) {
            var a = Vector2.zero;
            var b = Rotate(1, 30);
            var sliderStart = Slider(b);
            var ground = Part(a); var crank = Part(a); var rod = Part(b); var slider = Part(sliderStart);
            Add(MechanismJointKind.Fixed, null, ground, a);
            Add(MechanismJointKind.Hinge, ground, crank, a);
            Add(MechanismJointKind.Hinge, crank, rod, b);
            Add(MechanismJointKind.Hinge, slider, rod, sliderStart);
            var guide = MechanismJointData.At(MechanismJointKind.Slider, ground, slider,
                new Pose(World(sliderStart), Plane * Quaternion.Euler(0, 90, 0)), true, -.9f, .18f);
            Require(MechanismJoints.Add(guide), "Could not create the bounded slider.");
            var baseline = Capture();
            tool.Activate();
            Require(tool.Begin(crank.gameObject), "Could not drive the crank-slider.");
            foreach (float angle in new[] { 20f, -45, 12, -18 }) {
                tool.Seek(angle / 90);
                Require(!tool.Current.HasConflict, tool.Current.ConflictStatus);
                var expected = Slider(Rotate(1, 30 + angle));
                Near(slider.transform.position, World(expected), "guided slider");
                Near(slider.transform.forward, Plane * Vector3.forward, "slider rotation");
            }
            var lastValid = Capture();
            tool.Seek(65.0 / 90);
            Require(tool.Current.HasConflict && !tool.CanSetPose, "A closed linkage moved through a slider limit.");
            PosesAre(lastValid);
            tool.ResetMotion();
            Require(!tool.Current.HasConflict, "Reset did not clear a limit conflict.");
            PosesAre(baseline);
            tool.Cancel();
            var linearDriver = MechanismSimulation.Create(slider.gameObject);
            Require(linearDriver?.HasMotion == true && !linearDriver.DriverRotates, "Could not select the linear input.");
            linearDriver.Evaluate(-.4);
            Require(!linearDriver.HasConflict, linearDriver.ConflictStatus);
            Near(slider.transform.position, World(sliderStart + Vector2.left * .4f), "prescribed slider travel");
            linearDriver.Evaluate(-1.2);
            Require(!linearDriver.HasConflict && linearDriver.ContactStatus?.Contains("stop") == true,
                "The slider did not settle at the direct travel stop.");
            Near(slider.transform.position, World(sliderStart + Vector2.left * .9f), "slider stop pose");
            linearDriver.Restore();
            PosesAre(baseline);
        }

        private static Vector3 IntoLocal(SavedObject body, Pose start, Vector3 world) =>
            body.transform.worldToLocalMatrix.MultiplyVector(body.transform.rotation * Quaternion.Inverse(start.rotation) * (world - start.position));
        private static Vector2 Slider(Vector2 b) => new(b.x + Mathf.Sqrt(9 - b.y * b.y), 0);
        private static Vector2 Rotate(float radius, float degrees) =>
            radius * new Vector2(Mathf.Cos(degrees * Mathf.Deg2Rad), Mathf.Sin(degrees * Mathf.Deg2Rad));
        private static Vector2 Intersect(Vector2 a, float ar, Vector2 b, float br) {
            var direction = (b - a).normalized;
            float length = (b - a).magnitude;
            float along = (ar * ar - br * br + length * length) / (2 * length);
            return a + along * direction + Mathf.Sqrt(ar * ar - along * along) * new Vector2(-direction.y, direction.x);
        }
        private static Vector3 World(Vector2 point) => Origin + Plane * (Vector3)point;
        private static SavedObject Part(Vector2 pivot) =>
            PartsManager.GeneratePart("CCHL-1x2-3", World(pivot), Plane).GetComponent<SavedObject>();
        private static void Add(MechanismJointKind kind, SavedObject parent, SavedObject child, Vector2 pivot) =>
            Require(MechanismJoints.Add(MechanismJointData.At(kind, parent, child, new Pose(World(pivot), Plane))), "Joint creation failed.");
        private static Dictionary<GameObject, Pose> Capture() => PartsManager.FindLoadedObjects()
            .ToDictionary(body => body, body => new Pose(body.transform.position, body.transform.rotation));
        private static void PosesAre(Dictionary<GameObject, Pose> poses) { foreach (var (body, pose) in poses) PoseIs(body, pose); }
        private static void PoseIs(GameObject body, Pose pose) {
            Near(body.transform.position, pose.position, body.name);
            Require(Quaternion.Angle(body.transform.rotation, pose.rotation) < .1f, "Unexpected rotation for " + body.name);
        }
        private static void Near(Vector3 actual, Vector3 expected, string label) =>
            Require(Vector3.Distance(actual, expected) < .002f, $"{label}: expected {expected:F4}, got {actual:F4}");
        private static void CheckAcceptedSave(Dictionary<GameObject, Pose> baseline, int joints) {
            var saved = SceneBuild.ToBuildData();
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".pbb");
            try {
                using (var stream = File.Create(path)) new System.Runtime.Serialization.Formatters.Binary.BinaryFormatter().Serialize(stream, saved);
                var loaded = BuildsManager.ParsePath(path);
                Require(loaded.joints?.Length == joints, "The build dropped the authored joints.");
                foreach (var (body, pose) in baseline) {
                    var part = loaded.parts.Single(data => data.connectionId == body.GetComponent<SavedObject>().ConnectionId);
                    Near(part.GetPos(), pose.position, "preview save");
                    Require(Quaternion.Angle(part.GetRot(), pose.rotation) < .1f, "A preview rotation entered the build file.");
                }
            }
            finally { File.Delete(path); }
        }
        private static void Require(bool condition, string message) {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
