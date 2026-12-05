using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Protobot.Simulation {
    public sealed partial class MechanismSimulation {
        private const double RackContactTolerance = .0001;
        private Edge[] rackContacts = Array.Empty<Edge>();
        private HashSet<Edge> inactiveContacts, pendingContacts;
        private double[] acceptedCoordinates, pendingCoordinates;

        public bool HasClutch => transmissions?.Any(edge => edge.clutchId != null) == true;
        public bool ClutchEngaged => HasClutch && transmissions.Where(edge => edge.clutchId != null)
            .All(edge => !inactiveContacts.Contains(edge));
        public string ContactStatus { get; private set; }

        private void InitializeContacts() {
            rackContacts = transmissions.Where(edge => edge.Rack != null).ToArray();
            if (rackContacts.Length == 0 && !HasClutch) return;
            inactiveContacts = transmissions.Where(edge => edge.clutchId != null).ToHashSet();
            StartContactCoordinates();
        }

        private void StartContactCoordinates() {
            acceptedCoordinates = new double[frameOrder.Length];
            foreach (var node in frameOrder) acceptedCoordinates[node.index] = Time * 90 * node.ratio;
            inactiveContacts ??= new HashSet<Edge>();
        }

        public void SetClutchEngaged(bool engaged) {
            if (!HasClutch) return;
            var previous = inactiveContacts;
            inactiveContacts = new HashSet<Edge>(inactiveContacts);
            foreach (var edge in transmissions.Where(edge => edge.clutchId != null)) {
                if (engaged) inactiveContacts.Remove(edge);
                else inactiveContacts.Add(edge);
            }
            Evaluate(Time);
            if (HasConflict) inactiveContacts = previous;
        }

        private double Coordinate(Node node, double seconds) => acceptedCoordinates?[node.index] ?? seconds * 90 * node.ratio;

        private void AcceptContacts() {
            if (pendingCoordinates == null) return;
            acceptedCoordinates = pendingCoordinates;
            inactiveContacts = pendingContacts;
            ContactStatus = rackContacts.Any(inactiveContacts.Contains) ? "Rack out of mesh" : null;
        }

        private void ResetContacts() {
            if (acceptedCoordinates == null) return;
            Array.Clear(acceptedCoordinates, 0, acceptedCoordinates.Length);
            inactiveContacts.ExceptWith(rackContacts);
            pendingCoordinates = null;
            pendingContacts = null;
            ContactStatus = null;
        }

        private bool EvaluateContacts(double target) {
            if (acceptedCoordinates == null) return EvaluateFrames(target);
            ConflictStatus = null;
            if (double.IsNaN(target) || double.IsInfinity(target)) {
                ConflictStatus = "Enter a finite driver position.";
                return false;
            }
            var state = (double[])acceptedCoordinates.Clone();
            var disabled = new HashSet<Edge>(inactiveContacts);
            var changeInPosition = new double[state.Length];
            double start = Time;
            double steps = rackContacts.Length == 0 ? 1 : Math.Max(1, Math.Ceiling(Math.Abs(target - start) / .125));
            if (steps > 4096) {
                ConflictStatus = "Scrub this mechanism in smaller steps to evaluate its contacts.";
                return false;
            }
            if (!EvaluateFrames(start, state, disabled)) return false;
            var controlStarts = inputTargets.ToDictionary(entry => entry.Key, entry =>
                inputNodes.TryGetValue(entry.Key, out var node) ? state[node.index] : 0);
            for (int step = 1; step <= (int)steps; step++) {
                double end = start + (target - start) * (step / steps);
                double current = start + (target - start) * ((step - 1) / steps);
                Dictionary<Node, double> Targets(double position, double sample) {
                    double fraction = target == start ? sample : (position - start) / (target - start);
                    var prescribed = new Dictionary<Node, double> { [transmissionInput] = 90 * transmissionRate * (position - current) };
                    foreach (var (id, value) in inputTargets)
                        if (inputNodes.TryGetValue(id, out var node))
                            prescribed[node] = controlStarts[id] + (value - controlStarts[id]) * fraction - state[node.index];
                    return prescribed;
                }

                for (int change = 0; ; change++) {
                    if (change > 2 + 2 * rackContacts.Length) {
                        ConflictStatus = "The rack contacts cannot agree at this position.";
                        return false;
                    }
                    var gaps = rackContacts.Select(RackGap).ToArray();
                    // A detached rack stays at its last position. If relative motion
                    // reverses at the end of the teeth, the pinion can pick it up again.
                    for (int i = 0; i < rackContacts.Length; i++) {
                        var edge = rackContacts[i];
                        if (gaps[i] > RackContactTolerance || !disabled.Remove(edge)) continue;
                        double time = current + (end - current) * .01;
                        if (!SolveCoordinates(changeInPosition, disabled, Targets(time, .01))) return false;
                        if (!EvaluateFrames(time, Predict(state, changeInPosition, 1), disabled)) return false;
                        if (RackGap(edge) >= gaps[i] - 1e-8) disabled.Add(edge);
                    }
                    if (!SolveCoordinates(changeInPosition, disabled, Targets(end, 1))) return false;
                    var proposed = Predict(state, changeInPosition, 1);
                    if (!EvaluateFrames(end, proposed, disabled)) return false;
                    Edge transition = null;
                    double eventAt = 1;
                    for (int i = 0; i < rackContacts.Length; i++) {
                        var edge = rackContacts[i];
                        bool engaged = !disabled.Contains(edge);
                        double endGap = RackGap(edge);
                        bool crosses = engaged ? endGap > RackContactTolerance :
                            gaps[i] > RackContactTolerance && endGap < -RackContactTolerance;
                        if (!crosses) continue;
                        double low = 0, high = 1;
                        for (int pass = 0; pass < 18; pass++) {
                            double mid = (low + high) / 2;
                            double elapsed = (end - current) * mid;
                            if (!EvaluateFrames(current + elapsed, Predict(state, changeInPosition, mid), disabled)) return false;
                            if ((RackGap(edge) > 0) == engaged) high = mid;
                            else low = mid;
                        }
                        if (high < eventAt) { eventAt = high; transition = edge; }
                        if (!EvaluateFrames(end, proposed, disabled)) return false;
                    }
                    if (transition == null) {
                        state = proposed;
                        break;
                    }
                    double travel = (end - current) * eventAt;
                    state = Predict(state, changeInPosition, eventAt);
                    current += travel;
                    if (!disabled.Remove(transition)) disabled.Add(transition);
                    if (!EvaluateFrames(current, state, disabled)) return false;
                }
            }
            pendingCoordinates = state;
            pendingContacts = disabled;
            return true;
        }

        private static double[] Predict(double[] start, double[] change, double fraction) {
            var target = new double[start.Length];
            for (int i = 0; i < start.Length; i++) target[i] = start[i] + fraction * change[i];
            return target;
        }

        private double RackGap(Edge edge) {
            var rack = edge.Rack;
            var pinion = rack == edge.from ? edge.to : edge.from;
            var rackPose = motions[rack.node.index];
            // Gear metadata is captured at graph creation. Live transforms may
            // already show the previous preview and cannot be used as baselines.
            var center = Point(rackPose, rack.contactCenter);
            var offset = Point(motions[pinion.node.index], pinion.contactCenter) - center;
            return Math.Abs(Vector3.Dot(offset, rackPose.rotation * rack.axis)) - rack.gear.span - pinion.gear.Radius;
        }
    }
}
