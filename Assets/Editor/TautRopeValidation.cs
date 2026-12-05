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
    public static class TautRopeValidation {
        private const string Key = "Protobot.TautRopeValidation";
        private const float Radius = .3625f;
        private static int frames;

        public static void Smoke() {
            EditorSceneManager.OpenScene("Assets/Scenes/Main.unity");
            SessionState.SetBool(Key, true);
            EditorApplication.EnterPlaymode();
        }

        public static void MaterialSmoke() {
            SessionState.SetBool(Key + ".Material", true);
            Smoke();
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
                if (SessionState.GetBool(Key + ".Material", false)) {
                    SessionState.SetBool(Key + ".Material", false);
                    Check(tool, false, materialCheck: true);
                    Debug.Log("Rope material smoke passed: slack and take-up, pulley release and re-engagement, stiffness and applied tension, moving span length, accepted saves, reset, cancellation and one-step history.");
                }
                else {
                    Check(tool, false);
                    SceneBuild.GenerateBuild(SceneBuild.DefaultBuild);
                    Check(tool, true);
                    Debug.Log("Taut rope smoke passed: moving pulley block and independent lift stages, analytic line travel and pulley phase, limits, reverse, reset, accepted file poses, cancellation and one-step Set Pose history.");
                }
                EditorApplication.Exit(0);
            }
            catch (Exception ex) { Debug.LogException(ex); EditorApplication.Exit(1); }
        }

        private static void Check(SimulationTool tool, bool multiStage, bool materialCheck = false) {
            var ground = Part("PLTE-1-1", new Vector3(0, 0, -2));
            var block = Part("PLTE-1-1", new Vector3(1, -4, -2));
            var drumShaft = Part("SHFT-Normal-2", Vector3.zero);
            var drum = Groove("WDRM", Vector3.zero);
            // Give every groove the same effective radius for an analytic
            // parallel-span fixture. The same catalog parts keep their bores.
            var settings = new SerializedObject(drum.GetComponent<RopeGroove>());
            settings.FindProperty("surfaceRadius").floatValue = Radius - RopeGroove.KitRopeDiameter * .5f;
            settings.ApplyModifiedPropertiesWithoutUndo();

            var lower = Pulley(new Vector3(0, -4, 0), block);
            var redirect = Pulley(new Vector3(2, -4, 0), block);
            var stage = multiStage ? Part("PLTE-1-1", new Vector3(2, 0, -2)) : null;
            var top = multiStage ? Pulley(Vector3.right * 2, stage) : null;
            var pulleys = multiStage ? new[] { lower, redirect, top } : new[] { lower, redirect };
            var loadPoint = multiStage ? new Vector3(.9f, Radius, 0) : new Vector3(2 + Radius, 1.5f, 0);
            var load = Part("PLTE-1-1", loadPoint);
            Joint(MechanismJointKind.Fixed, null, ground, Vector3.zero, Vector3.forward);
            Joint(MechanismJointKind.Hinge, ground, drumShaft, pivot: Vector3.zero, axis: Vector3.forward);
            string blockSlide = Joint(MechanismJointKind.Slider, ground, block, block.transform.position, Vector3.down);
            string stageSlide = multiStage ? Joint(MechanismJointKind.Slider, ground, stage, stage.transform.position, Vector3.up) : null;
            var guide = multiStage ? Vector3.left : Vector3.up;
            Joint(MechanismJointKind.Slider, multiStage ? stage : ground, load, loadPoint, guide, true, -.9f, .9f);
            var data = new RopeRouteData {
                start = At(drum, Vector3.up * Radius), end = At(load, loadPoint), pulleys = pulleys.Select(pulley => pulley.ConnectionId).ToArray(),
                wraps = new int[pulleys.Length + 1], availableLength = 32
            };
            Require(RopeRoute.Apply(data, out string reason), reason);
            var baseline = PartsManager.FindLoadedObjects().ToDictionary(body => body, PoseOf);
            tool.Activate();
            Require(tool.Begin(drumShaft.gameObject), "Could not drive the generated winch.");
            Require(tool.Current.HasWinch, tool.Current.WinchStatus ?? "No driven rope constraint was created.");
            tool.Seek(0);
            Require(!tool.Current.HasConflict, tool.Current.ConflictStatus);
            double initialLength = tool.Current.FreeRopeLength;
            if (materialCheck) {
                Material();
                return;
            }
            Step(50, .18, .16);
            Step(-25, .11, .13);
            Step(30, -.12, -.08);
            var valid = AtCurrent(load);
            var excessive = new[] { (blockSlide, MechanismInputMode.Driven, .8) };
            Require(!tool.Current.SetInputs(excessive, 0) && tool.Current.HasConflict && !tool.CanSetPose,
                "The rope was solved past the load's travel limit.");
            Near(load.transform.position, valid.position, "limit preserves last valid pose");
            tool.ResetMotion();
            foreach (var pair in baseline) PoseIs(pair.Key, pair.Value);
            Step(64, .1, .12);

            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".pbb");
            try {
                using (var stream = File.Create(path)) new System.Runtime.Serialization.Formatters.Binary.BinaryFormatter().Serialize(stream, SceneBuild.ToBuildData());
                var saved = BuildsManager.ParsePath(path);
                Require(saved.ropes.Single().pulleys.Length == pulleys.Length, "Save dropped pulleys from the route.");
                foreach (var pair in baseline) Near(saved.parts.Single(part =>
                    part.connectionId == pair.Key.GetComponent<SavedObject>().ConnectionId).GetPos(), pair.Value.position, "accepted save");
            }
            finally { File.Delete(path); }

            int before = StateSystem.curIndex;
            tool.Cancel();
            foreach (var pair in baseline) PoseIs(pair.Key, pair.Value);
            Require(StateSystem.curIndex == before, "Cancel added an edit.");
            Require(tool.Begin(drumShaft.gameObject), "Could not restart the routed winch.");
            Step(56, .15, .08);
            var accepted = PartsManager.FindLoadedObjects().ToDictionary(body => body, PoseOf);
            tool.Commit();
            Require(StateSystem.curIndex == before + 1, "Set Pose added more than one edit.");
            StateSystem.instance.Undo();
            foreach (var pair in baseline) { pair.Key.transform.DOComplete(); PoseIs(pair.Key, pair.Value); }
            StateSystem.instance.Redo();
            foreach (var pair in accepted) { pair.Key.transform.DOComplete(); PoseIs(pair.Key, pair.Value); }

            void Material() {
                var model = tool.Current;
                var specification = new RopeMaterial(.4, 500, 30);
                Require(!tool.SetRopeMaterial(0, new RopeMaterial(.4, 0, 30)), "Nonzero applied tension was accepted without a stiffness.");
                Require(tool.SetRopeMaterial(0, specification), model.ConflictStatus);
                Close(model.RopeSlack(0), .4, "initial slack");
                var original = baseline[load.gameObject].position;
                var originalRoll = lower.transform.rotation;
                Travel(-.2);
                Close(model.RopeSlack(0), .2, "drum take-up before contact");
                Near(load.transform.position, original, "slack does not pull the load");
                Require(Quaternion.Angle(lower.transform.rotation, originalRoll) < .1f, "A slack route spun its pulley.");
                Travel(-.5);
                Close(model.RopeSlack(0), 0, "taut route");
                Close(model.RopeExtension(0), .06, "Hooke-law stretch");
                Near(load.transform.position, original - guide * .04f, "take-up plus elastic extension");
                Travel(-.58);
                Near(load.transform.position, original - guide * .12f, "additional take-up");
                Travel(-.4);
                Close(model.RopeSlack(0), .12, "payout goes slack");
                Close(model.RopeExtension(0), 0, "slack carries no stretch");
                var releasedRoll = lower.transform.rotation;
                var repeated = new[] { (blockSlide, MechanismInputMode.Driven, .05) };
                Require(model.SetInputs(repeated, -.4 / (Math.PI / 180 * Radius)), model.ConflictStatus);
                Close(model.RopeSlack(0), .02, "moving block takes up two free spans");
                Require(Quaternion.Angle(lower.transform.rotation, releasedRoll) < .1f, "Moving a slack support spun its pulley.");
                Require(model.SetInputs(new[] { (blockSlide, MechanismInputMode.Driven, .09) }, -.4 / (Math.PI / 180 * Radius)), model.ConflictStatus);
                Close(model.RopeSlack(0), 0, "support movement retensions the rope");
                Close(model.RopeExtension(0), .06, "retensioned extension");
                var accepted = SceneBuild.ToBuildData();
                Near(accepted.parts.Single(part => part.connectionId == load.ConnectionId).GetPos(), original, "private slack preview save");
                tool.ResetMotion();
                Near(load.transform.position, original, "material reset");
                Close(model.RopeSlack(0), .4, "reset restores starting slack");
                int history = StateSystem.curIndex;
                Travel(-.58);
                tool.Cancel();
                Require(StateSystem.curIndex == history, "Cancel added a rope edit.");
                foreach (var pair in baseline) PoseIs(pair.Key, pair.Value);
                Require(tool.Begin(drumShaft.gameObject) && tool.SetRopeMaterial(0, specification), "Could not restart the material preview.");
                model = tool.Current;
                Travel(-.58);
                var destination = load.transform.position;
                tool.Commit();
                Require(StateSystem.curIndex == history + 1, "Stretch preview did not commit one pose.");
                StateSystem.instance.Undo();
                load.transform.DOComplete();
                Near(load.transform.position, original, "undo stretched pose");
                StateSystem.instance.Redo();
                load.transform.DOComplete();
                Near(load.transform.position, destination, "redo stretched pose");

                void Travel(double inches) {
                    tool.Seek(inches / (Math.PI / 2 * Radius));
                    Require(!model.HasConflict, model.ConflictStatus);
                }
                void Close(double actual, double expected, string label) => Require(Math.Abs(actual - expected) < .001,
                    $"{label}: expected {expected:0.####}, saw {actual:0.####}");
            }

            void Step(double angle, double blockTravel, double stageTravel) {
                var inputs = multiStage ? new[] { (blockSlide, MechanismInputMode.Driven, blockTravel),
                    (stageSlide, MechanismInputMode.Driven, stageTravel) } : new[] { (blockSlide, MechanismInputMode.Driven, blockTravel) };
                Require(tool.Current.SetInputs(inputs, angle), tool.Current.ConflictStatus);
                double payout = angle * Mathf.Deg2Rad * Radius;
                double topTravel = multiStage ? stageTravel : 0;
                double expected = payout - 2 * blockTravel - topTravel;
                Near(load.transform.position, baseline[load.gameObject].position + Vector3.up * (float)topTravel + guide * (float)expected, "analytic load travel");
                Near(lower.GetComponent<RopeGroove>().Center, new Vector3(0, -4 - (float)blockTravel, 0), "moving block center");
                Require(Math.Abs(tool.Current.FreeRopeLength - initialLength - payout) < .001, "Rope length was not conserved.");
                CheckRoll(lower, (payout - blockTravel) / Radius);
                CheckRoll(redirect, (payout - blockTravel) / Radius);
                if (multiStage) CheckRoll(top, expected / Radius);
            }

            void CheckRoll(SavedObject pulley, double radians) {
                var expected = Quaternion.AngleAxis((float)radians * Mathf.Rad2Deg, Vector3.forward) * baseline[pulley.gameObject].rotation;
                Require(Quaternion.Angle(pulley.transform.rotation, expected) < .1f, "Pulley spin did not match its rope feed.");
            }
        }

        private static SavedObject Pulley(Vector3 center, SavedObject frame) {
            var pulley = Groove("PULY", center);
            var hole = pulley.GetComponentsInChildren<HoleCollider>().First();
            var axle = Part("SHFT-Normal-2", hole.transform.position);
            axle.transform.SetParent(frame.transform, true);
            return pulley;
        }

        private static SavedObject Groove(string id, Vector3 center) {
            var body = Part(id, center);
            var groove = body.GetComponent<RopeGroove>();
            body.transform.rotation = Quaternion.FromToRotation(groove.Axis, Vector3.forward) * body.transform.rotation;
            body.transform.position += center - groove.Center;
            return body;
        }

        private static SavedObject Part(string id, Vector3 position) =>
            PartsManager.GeneratePart(id, position, Quaternion.identity).GetComponent<SavedObject>();

        private static string Joint(MechanismJointKind kind, SavedObject parent, SavedObject child, Vector3 pivot, Vector3 axis,
            bool limited = false, float min = 0, float max = 0) {
            var data = MechanismJointData.At(kind, parent, child, new Pose(pivot, Quaternion.FromToRotation(Vector3.forward, axis)), limited, min, max);
            Require(MechanismJoints.Add(data), "Could not configure a rope fixture joint.");
            return data.id;
        }

        private static RopeAttachment At(SavedObject body, Vector3 point) => RopeAttachment.At(body, point);
        private static Pose AtCurrent(SavedObject body) => PoseOf(body.gameObject);
        private static Pose PoseOf(GameObject body) => new(body.transform.position, body.transform.rotation);
        private static void PoseIs(GameObject body, Pose pose) {
            Near(body.transform.position, pose.position, body.name);
            Require(Quaternion.Angle(body.transform.rotation, pose.rotation) < .1f, "Unexpected rotation on " + body.name);
        }
        private static void Near(Vector3 a, Vector3 b, string label) =>
            Require(Vector3.Distance(a, b) < .002f, $"{label}: expected {b:F4}, saw {a:F4}");
        private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    }
}
