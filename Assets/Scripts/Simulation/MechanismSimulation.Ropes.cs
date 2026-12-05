using System;
using System.Collections.Generic;
using System.Linq;
using Protobot.Builds;
using UnityEngine;

namespace Protobot.Simulation {
    public sealed partial class MechanismSimulation {
        private sealed class RoutedWinch {
            public RopeRoute route;
            public Port drum;
            public Node[] grooveNodes;
            public Node load, guideParent;
            public Vector3 guide;
            public double minimum, maximum;
            public TautRopeMotion solver;
            public string guideId;
            public Node[] travellingNodes;
        }

        private readonly List<RoutedWinch> routedWinches = new();
        private bool RoutedWinchesValid => routedWinches.All(rope => rope.route != null && rope.route.isActiveAndEnabled);
        private double RoutedTravel => routedWinches.Count == 0 ? 0 : routedWinches[0].solver.Travel;
        public double FreeRopeLength => routedWinches.Count == 0 ? 0 : routedWinches[0].solver.FreeLength;

        public int MaterialRopeCount => routedWinches.Count;
        public string MaterialRopeLabel(int index) => PartLabel(routedWinches[index].drum.body) + $" route {index + 1}";
        public RopeMaterial GetRopeMaterial(int index) => routedWinches[index].solver.Material;
        public double RopeSlack(int index) => routedWinches[index].solver.Slack;
        public double RopeExtension(int index) => routedWinches[index].solver.Extension;

        public bool SetRopeMaterial(int index, RopeMaterial material) {
            if (index < 0 || index >= routedWinches.Count) return false;
            var solver = routedWinches[index].solver;
            var previous = solver.Material;
            bool wasActive = solver.MaterialActive;
            if (!solver.SetMaterial(material)) {
                ConflictStatus = "Enter nonnegative rope slack within the wound length, and positive stiffness for a loaded rope.";
                return false;
            }
            Evaluate(Time);
            if (!HasConflict) return true;
            solver.RestoreMaterial(previous, wasActive);
            return false;
        }

        internal void ClearRopePreviews() {
            foreach (var rope in routedWinches)
                if (rope.route != null) rope.route.ClearMotionPreview();
        }

        private void AcceptRopePoses() {
            foreach (var rope in routedWinches) rope.solver.Accept();
        }

        private void PresentRopePoses() {
            foreach (var rope in routedWinches) {
                if (rope.solver.MaterialActive && rope.route != null)
                    rope.route.ShowMotionPreview(rope.solver.PreviewContour, rope.solver.PreviewBudget, (float)rope.solver.Slack);
            }
        }

