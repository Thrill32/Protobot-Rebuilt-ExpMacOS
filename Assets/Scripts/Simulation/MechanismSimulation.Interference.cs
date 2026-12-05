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

        public void SetInterferenceCheck(bool enabled) {
            if (!enabled) {
                interference = null;
                Evaluate(Time);
                return;
            }
            if (interferenceBodies == null) return;
            Physics.SyncTransforms();
            var moving = tracks.Where(track => track.rotates).ToDictionary(track => track.body);
            tracksByBody = moving;
            var surface = new Dictionary<Mesh, SimulationInterference.MeshSurface>();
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
                    SimulationInterference.MeshSurface mesh = null;
                    if (collider is MeshCollider { convex: false, sharedMesh: { isReadable: true } geometry }) {
                        if (!surface.TryGetValue(geometry, out mesh)) {
                            mesh = new SimulationInterference.MeshSurface(geometry);
                            surface.Add(geometry, mesh);
                        }
                    }
                    shapes.Add(new SimulationInterference.Shape {
                        body = body, node = node.index, moves = moves, collider = collider,
                        start = Compose(restore, new Pose(collider.transform.position, collider.transform.rotation)),
                        bounds = SimulationInterference.TransformBounds(toBaseline, collider.bounds),
                        surface = mesh, meshToWorld = toBaseline * collider.transform.localToWorldMatrix
                    });
                }
            }
            interference = new SimulationInterference(shapes.ToArray());
            Evaluate(Time);
        }

        private bool EvaluateSweep(double target) {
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
            for (int i = 1; i <= slices; i++) {
                double position = Time + (target - Time) * (i / (double)slices);
                if (!EvaluateContacts(position)) return false;
                if (interference.Check(body => tracksByBody.TryGetValue(body, out var track) ? Displacement(track, position) : Identity,
                    out string conflict)) continue;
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
