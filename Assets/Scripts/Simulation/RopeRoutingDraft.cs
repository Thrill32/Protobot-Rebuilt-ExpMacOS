using System;
using System.Collections.Generic;
using System.Linq;
using Protobot.Builds;
using UnityEngine;

namespace Protobot.Simulation {
    internal sealed class RopeRoutingDraft {
        internal enum Pick { None, Drum, End, Pulley }
        internal readonly SavedObject drum;
        internal readonly RopeRoute original;
        internal readonly List<SavedObject> pulleys = new();
        internal readonly List<int> wraps = new() { 0 };
        internal SavedObject EndBody { get; private set; }
        internal RopeAttachment Start { get; private set; }
        internal RopeAttachment End { get; private set; }
        internal float availableLength = RopeRouteData.KitLength;
        private Matrix4x4[] matrices;
        private RopeRouteGeometry.Contour contour;
        private string problem;
        private readonly Dictionary<SavedObject, Matrix4x4> warningPoses = new();
        private SavedObject proposedPart;
        private static readonly Pose Identity = new(Vector3.zero, Quaternion.identity);
        internal readonly List<MechanismSimulation.InterferenceLocation> Warnings = new();
        internal readonly HashSet<GameObject> WarningBodies = new();
        internal bool IncludesProposedOverlap { get; private set; }

        internal RopeRoutingDraft(SavedObject drum, IEnumerable<SavedObject> selected) {
            this.drum = drum;
            original = RopeRoute.Find(drum.ConnectionId);
            if (original == null) {
                var groove = drum.GetComponent<RopeGroove>();
                Start = RopeAttachment.At(drum, RopeRouteGeometry.DrumPoint(groove, groove.Center - drum.transform.right));
                foreach (var pulley in selected.OrderBy(p => Vector3.Distance(p.transform.position, drum.transform.position))
                             .ThenBy(p => p.ConnectionId, StringComparer.Ordinal))
                    AddPulley(pulley, 0);
                return;
            }
            var saved = original.Data;
            var bodies = UnityEngine.Object.FindObjectsByType<SavedObject>(FindObjectsSortMode.None)
                .Where(body => !body.gameObject.IsDeleted()).ToLookup(body => body.ConnectionId);
            Start = saved.start;
            End = saved.end;
            EndBody = bodies[End.part].FirstOrDefault();
            availableLength = saved.availableLength;
            wraps[0] = saved.wraps[0];
            for (int i = 0; i < saved.pulleys.Length; i++) {
                var pulley = bodies[saved.pulleys[i]].FirstOrDefault();
                if (pulley != null) AddPulley(pulley, saved.wraps[i + 1]);
            }
        }

        internal RopeRouteData Data => new() {
            start = Start, end = End, availableLength = availableLength,
            pulleys = pulleys.Select(pulley => pulley.ConnectionId).ToArray(), wraps = wraps.ToArray()
        };

        internal readonly struct Alignment {
            internal readonly SavedObject body;
            internal readonly RopeGroove pulley;
            internal readonly Vector3 center;
            internal readonly float offset;
            private readonly float parallel;

            internal Alignment(SavedObject body, RopeGroove pulley, Vector3 center, Vector3 origin, Vector3 normal) {
                this.body = body;
                this.pulley = pulley;
                this.center = center;
                offset = Vector3.Dot(center - origin, normal);
                parallel = pulley != null ? Mathf.Abs(Vector3.Dot(pulley.Axis, normal)) : 1;
            }

            internal float Angle => Mathf.Acos(Mathf.Min(1, parallel)) * Mathf.Rad2Deg;
            internal bool NeedsMove => Mathf.Abs(offset) > RopeRouteGeometry.PlaneSlop ||
                pulley != null && parallel < RopeRouteGeometry.ParallelDot;
        }

        private static Vector3 Facing(Vector3 normal, Vector3 axis) => Vector3.Dot(normal, axis) < 0 ? -normal : normal;

        internal Alignment FindAlignment(SavedObject preferred) {
            if (!drum.TryGetComponent<RopeGroove>(out var reference)) return default;
            if (preferred != null && ForPart(preferred) is { NeedsMove: true } picked) return picked;
            foreach (var pulley in pulleys)
                if (pulley != preferred && ForPulley(pulley) is { NeedsMove: true } alignment) return alignment;
            return EndBody != preferred && ForPart(EndBody) is { NeedsMove: true } end ? end : default;

            Alignment ForPart(SavedObject body) {
                if (body == null || !body.gameObject.activeInHierarchy || body.gameObject.IsDeleted()) return default;
                if (body == EndBody) return new Alignment(body, null, End.WorldPoint(body), reference.Center, reference.Axis);
                return pulleys.Contains(body) ? ForPulley(body) : default;
            }

            Alignment ForPulley(SavedObject body) => body != null && body.gameObject.activeInHierarchy && !body.gameObject.IsDeleted() &&
                body.TryGetComponent<RopeGroove>(out var pulley) ? new Alignment(body, pulley, pulley.Center, reference.Center, reference.Axis) : default;
        }

