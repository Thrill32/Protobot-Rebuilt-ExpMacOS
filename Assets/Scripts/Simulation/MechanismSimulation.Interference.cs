using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Protobot.Simulation {
    public sealed partial class MechanismSimulation {
        private Dictionary<GameObject, Node> interferenceBodies;
        private SimulationInterference interference;
        private Dictionary<GameObject, Track> tracksByBody;
        public bool ChecksInterference => interference != null;

        public readonly struct InterferenceLocation {
            public Vector3 Position { get; }
            public bool Estimated { get; }

            internal InterferenceLocation(Vector3 position, bool estimated) {
                Position = position;
                Estimated = estimated;
            }
        }

        public InterferenceLocation? InterferenceMarker { get; private set; }
        internal void ClearInterferenceMarker() => InterferenceMarker = null;

        public void SetInterferenceCheck(bool enabled) {
            ClearInterferenceMarker();
            if (!enabled) {
                interference = null;
                Evaluate(Time);
                return;
            }
            if (interferenceBodies == null) return;
            Physics.SyncTransforms();
            var moving = tracks.Where(track => track.rotates).ToDictionary(track => track.body);
            tracksByBody = moving;
            var shapes = new List<SimulationInterference.Shape>();
            foreach (var (body, node) in interferenceBodies) {
                if (body == null) continue;
                var live = new Pose(body.transform.position, body.transform.rotation);
                var restore = Identity;
                bool moves = moving.TryGetValue(body, out var track);
                if (moves) restore = Compose(track.start, Inverse(live));
                var toBaseline = Matrix4x4.TRS(restore.position, restore.rotation, Vector3.one);
                foreach (var collider in body.GetComponentsInChildren<Collider>()) {
                    if (!collider.enabled || collider.isTrigger || collider.gameObject.layer == HoleCollider.HOLE_COLLISIONS_LAYER ||
                        collider.GetComponentInParent<SavedObject>()?.gameObject != body) continue;
                    var mesh = collider is MeshCollider { convex: false, sharedMesh: { isReadable: true } geometry } ? geometry : null;
                    var meshToWorld = toBaseline * collider.transform.localToWorldMatrix;
                    shapes.Add(new SimulationInterference.Shape {
                        body = body, node = node.index, moves = moves, collider = collider,
                        start = Compose(restore, new Pose(collider.transform.position, collider.transform.rotation)),
                        bounds = mesh == null ? SimulationInterference.TransformBounds(toBaseline, collider.bounds) :
                            SimulationInterference.TransformBounds(meshToWorld, mesh.bounds),
                        geometry = mesh, meshToWorld = meshToWorld
                    });
                }
            }
            interference = new SimulationInterference(shapes.ToArray());
            Evaluate(Time);
        }

        private bool EvaluateSweep(double target, bool locateInterference = true) {
            ClearInterferenceMarker();
            if (interference == null) return EvaluateContacts(target);
            double delta = Math.Abs(target - Time);
            double distance = tracks.Where(track => track.linear).Select(track => delta * Math.Abs(track.LinearSpeed)).DefaultIfEmpty(0).Max();
            double rotation = tracks.Where(track => !track.linear).Select(track => delta * 90 * Math.Abs(track.ratio)).DefaultIfEmpty(0).Max();
            double subdivisions = Math.Max(delta * 30, Math.Max(distance / .03, rotation / 2));
            if (subdivisions > 4096 || double.IsNaN(subdivisions)) {
                ConflictStatus = "Scrub in smaller steps to check interference.";
                return false;
            }
            int slices = Math.Max(1, (int)Math.Ceiling(subdivisions));
            double sweepPosition = Time;
            Pose Motion(GameObject body) => tracksByBody.TryGetValue(body, out var track) ? Displacement(track, sweepPosition) : Identity;
            Func<GameObject, Pose> displacement = Motion;
            for (int i = 1; i <= slices; i++) {
                sweepPosition = Time + (target - Time) * (i / (double)slices);
                if (!EvaluateContacts(sweepPosition)) return false;
                if (interference.Check(displacement, locateInterference, out string conflict, out var marker)) continue;
                InterferenceMarker = marker;
                ConflictStatus = conflict;
                return false;
            }
            return true;
        }

        private static Pose Inverse(Pose pose) {
            var rotation = Quaternion.Inverse(pose.rotation);
            return new Pose(rotation * -pose.position, rotation);
        }
    }
}
