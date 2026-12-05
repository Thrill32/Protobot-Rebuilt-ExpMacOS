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
using Object = UnityEngine.Object;

namespace ProtobotEditorTools {
    public static class DynamicsValidation {
        private const string Key = "Protobot.DynamicsValidation";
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
                CatalogDefaults(tool);
                SceneBuild.GenerateBuild(SceneBuild.DefaultBuild);
                Flywheel(tool);
                SceneBuild.GenerateBuild(SceneBuild.DefaultBuild);
                PacedRun(tool);
                SceneBuild.GenerateBuild(SceneBuild.DefaultBuild);
                GravityAndFriction();
                SceneBuild.GenerateBuild(SceneBuild.DefaultBuild);
                Contact(tool);
                SceneBuild.GenerateBuild(SceneBuild.DefaultBuild);
                Worm();
                Debug.Log("Dynamics smoke passed: paced playback and run summary, torque-speed flywheel, reflected gravity and inertia, friction stall, inelastic interference, worm backdrive and self-lock, accepted saves, Reset, Cancel and one-step Set Pose.");
                EditorApplication.Exit(0);
            }
            catch (Exception ex) { Debug.LogException(ex); EditorApplication.Exit(1); }
        }

        private static void CatalogDefaults(SimulationTool tool) {
            foreach (string motorId in new[] { "MOTR-11W", "MOTR-5.5W" }) {
                var motor = Part(motorId, Vector3.zero).GetComponent<Motor>();
                var seated = motor.GetShaftDisplacement(2, false);
                var shaft = Part("SHFT-Normal-2", seated.translation.Position);
                shaft.transform.forward = motor.ShaftHole.transform.forward;
                var winch = Part("WDRM", Vector3.right * 4);
                tool.Activate();
                Require(tool.Begin(motor.gameObject), "Could not start the catalog motor.");
                var model = tool.Current;
                bool cartridges = motorId == "MOTR-11W";
                Require(model.HasDynamicsCartridge == cartridges, "Wrong cartridge availability.");
                Require(model.TryDynamicsMotor(100, out var speed, out var torque, out _), "Motor defaults were missing.");
                Near(speed, cartridges ? 100 : 200, .001, "published motor speed");
                Near(torque, cartridges ? 2.1 : .5, .001, "published motor torque");
                Require(model.TryDynamicsMotor(600, out speed, out torque, out _), "Cartridge values were missing.");
                Near(speed, cartridges ? 600 : 200, .001, "cartridge speed");
                Near(torque, cartridges ? .35 : .5, .001, "cartridge torque");
                Require(model.TryDynamicsBody(shaft, 0, out var mass, out var source) && source.Contains("volume"),
                    "CAD-based shaft mass was missing.");
                Near(mass.MassKg, .00402, .00065, "2-inch steel shaft mass");
                Require(model.TryDynamicsBody(winch, 0, out mass, out source) && source.Contains("published"), "Published drum mass missing.");
                Near(mass.MassKg, .01089, .0001, "published drum mass");
                typeof(SimulationTool).GetMethod("ToggleDynamicsPanel", System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.NonPublic).Invoke(tool, null);
                var fields = Object.FindObjectsByType<UnityEngine.UI.InputField>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
                Require(fields.Single(field => field.name == "No-load speed (rpm)").text == "200", "The Dynamics panel did not preload the motor speed.");
                var command = fields.Single(field => field.name == "Command (−1 to 1)");
                command.text = ".4";
                var direction = Button("Dynamics Setup Direction");
                direction.onClick.Invoke();
                Require(command.text == "-0.4" && ButtonText(direction) == "Reverse", "Setup reverse did not keep the configured command strength.");
                command.text = "0";
                Require(!direction.interactable && ButtonText(direction) == "Motor off", "Zero command did not disable reverse.");
                command.text = "1";
                Button("Start Dynamics").onClick.Invoke();
                Require(model.IsDynamics && model.AdvanceDynamics(.25), model.DynamicsStatus ?? "Catalog Dynamics did not start.");
                Require(model.DynamicsSpeedRpm > 0 && model.DynamicsSpeedRpm < 205, "Unloaded catalog motor speed became unstable.");
                tool.Cancel();
                SceneBuild.GenerateBuild(SceneBuild.DefaultBuild);
            }

            var arm = Part("CCHL-1x2-5", Vector3.zero);
            Hinge(arm);
            var mechanism = MechanismSimulation.Create(arm);
            Require(mechanism.TryDynamicsBody(arm, 0, out var data, out _) && data.MassKg > .003,
                "The structural channel did not receive an estimated mass.");
            var unknown = Part("CCHL-1x2-5", Vector3.right * 10);
            unknown.GetComponent<SavedObject>().id = "Error";
            Hinge(unknown);
            mechanism = MechanismSimulation.Create(unknown);
            Require(!mechanism.BeginDynamics(Settings(applied: 1), false) && mechanism.DynamicsStatus.Contains("mass"),
                "An unknown part started without a mass or manual override.");
        }

        private static void Flywheel(SimulationTool tool) {
            var shaft = Part("SHFT-Normal-2", Vector3.zero);
            string shaftId = shaft.GetComponent<SavedObject>().ConnectionId;
            tool.Activate();
            Require(tool.Begin(shaft), "Could not start the flywheel preview.");
            var model = tool.Current;
            var motor = Settings(stall: 2, rpm: 60, command: 1);
            Require(model.SetBodyDynamics(shaft, Body(1, .1)), "Could not set the flywheel inertia.");
            Require(tool.BeginDynamics(motor), model.DynamicsStatus);
            Require(model.AdvanceDynamics(.25), model.DynamicsStatus);
            double exact = 60 * (1 - Math.Exp(-2 * .25 / (.1 * 2 * Math.PI)));
            Near(model.DynamicsSpeedRpm, exact, .4, "DC motor transient");
            Near(model.DynamicsMotorTorque, 2 * (1 - model.DynamicsSpeedRpm / 60), .03, "torque at the measured speed");
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".pbb");
            try {
                using (var stream = File.Create(path)) new System.Runtime.Serialization.Formatters.Binary.BinaryFormatter().Serialize(stream, SceneBuild.ToBuildData());
                var saved = BuildsManager.ParsePath(path).parts.Single(part => part.connectionId == shaftId);
                Near(Quaternion.Angle(saved.GetRot(), Quaternion.identity), 0, .1, "accepted file contains the baseline");
            }
            finally { File.Delete(path); }

            tool.ResetMotion();
            Near(model.DynamicsElapsed, 0, 1e-8, "reset time");
            Near(model.DynamicsSpeedRpm, 0, 1e-8, "reset speed");
            Near(Quaternion.Angle(shaft.transform.rotation, Quaternion.identity), 0, .1, "reset pose");
            Require(model.AdvanceDynamics(.25), model.DynamicsStatus);
            int before = StateSystem.curIndex;
            tool.Cancel();
            Require(StateSystem.curIndex == before, "Dynamics Cancel created history.");
            Near(Quaternion.Angle(shaft.transform.rotation, Quaternion.identity), 0, .1, "cancel pose");
            Require(tool.Begin(shaft), "Could not start a second flywheel preview.");
            model = tool.Current;
            Require(model.SetBodyDynamics(shaft, Body(1, .1)) && tool.BeginDynamics(motor), model.DynamicsStatus);
            Require(model.AdvanceDynamics(.25), model.DynamicsStatus);
            var accepted = shaft.transform.rotation;
            tool.Commit();
            Require(StateSystem.curIndex == before + 1, "Dynamics Set Pose did not make one history edit.");
            StateSystem.instance.Undo();
            shaft.transform.DOComplete();
            Near(Quaternion.Angle(shaft.transform.rotation, Quaternion.identity), 0, .1, "undo");
            StateSystem.instance.Redo();
            shaft.transform.DOComplete();
            Near(Quaternion.Angle(shaft.transform.rotation, accepted), 0, .1, "redo");
            Require(tool.Begin(shaft) && !tool.Current.IsDynamics, "A new preview could not scrub kinematically.");
            tool.Seek(-.3);
            Require(!tool.Current.HasConflict, tool.Current.ConflictStatus);
            Near(Quaternion.Angle(shaft.transform.rotation, Quaternion.AngleAxis(-27, Vector3.forward) * accepted), 0, .1, "kinematic mode");
            tool.Cancel();
        }

        private static void PacedRun(SimulationTool tool) {
            var shaft = Part("SHFT-Normal-2", Vector3.zero);
            tool.Activate();
            Require(tool.Begin(shaft), "Could not open the paced Dynamics fixture.");
            var model = tool.Current;
            Require(model.SetBodyDynamics(shaft, Body(1, .1)), "Could not set paced fixture mass.");
            const double duration = .137;
            Require(tool.BeginDynamics(Settings(stall: 2, rpm: 60, command: 1), duration), model.DynamicsStatus);
            var direction = Button("Dynamics Direction");
            direction.onClick.Invoke();
            Require(ButtonText(direction) == "Reverse", "Dynamics reverse did not update its label.");
            Require(model.AdvanceDynamicsFrame(.25, duration), "One late render frame finished the entire run.");
            Require(model.DynamicsElapsed > 0 && model.DynamicsElapsed <= 8.0 / 240 + 1e-9 && model.DynamicsBehind,
                "A late render frame exceeded the physics work limit.");
            Near(Quaternion.Angle(shaft.transform.rotation, Quaternion.AngleAxis((float)model.DynamicsNetDegrees, Vector3.forward)),
                0, .1, "batch presented the last valid simulated pose");
            int frames = 1;
            while (model.AdvanceDynamicsFrame(.016, duration) && ++frames < 100) { }
            Require(frames > 1 && model.DynamicsStatus == "Run complete", "The bounded run did not finish.");
            Near(model.DynamicsElapsed, duration, 1e-8, "end of the requested simulated duration");
            Require(model.DynamicsNetDegrees < 0 && model.DynamicsSpeedRpm < 0 &&
                model.DynamicsPeakRpm >= -model.DynamicsSpeedRpm && model.DynamicsMeanRpm > 0 &&
                model.DynamicsMeanRpm < model.DynamicsPeakRpm, "Reverse run speed statistics did not reflect the samples.");
            Near(model.DynamicsPeakTorque, 2, .001, "initial peak torque");
            Require(model.DynamicsMeanTorque > Math.Abs(model.DynamicsMotorTorque) && model.DynamicsMeanTorque < model.DynamicsPeakTorque,
                "Torque stats were not sampled across the run.");

            var summary = Button("Copy Dynamics Summary");
            Button("Dynamics Playback Speed").onClick.Invoke();
            string copiedBefore = GUIUtility.systemCopyBuffer;
            try {
                summary.onClick.Invoke();
                Require(GUIUtility.systemCopyBuffer.Contains("Run complete") && GUIUtility.systemCopyBuffer.Contains("Peak") &&
                    GUIUtility.systemCopyBuffer.Contains("Net shaft rotation"), "The finished summary was missing from the clipboard.");
            }
            finally { GUIUtility.systemCopyBuffer = copiedBefore; }
            Button("Reset Dynamics").onClick.Invoke();
            Require(model.DynamicsPeakRpm == 0 && model.DynamicsPeakTorque == 0 && model.DynamicsElapsed == 0 &&
                !summary.interactable && ButtonText(direction) == "Reverse", "Reset kept the previous report or lost the chosen direction.");
            Require(model.AdvanceDynamics(.12), model.DynamicsStatus);
            tool.TogglePlayback();
            double elapsed = model.DynamicsElapsed, previousSpeed = model.DynamicsSpeedRpm, previousAngle = model.DynamicsNetDegrees;
            direction.onClick.Invoke();
            Require(tool.IsPlaying && ButtonText(direction) == "Forward" && model.DynamicsElapsed == elapsed &&
                model.DynamicsSpeedRpm == previousSpeed && model.DynamicsNetDegrees == previousAngle, "Changing direction jumped the live run.");
            Require(model.AdvanceDynamics(.0042) && model.DynamicsMotorTorque > 0 && model.DynamicsSpeedRpm < 0 &&
                model.DynamicsSpeedRpm > previousSpeed, "Switching the motor command did not brake the shaft under inertia.");
            Require(model.AdvanceDynamics(.4) && model.DynamicsSpeedRpm > 0, "The shaft did not reverse after braking.");
            tool.Cancel();

            // The same shaft with an offset center of mass exercises the fixed-axis
            // gravity coefficients as well as rotational and translational inertia.
            model = MechanismSimulation.Create(shaft);
            Require(model.SetBodyDynamics(shaft, new DynamicsBodyProperties(2, Vector3.right * 10, Vector3.one * .02f)),
                "Could not configure offset shaft mass.");
            Require(model.BeginDynamics(Settings(gravity: Vector3.down * 9.80665f), false), model.DynamicsStatus);
            Require(model.AdvanceDynamics(.025), model.DynamicsStatus);
            double expected = -2 * 9.80665 * .254 / (.02 + 2 * .254 * .254) * .025 * 60 / (2 * Math.PI);
            Near(model.DynamicsSpeedRpm, expected, .12, "fixed-axis gravity and inertia");
            model.ExitDynamics();
            model.Restore();
        }

        private static void GravityAndFriction() {
            var arm = Part("CCHL-1x2-5", Vector3.zero);
            Hinge(arm);
            var model = MechanismSimulation.Create(arm);
            var properties = new DynamicsBodyProperties(2, Vector3.right * 10, Vector3.one * .02f);
            Require(model.SetBodyDynamics(arm, properties), "Center of mass was not accepted.");
            Require(model.BeginDynamics(Settings(gravity: Vector3.down * 9.80665f), checkContacts: false), model.DynamicsStatus);
            Require(model.AdvanceDynamics(.025), model.DynamicsStatus);
            double effective = .02 + 2 * .254 * .254;
            double expected = -2 * 9.80665 * .254 / effective * .025 * 60 / (2 * Math.PI);
            Near(model.DynamicsSpeedRpm, expected, .12, "gravity and parallel-axis inertia");
            model.ExitDynamics();
            model.Restore();
            Require(model.BeginDynamics(Settings(stall: 1, rpm: 100, command: 1, dryFriction: 1.2), false), model.DynamicsStatus);
            Require(model.AdvanceDynamics(.25), model.DynamicsStatus);
            Require(model.DynamicsStatus == "Stalled" && model.DynamicsSpeedRpm == 0, "Static friction failed to stall the motor.");
            model.ExitDynamics();
            model.Restore();
        }

        private static void Contact(SimulationTool tool) {
            var arm = Part("CCHL-1x2-5", Vector3.right * 2);
            var obstacle = Part("CCHL-1x2-5", new Vector3(1.4142f, 1.4142f, 0));
            Box(arm);
            Box(obstacle);
            Hinge(arm);
            tool.SetActive(true);
            Require(tool.Begin(arm), "Could not start the contact preview.");
            var model = tool.Current;
            Require(model.SetBodyDynamics(arm, Body(.5, .04)), "Could not set the contact fixture mass.");
            Require(tool.BeginDynamics(Settings(applied: 3)), model.DynamicsStatus);
            bool clear = true;
            bool refining = false;
            for (int i = 0; i < 120 && clear; i++) {
                clear = model.AdvanceDynamicsFrame(.1, 1.5);
                if (model.DynamicsStatus == "Locating contact…") {
                    refining = true;
                    Require(!model.HasConflict && !model.InterferenceMarker.HasValue && model.DriverDegrees < 45,
                        "Contact search published a provisional contact.");
                }
            }
            Require(refining && !clear && model.DynamicsStatus.StartsWith("At contact"), "Contact was not refined across preview frames.");
            Require(model.DynamicsPeakRpm > 0 && model.DynamicsSpeedRpm == 0, "The finished run forgot the speed before hitting contact.");
            Require(!model.HasConflict && model.DynamicsSpeedRpm == 0 &&
                model.DriverDegrees > 30 && model.DriverDegrees < 45, "Contact did not keep the last clear position and stop the arm.");
            Require(model.InterferenceMarker.HasValue && !model.InterferenceMarker.Value.Estimated, "The refined stop lost its collision point.");
            var local = obstacle.transform.InverseTransformPoint(model.InterferenceMarker.Value.Position);
            Near(local.y, -.11, .002, "refined collision point on the approached obstacle face");
            Require(Math.Abs(local.x) <= .112 && Math.Abs(local.z) <= .112, $"The collision point {local:F4} is outside the obstacle face.");
            Require(tool.CanSetPose, "The refined collision point blocked confirming the last clear pose.");
            var camera = (Camera)typeof(SimulationTool).GetField("refCamera", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(tool);
            var cameraPose = new Pose(camera.transform.position, camera.transform.rotation);
            camera.transform.SetPositionAndRotation(new Vector3(1, 1, -10), Quaternion.identity);
            var glyph = GameObject.Find("Simulation Controls").transform.Find("Interference Marker");
            typeof(SimulationTool).GetMethod("LateUpdate", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(tool, null);
            ChangingContactValidation.RequireMarker(glyph, camera, model.InterferenceMarker.Value);
            camera.transform.SetPositionAndRotation(cameraPose.position, cameraPose.rotation);
            tool.TogglePlayback();
            Require(!model.InterferenceMarker.HasValue && !glyph.gameObject.activeInHierarchy,
                "Restarting dynamics kept the previous run's marker.");
            tool.ResetMotion();
            model.ExitDynamics();
            model.Restore();
            model.SetInterferenceCheck(true);
            Require(model.BeginDynamics(Settings(applied: 3), checkContacts: false) && !model.ChecksInterference,
                "The optional Dynamics body-interference setting was ignored.");
            for (int i = 0; i < 8 && model.DriverDegrees < 50; i++) Require(model.AdvanceDynamics(.1), model.DynamicsStatus);
            Require(model.DriverDegrees >= 50, "The motor-only run stopped at a body intersection.");
            model.ExitDynamics();
            Require(model.ChecksInterference, "Dynamics changed the saved kinematic interference setting.");
            tool.SetActive(false);
        }

        private static void Worm() {
            var wheel = Part("MCMS-Worm and Wheel-Gear", Vector3.zero).GetComponent<SimulationPart>();
            var worm = Part("MCMS-Worm and Wheel-Worm", Vector3.right * 4).GetComponent<SimulationPart>();
            var ray = new Ray(wheel.ContactCenter + Vector3.right * wheel.Radius - wheel.Axis * 10, wheel.Axis);
            Physics.SyncTransforms();
            Require(GearSnapping.TrySnap(ray, new GearSnapping.Source(worm), new Pose(worm.transform.position, worm.transform.rotation),
                transform => transform.IsChildOf(worm.transform), out var pose, out _), "Could not mesh the worm test pair.");
            worm.transform.SetPositionAndRotation(pose.position, pose.rotation);
            Require(GearSnapping.TryTransmission(worm, wheel, out _), "Worm test fixture is disconnected.");
            var model = MechanismSimulation.Create(wheel.gameObject);
            Require(model.SetBodyDynamics(wheel.gameObject, Body(.2, .001)) && model.SetBodyDynamics(worm.gameObject, Body(.2, .001)),
                "Missing worm drive bodies.");
            Require(model.BeginDynamics(Settings(applied: 2, wormFriction: .2), false), model.DynamicsStatus);
            Require(model.AdvanceDynamics(.25), model.DynamicsStatus);
            Require(model.DynamicsStatus == "Worm self-lock" && model.DynamicsSpeedRpm == 0, "The high-friction worm backdrove.");
            model.ExitDynamics();
            model.Restore();
            Require(model.BeginDynamics(Settings(applied: 2, wormFriction: .02), false), model.DynamicsStatus);
            Require(model.AdvanceDynamics(.25), model.DynamicsStatus);
            Require(model.DynamicsSpeedRpm > 1 && Quaternion.Angle(worm.transform.rotation, pose.rotation) > 1,
                "The low-friction worm did not backdrive through the gear ratio.");
            model.ExitDynamics();
            model.Restore();
        }

        private static void Hinge(GameObject body) => Require(MechanismJoints.Add(MechanismJointData.At(MechanismJointKind.Hinge, null,
            body.GetComponent<SavedObject>(), new Pose(Vector3.zero, Quaternion.identity))), "Could not create a ground hinge.");

        private static void Box(GameObject body) {
            foreach (var collider in body.GetComponentsInChildren<Collider>()) collider.enabled = false;
            var box = body.AddComponent<BoxCollider>();
            box.center = Vector3.zero;
            box.size = Vector3.one * .22f;
        }

        private static DynamicsSettings Settings(double stall = 0, double rpm = 0, double command = 0, double dryFriction = 0,
            double applied = 0, double wormFriction = 0, Vector3 gravity = default) =>
            new(stall, rpm, command, 0, dryFriction, 0, applied, wormFriction, gravity);

        private static DynamicsBodyProperties Body(double mass, double inertia) => new(mass, Vector3.zero, Vector3.one * (float)inertia);
        private static GameObject Part(string id, Vector3 pos) => PartsManager.GeneratePart(id, pos, Quaternion.identity);
        private static UnityEngine.UI.Button Button(string name) => Object.FindObjectsByType<UnityEngine.UI.Button>(FindObjectsInactive.Exclude, FindObjectsSortMode.None)
            .Single(button => button.name == name);
        private static string ButtonText(UnityEngine.UI.Button button) => button.GetComponentInChildren<UnityEngine.UI.Text>().text;
        private static void Near(double actual, double expected, double tolerance, string label) =>
            Require(Math.Abs(actual - expected) <= tolerance, $"{label}: expected {expected:g5}, saw {actual:g5}");
        private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    }
}
