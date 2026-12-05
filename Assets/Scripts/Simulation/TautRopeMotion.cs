using System;
using System.Collections.Generic;
using UnityEngine;
using Groove = Protobot.Simulation.RopeRouteGeometry.Groove;
using Contour = Protobot.Simulation.RopeRouteGeometry.Contour;

namespace Protobot.Simulation {
    /// <summary>Conserves rope length around independently positioned circular grooves.</summary>
    internal sealed class TautRopeMotion {
        private const double LengthTolerance = .00015;
        private readonly Groove[] restGrooves;
        private readonly int[] wraps;
        private readonly Vector3 start, end;
        private readonly Contour rest;
        private readonly double extraWound, ropeBudget;
        private readonly Groove[] grooves;
        private readonly double[] rolls, acceptedRolls, rollOffsets, pendingOffsets;
        private readonly bool[] movesWithLoad;
        private double acceptedTravel, pendingTravel, pendingPayout, pendingLength;
        private double pendingSlack, pendingExtension;
        private Contour pendingContour;
        private RopeMaterial material;
        private bool materialActive, acceptedSlack;
        internal bool MaterialActive => materialActive;
        internal RopeMaterial Material => material;
        internal double Slack { get; private set; }
        internal double Extension { get; private set; }
        internal Contour PreviewContour { get; private set; }
        internal float PreviewBudget => (float)(FreeLength + Math.Max(0, extraWound - material.SlackAtStart - Travel));

        internal TautRopeMotion(Groove[] grooves, int[] wraps, Vector3 start, Vector3 end, Contour rest, double budget, bool[] movesWithLoad) {
            this.restGrooves = grooves;
            this.wraps = wraps;
            this.start = start;
            this.end = end;
            this.rest = rest;
            this.movesWithLoad = movesWithLoad;
            ropeBudget = budget;
            extraWound = (rest.FullDrumTurns((float)budget) * rest.DrumCircumference) + rest.drumWrapLength;
            this.grooves = new Groove[grooves.Length];
            rolls = new double[grooves.Length];
            acceptedRolls = new double[grooves.Length];
            rollOffsets = new double[grooves.Length];
            pendingOffsets = new double[grooves.Length];
            Reset();
        }

        internal double Travel { get; private set; }
        internal double FreeLength { get; private set; }
        internal double PayoutFromDrum(double degrees) => degrees * Math.PI / 180 * rest.drumRadius * Sign(0);

        internal bool SetMaterial(RopeMaterial value) {
            if (!value.Valid || value.SlackAtStart > extraWound + LengthTolerance) return false;
            material = value;
            materialActive = true;
            return true;
        }

        internal void RestoreMaterial(RopeMaterial previous, bool wasActive) {
            material = previous;
            materialActive = wasActive;
        }

        internal void Accept() {
            acceptedTravel = pendingTravel;
            Travel = pendingPayout;
            FreeLength = pendingLength;
            Slack = pendingSlack;
            Extension = pendingExtension;
            PreviewContour = pendingContour;
            acceptedSlack = Slack > LengthTolerance;
            Array.Copy(rolls, acceptedRolls, rolls.Length);
            Array.Copy(pendingOffsets, rollOffsets, rolls.Length);
        }
        internal void Reset() {
            acceptedTravel = pendingTravel = pendingPayout = Travel = 0;
            pendingLength = FreeLength = rest.FreeLength;
            pendingSlack = Slack = material.SlackAtStart;
            pendingExtension = Extension = 0;
            acceptedSlack = Slack > LengthTolerance;
            PreviewContour = pendingContour = null;
            Array.Clear(rolls, 0, rolls.Length);
            Array.Clear(acceptedRolls, 0, acceptedRolls.Length);
            Array.Clear(rollOffsets, 0, rollOffsets.Length);
            Array.Clear(pendingOffsets, 0, pendingOffsets.Length);
        }