        internal bool TryAlignedPose(Alignment alignment, out Pose pose, out string reason) {
            pose = default;
            var body = alignment.body;
            var part = body.gameObject;
            var detectors = HoleDetector.GetAffectedDetectors(part);
            HoleDetector.RefreshPart(part, detectors);
            // An editor group can represent a stack retained on a shaft.
            // That does not make its freely rotating pulley a bolted part.
            bool joined = alignment.pulley != null ? GroupManager.HasFastenerConnection(part) : part.TryGetGroup(out List<GameObject> _);
            if (joined || MechanismJoints.References(body)) {
                reason = "This part belongs to an assembly or joint. Reposition its mounting parts in the build.";
                return false;
            }
            if (UnityEngine.Object.FindObjectsByType<RopeRoute>(FindObjectsSortMode.None)
                .Any(route => route != original && route.MemberIds.Contains(body.ConnectionId))) {
                reason = "This part already supports another rope. Reposition it in the build to check both routes.";
                return false;
            }

            var normal = drum.GetComponent<RopeGroove>().Axis;
            var translation = -alignment.offset * normal;
            var rotation = Quaternion.identity;
            var supports = detectors.Select(detector => detector != null ? detector.Owner as Shaft : null)
                .Where(shaft => shaft != null).Distinct().Select(shaft => (shaft, bores: shaft.GetSimulationBores().ToArray()))
                .Where(support => support.bores.Any(bore => bore.holeData.part == part)).ToArray();
            if (supports.Length > 0) {
                reason = "This part is mounted. Align its supporting axle with the drum plane in the build.";
                if (alignment.pulley == null || supports.Length != 1 ||
                    Mathf.Abs(Vector3.Dot(alignment.pulley.Axis, normal)) < RopeRouteGeometry.ParallelDot) return false;
                var (shaft, bores) = supports[0];
                var axis = shaft.transform.forward;
                var sleeve = bores.First(bore => bore.holeData.part == part);
                float start = Vector3.Dot(sleeve.transform.position - shaft.transform.position, axis);
                float travel = -alignment.offset / Vector3.Dot(axis, normal);
                if (Mathf.Abs(start + travel) + sleeve.WorldHalfDepth > shaft.WorldHalfLength + Shaft.SeatTolerance) {
                    reason = "The pulley would slide past the end of its axle. Reposition the axle in the build.";
                    return false;
                }
                translation = travel * axis;
            }
            else if (alignment.pulley != null) {
                var axis = alignment.pulley.Axis;
                rotation = Quaternion.FromToRotation(axis, Facing(normal, axis));
            }

            pose = new Pose(alignment.center + translation + rotation * (body.transform.position - alignment.center),
                rotation * body.transform.rotation);
            reason = null;
            return true;
        }

        internal bool RefreshWarnings(Alignment alignment) {
            var members = pulleys.Prepend(drum).Append(EndBody)
                .Where(body => body != null && body.gameObject.activeInHierarchy && !body.gameObject.IsDeleted()).ToArray();
            if (alignment.body == proposedPart && members.Length == warningPoses.Count &&
                members.All(body => warningPoses.TryGetValue(body, out var previous) && previous.Equals(body.transform.localToWorldMatrix)))
                return false;

            proposedPart = alignment.body;
            Warnings.Clear();
            WarningBodies.Clear();
            IncludesProposedOverlap = false;
            warningPoses.Clear();
            foreach (var body in members) warningPoses.Add(body, body.transform.localToWorldMatrix);
            Physics.SyncTransforms();
            var shapes = new List<SimulationInterference.Shape>();
            int node = 0;
            foreach (var part in UnityEngine.Object.FindObjectsByType<SavedObject>(FindObjectsSortMode.None))
                if (!part.gameObject.IsDeleted() && part.id != "Error")
                    SimulationInterference.AddShapes(shapes, part.gameObject, node++, warningPoses.ContainsKey(part), Identity);
            var check = new SimulationInterference(shapes.ToArray());
            var contacts = new Dictionary<(GameObject, GameObject), MechanismSimulation.InterferenceLocation>();
            if (proposedPart != null && TryAlignedPose(alignment, out var target, out _)) {
                var part = proposedPart.gameObject;
                var rotation = target.rotation * Quaternion.Inverse(part.transform.rotation);
                var displacement = new Pose(target.position - rotation * part.transform.position, rotation);
                check.ListOverlaps(body => body == part ? displacement : Identity, (a, b, location) => {
                    if (a == part || b == part) Report(a, b, location);
                });
            }
            int proposedCount = contacts.Count;
            int existingAtTarget = 0;
            check.ListOverlaps(_ => Identity, (a, b, location) => {
                if (contacts.ContainsKey((a, b))) existingAtTarget++;
                Report(a, b, location);
            });
            IncludesProposedOverlap = proposedCount > existingAtTarget;
            Warnings.AddRange(contacts.Values);
            return true;

            void Report(GameObject a, GameObject b, MechanismSimulation.InterferenceLocation location) {
                contacts[(a, b)] = location;
                WarningBodies.Add(a);
                WarningBodies.Add(b);
            }
        }

