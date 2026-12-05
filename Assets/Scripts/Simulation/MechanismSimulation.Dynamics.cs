using System;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using UnityEngine;

namespace Protobot.Simulation {
    public sealed partial class MechanismSimulation {
        private const double PoseProbe = .0015;
        private const double MinimumInertia = 1e-10;
        private const double RadiansPerSimulationSecond = Math.PI / 2;
        private const int MaxStepsPerFrame = 8;
        private const double MaxWorkMilliseconds = 4;
        private const double TimeTolerance = 1e-9;

        private sealed class DynamicsContact {
            public double clearAngle, blockedAngle, step;
            public string reason;
            public InterferenceLocation? marker;
            public int remaining = 14;
        }
        private sealed class MassSample {
            public Track track;
            public double mass;
            public Vector3 center, inertia;
        }

        private readonly Dictionary<GameObject, DynamicsBodyProperties> bodyDynamics = new();
        private MassSample[] massSamples;
        private Pose[] massAtCenter, massBefore, massAfter, dynamicsMotions, dynamicsFrames;
        private (double ratio, double cosine, double sine)[] fixedGravity;
        private double fixedInertia;
        private bool dynamicsPoseChanged, haveCenter, haveMass;
        private double cachedInertia, cachedGravity, cachedGradient;
        private DynamicsContact dynamicsContact;
        private DriveDynamics dynamics;
        private DynamicsSettings dynamicSettings;
        private double wormThreshold, dynamicsRemainder;
        private bool priorInterference, inputOnWorm;
        public bool IsDynamics => dynamics != null;
        internal double DynamicsCommand => dynamics?.Command ?? 0;
        internal bool CanReverseDynamics => IsDynamics && dynamicSettings.StallTorque > 0 && DynamicsCommand != 0 && !ResolvingDynamicsContact;
        public double DynamicsElapsed => dynamics?.Time ?? 0;
        public double DynamicsSpeedRpm => (dynamics?.Speed ?? 0) * 60 / (2 * Math.PI);
        public double DynamicsMotorTorque => dynamics?.MotorTorque ?? 0;
        public double DynamicsPeakRpm => dynamics?.PeakRpm ?? 0;
        public double DynamicsMeanRpm => dynamics?.MeanRpm ?? 0;
        public double DynamicsPeakTorque => dynamics?.PeakTorque ?? 0;
        public double DynamicsMeanTorque => dynamics?.MeanTorque ?? 0;
        public double DynamicsNetDegrees => dynamics?.NetDegrees ?? 0;
        public bool DynamicsBehind { get; private set; }
        internal bool ResolvingDynamicsContact => dynamicsContact != null;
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
            massAtCenter = new Pose[massSamples.Length];
            massBefore = new Pose[massSamples.Length];
            massAfter = new Pose[massSamples.Length];
            dynamicsMotions = new Pose[motions.Length];
            dynamicsFrames = new Pose[frames.Length];
            dynamicSettings = settings;
            PrepareFixedAxisMass();
            (wormThreshold, inputOnWorm) = WormBackdriveThreshold();
            DynamicsAssumptions = (estimated == 0 ? "Using supplied masses and inertias." :
                $"Box inertia estimated for {estimated} of {massSamples.Length} parts." +
                (fallback > 0 ? $" Fallback mass used for {fallback}." : "")) +
                " Linear motor curve." +
                (checkContacts ? " Body interference stops motion at contact." : " Body interference off. Joint and travel limits active.") +
                (wormThreshold > 0 ? " Worm self-lock uses the lead and friction angles." : "");
            priorInterference = ChecksInterference;
            if (checkContacts != priorInterference) SetInterferenceCheck(checkContacts);
            if (HasConflict) { DynamicsStatus = ConflictStatus; return false; }
            RestartDynamics(settings.Drive);
            return true;
        }

        private void RestartDynamics(double command) {
            ClearInterferenceMarker();
            dynamics = new DriveDynamics(dynamicSettings, Time * RadiansPerSimulationSecond, command);
            dynamicsRemainder = 0;
            dynamicsContact = null;
            dynamicsPoseChanged = haveCenter = haveMass = DynamicsBehind = false;
            DynamicsStatus = HasConflict ? ConflictStatus : "Ready";
        }

        public void ResetDynamics() {
            if (!IsDynamics) return;
            Restore(preserveInputs: true);
            Evaluate(0);
            RestartDynamics(DynamicsCommand);
        }

        internal void ReverseDynamicsCommand() {
            if (CanReverseDynamics) dynamics.ReverseCommand();
        }

