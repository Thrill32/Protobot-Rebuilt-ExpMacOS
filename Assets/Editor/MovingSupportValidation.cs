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
using Object = UnityEngine.Object;

namespace ProtobotEditorTools {
    public static class MovingSupportValidation {
        private const string Key = "Protobot.MovingSupport";
        private static int frames;

        public static void Smoke() {
            EditorSceneManager.OpenScene("Assets/Scenes/Main.unity");
            SessionState.SetBool(Key, true);
            EditorApplication.EnterPlaymode();
        }

        [InitializeOnLoadMethod] private static void Resume() {
            if (SessionState.GetBool(Key, false)) EditorApplication.update += Tick;
        }

        private static void Tick() {
            if (!EditorApplication.isPlaying || ++frames < 20) return;
            EditorApplication.update -= Tick;
            SessionState.SetBool(Key, false);
            try {
                GameObject.Find("Launch Canvas")?.SetActive(false);
                GameObject.Find("Splash Screen")?.SetActive(false);
                CheckDrivechain();
                SceneBuild.GenerateBuild(SceneBuild.DefaultBuild);
                CheckGenerated();
                CheckAxialSlide();
                CheckConflictingLoop();
                Debug.Log("Moving-support smoke passed: Drivechain6 and generated carrier, reverse and reset, independent shaft spin, conflicting bores and gear loops, axial stops, a carried winch, preview save, cancel and one-step history.");
                EditorApplication.Exit(0);
            }
            catch (Exception ex) { Debug.LogException(ex); EditorApplication.Exit(1); }
        }

        internal static GameObject OpenDrivechain() {
            var args = Environment.GetCommandLineArgs();
            int pathIndex = Array.IndexOf(args, "--drivechain-fixture");
            string path = pathIndex < 0 ? "Notes/Drivechain6.pbb" : args[pathIndex + 1];
            var build = BuildsManager.ParsePath(path);
            Require(build != null, "Drivechain6 fixture is missing at " + path);
            SceneBuild.GenerateBuild(build);
            return PartsManager.FindLoadedObjects().Where(body => Id(body) == "SHFT-High Strength-9.5")
                .OrderByDescending(body => body.transform.position.y).First();
        }

        private static void CheckDrivechain() {
            var driver = OpenDrivechain();
            var tool = Object.FindFirstObjectByType<SimulationTool>();
            var start = Capture(PartsManager.FindLoadedObjects());
            var pivot = start[driver].position;
            var axis = driver.transform.forward;
            var sideShafts = start.Keys.Where(body => body.TryGetComponent<Shaft>(out _) &&
                Mathf.Abs(start[body].position.y - 11.767f) < .01f && start[body].position.x > 4.9f).ToArray();
            var channels = start.Keys.Where(body => Id(body) == "CCHL-1x2-17" &&
                Mathf.Abs(start[body].position.y - 11.767f) < .01f).ToArray();
            var stationary = start.Keys.Single(body => Id(body) == "SHFT-Normal-9" && NearPoint(start[body].position, new Vector3(1.2864f, 11.767f, -8.686f)));
            var fixedAxisOutput = start.Keys.Single(body => Id(body) == "SHFT-Normal-10" && NearPoint(start[body].position, new Vector3(1.2864f, 11.267f, -8.719f)));
            Require(sideShafts.Length == 3 && channels.Length == 2, "Drivechain fixture has changed.");
            tool.Activate();
            Require(tool.Begin(driver), "Tool 5 could not select the Drivechain6 driver.");
            var moving = tool.Current.tracks.Where(track => track.rotates).ToArray();
            var missingMass = moving.Where(track => !tool.Current.TryDynamicsBody(track.body, 0, out _, out _)).ToArray();
            Debug.Log($"Drivechain6 dynamics defaults: {moving.Length - missingMass.Length}/{moving.Length} moving parts. " +
                $"Unmatched catalog IDs: {string.Join(", ", missingMass.Select(track => Id(track.body)).Distinct())}.");
            Require(missingMass.Length < moving.Length / 2, "Most moving Drivechain6 parts should have a dynamics default.");

            foreach (float angle in new[] { 45, -75, 180, 410 }) {
                tool.Seek(angle / 90.0);
                Require(!tool.Current.HasConflict, tool.Current.ConflictStatus);
                var turn = Quaternion.AngleAxis(angle, axis);
                foreach (var body in sideShafts.Concat(channels)) {
                    var original = start[body];
                    Centerline(body, pivot + turn * (original.position - pivot), turn * (original.rotation * Vector3.forward));
                    Rotation(body, turn * original.rotation);
                }
                AtPose(stationary, start[stationary]);
                Centerline(fixedAxisOutput, start[fixedAxisOutput].position, start[fixedAxisOutput].rotation * Vector3.forward);
                Rotation(fixedAxisOutput, Quaternion.AngleAxis(-3 * angle, axis) * start[fixedAxisOutput].rotation);
            }

            // Serialize the actual save snapshot while the carrier is still off its baseline.
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".pbb");
            try {
                var snapshot = SceneBuild.ToBuildData();
                using (var stream = File.Create(path)) new System.Runtime.Serialization.Formatters.Binary.BinaryFormatter().Serialize(stream, snapshot);
                var saved = BuildsManager.ParsePath(path).parts.ToDictionary(part => part.connectionId);
                foreach (var pair in start) {
                    var part = saved[pair.Key.GetComponent<SavedObject>().ConnectionId];
                    Require(NearPoint(part.GetPos(), pair.Value.position) && NearRotation(part.GetRot(), pair.Value.rotation),
                        "Preview leaked into file for " + Id(pair.Key));
                }
            }
            finally { File.Delete(path); }

