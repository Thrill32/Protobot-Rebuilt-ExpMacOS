using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Protobot.Simulation {
    public sealed partial class MechanismSimulation {
        private const float ConstraintTolerance = .005f;
        private static readonly Pose Identity = new(Vector3.zero, Quaternion.identity);

        // A cylindrical joint has an axis and an engagement span. Its faces constrain
        // axial travel independently of its ability to transmit torque.
        private sealed class Journal {
            public Node support;
            public GameObject owner;
            public Vector3 center, axis, bore;
            public float min, max;
            public bool fixedToFrame;
            public readonly List<(Vector3 face, float side, float gap)> stops = new();
        }

        private Node[] frameOrder;
        private Pose[] motions, frames;
        private Edge[] transmissions;

        private static bool KeysShaft(Port shaft, HoleCollider bore) {
            var body = bore.holeData.part;
            if (bore.holeType == HoleCollider.HoleType.Clamp) return true;
            if (bore.holeData.shape != HoleShapes.instance.GetShapeMesh("square") || body.GetComponent<Motor>() != null) return false;
            float width = shaft.shaft.IsHighStrength ? .25f : .125f;
            var size = bore.holeData.size;
            // Rounded-square winch bores have .002 in of nominal clearance.
            float fit = Shaft.SeatTolerance + .00001f;
            bool keyed = Mathf.Abs(size.x - width) <= fit && Mathf.Abs(size.y - width) <= fit ||
                (!shaft.shaft.IsHighStrength && bore.GetComponent<HoleInsert>() != null);
            return keyed && (IsHubBore(bore) || body.GetComponent<SavedObject>().nameId == "SPCR");
        }

        private static bool IsHubBore(HoleCollider bore) =>
            bore.holeData.part.GetComponent<SimulationPart>() is { IsLinear: false } hub &&
            SameAxis(bore.transform.position, bore.transform.forward, hub.Center, hub.Axis);

        private static void AddJournals(Port[] shafts, Dictionary<Port, HoleCollider[]> bores, Dictionary<Port, Port> sockets,
            Func<GameObject, Node> nodeOf) {
            foreach (var shaft in shafts) {
                var boreStack = bores[shaft].Where(bore => nodeOf(bore.holeData.part) != null).ToArray();
                float Axial(Vector3 point) => Vector3.Dot(point - shaft.center, shaft.axis);
                var movingFaces = boreStack.Where(bore => nodeOf(bore.holeData.part) == shaft.node)
                    .Select(bore => (min: Axial(bore.transform.position) - bore.WorldHalfDepth,
                                     max: Axial(bore.transform.position) + bore.WorldHalfDepth)).ToArray();
                bool LooseSleeve(HoleCollider bore) => nodeOf(bore.holeData.part).bodies.Count == 1 &&
                    (bore.holeData.part.GetComponent<SavedObject>().nameId is "SPCR" or "WSHR" or "PULY" || IsHubBore(bore));
                foreach (var bore in boreStack) {
                    var body = bore.holeData.part;
                    var support = nodeOf(body);
                    if (support == shaft.node || bore.holeType != HoleCollider.HoleType.Normal) continue;
                    float position = Axial(bore.transform.position), halfDepth = bore.WorldHalfDepth;
                    float reach = shaft.shaft.WorldHalfLength + halfDepth;
                    var journal = new Journal {
                        support = support, owner = body, center = shaft.center, axis = shaft.axis,
                        bore = bore.transform.position, min = position - reach, max = position + reach
                    };
                    if (LooseSleeve(bore)) {
                        // Loose round sleeves follow the axle line, with no torque transfer.
                        var sleeve = new Journal {
                            support = shaft.node, owner = shaft.body, center = bore.transform.position, axis = shaft.axis,
                            bore = shaft.center, min = -position - reach, max = -position + reach
                        };
                        foreach (float side in new[] { -1f, 1f }) {
                            float end = side * position + halfDepth;
                            float gap = NearestShoulder(movingFaces, end, side);
                            if (!float.IsPositiveInfinity(gap))
                                sleeve.stops.Add((shaft.center + shaft.axis * (side * (end + gap)), -side, Mathf.Max(0, gap)));
                        }
                        support.journals.Add(sleeve);
                        continue;
                    }
                    if (body.TryGetComponent<Motor>(out var motor) && motor.ShaftHole != bore) continue;
                    if (motor != null && shaft.shaft.IsSeatedIn(motor)) {
                        var seat = motor.ShaftSeat(shaft.shaft.IsHighStrength);
                        journal.stops.Add((seat, Mathf.Sign(Vector3.Dot(shaft.axis, motor.ShaftHole.transform.forward)), 0));
                    }
                    if (motor == null) foreach (float side in new[] { -1f, 1f }) {
                        float wall = side * position + halfDepth;
                        // Follow contacting spacers to the first keyed shoulder or collar.
                        foreach (var sleeve in boreStack.Where(LooseSleeve).OrderBy(hole => side * Axial(hole.transform.position))) {
                            float near = side * Axial(sleeve.transform.position) - sleeve.WorldHalfDepth;
                            if (Mathf.Abs(near - wall) <= ConstraintTolerance) wall = near + 2 * sleeve.WorldHalfDepth;
                        }
                        float gap = NearestShoulder(movingFaces, wall, side);
                        if (!float.IsPositiveInfinity(gap))
                            journal.stops.Add((shaft.center + shaft.axis * (side * wall), side, Mathf.Max(0, gap)));
                    }
                    shaft.node.journals.Add(journal);
                }
                // The motor's virtual rotor shares the housing's motion and drives only its output.
                if (sockets.TryGetValue(shaft, out var socket)) {
                    socket.node.journals.Add(new Journal {
                        support = nodeOf(socket.body), owner = socket.body, center = socket.center, axis = socket.axis,
                        bore = socket.center, min = float.NegativeInfinity, max = float.PositiveInfinity, fixedToFrame = true
                    });
                }
            }
        }

        private static float NearestShoulder((float min, float max)[] faces, float end, float side) =>
            faces.Select(face => (side > 0 ? face.min : -face.max) - end)
                .Where(gap => gap >= -ConstraintTolerance).DefaultIfEmpty(float.PositiveInfinity).Min();

        private static Vector3 Point(Pose pose, Vector3 point) => pose.position + pose.rotation * point;
        private static Pose Compose(Pose outer, Pose inner) => new(Point(outer, inner.position), outer.rotation * inner.rotation);
        private static Pose LocalMotion(Vector3 center, Vector3 axis, bool linear, double amount) {
            if (linear) return new Pose(axis * (float)amount, Quaternion.identity);
            var rotation = Quaternion.AngleAxis((float)(amount % 360), axis);
            return new Pose(center - rotation * center, rotation);
        }

        private static bool SameAxis(Vector3 center, Vector3 axis, Vector3 other, Vector3 direction) =>
            Mathf.Abs(Vector3.Dot(axis, direction)) > .9999f &&
            Vector3.ProjectOnPlane(center - other, direction).sqrMagnitude < ConstraintTolerance * ConstraintTolerance;

        private void ResolveFrames(Node[] nodes) {
            // Start at the driven joints and walk out through physical supports. Coaxial
            // motion of a journal leaves its line unchanged and supplies no spin.
            var order = new List<Node>(nodes.Length);
            foreach (var node in nodes) node.moving = node.assigned || node.authored;
            bool changed;
            do {
                changed = false;
                foreach (var node in nodes) {
                    if (node.carrier != null || node.authored || node.grounded) continue;
                    foreach (var journal in node.journals) {
                        var support = journal.support;
                        if (!support.moving) continue;
                        var carrier = support;
                        if (!journal.fixedToFrame && !support.authored && (!support.assigned || (support.linear
                                ? Mathf.Abs(Vector3.Dot(journal.axis, support.axis)) > .9999f
                                : SameAxis(journal.center, journal.axis, support.center, support.axis)))) carrier = support.carrier;
                        if (!node.moving && (carrier != null || support.linear || support.journals.Count != 0)) {
                            node.moving = true;
                            changed = true;
                        }
                        if (carrier == null) continue;
                        var ancestor = carrier;
                        while (ancestor != null && ancestor != node) ancestor = ancestor.carrier;
                        if (ancestor != null) continue;
                        node.carrier = carrier;
                        changed = true;
                        break;
                    }
                }
            } while (changed);
            var added = new HashSet<Node>();
            void Add(Node node) {
                if (node == null || !added.Add(node)) return;
                Add(node.carrier);
                order.Add(node);
            }
            foreach (var node in nodes) Add(node);
            frameOrder = order.ToArray();
            motions = new Pose[nodes.Length];
            frames = new Pose[nodes.Length];
        }

        private static bool CanDrive(Port port) {
            var node = port.node;
            return node.assigned && node.linear == port.Linear && Mathf.Abs(Vector3.Dot(node.axis, port.axis)) > .995f &&
                (node.linear || Vector3.ProjectOnPlane(node.center - port.center, node.axis).magnitude < .025f);
        }

        private static bool InFrame(Node node, Node frame) {
            for (; node != null; node = node.carrier)
                if (node == frame) return true;
            return frame == null;
        }

        private List<(Port carrier, Port left, Port right)> differentials;
        private Node transmissionInput;
        private double transmissionRate;

        private bool ResolveTransmission(List<Edge> links, Port source) {
            transmissions = links.Where(edge => CanDrive(edge.from) || CanDrive(edge.to)).ToArray();
            transmissionInput = source.node;
            transmissionRate = source.node.ratio;
            foreach (var edge in transmissions) {
                var a = edge.from.node.carrier;
                var b = edge.to.node.carrier;
                edge.frame = InFrame(a, b) ? a : b;
                if (!InFrame(edge.frame, a) || !InFrame(edge.frame, b)) {
                    // Independently mounted frames can have identical motion. Their
                    // geometry is checked at evaluation before any poses are applied.
                    edge.frame = a ?? b;
                }
                edge.terms = new Dictionary<Node, double>();
                AddPort(edge.from, -edge.factor);
                AddPort(edge.to, 1);

                void AddPort(Port port, double factor) {
                    foreach (var (node, sign) in RelativeMotion(port, edge.frame)) AddTerm(edge.terms, node, factor * sign);
                }
            }
            InitializeContacts();
            var rates = new double[frameOrder.Length];
            if (!SolveTransmission(rates, inactiveContacts)) return false;
            foreach (var node in frameOrder) node.ratio = rates[node.index];
            return true;
        }

        private bool SolveTransmission(double[] rates, ISet<Edge> inactive) =>
            SolveCoordinates(rates, inactive, new Dictionary<Node, double> { [transmissionInput] = transmissionRate });

        private bool SolveCoordinates(double[] result, ISet<Edge> inactive, Dictionary<Node, double> specified) {
            // Relative tooth motion is measured in the frame carrying the mesh.
            // A centered sun or motor output can share a moving mesh even when its
            // own support is outside that frame. Subtract that carrier's turn.
            var equations = new List<Dictionary<Node, double>>();
            var values = new List<double>();
            bool AddEquation(Dictionary<Node, double> terms, double value) {
                for (int i = 0; i < equations.Count; i++) {
                    var row = equations[i];
                    if (!terms.TryGetValue(row.First().Key, out double factor)) continue;
                    foreach (var term in row) AddTerm(terms, term.Key, -factor * term.Value);
                    value -= factor * values[i];
                }
                if (terms.Count == 0) return Math.Abs(value) <= .0001;
                double coefficient = terms.First().Value;
                equations.Add(terms.ToDictionary(term => term.Key, term => term.Value / coefficient));
                values.Add(value / coefficient);
                return true;
            }
            foreach (var (node, value) in specified)
                if (!AddEquation(new Dictionary<Node, double> { [node] = 1 }, value)) {
                    ConflictStatus = "The prescribed inputs disagree.";
                    return false;
                }
            foreach (var node in frameOrder.Where(node => node.assigned && node.grounded))
                if (!AddEquation(new Dictionary<Node, double> { [node] = 1 }, 0)) {
                    ConflictStatus = PartLabel(node.bodies[0]) + " is fixed to the world and cannot be driven.";
                    return false;
                }
            foreach (var edge in transmissions) {
                if (inactive?.Contains(edge) == true || AddEquation(new Dictionary<Node, double>(edge.terms), 0)) continue;
                ConflictStatus = specified.Count > 1
                    ? $"The prescribed inputs conflict at {PartLabel(edge.from.body)} and {PartLabel(edge.to.body)}."
                    : "The mechanism has conflicting transmission ratios.";
                return false;
            }
            foreach (var (carrier, left, right) in differentials) {
                if (!CanDrive(carrier) || !CanDrive(left) || !CanDrive(right)) continue;
                var terms = new Dictionary<Node, double>();
                AddTerm(terms, carrier.node, -2 * Vector3.Dot(carrier.axis, carrier.node.axis));
                AddTerm(terms, left.node, Vector3.Dot(carrier.axis, left.node.axis));
                AddTerm(terms, right.node, Vector3.Dot(carrier.axis, right.node.axis));
                if (!AddEquation(terms, 0)) {
                    ConflictStatus = $"The prescribed inputs conflict at the differential on {PartLabel(carrier.body)}.";
                    return false;
                }
            }
            freeTransmissionNodes = equations.SelectMany(row => row.Keys)
                .Concat(frameOrder.Where(node => node.assigned)).ToHashSet();
            freeTransmissionNodes.ExceptWith(equations.Select(row => row.First().Key));
            Array.Clear(result, 0, result.Length);
            for (int i = equations.Count - 1; i >= 0; i--) {
                var row = equations[i];
                result[row.First().Key.index] = values[i] - row.Skip(1).Sum(term => result[term.Key.index] * term.Value);
            }
            return true;
        }

        private static IEnumerable<(Node node, double sign)> RelativeMotion(Port port, Node meshFrame) {
            if (CanDrive(port)) yield return (port.node, Math.Sign(Vector3.Dot(port.axis, port.node.axis)));
            if (port.Linear || !InFrame(meshFrame, port.node.carrier)) yield break;
            for (var frame = meshFrame; frame != port.node.carrier; frame = frame.carrier)
                if (frame.assigned && !frame.linear && SameAxis(port.center, port.axis, frame.center, frame.axis))
                    yield return (frame, -Math.Sign(Vector3.Dot(port.axis, frame.axis)));
        }

        private static void AddTerm(Dictionary<Node, double> terms, Node node, double value) {
            terms.TryGetValue(node, out double previous);
            double total = previous + value;
            if (Math.Abs(total) < 1e-8) terms.Remove(node);
            else terms[node] = total;
        }

        private bool EvaluateFrames(double seconds, double[] coordinates = null, ISet<Edge> inactive = null) {
            ConflictStatus = null;
            if (!EvaluateLinkage(seconds)) return false;
            foreach (var node in frameOrder) {
                // The baseline world-space local motion is applied first. The
                // carrier then transports both the pivot and the rotated body.
                var frame = node.carrier == null ? Identity : motions[node.carrier.index];
                frames[node.index] = frame;
                if (node.authored) {
                    motions[node.index] = linkage.Motion(node.index);
                    continue;
                }
                double coordinate = coordinates?[node.index] ?? seconds * 90 * node.ratio;
                if (node.grounded && Math.Abs(coordinate) > 1e-8) {
                    ConflictStatus = PartLabel(node.bodies[0]) + " is fixed to the world and cannot be driven.";
                    return false;
                }
                motions[node.index] = node.assigned
                    ? Compose(frame, LocalMotion(node.center, node.axis, node.linear, coordinate))
                    : frame;
            }

            foreach (var node in frameOrder) {
                if (!node.moving || node.journals.Count == 0) continue;
                if (!AxialLimits(node, out var axis, out float min, out float max)) return false;
                var motion = motions[node.index];
                float slide = Mathf.Clamp(0, min, Mathf.Max(min, max));
                if (Mathf.Abs(slide) <= Shaft.SeatTolerance) continue;
                if (node.authored || node.grounded) return JointConflict(node, node.journals[0].owner, "axial stops disagree with the explicit joint");
                var shift = axis * slide;
                motion.position += shift;
                motions[node.index] = motion;
                var frame = frames[node.index];
                frame.position += shift;
                frames[node.index] = frame;
                // New axial positions must also be visible to downstream carried parts.
                foreach (var follower in frameOrder) {
                    if (follower == node || !InFrame(follower.carrier, node)) continue;
                    motion = motions[follower.index];
                    motion.position += shift;
                    motions[follower.index] = motion;
                    frame = frames[follower.index];
                    frame.position += shift;
                    frames[follower.index] = frame;
                }
            }

            foreach (var node in frameOrder) {
                if (!node.moving || node.journals.Count == 0) continue;
                if (!AxialLimits(node, out _, out float min, out float max, verifyEngagement: true)) return false;
                if (min > ConstraintTolerance || max < -ConstraintTolerance)
                    return JointConflict(node, node.journals[0].owner, "axial stops disagree");
            }

            if (winch != null) {
                var reference = frames[winchDrum.index];
                var actual = motions[winchPulley.index];
                if (Vector3.Distance(Point(reference, winch.pulleyCenter), Point(actual, winch.pulleyCenter)) > ConstraintTolerance ||
                    Vector3.Dot(reference.rotation * winch.pulleyAxis, actual.rotation * winch.pulleyAxis) < .9999f) {
                    ConflictStatus = "The winch drum and redirect need to share a moving frame.";
                    return false;
                }
                if (PawlEngaged && !MaintainsContact(winchPawl, reference, axialSlide: false)) {
                    ConflictStatus = "The engaged pawl and ratchet need to share a moving frame.";
                    return false;
                }
            }

            foreach (var edge in transmissions) {
                if (inactive?.Contains(edge) == true) continue;
                var frame = edge.frame == null ? Identity : motions[edge.frame.index];
                bool spur = edge.from.gear?.kind == DriveKind.Spur && edge.to.gear?.kind == DriveKind.Spur;
                bool socket = edge.from.motor != null || edge.to.motor != null;
                if (MaintainsContact(edge.from, frame, spur || socket || edge.axialSlip) && MaintainsContact(edge.to, frame, spur || socket || edge.axialSlip)) {
                    if (!spur) continue;
                    var a = Point(motions[edge.from.node.index], edge.from.center);
                    var b = Point(motions[edge.to.node.index], edge.to.center);
                    float axial = Mathf.Abs(Vector3.Dot(b - a, frame.rotation * edge.from.axis));
                    float halfWidth = Mathf.Min(edge.from.gear.HalfWidth, edge.to.gear.HalfWidth);
                    if (axial < Mathf.Max(.025f, halfWidth) + ConstraintTolerance) continue;
                }
                ConflictStatus = $"{PartLabel(edge.from.body)} and {PartLabel(edge.to.body)} cannot maintain engagement as their supports move.";
                return false;
            }
            return SolveRoutedWinches(seconds, coordinates);
        }

        private bool AxialLimits(Node node, out Vector3 axis, out float min, out float max, bool verifyEngagement = false) {
            min = float.NegativeInfinity;
            max = float.PositiveInfinity;
            var motion = motions[node.index];
            axis = motion.rotation * node.journals[0].axis;
            foreach (var journal in node.journals) {
                var support = motions[journal.support.index];
                var center = Point(motion, journal.center);
                var direction = motion.rotation * journal.axis;
                if (!SameAxis(Point(support, journal.bore), support.rotation * journal.axis, center, direction))
                    return JointConflict(node, journal.owner, "support bores no longer share an axis");
                float offset = Vector3.Dot(Point(support, journal.bore) - Point(motion, journal.bore), direction);
                if (verifyEngagement && (offset + journal.min > ConstraintTolerance || offset + journal.max < -ConstraintTolerance))
                    return JointConflict(node, journal.owner, "the axle would leave its support bore");
                float sign = Vector3.Dot(axis, direction);
                if (Mathf.Abs(sign) < .9999f) {
                    // A rigid assembly with multiple nonparallel journals has
                    // no common sliding direction.
                    min = Mathf.Max(min, 0);
                    max = Mathf.Min(max, 0);
                }
                foreach (var (face, side, gap) in journal.stops) {
                    float travel = Vector3.Dot(Point(support, face) - Point(motion, face), direction);
                    if (side * sign > 0) min = Mathf.Max(min, sign * travel - gap);
                    else if (side * sign < 0) max = Mathf.Min(max, sign * travel + gap);
                }
            }
            if (min > max + ConstraintTolerance) return JointConflict(node, node.journals[0].owner, "axial stops disagree");
            return true;
        }

        private bool MaintainsContact(Port port, Pose frame, bool axialSlide) {
            var expectedCenter = Point(frame, port.center);
            var expectedAxis = frame.rotation * port.axis;
            var actual = motions[port.node.index];
            var delta = Point(actual, port.center) - expectedCenter;
            if (port.Linear || axialSlide) delta = Vector3.ProjectOnPlane(delta, expectedAxis);
            return delta.sqrMagnitude < .025f * .025f && Vector3.Dot(actual.rotation * port.axis, expectedAxis) > .995f;
        }

        private bool JointConflict(Node node, GameObject support, string reason) {
            ConflictStatus = $"{PartLabel(node.bodies.FirstOrDefault())} at {PartLabel(support)}: {reason}.";
            return false;
        }
    }
}