        internal void PauseDynamics() {
            dynamicsRemainder = 0;
            DynamicsBehind = false;
        }

        public void ExitDynamics() {
            ClearInterferenceMarker();
            if (IsDynamics && priorInterference != ChecksInterference) SetInterferenceCheck(priorInterference);
            dynamics = null;
            dynamicsContact = null;
            massSamples = null;
            fixedGravity = null;
            massAtCenter = massBefore = massAfter = dynamicsMotions = dynamicsFrames = null;
            PauseDynamics();
            DynamicsStatus = DynamicsAssumptions = null;
        }

        public bool AdvanceDynamics(double elapsed) => RunDynamics(elapsed, double.PositiveInfinity, interactive: false);

        public bool AdvanceDynamicsFrame(double elapsed, double endTime) => RunDynamics(elapsed, endTime, interactive: true);

        private bool RunDynamics(double elapsed, double endTime, bool interactive) {
            if (dynamics == null || !IsValid || !double.IsFinite(elapsed) || elapsed <= 0 || double.IsNaN(endTime)) return false;
            dynamicsRemainder = Math.Min(dynamicsRemainder + elapsed, interactive ? .10 : .25);
            long began = interactive ? Stopwatch.GetTimestamp() : 0;
            int work = 0;
            bool running = true;
            while (dynamicsContact != null || dynamics.Time < endTime - TimeTolerance) {
                double step = Math.Min(DriveDynamics.MaximumStep, endTime - dynamics.Time);
                if (dynamicsContact == null && dynamicsRemainder + TimeTolerance < step) break;
                if (interactive && work > 0 && (work >= MaxStepsPerFrame ||
                    (Stopwatch.GetTimestamp() - began) * 1000.0 / Stopwatch.Frequency >= MaxWorkMilliseconds)) break;
                work++;
                if (dynamicsContact == null) {
                    dynamicsRemainder -= step;
                    running = IntegrateDynamics(step);
                }
                else running = RefineDynamicsContact();
                if (!running) break;
            }
            if (dynamicsPoseChanged) {
                Array.Copy(dynamicsMotions, motions, motions.Length);
                Array.Copy(dynamicsFrames, frames, frames.Length);
                PresentPose(refreshInputs: false);
                dynamicsPoseChanged = false;
            }
            bool complete = running && dynamicsContact == null && dynamics.Time >= endTime - TimeTolerance;
            if (complete) {
                DynamicsStatus = dynamics.Status is "Stalled" or "Worm self-lock" or "At rest"
                    ? "Run complete · " + dynamics.Status : "Run complete";
            }
            if (!running || complete) PauseDynamics();
            else DynamicsBehind = interactive && dynamicsContact == null && dynamicsRemainder >= DriveDynamics.MaximumStep;
            return running && !complete;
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
            if (!AcceptDynamicsPose(prediction.angle)) {
                // Refine only the last integration step. Each probe can yield to
                // the next rendered frame without publishing an invalid pose.
                dynamicsContact = new DynamicsContact {
                    clearAngle = current, blockedAngle = prediction.angle, step = step, reason = ConflictStatus, marker = InterferenceMarker
                };
                ClearInterferenceMarker();
                ConflictStatus = null;
                DynamicsStatus = "Locating contact…";
                return true;
            }
            double angle = Time * RadiansPerSimulationSecond;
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

        private bool RefineDynamicsContact() {
            var contact = dynamicsContact;
            if (contact.remaining-- > 0 && Math.Abs(contact.clearAngle - contact.blockedAngle) > .00001) {
                double middle = (contact.clearAngle + contact.blockedAngle) * .5;
                if (EvaluateSweep(middle / RadiansPerSimulationSecond, locateInterference: false)) contact.clearAngle = middle;
                else contact.blockedAngle = middle;
                ConflictStatus = null;
                return true;
            }
            if (contact.marker.HasValue) {
                EvaluateSweep(contact.blockedAngle / RadiansPerSimulationSecond);
                contact.marker = InterferenceMarker ?? contact.marker;
            }
            if (contact.clearAngle != dynamics.Angle) AcceptDynamicsPose(contact.clearAngle);
            InterferenceMarker = contact.marker;
            ConflictStatus = null;
            dynamics.Accept(Time * RadiansPerSimulationSecond, 0, contact.step);
            dynamics.Block("At contact");
            DynamicsStatus = $"At contact. {contact.reason}";
            dynamicsContact = null;
            return false;
        }

        private bool AcceptDynamicsPose(double angle) {
            if (!AcceptPose(angle / RadiansPerSimulationSecond)) return false;
            if (fixedGravity == null) {
                ReadMassPoses(Time, massAtCenter);
                haveCenter = true;
            }
            haveMass = false;
            Array.Copy(motions, dynamicsMotions, motions.Length);
            Array.Copy(frames, dynamicsFrames, frames.Length);
            dynamicsPoseChanged = true;
            return true;
        }

        private void PrepareFixedAxisMass() {
            fixedGravity = null;
            fixedInertia = 0;
            if (linkage != null || HasWinch || acceptedCoordinates != null ||
                frameOrder.Any(node => node.moving && (node.carrier != null || node.linear ||
                    node.journals.Any(journal => journal.support.moving ||
                        !SameAxis(journal.center, journal.axis, node.center, node.axis))))) return;

            var gravityByRatio = new Dictionary<double, (double cosine, double sine)>();
            var nodes = new Node[frameOrder.Length];
            foreach (var node in frameOrder) nodes[node.index] = node;
            foreach (var part in massSamples) {
                var track = part.track;
                var node = nodes[track.nodeIndex];
                if (!node.assigned || node.ratio == 0) continue;
                var radius = Point(track.start, part.center) - node.center;
                var tangent = Vector3.Cross(node.axis, radius) * (float)(VexDynamicsDefaults.MetersPerInch * node.ratio);
                var axisInBody = Quaternion.Inverse(track.start.rotation) * node.axis * (float)node.ratio;
                fixedInertia += part.mass * tangent.sqrMagnitude + Vector3.Dot(part.inertia, Vector3.Scale(axisInBody, axisInBody));
                if (dynamicSettings.Gravity == Vector3.zero) continue;
                gravityByRatio.TryGetValue(node.ratio, out var weight);
                weight.cosine += part.mass * Vector3.Dot(dynamicSettings.Gravity, tangent);
                weight.sine += part.mass * Vector3.Dot(dynamicSettings.Gravity, Vector3.Cross(node.axis, tangent));
                gravityByRatio[node.ratio] = weight;
            }
            fixedGravity = gravityByRatio.Select(term => (term.Key, term.Value.cosine, term.Value.sine)).ToArray();
        }

        private bool SampleMass(double angle, out double inertia, out double gravity, out double gradient) {
            if (fixedGravity != null) {
                inertia = fixedInertia;
                gravity = 0;
                gradient = 0;
                foreach (var (ratio, cosine, sine) in fixedGravity)
                    gravity += cosine * Math.Cos(angle * ratio) + sine * Math.Sin(angle * ratio);
                return inertia > MinimumInertia && double.IsFinite(gravity);
            }
            inertia = cachedInertia;
            gravity = cachedGravity;
            gradient = cachedGradient;
            if (haveMass) return true;
            if (!haveCenter && !ProbePoses(angle, massAtCenter)) return false;
            haveCenter = true;
            bool previous = ProbePoses(angle - PoseProbe, massBefore);
            bool next = ProbePoses(angle + PoseProbe, massAfter);
            ConflictStatus = null;
            if (!previous && !next) return false;
            gradient = 0;
            if (previous && next) {
                var before = EffectiveMass(massBefore, massAtCenter, PoseProbe);
                var after = EffectiveMass(massAtCenter, massAfter, PoseProbe);
                (inertia, gravity) = EffectiveMass(massBefore, massAfter, 2 * PoseProbe);
                gradient = (after.inertia - before.inertia) / PoseProbe;
            }
            else (inertia, gravity) = previous ? EffectiveMass(massBefore, massAtCenter, PoseProbe) :
                EffectiveMass(massAtCenter, massAfter, PoseProbe);
            (cachedInertia, cachedGravity, cachedGradient) = (inertia, gravity, gradient);
            return haveMass = inertia > MinimumInertia && double.IsFinite(gravity) && double.IsFinite(gradient);
        }

        private bool ProbePoses(double angle, Pose[] result) {
            double time = angle / RadiansPerSimulationSecond;
            if (linkage != null && (angle < linkage.MinimumInput - 1e-6 || angle > linkage.MaximumInput + 1e-6)) return false;
            if (winch != null && (time < winch.MinTime || time > winch.MaxTime) || !EvaluateContacts(time)) return false;
            ReadMassPoses(time, result);
            return true;
        }

        private void ReadMassPoses(double time, Pose[] result) {
            for (int i = 0; i < massSamples.Length; i++) {
                var track = massSamples[i].track;
                result[i] = Compose(Displacement(track, time), track.start);
            }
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