            tool.ResetMotion();
            CheckPoses(start);
            int history = StateSystem.curIndex;
            tool.Seek(-.7);
            tool.Cancel();
            CheckPoses(start);
            Require(StateSystem.curIndex == history, "Cancel changed history.");

            Require(tool.Begin(driver), "Drivechain6 could not restart.");
            tool.Seek(.8);
            var accepted = Capture(start.Keys);
            tool.Commit();
            Require(StateSystem.curIndex == history + 1 && tool.Current == null, "Set Pose must record one edit.");
            StateSystem.instance.Undo();
            Complete(start.Keys);
            CheckPoses(start);
            StateSystem.instance.Redo();
            Complete(start.Keys);
            CheckPoses(accepted);
            SimulationTool.ExitForEdit();
        }

        private static void CheckGenerated() {
            var origin = new Vector3(10, 20, -15);
            var orientation = Quaternion.Euler(23, -59, 37);
            var axis = orientation * Vector3.forward;
            Vector3 Point(float x, float z) => origin + orientation * new Vector3(x, 0, z);
            GameObject Part(string id, float x, float z) => PartsManager.GeneratePart(id, Point(x, z), orientation);
            void Gear(string id, float x, float z) {
                var gear = Part(id, x, z).GetComponent<SimulationPart>();
                gear.transform.position += Point(x, z) - gear.Center;
            }
            GameObject Bearing(float x, float z) => FlatBearing(Point(x, z), orientation).holeData.part;

            var driver = Part("SHFT-Normal-2", 0, 0);
            Part("SHFT-Normal-7", 1, 2.75f);
            var carrier = Part("SHFT-Normal-2", 0, 3);
            var secondCarrier = Part("SHFT-Normal-2", 0, 5.5f);
            var shaft = Part("SHFT-Normal-5", -1, 0);
            Gear("GEAR-Normal-12T", 0, 0);
            Gear("GEAR-High Strength v2-36T", 1, 0);
            Gear("GEAR-Normal-12T", 1, 3);
            Gear("GEAR-High Strength v2-36T", 0, 3);
            Gear("GEAR-Normal-12T", 1, 5.5f);
            Gear("GEAR-High Strength v2-36T", 0, 5.5f);
            Gear("GEAR-High Strength v2-36T", -1, 0);
            var supports = new[] { Bearing(-1, -.75f), Bearing(-1, .75f) };
            supports[0].transform.SetParent(carrier.transform, true);
            supports[1].transform.SetParent(secondCarrier.transform, true);
            var independent = Bearing(-1.15f, 0);
            var tiltedCenter = Point(0, 1.5f) + orientation * Vector3.up * 3;
            var tiltedAxis = orientation * Vector3.right;
            var tilt = Quaternion.FromToRotation(axis, tiltedAxis) * orientation;
            var tiltedShaft = PartsManager.GeneratePart("SHFT-Normal-3", tiltedCenter, tilt);
            foreach (float side in new[] { -1f, 1f }) {
                var support = FlatBearing(tiltedCenter + tiltedAxis * (.75f * side), tilt);
                support.holeData.part.transform.SetParent(carrier.transform, true);
            }
            var pulley = Part("PULY", -1, 1.1f);
            var pulleyBore = pulley.GetComponentInChildren<HoleCollider>();
            pulley.transform.rotation = Quaternion.FromToRotation(pulleyBore.transform.forward, axis) * pulley.transform.rotation;
            pulley.transform.position += Point(-1, 1.1f) - pulleyBore.transform.position;
            var start = Capture(PartsManager.FindLoadedObjects());
            var mechanism = MechanismSimulation.Create(driver);
            Require(mechanism.HasMotion && !mechanism.HasConflict, mechanism.ConflictStatus ?? "Generated mechanism has no motion.");

            foreach (float degrees in new[] { 27, 94, -123, 450, 0 }) {
                mechanism.Evaluate(degrees / 90.0);
                Require(!mechanism.HasConflict, mechanism.ConflictStatus);
                float carrierDegrees = degrees / 9;
                var turn = Quaternion.AngleAxis(carrierDegrees, axis);
                Centerline(shaft, origin + turn * (start[shaft].position - origin), axis);
                // A 12T sun and 36T output counter-rotate at 1:3 in the carrier.
                var relative = Quaternion.AngleAxis(-(degrees - carrierDegrees) / 3, axis);
                Rotation(shaft, turn * relative * start[shaft].rotation);
                foreach (var support in supports) Rotation(support, turn * start[support].rotation);
                Centerline(tiltedShaft, origin + turn * (tiltedCenter - origin), turn * tiltedAxis);
                Rotation(tiltedShaft, turn * start[tiltedShaft].rotation);
                Centerline(pulley, origin + turn * (start[pulley].position - origin), turn * (start[pulley].rotation * Vector3.forward));
                Rotation(pulley, turn * start[pulley].rotation);
                AtPose(independent, start[independent]);
            }
            mechanism.Restore();
            CheckPoses(start);

            // Add a fixed bore on the original line at a third axial station.
            // Both moving bores still agree, but the fixed frame prevents the orbit.
            var fixedSupport = Bearing(-1, -1.15f);
            var fixedStart = new Pose(fixedSupport.transform.position, fixedSupport.transform.rotation);
            var constrained = MechanismSimulation.Create(driver);
            constrained.Evaluate(1);
            Require(constrained.HasConflict && constrained.ConflictStatus.Contains("support bores"), "Incompatible support frames were accepted.");
            CheckPoses(start);
            AtPose(fixedSupport, fixedStart);
            constrained.Evaluate(0);
            Require(!constrained.HasConflict, "Reset did not clear the support conflict.");
            fixedSupport.SetActive(false);

            const float drumStation = 2.1f;
            var drum = Part("WDRM", -1, drumStation).GetComponent<RopeGroove>();
            var redirectAxle = Part("SHFT-Normal-2", 4, drumStation);
            redirectAxle.transform.position += orientation * Vector3.up * .5f;
            redirectAxle.transform.SetParent(carrier.transform, true);
            var redirect = Part("PULY", 4, drumStation).GetComponent<RopeGroove>();
            redirect.transform.position += orientation * Vector3.up * .5f;
            redirect.transform.position += axis * Vector3.Dot(drum.Center - redirect.Center, axis);
            var load = Part("PLTE-1-1", 8, drumStation);
            load.transform.position += orientation * Vector3.up * 4;
            load.transform.position += axis * Vector3.Dot(drum.Center - load.transform.position, axis);
            var route = new RopeRouteData {
                start = RopeAttachment.At(drum.GetComponent<SavedObject>(), drum.Center + orientation * Vector3.up * drum.EffectiveRadius()),
                end = RopeAttachment.At(load.GetComponent<SavedObject>(), load.transform.position),
                pulleys = new[] { redirect.GetComponent<SavedObject>().ConnectionId },
                wraps = new[] { 0, 0 }
            };
            bool routed = false;
            foreach (float angle in new[] { 0, 90, 180, 270 }) {
                var radial = Quaternion.AngleAxis(angle, axis) * orientation * Vector3.up;
                route.start = RopeAttachment.At(drum.GetComponent<SavedObject>(), drum.Center + radial * drum.EffectiveRadius());
                if (!RopeRoute.Apply(route, out _)) continue;
                routed = true;
                break;
            }
            Require(routed, "Could not route the moving winch fixture.");
            var winch = MechanismSimulation.Create(driver);
            Require(winch.HasWinch, winch.WinchStatus ?? winch.ConflictStatus ?? "Moving winch was undetected.");
            var loadStart = load.transform.position;
            var pulleyStart = redirect.Center;
            var travelAxis = winch.WinchTravelAxis;
            winch.Evaluate(-.8);
            Require(!winch.HasConflict && Math.Abs(winch.RopeTravel) > .01, winch.ConflictStatus ?? "No winch travel.");
            var winchCarrier = Quaternion.AngleAxis((float)winch.DriverDegrees / 9, axis);
            Require(NearPoint(redirect.Center, origin + winchCarrier * (pulleyStart - origin)), "The guide left the moving winch frame.");
            Require(NearPoint(load.transform.position, origin + winchCarrier * (loadStart - origin + travelAxis * (float)winch.RopeTravel)),
                "The rope load did not combine carrier motion with local travel.");
            winch.Restore();
        }