        internal bool Solve(IReadOnlyList<Pose> grooveMotions, Pose attachmentMotion, Vector3 guide, double payout,
            double minimum, double maximum, out Vector3 displacement, out string reason) {
            displacement = Vector3.zero;
            reason = null;
            for (int i = 0; i < grooves.Length; i++) grooves[i] = restGrooves[i].Moved(grooveMotions[i]);
            Vector3 startPoint = Point(grooveMotions[0], start);
            Vector3 endPoint = Point(attachmentMotion, end);
            double natural = rest.FreeLength + material.SlackAtStart + payout;
            if (payout + material.SlackAtStart > extraWound + LengthTolerance || natural > ropeBudget + LengthTolerance || natural <= 0) {
                reason = "The drum has reached the available rope length.";
                return false;
            }

            var groovesAtRest = (Groove[])grooves.Clone();
            bool Sample(double slide, out Contour sampled, out string error) {
                var translation = guide * (float)slide;
                for (int i = 1; i < grooves.Length; i++)
                    if (movesWithLoad[i]) grooves[i] = groovesAtRest[i].Moved(new Pose(translation, Quaternion.identity));
                return RopeRouteGeometry.TryBuild(grooves, startPoint, endPoint + translation, wraps, out sampled, out error);
            }

            double position = Math.Clamp(acceptedTravel, minimum, maximum);
            if (!Sample(position, out var contour, out reason)) return false;
            double heldLength = contour.FreeLength;
            double excess = natural - heldLength;
            if (materialActive && excess > LengthTolerance) {
                pendingSlack = excess;
                pendingExtension = 0;
                pendingPayout = payout;
                pendingLength = heldLength;
                pendingTravel = position;
                pendingContour = contour;
                displacement = guide * (float)position;
                Array.Copy(acceptedRolls, rolls, rolls.Length);
                Array.Copy(rollOffsets, pendingOffsets, rollOffsets.Length);
                return true;
            }
            double targetLength = natural + material.Extension;
            for (int attempt = 0; attempt < 36; attempt++) {
                double residual = contour.FreeLength - targetLength;
                if (Math.Abs(residual) <= LengthTolerance) {
                    pendingTravel = position;
                    displacement = guide * (float)position;
                    pendingLength = contour.FreeLength;
                    pendingPayout = payout;
                    pendingContour = contour;
                    pendingSlack = 0;
                    pendingExtension = material.Extension;
                    Array.Copy(rollOffsets, pendingOffsets, rollOffsets.Length);
                    if (acceptedSlack && Sample(acceptedTravel, out var atContact, out _)) {
                        double contactPayout = atContact.FreeLength - rest.FreeLength - material.SlackAtStart;
                        MeasureRolls(atContact, grooveMotions, contactPayout);
                        for (int i = 1; i < rolls.Length; i++) pendingOffsets[i] = acceptedRolls[i] - rolls[i];
                    }
                    Sample(position, out contour, out _);
                    MeasureRolls(contour, grooveMotions, payout);
                    for (int i = 1; i < rolls.Length; i++) rolls[i] += pendingOffsets[i];
                    reason = null;
                    return true;
                }
                const float sample = .002f;
                double ahead = Math.Clamp(position + sample, minimum, maximum);
                if (ahead == position || !Sample(ahead, out var nearby, out _)) {
                    ahead = Math.Clamp(position - sample, minimum, maximum);
                    if (ahead == position || !Sample(ahead, out nearby, out _)) break;
                }
                double gradient = (nearby.FreeLength - contour.FreeLength) / (ahead - position);
                if (Math.Abs(gradient) < .0001) break;
                double correction = -residual / gradient;
                bool improved = false;
                for (double fraction = 1; fraction >= 1.0 / 128; fraction /= 2) {
                    double next = Math.Clamp(position + correction * fraction, minimum, maximum);
                    if (Math.Abs(next - position) < 1e-7 || !Sample(next, out var candidate, out _) ||
                        Math.Abs(candidate.FreeLength - targetLength) >= Math.Abs(residual)) continue;
                    position = next;
                    contour = candidate;
                    improved = true;
                    break;
                }
                if (!improved) break;
            }
            reason = "The taut rope cannot reach that position. Check the load's travel limits and the rope path.";
            return false;
        }

        internal Pose AddPulleyRoll(int index, Pose movement) {
            var rotation = Quaternion.AngleAxis((float)(rolls[index] % 360), grooves[index].axis);
            var center = grooves[index].center;
            return new Pose(center + rotation * (movement.position - center), rotation * movement.rotation);
        }

        private void MeasureRolls(Contour contour, IReadOnlyList<Pose> movement, double payout) {
            for (int i = 1; i < grooves.Length; i++) {
                var restRadial = rest.entries[i] - restGrooves[i].center;
                var currentRadial = contour.entries[i] - grooves[i].center;
                double entryPhase = Vector3.SignedAngle(movement[i].rotation * restRadial, currentRadial, grooves[i].axis);
                double running = contour.lengthAtEntry[i] - contour.drumWrapLength;
                double starting = rest.lengthAtEntry[i] - rest.drumWrapLength;
                float orientation = Mathf.Sign(Vector3.Dot(grooves[i].axis, contour.normal));
                rolls[i] = entryPhase + orientation * Sign(i) * (payout - (running - starting)) / grooves[i].radius * (180 / Math.PI);
            }
        }

        private double Sign(int index) => wraps[index] == 0 ? 1 : -1;
        private static Vector3 Point(Pose pose, Vector3 point) => pose.position + pose.rotation * point;
    }
}
