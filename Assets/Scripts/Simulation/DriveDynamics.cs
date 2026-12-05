using System;
using UnityEngine;

namespace Protobot.Simulation {
    public readonly struct DynamicsSettings {
        public double StallTorque { get; }
        public double FreeSpeedRpm { get; }
        public double Drive { get; }
        public double BodyMassKg { get; }
        public double DryFriction { get; }
        public double ViscousFriction { get; }
        public double AppliedTorque { get; }
        public double WormFriction { get; }
        public Vector3 Gravity { get; }

        public DynamicsSettings(double stallTorque, double freeSpeedRpm, double drive, double bodyMassKg, double dryFriction,
            double viscousFriction, double appliedTorque, double wormFriction, Vector3 gravity) {
            StallTorque = stallTorque;
            FreeSpeedRpm = freeSpeedRpm;
            Drive = drive;
            BodyMassKg = bodyMassKg;
            DryFriction = dryFriction;
            ViscousFriction = viscousFriction;
            AppliedTorque = appliedTorque;
            WormFriction = wormFriction;
            Gravity = gravity;
        }

        internal bool Valid => FiniteNonnegative(StallTorque) && FiniteNonnegative(FreeSpeedRpm) &&
            (StallTorque == 0 || FreeSpeedRpm > 0) && double.IsFinite(Drive) && Math.Abs(Drive) <= 1 &&
            FiniteNonnegative(BodyMassKg) && FiniteNonnegative(DryFriction) && FiniteNonnegative(ViscousFriction) &&
            double.IsFinite(AppliedTorque) && Math.Abs(AppliedTorque) <= 100000 && FiniteNonnegative(WormFriction) &&
            WormFriction <= 2 && Gravity.sqrMagnitude <= 10000;
        private static bool FiniteNonnegative(double value) => double.IsFinite(value) && value >= 0 && value <= 100000;
    }

    public readonly struct DynamicsBodyProperties {
        public double MassKg { get; }
        public Vector3 CenterOfMassInches { get; }
        public Vector3 PrincipalInertia { get; }

        public DynamicsBodyProperties(double massKg, Vector3 centerOfMassInches, Vector3 principalInertia) {
            MassKg = massKg;
            CenterOfMassInches = centerOfMassInches;
            PrincipalInertia = principalInertia;
        }

        internal bool Valid => double.IsFinite(MassKg) && MassKg > 0 && MassKg <= 100000 &&
            CenterOfMassInches.sqrMagnitude <= 1e8f && PrincipalInertia.sqrMagnitude <= 1e10f &&
            PrincipalInertia.x > 0 && PrincipalInertia.y > 0 && PrincipalInertia.z > 0;
    }

    internal sealed class DriveDynamics {
        private const double RestSpeed = .0002;
        private readonly DynamicsSettings settings;
        internal const double MaximumStep = 1.0 / 240;
        private readonly double startingAngle;
        private double travel, torqueIntegral;
        internal double Angle, Speed, Time;
        internal double NetDegrees => (Angle - startingAngle) * Mathf.Rad2Deg;
        internal double PeakRpm { get; private set; }
        internal double PeakTorque { get; private set; }
        internal double MeanRpm => Time > 0 ? ToRpm(travel / Time) : 0;
        internal double MeanTorque => Time > 0 ? torqueIntegral / Time : 0;
        private double startingTorque;
        internal double MotorTorque { get; private set; }
        internal string Status { get; private set; }

        internal double Command { get; private set; }

        internal DriveDynamics(DynamicsSettings settings, double angle, double command) {
            this.settings = settings;
            startingAngle = Angle = angle;
            Command = command;
        }

        internal void ReverseCommand() => Command = -Command;

        internal (double angle, double speed) Predict(double dt, double inertia, double gravityTorque,
            double inertiaGradient, double wormThreshold, bool directWormDrive) {
            // An unpowered motor is open circuit. A powered DC motor follows the
            // linear stall/free-speed pair and develops braking torque above its no-load speed.
            double noLoad = settings.FreeSpeedRpm * 2 * Math.PI / 60;
            bool powered = Command != 0 && settings.StallTorque > 0;
            double motorSlope = powered ? settings.StallTorque / noLoad : 0;
            double commandedTorque = settings.StallTorque * Command;
            startingTorque = MotorTorque = MotorAt(Speed);

            double MotorAt(double speed) => powered
                ? Math.Clamp(commandedTorque - motorSlope * speed, -settings.StallTorque, settings.StallTorque)
                : 0;
            double dryTorque = settings.DryFriction;
            double external = gravityTorque + settings.AppliedTorque;
            double applied = external - .5 * inertiaGradient * Speed * Speed;
            double frictionless = MotorTorque + applied - settings.ViscousFriction * Speed;
            // Coulomb friction at the worm blocks output-side backdrive when the lead angle is below the friction angle.
            double backdrive = directWormDrive ? gravityTorque : gravityTorque + settings.AppliedTorque + MotorTorque;
            double driveTorque = directWormDrive ? settings.AppliedTorque + MotorTorque : 0;
            if (wormThreshold > 0 && settings.WormFriction >= wormThreshold && Math.Abs(Speed) < RestSpeed &&
                Math.Sign(backdrive) == Math.Sign(frictionless) && Math.Abs(backdrive) > Math.Abs(driveTorque)) {
                Status = "Worm self-lock";
                return (Angle, 0);
            }
            if (Math.Abs(Speed) < RestSpeed && Math.Abs(frictionless) <= dryTorque) {
                Status = Math.Abs(MotorTorque) > RestSpeed ? "Stalled" : "At rest";
                return (Angle, 0);
            }
            double kinetic = dryTorque * Math.Sign(Math.Abs(Speed) < RestSpeed ? frictionless : Speed);
            // Solve the motor slope and viscous damping implicitly. A catalog
            // motor can reach free speed within one step on an unloaded shaft.
            double acceleration = inertia / dt;
            double resistance = acceleration + settings.ViscousFriction;
            double momentum = acceleration * Speed + applied - kinetic;
            double speed = (momentum + commandedTorque) / (resistance + motorSlope);
            if (!powered || Math.Abs(commandedTorque - motorSlope * speed) > settings.StallTorque)
                speed = (momentum + MotorAt(speed)) / resistance;
            if (Math.Sign(speed) != Math.Sign(Speed) && Math.Abs(commandedTorque + applied) <= dryTorque) speed = 0;
            MotorTorque = MotorAt(speed);
            Status = "Running";
            return (Angle + dt * speed, speed);
        }

        internal void Accept(double angle, double speed, double elapsed) {
            PeakRpm = Math.Max(PeakRpm, ToRpm(Math.Max(Math.Abs(Speed), Math.Abs(speed))));
            PeakTorque = Math.Max(PeakTorque, Math.Max(Math.Abs(startingTorque), Math.Abs(MotorTorque)));
            travel += Math.Abs(angle - Angle);
            torqueIntegral += (Math.Abs(startingTorque) + Math.Abs(MotorTorque)) * .5 * elapsed;
            Angle = angle;
            Speed = speed;
            Time += elapsed;
        }

        private static double ToRpm(double speed) => speed * 60 / (2 * Math.PI);

        internal void Block(string status) {
            Speed = 0;
            MotorTorque = settings.StallTorque * Command;
            PeakTorque = Math.Max(PeakTorque, Math.Abs(MotorTorque));
            Status = status;
        }
    }
}