        private static void CheckAxialSlide() {
            var origin = new Vector3(-30, 20, 10);
            var shaft = PartsManager.GeneratePart("SHFT-Normal-3", origin, Quaternion.identity);
            var rack = PartsManager.GeneratePart("MCMS-Rack", origin + Vector3.left * 10, Quaternion.identity)
                .GetComponent<SimulationPart>();
            rack.transform.rotation = Quaternion.FromToRotation(rack.Travel, Vector3.forward) * rack.transform.rotation;
            var bore = FlatBearing(origin, Quaternion.identity);
            bore.holeData.part.transform.SetParent(rack.transform, true);
            var freelySliding = MechanismSimulation.Create(rack.gameObject);
            freelySliding.Evaluate(.1);
            Require(!freelySliding.HasConflict, freelySliding.ConflictStatus);
            Centerline(shaft, origin, Vector3.forward);
            freelySliding.Restore();

            // A pair of keyed collars gives the moving bearing .08 in of endplay
            // on either side. Only the face moving into contact can push the shaft.
            foreach (float side in new[] { -1f, 1f }) {
                var collar = PartsManager.GeneratePart("CLMP-Normal-Normal", origin, Quaternion.identity);
                var clamp = collar.GetComponentsInChildren<HoleCollider>().Single(hole => hole.holeType == HoleCollider.HoleType.Clamp);
                var stop = origin + Vector3.forward * (side * ((bore.holeData.depth + clamp.holeData.depth) / 2 + .08f));
                collar.transform.position += stop - clamp.transform.position;
            }
            var retained = MechanismSimulation.Create(rack.gameObject);
            foreach (float distance in new[] { .05f, .18f, -.23f, 0 }) {
                retained.Evaluate(distance);
                Require(!retained.HasConflict, retained.ConflictStatus);
                float slide = Mathf.Sign(distance) * Mathf.Max(0, Mathf.Abs(distance) - .08f);
                Centerline(shaft, origin + Vector3.forward * slide, Vector3.forward);
                Rotation(shaft, Quaternion.identity);
            }
            retained.Restore();
        }

