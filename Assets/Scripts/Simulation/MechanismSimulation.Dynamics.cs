using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Protobot.Simulation {
    public sealed partial class MechanismSimulation {
        private const double MetersPerInch = .0254;
        private const double PoseProbe = .0015;
        private const double MinimumInertia = 1e-10;
        private sealed class MassSample {
            public Track track;
            public double mass;
            public Vector3 center, inertia;
        }

        private readonly Dictionary<GameObject, DynamicsBodyProperties> bodyDynamics = new();
        private MassSample[] massSamples;
        private DriveDynamics dynamics;
        private DynamicsSettings dynamicSettings;
        private double wormThreshold, dynamicsRemainder;
        private bool priorInterference, inputOnWorm;
        public bool IsDynamics => dynamics != null;
        public double DynamicsElapsed => dynamics?.Time ?? 0;
        public double DynamicsSpeedRpm => (dynamics?.Speed ?? 0) * 60 / (2 * Math.PI);
        public double DynamicsMotorTorque => dynamics?.MotorTorque ?? 0;
        public string DynamicsStatus { get; private set; }
        public string DynamicsAssumptions { get; private set; }

        public bool SetBodyDynamics(GameObject body, DynamicsBodyProperties properties) {
            if (IsDynamics || !properties.Valid || tracks.All(track => track.body != body)) return false;
            bodyDynamics[body] = properties;
            return true;
        }

        public bool BeginDynamics(DynamicsSettings settings, bool checkContacts = true) {
            if (!DriverRotates || !HasMotion || !settings.Valid || HasConflict) {
                DynamicsStatus = HasConflict ? ConflictStatus : "Choose a rotary driver and enter valid dynamics inputs.";
                return false;
            }
            if (MobilityStatus != null) {
                DynamicsStatus = "Hold or drive the free coordinates before starting dynamics.";
                return false;
            }

            var masses = new List<MassSample>();
            int assumed = 0, missing = 0;
            foreach (var track in tracks.Where(track => track.rotates)) {
                if (bodyDynamics.TryGetValue(track.body, out var properties)) {
                    masses.Add(new MassSample {
                        track = track, mass = properties.MassKg, center = properties.CenterOfMassInches, inertia = properties.PrincipalInertia
                    });
                    continue;
                }
                if (settings.BodyMassKg <= 0 || !TryEstimateMass(track.body, settings.BodyMassKg, out var center, out var inertia)) {
                    missing++;
                    continue;
                }
                masses.Add(new MassSample { track = track, mass = settings.BodyMassKg, center = center, inertia = inertia });
                assumed++;
            }
            if (missing != 0 || masses.Count == 0) {
                DynamicsStatus = $"Supply mass and inertia for {Math.Max(1, missing)} {(missing == 1 ? "part" : "parts")}, or enter an assumed mass per part.";
                return false;
            }

            massSamples = masses.ToArray();
            dynamicSettings = settings;
            (wormThreshold, inputOnWorm) = WormBackdriveThreshold();
            DynamicsAssumptions = (assumed == 0 ? "Using supplied masses and inertias." :
                $"Uniform mass and box inertia assumed for {assumed} of {massSamples.Length} parts.") +
                " Motor curve uses stall torque and no-load speed. Contact is inelastic." +
                (wormThreshold > 0 ? " Worm self-lock uses the lead and friction angles." : "");
            priorInterference = ChecksInterference;
            if (checkContacts && !ChecksInterference) SetInterferenceCheck(true);
            if (HasConflict) { DynamicsStatus = ConflictStatus; return false; }
            dynamics = new DriveDynamics(settings, Time * Math.PI / 2);
            dynamicsRemainder = 0;
            DynamicsStatus = "Ready";
            return true;
        }

        public void ResetDynamics() {
            if (!IsDynamics) return;
            Restore(preserveInputs: true);
            Evaluate(0);
            dynamics = new DriveDynamics(dynamicSettings, Time * Math.PI / 2);
            dynamicsRemainder = 0;
            DynamicsStatus = HasConflict ? ConflictStatus : "Ready";
        }

        public void ExitDynamics() {
            if (IsDynamics && !priorInterference && ChecksInterference) SetInterferenceCheck(false);
            dynamics = null;
            massSamples = null;
            dynamicsRemainder = 0;
            DynamicsStatus = DynamicsAssumptions = null;
        }

        public bool AdvanceDynamics(double elapsed) {
            if (dynamics == null || !IsValid || !double.IsFinite(elapsed) || elapsed <= 0) return false;
            dynamicsRemainder += Math.Min(elapsed, .25);
            while (dynamicsRemainder + 1e-10 >= DriveDynamics.MaximumStep) {
                dynamicsRemainder -= DriveDynamics.MaximumStep;
                if (!IntegrateDynamics(DriveDynamics.MaximumStep)) return false;
            }
            return true;
        }

        private bool IntegrateDynamics(double step) {
            var current = dynamics.Angle;
            if (!SampleMass(current, out double inertia, out double gravityTorque, out double gradient)) {
                DynamicsStatus = "At a singular pose or a contact limit.";
                dynamics.Block(DynamicsStatus);
                return false;
            }
            var prediction = dynamics.Predict(step, inertia, gravityTorque, gradient, wormThreshold, inputOnWorm);
            if (Math.Abs(prediction.angle - current) <= 1e-10) {
                dynamics.Accept(current, prediction.speed, step);
                DynamicsStatus = dynamics.Status;
                return true;
            }
            Evaluate(prediction.angle / (Math.PI / 2));
            if (HasConflict) {
                string reason = ConflictStatus;
                // The visual solver keeps its last valid pose. Find first contact on
                // the current path and dissipate the driver speed there.
                double low = current, high = prediction.angle;
                for (int i = 0; i < 14; i++) {
                    double middle = (low + high) * .5;
                    if (EvaluateSweep(middle / (Math.PI / 2))) low = middle;
                    else high = middle;
                }
                Evaluate(low / (Math.PI / 2));
                dynamics.Accept(Time * Math.PI / 2, 0, step);
                dynamics.Block("At contact");
                DynamicsStatus = $"At contact. {reason}";
                return false;
            }
            double angle = Time * Math.PI / 2;
            if (Math.Abs(angle - prediction.angle) > 1e-7) {
                dynamics.Accept(angle, 0, step);
                dynamics.Block("At travel stop");
                DynamicsStatus = "At travel stop.";
                return false;
            }
            dynamics.Accept(angle, prediction.speed, step);
            DynamicsStatus = dynamics.Status;
            return true;
        }

        private bool SampleMass(double angle, out double inertia, out double gravity, out double gradient) {
            inertia = gravity = gradient = 0;
            Pose[] center = ProbePoses(angle);
            if (center == null) return false;
            Pose[] previous = ProbePoses(angle - PoseProbe);
            Pose[] next = ProbePoses(angle + PoseProbe);
            ConflictStatus = null;
            if (previous == null && next == null) return false;
            if (previous != null && next != null) {
                var before = EffectiveMass(previous, center, PoseProbe);
                var after = EffectiveMass(center, next, PoseProbe);
                (inertia, gravity) = EffectiveMass(previous, next, 2 * PoseProbe);
                gradient = (after.inertia - before.inertia) / PoseProbe;
            }
            else (inertia, gravity) = previous != null ? EffectiveMass(previous, center, PoseProbe) : EffectiveMass(center, next, PoseProbe);
            return inertia > MinimumInertia && double.IsFinite(gravity) && double.IsFinite(gradient);
        }

        private Pose[] ProbePoses(double angle) {
            double time = angle / (Math.PI / 2);
            if (linkage != null && (angle < linkage.MinimumInput - 1e-6 || angle > linkage.MaximumInput + 1e-6)) return null;
            if (winch != null && (time < winch.MinTime || time > winch.MaxTime) || !EvaluateContacts(time)) return null;
            return massSamples.Select(sample => Compose(Displacement(sample.track, time), sample.track.start)).ToArray();
        }

        private (double inertia, double gravity) EffectiveMass(Pose[] before, Pose[] after, double difference) {
            double inertia = 0, gravity = 0;
            for (int i = 0; i < massSamples.Length; i++) {
                var part = massSamples[i];
                var linear = (Point(after[i], part.center) - Point(before[i], part.center)) * (float)(MetersPerInch / difference);
                var turn = Quaternion.Inverse(before[i].rotation) * after[i].rotation;
                float sign = turn.w < 0 ? -2 : 2;
                var angular = new Vector3(turn.x, turn.y, turn.z) * (float)(sign / difference);
                inertia += part.mass * linear.sqrMagnitude + Vector3.Dot(part.inertia, Vector3.Scale(angular, angular));
                gravity += part.mass * Vector3.Dot(dynamicSettings.Gravity, linear);
            }
            return (inertia, gravity);
        }

        private static bool TryEstimateMass(GameObject body, double mass, out Vector3 center, out Vector3 inertia) {
            center = inertia = Vector3.zero;
            var meshFilters = body.GetComponentsInChildren<MeshFilter>().Where(filter => filter.sharedMesh != null &&
                filter.GetComponentInParent<SavedObject>()?.gameObject == body && filter.gameObject.layer != HoleCollider.HOLE_COLLISIONS_LAYER).ToArray();
            var transform = body.transform;
            var inverse = Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one).inverse;
            Bounds? box = null;
            foreach (var filter in meshFilters) {
                var bounds = SimulationInterference.TransformBounds(inverse * filter.transform.localToWorldMatrix, filter.sharedMesh.bounds);
                if (box is not Bounds combined) box = bounds;
                else { combined.Encapsulate(bounds); box = combined; }
            }
            if (box is not Bounds local || local.size.sqrMagnitude < 1e-7f) return false;
            center = local.center;
            var meters = local.size * (float)MetersPerInch;
            var square = Vector3.Scale(meters, meters);
            inertia = (float)(mass / 12) * new Vector3(square.y + square.z, square.x + square.z, square.x + square.y);
            return true;
        }

        private (double threshold, bool directDrive) WormBackdriveThreshold() {
            var worm = transmissions.SelectMany(edge => new[] { edge.from, edge.to })
                .FirstOrDefault(port => port.gear?.kind == DriveKind.Worm && CanDrive(port));
            if (worm == null || worm.gear.Radius <= 0) return (0, false);
            // The catalog worm uses 24-DP effective pitch and the metadata
            // gives its number of starts. tan(lead angle) = lead / circumference.
            return (worm.gear.starts / (48.0 * worm.gear.Radius), worm.node == transmissionInput);
        }
    }
}
