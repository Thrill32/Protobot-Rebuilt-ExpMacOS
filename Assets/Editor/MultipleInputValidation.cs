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
    public static class MultipleInputValidation {
        private const string Key = "Protobot.MultipleInputValidation";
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
                var tool = Object.FindFirstObjectByType<SimulationTool>();
                Differential(tool);
                SceneBuild.GenerateBuild(SceneBuild.DefaultBuild);
                IndependentJoints(tool);
                Debug.Log("Multiple-input smoke passed: differential free DOF, held and prescribed outputs, incompatible positions, reverse and reset, two independent joint coordinates, preview-safe file, cancel and one-step undo/redo.");
                EditorApplication.Exit(0);
            }
            catch (Exception ex) { Debug.LogException(ex); EditorApplication.Exit(1); }
        }

        private static void Differential(SimulationTool tool) {
            var carrier = Shaft(0);
            var left = Shaft(-4);
            var right = Shaft(4);
            var related = new[] { carrier, left, right };
            var joint = MechanismJointData.Differential(carrier, left, right, new Pose(Vector3.zero, Quaternion.identity));
            Require(MechanismJoints.Add(joint), "Could not author the differential.");
            tool.Activate();
            Require(tool.Begin(carrier.gameObject), "Unable to drive the differential.");
            var model = tool.Current;
            string leftId = left.ConnectionId, rightId = right.ConnectionId;
            Require(model.Inputs.Count == 2 && model.MobilityStatus?.Contains("Free motion") == true,
                "Unconstrained differential output was not reported.");
            ToolSeek(30);
            Relation(30);
            tool.ResetMotion();
            Require(tool.SetInput(leftId, MechanismInputMode.Held), model.ConflictStatus);
            Require(model.MobilityStatus == null, "Holding one shaft still left the differential undetermined.");
            foreach (float degrees in new[] { 42f, -33, 18 }) {
                ToolSeek(degrees);
                Angles(degrees, 0, 2 * degrees);
            }
            Require(tool.SetInput(leftId, MechanismInputMode.Driven, 8), model.ConflictStatus);
            Angles(18, 8, 28);
            Require(!tool.SetInput(rightId, MechanismInputMode.Driven, 70) && model.ConflictStatus?.Contains("differential") == true,
                "Incompatible side-shaft positions were accepted.");
            Angles(18, 8, 28);
            Require(!tool.CanSetPose, "The conflicting preview can be confirmed.");
            ToolSeek(-16);
            Angles(-16, 8, -40);
            Require(tool.SetInput(leftId, MechanismInputMode.Free), model.ConflictStatus);
            Require(tool.SetInput(rightId, MechanismInputMode.Driven, -10), model.ConflictStatus);
            Angles(-16, -22, -10);
            Require(model.SetInputs(new[] { (leftId, MechanismInputMode.Driven, 12.0),
                (rightId, MechanismInputMode.Driven, 28.0) }, primaryPosition: 20), model.ConflictStatus);
            Angles(20, 12, 28);

            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".pbb");
            try {
                using (var stream = File.Create(path)) new System.Runtime.Serialization.Formatters.Binary.BinaryFormatter().Serialize(stream, SceneBuild.ToBuildData());
                var saved = BuildsManager.ParsePath(path);
                Require(saved.joints.Single().other == rightId, "The file lost its differential.");
                foreach (var part in saved.parts) Require(Quaternion.Angle(part.GetRot(), Quaternion.identity) < .1f, "A private output rotation was saved.");
            }
            finally { File.Delete(path); }

            int before = StateSystem.curIndex;
            tool.Cancel();
            Angles(0, 0, 0);
            Require(StateSystem.curIndex == before, "Cancel added a history step.");
            Require(tool.Begin(carrier.gameObject), "The differential could not restart.");
            Require(tool.SetInput(rightId, MechanismInputMode.Held), tool.Current.ConflictStatus);
            ToolSeek(55);
            Angles(55, 110, 0);
            tool.Commit();
            Require(StateSystem.curIndex == before + 1, "Set Pose added more than one history step.");
            StateSystem.instance.Undo();
            foreach (var part in related) part.transform.DOComplete();
            Angles(0, 0, 0);
            StateSystem.instance.Redo();
            foreach (var part in related) part.transform.DOComplete();
            Angles(55, 110, 0);

            void ToolSeek(float degrees) {
                tool.Seek(degrees / 90.0);
                Require(!tool.Current.HasConflict, tool.Current.ConflictStatus);
            }
            void Relation(float degrees) {
                float leftAngle = Vector3.SignedAngle(Vector3.up, left.transform.up, Vector3.forward);
                float rightAngle = Vector3.SignedAngle(Vector3.up, right.transform.up, Vector3.forward);
                Require(Mathf.Abs(leftAngle + rightAngle - 2 * degrees) < .05f, "Free differential did not preserve the side-shaft sum.");
            }
            void Angles(float input, float a, float b) {
                CheckAngle(carrier, input);
                CheckAngle(left, a);
                CheckAngle(right, b);
            }
        }

        private static void IndependentJoints(SimulationTool tool) {
            var basePart = Body(Vector3.zero);
            var crank = Body(Vector3.right);
            var tip = Body(Vector3.right * 2);
            var frame = new Pose(Vector3.zero, Quaternion.identity);
            Require(MechanismJoints.Add(MechanismJointData.At(MechanismJointKind.Fixed, null, basePart, frame)), "Ground joint failed.");
            Require(MechanismJoints.Add(MechanismJointData.At(MechanismJointKind.Hinge, basePart, crank, frame)), "First hinge failed.");
            var second = MechanismJointData.At(MechanismJointKind.Hinge, crank, tip, new Pose(Vector3.right, Quaternion.identity));
            Require(MechanismJoints.Add(second), "Second hinge failed.");
            tool.Activate();
            Require(tool.Begin(crank.gameObject), "Could not start independent hinges.");
            Require(tool.Current.MobilityStatus?.Contains("Free motion") == true, "The uncoupled hinge is underdetermined.");
            tool.Seek(1);
            Require(tool.SetInput(second.id, MechanismInputMode.Driven, -90), tool.Current.ConflictStatus);
            Require(Vector3.Distance(tip.transform.position, Vector3.up + Vector3.right) < .002f, "The prescribed hinge did not move inside its moving frame.");
            CheckAngle(tip, 0);
            tool.ResetMotion();
            Require(tool.Current.Inputs.Single().Mode == MechanismInputMode.Free, "Reset left a secondary driver active.");
            CheckAngle(tip, 0);
            tool.Cancel();
        }

        private static SavedObject Shaft(float z) => PartsManager.GeneratePart("SHFT-Normal-2",
            Vector3.forward * z, Quaternion.identity).GetComponent<SavedObject>();
        private static SavedObject Body(Vector3 position) => PartsManager.GeneratePart("CCHL-1x2-5",
            position, Quaternion.identity).GetComponent<SavedObject>();
        private static void CheckAngle(SavedObject body, float angle) =>
            Require(Quaternion.Angle(body.transform.rotation, Quaternion.AngleAxis(angle, Vector3.forward)) < .1f, $"Expected {angle:0.##} degrees on {body.name}.");
        private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    }
}