        private static void CheckConflictingLoop() {
            var origin = new Vector3(-30, -20, -10);
            SimulationPart Gear(Vector3 point) {
                var gear = PartsManager.GeneratePart("GEAR-Normal-12T", point, Quaternion.identity).GetComponent<SimulationPart>();
                gear.transform.position += point - gear.Center;
                return gear;
            }
            var driver = Gear(origin);
            float pitchDiameter = 2 * driver.Radius;
            Gear(origin + Vector3.right * pitchDiameter);
            Gear(origin + new Vector3(.5f, Mathf.Sqrt(.75f), 0) * pitchDiameter);
            var impossible = MechanismSimulation.Create(driver.gameObject);
            Require(impossible.HasConflict && impossible.ConflictStatus.Contains("transmission ratios"), "An odd closed spur loop accepted incompatible ratios.");
        }

        private static HoleCollider FlatBearing(Vector3 center, Quaternion rotation) {
            var bearing = PartsManager.GeneratePart("BRNG-Normal", center, rotation);
            // Drivechain6 uses this same outer .164-inch bore.
            var bore = bearing.GetComponentsInChildren<HoleCollider>().Single(hole => hole.transform.localPosition.x < -.49f);
            bearing.transform.rotation = Quaternion.FromToRotation(bore.transform.forward, rotation * Vector3.forward) * bearing.transform.rotation;
            bearing.transform.position += center - bore.transform.position;
            return bore;
        }

        private static Dictionary<GameObject, Pose> Capture(IEnumerable<GameObject> bodies) =>
            bodies.ToDictionary(body => body, body => new Pose(body.transform.position, body.transform.rotation));
        private static string Id(GameObject body) => body.GetComponent<SavedObject>().id;
        private static void Complete(IEnumerable<GameObject> bodies) {
            foreach (var body in bodies) body.transform.DOComplete();
        }
        private static void CheckPoses(Dictionary<GameObject, Pose> poses) {
            foreach (var pair in poses) AtPose(pair.Key, pair.Value);
        }
        private static void AtPose(GameObject body, Pose pose) {
            Centerline(body, pose.position, pose.rotation * Vector3.forward);
            Rotation(body, pose.rotation);
        }
        private static void Centerline(GameObject body, Vector3 center, Vector3 axis) {
            Require(NearPoint(body.transform.position, center) && Vector3.Dot(body.transform.forward, axis) > .99999f,
                Id(body) + " centerline: " + body.transform.position.ToString("F4") + " vs " + center.ToString("F4"));
        }
        private static void Rotation(GameObject body, Quaternion rotation) =>
            Require(NearRotation(body.transform.rotation, rotation), Id(body) + " rotation did not match the expected phase.");
        private static bool NearPoint(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < .003f;
        private static bool NearRotation(Quaternion a, Quaternion b) => Quaternion.Angle(a, b) < .08f;
        private static void Require(bool condition, string message) {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
