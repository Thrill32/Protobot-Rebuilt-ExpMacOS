using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Protobot.Simulation {
    public sealed partial class MechanismSimulation {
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

        private string dynamicsMotorId;
        private double dynamicsMotorSign = 1;
        private readonly Dictionary<GameObject, (DynamicsBodyProperties properties, string source)> catalogDynamics = new();

        public bool HasDynamicsCartridge => dynamicsMotorId is "MOTR" or "MOTR-11W";

        public bool TryDynamicsMotor(int cartridgeRpm, out double rpm, out double torque, out double sign) {
            sign = dynamicsMotorSign;
            return VexDynamicsDefaults.TryMotor(dynamicsMotorId, cartridgeRpm, out rpm, out torque);
        }

        private void FindDynamicsMotor(Port source) {
            if (source.motor != null) {
                dynamicsMotorId = source.body.GetComponent<SavedObject>().id;
                return;
            }
            var motors = transmissions.SelectMany(edge => new[] { edge.from, edge.to })
                .Where(port => port.motor != null && CanDrive(port) && Math.Abs(Math.Abs(port.node.ratio) - 1) < .0001 &&
                    SameAxis(source.center, source.axis, port.center, port.axis)).Distinct().ToArray();
            if (motors.Length != 1) return;
            var motor = motors[0];
            dynamicsMotorId = motor.body.GetComponent<SavedObject>().id;
            dynamicsMotorSign = Math.Sign(motor.node.ratio * Vector3.Dot(motor.axis, motor.node.axis));
        }

        public bool TryDynamicsBody(GameObject body, double fallbackMass, out DynamicsBodyProperties data, out string source) {
            if (body != null && bodyDynamics.TryGetValue(body, out data)) {
                source = "Manual override";
                return true;
            }
            if (body != null && !catalogDynamics.TryGetValue(body, out _)) {
                VexDynamicsDefaults.TryBody(body, 0, out var catalog, out string catalogSource);
                catalogDynamics.Add(body, (catalog, catalogSource));
            }
            if (body != null && catalogDynamics.TryGetValue(body, out var estimate) && estimate.source != null) {
                (data, source) = estimate;
                return true;
            }
            return VexDynamicsDefaults.TryBody(body, fallbackMass, out data, out source);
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
            int estimated = 0, fallback = 0, missing = 0;
            foreach (var track in tracks.Where(track => track.rotates)) {
                if (!TryDynamicsBody(track.body, settings.BodyMassKg, out var data, out string source)) {
                    missing++;
                    continue;
                }
                masses.Add(new MassSample {
                    track = track, mass = data.MassKg, center = data.CenterOfMassInches, inertia = data.PrincipalInertia
                });
                if (source == "Assumed mass") fallback++;
                if (source != "Manual override") estimated++;
            }
            if (missing != 0 || masses.Count == 0) {
                DynamicsStatus = $"Supply mass and inertia for {Math.Max(1, missing)} {(missing == 1 ? "part" : "parts")}, or enter an assumed mass per part.";
                return false;
            }

            massSamples = masses.ToArray();
            dynamicSettings = settings;
            (wormThreshold, inputOnWorm) = WormBackdriveThreshold();
            DynamicsAssumptions = (estimated == 0 ? "Using supplied masses and inertias." :
                $"Box inertia estimated for {estimated} of {massSamples.Length} parts." +
                (fallback > 0 ? $" Fallback mass used for {fallback}." : "")) +
                " Linear motor curve and inelastic contact." +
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
                var linear = (Point(after[i], part.center) - Point(before[i], part.center)) * (float)(VexDynamicsDefaults.MetersPerInch / difference);
                var turn = Quaternion.Inverse(before[i].rotation) * after[i].rotation;
                float sign = turn.w < 0 ? -2 : 2;
                var angular = new Vector3(turn.x, turn.y, turn.z) * (float)(sign / difference);
                inertia += part.mass * linear.sqrMagnitude + Vector3.Dot(part.inertia, Vector3.Scale(angular, angular));
                gravity += part.mass * Vector3.Dot(dynamicSettings.Gravity, linear);
            }
            return (inertia, gravity);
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