        private bool TryAddGeneralRope(RopeRoute route, RopeRouteData data, Port drum, Func<GameObject, Node> nodeOf,
            IReadOnlyList<MechanismJointData> authored, IReadOnlyDictionary<string, SavedObject> saved, bool force) {
            var parts = RopeRoute.Resolve(data);
            if (parts.Any(part => part == null || nodeOf(part.gameObject) == null)) return false;
            var load = nodeOf(parts[^1].gameObject);
            var guide = authored.FirstOrDefault(joint => joint.kind == MechanismJointKind.Slider && joint.child == data.end.part);
            var pulleyNodes = parts.Skip(1).Take(parts.Length - 2).Select(part => nodeOf(part.gameObject)).ToArray();
            if (!force && guide == null && data.pulleys.Length == 1 &&
                (!pulleyNodes[0].moving || pulleyNodes[0].carrier == drum.node.carrier)) return false;
            WinchStatus = "A routed winch needs a free load or one load slider, and independently spinning pulleys.";
            if (load == drum.node || guide == null && (load.assigned || load.journals.Count != 0) ||
                pulleyNodes.Any(node => node == load || node == drum.node || node.assigned || node.bodies.Count != 1) ||
                pulleyNodes.Distinct().Count() != pulleyNodes.Length) return true;
            if (routedWinches.Any(other => other.load == load || other.grooveNodes.Any(pulleyNodes.Contains))) {
                WinchStatus = "Rope routes that share a free load or pulley need coupled constraints.";
                return true;
            }
            if (!RopeRoute.TryContour(data, parts, out var contour, out string reason)) {
                WinchStatus = reason;
                return true;
            }
            if (contour.length > data.availableLength + .0001) {
                WinchStatus = "The winch route exceeds its rope length.";
                return true;
            }
            var guides = authored.Count(joint => joint.child == data.end.part && joint.kind is (MechanismJointKind.Slider or MechanismJointKind.Hinge or MechanismJointKind.Fixed));
            if (load.grounded || guide != null && guides != 1) return true;
            var loadAttachment = data.end.WorldPoint(parts[^1]);
            var direction = Vector3.ProjectOnPlane(loadAttachment - contour.exit, contour.normal).normalized;
            Node support = drum.node.carrier;
            double minimum = double.NegativeInfinity;
            double maximum = double.PositiveInfinity;
            if (guide != null) {
                var guideBody = string.IsNullOrEmpty(guide.parent) ? null : saved[guide.parent];
                var restGuide = MechanismJointData.WorldFrame(guideBody, guide.parentFrame);
                direction = restGuide.rotation * Vector3.forward;
                support = guideBody == null ? null : nodeOf(guideBody.gameObject);
                var restLoad = MechanismJointData.WorldFrame(parts[^1], guide.childFrame);
                var offset = restLoad.position - restGuide.position;
                if (support == load || Vector3.ProjectOnPlane(offset, direction).magnitude > .002f ||
                    Quaternion.Angle(restGuide.rotation, restLoad.rotation) > .1f) return true;
                if (guide.limited) {
                    float travel = Vector3.Dot(offset, direction);
                    minimum = guide.minimum - travel;
                    maximum = guide.maximum - travel;
                    if (minimum > .0001 || maximum < -.0001) return true;
                    minimum = Math.Min(minimum, 0);
                    maximum = Math.Max(maximum, 0);
                }
            }

            var grooves = parts.Take(parts.Length - 1).Select(part => part.GetComponent<RopeGroove>())
                .Select(groove => new RopeRouteGeometry.Groove(groove.Center, groove.Axis, RopeRouteGeometry.Radius(groove))).ToArray();
            var grooveNodes = new[] { drum.node }.Concat(pulleyNodes).ToArray();
            var travelling = frameOrder.Where(node => node == load || InFrame(node.carrier, load)).ToArray();
            var carriedPulleys = grooveNodes.Select(travelling.Contains).ToArray();
            if (carriedPulleys[0]) return true;
            var winch = new RoutedWinch {
                route = route, drum = drum, grooveNodes = grooveNodes, load = load, guide = direction,
                guideParent = support, guideId = guide?.id, minimum = minimum, maximum = maximum, travellingNodes = travelling,
                solver = new TautRopeMotion(grooves, data.WorldWraps(parts[0]), data.start.WorldPoint(parts[0]),
                    loadAttachment, contour, data.availableLength, carriedPulleys)
            };
            foreach (var node in travelling.Concat(pulleyNodes).Distinct()) {
                foreach (var body in node.bodies.Where(body => tracks.All(track => track.body != body))) tracks.Add(new Track {
                    body = body, nodeIndex = node.index, rotates = true, showInTimeline = false,
                    start = new Pose(body.transform.position, body.transform.rotation)
                });
            }
            routedWinches.Add(winch);
            WinchStatus = null;
            return true;
        }

        private bool SolveRoutedWinches(double seconds, double[] coordinates) {
            foreach (var rope in routedWinches) {
                var groovePoses = rope.grooveNodes.Select(node => motions[node.index]).ToArray();
                var loadPose = rope.guideParent == null ? Identity : motions[rope.guideParent.index];
                var direction = loadPose.rotation * rope.guide;
                var drum = rope.drum;
                double degrees = (coordinates?[drum.node.index] ?? seconds * 90 * drum.node.ratio) *
                    Math.Sign(Vector3.Dot(drum.axis, drum.node.axis));
                double payout = rope.solver.PayoutFromDrum(degrees);
                if (!rope.solver.Solve(groovePoses, loadPose, direction, payout, rope.minimum, rope.maximum,
                    out var displacement, out var reason)) {
                    ConflictStatus = reason;
                    return false;
                }
                var transport = Compose(loadPose, Inverse(motions[rope.load.index]));
                transport.position += displacement;
                foreach (var node in rope.travellingNodes) motions[node.index] = Compose(transport, motions[node.index]);
                for (int i = 1; i < rope.grooveNodes.Length; i++) {
                    var pulley = rope.grooveNodes[i];
                    motions[pulley.index] = rope.solver.AddPulleyRoll(i, motions[pulley.index]);
                }
            }
            return true;
        }
    }
}