        internal void Invalidate() => matrices = null;

        internal void Move(int index, int target) {
            (pulleys[index], pulleys[target]) = (pulleys[target], pulleys[index]);
            (wraps[index + 1], wraps[target + 1]) = (wraps[target + 1], wraps[index + 1]);
            Invalidate();
        }

        internal void Reverse() {
            pulleys.Reverse();
            wraps.Reverse(1, pulleys.Count);
            Invalidate();
        }

        internal void Remove(int index) {
            pulleys.RemoveAt(index);
            wraps.RemoveAt(index + 1);
            Invalidate();
        }

        internal bool Attach(Pick pick, RaycastHit hit, out string reason) {
            reason = "Click a visible part in the build.";
            var body = hit.collider?.GetComponentInParent<SavedObject>();
            if (body == null || body.gameObject.IsDeleted()) return false;
            switch (pick) {
                case Pick.Drum:
                    reason = "Click the selected winch drum, away from its axle center.";
                    if (body != drum) return false;
                    var groove = drum.GetComponent<RopeGroove>();
                    var point = RopeRouteGeometry.DrumPoint(groove, hit.point);
                    if (Vector3.Distance(point, groove.Center) < .001f) return false;
                    Start = RopeAttachment.At(drum, point);
                    break;
                case Pick.End:
                    reason = "Choose an end attachment on a separate part.";
                    if (body == drum || pulleys.Contains(body)) return false;
                    EndBody = body;
                    End = RopeAttachment.At(body, hit.collider.TryGetComponent(out HoleCollider hole) ? hole.transform.position : hit.point);
                    break;
                case Pick.Pulley:
                    reason = "Choose an unused VEX Pulley.";
                    if (body.id != RopeRouteData.PulleyId || body == EndBody || pulleys.Contains(body)) return false;
                    if (pulleys.Count >= RopeRouteData.MaxPulleys) {
                        reason = $"The route would have {pulleys.Count + 1} pulleys. The route limit is {RopeRouteData.MaxPulleys}.";
                        return false;
                    }
                    AddPulley(body, 0);
                    break;
                default:
                    return false;
            }
            Invalidate();
            reason = null;
            return true;
        }

        internal bool TryPreview(out RopeRouteGeometry.Contour preview, out string reason) {
            preview = null;
            reason = "Pick an end attachment and add at least one VEX Pulley.";
            if (string.IsNullOrEmpty(Start.part) || EndBody == null || pulleys.Count == 0) return false;
            var parts = pulleys.Prepend(drum).Append(EndBody).ToArray();
            if (parts.Any(body => body == null || !body.gameObject.activeInHierarchy || body.gameObject.IsDeleted())) {
                Invalidate();
                reason = "One of the route parts is unavailable.";
                return false;
            }
            if (CollaborationSession.IsShared) {
                reason = CollaborationSession.RouteBudgetError(original?.MemberIds ?? Enumerable.Empty<string>(),
                    parts.Select(part => part.ConnectionId), original == null);
                if (reason != null) return false;
            }
            bool changed = matrices == null;
            matrices ??= new Matrix4x4[parts.Length];
            for (int i = 0; i < parts.Length; i++) {
                var matrix = parts[i].transform.localToWorldMatrix;
                changed |= !matrices[i].Equals(matrix);
                matrices[i] = matrix;
            }
            if (changed) RopeRoute.TryContour(Data, parts, out contour, out problem);
            preview = contour;
            reason = problem;
            return contour != null;
        }

        private void AddPulley(SavedObject pulley, int wrap) {
            pulleys.Add(pulley);
            wraps.Add(wrap);
        }
    }
}
