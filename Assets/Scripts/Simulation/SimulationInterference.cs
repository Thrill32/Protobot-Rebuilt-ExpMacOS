using System;
using System.Collections.Generic;
using UnityEngine;

namespace Protobot.Simulation {
    /// <summary>Body-collider checks at intermediate, unapplied mechanism poses.</summary>
    internal sealed class SimulationInterference {
        internal sealed class Shape {
            public GameObject body;
            public int node;
            public bool moves;
            public Collider collider;
            public Pose start;
            public Bounds bounds;
            public Mesh geometry;
            public Matrix4x4 meshToWorld;
        }

        private sealed class BoundsNode {
            internal Bounds bounds;
            internal BoundsNode left, right;
            internal int shape;

            internal Bounds Refit(EvaluatedShape[] evaluated) {
                if (left == null) return bounds = evaluated[shape].bounds;
                bounds = left.Refit(evaluated);
                bounds.Encapsulate(right.Refit(evaluated));
                return bounds;
            }
        }

        private struct EvaluatedShape {
            internal Pose pose;
            internal Pose motion;
            internal Bounds bounds;
            internal Matrix4x4 mesh, inverse;
            internal bool inverted;
        }

        private readonly Shape[] shapes;
        private readonly int[] moving;
        private readonly BoundsNode movingTree, stationaryTree;
        private readonly EvaluatedShape[] evaluated;
        private readonly Dictionary<Mesh, MeshSurface> surfaces = new();
        private readonly Dictionary<(int, int), bool> startingOverlaps = new();
        private static readonly Pose Identity = new(Vector3.zero, Quaternion.identity);

        internal SimulationInterference(Shape[] shapes) {
            this.shapes = shapes;
            evaluated = new EvaluatedShape[shapes.Length];
            var movingIndices = new List<int>();
            var stationaryIndices = new List<int>();
            for (int i = 0; i < shapes.Length; i++) {
                var shape = shapes[i];
                (shape.moves ? movingIndices : stationaryIndices).Add(i);
                evaluated[i] = new EvaluatedShape { pose = shape.start, motion = Identity, mesh = shape.meshToWorld, bounds = shape.bounds };
            }
            moving = movingIndices.ToArray();
            movingTree = BuildTree(moving, 0, moving.Length);
            stationaryTree = BuildTree(stationaryIndices.ToArray(), 0, stationaryIndices.Count);
        }

        private BoundsNode BuildTree(int[] indices, int start, int count) {
            if (count == 0) return null;
            int index = indices[start];
            var tree = new BoundsNode { bounds = shapes[index].bounds, shape = index };
            if (count == 1) return tree;
            for (int i = start + 1; i < start + count; i++) tree.bounds.Encapsulate(shapes[indices[i]].bounds);
            int axis = LongestAxis(tree.bounds);
            Array.Sort(indices, start, count, Comparer<int>.Create((a, b) => shapes[a].bounds.center[axis].CompareTo(shapes[b].bounds.center[axis])));
            int half = count / 2;
            tree.left = BuildTree(indices, start, half);
            tree.right = BuildTree(indices, start + half, count - half);
            return tree;
        }

        internal bool Check(Func<GameObject, Pose> displacement, out string message) {
            foreach (int index in moving) {
                var shape = shapes[index];
                var motion = displacement(shape.body);
                var transform = Matrix4x4.TRS(motion.position, motion.rotation, Vector3.one);
                evaluated[index] = new EvaluatedShape {
                    pose = new Pose(transform.MultiplyPoint3x4(shape.start.position), motion.rotation * shape.start.rotation),
                    motion = motion, mesh = transform * shape.meshToWorld, bounds = TransformBounds(transform, shape.bounds)
                };
            }
            movingTree?.Refit(evaluated);
            foreach (int index in moving) {
                int other = FindOverlap(index, stationaryTree, movingPair: false);
                if (other < 0) other = FindOverlap(index, movingTree, movingPair: true);
                if (other < 0) continue;
                message = $"Interference between {MechanismSimulation.PartLabel(shapes[index].body)} and {MechanismSimulation.PartLabel(shapes[other].body)}.";
                return false;
            }
            message = null;
            return true;
        }

        private int FindOverlap(int index, BoundsNode tree, bool movingPair) {
            if (tree == null || !tree.bounds.Intersects(evaluated[index].bounds)) return -1;
            if (tree.left != null) {
                int found = FindOverlap(index, tree.left, movingPair);
                return found >= 0 ? found : FindOverlap(index, tree.right, movingPair);
            }
            int other = tree.shape;
            if (movingPair && other <= index || shapes[index].node == shapes[other].node) return -1;
            ref var first = ref evaluated[index];
            ref var second = ref evaluated[other];
            // Bodies undergoing the same rigid motion cannot gain a new collision.
            if (first.motion.position.Equals(second.motion.position) && first.motion.rotation.Equals(second.motion.rotation)) return -1;
            if (StartedOverlapping(index, other)) return -1;
            if (shapes[index].geometry != null && shapes[other].geometry != null && !second.inverted) {
                second.inverse = second.mesh.inverse;
                second.inverted = true;
            }
            return Intersects(index, other, first.pose, second.pose, first.mesh, second.inverse) ? other : -1;
        }

        private bool StartedOverlapping(int a, int b) {
            var first = shapes[a];
            var second = shapes[b];
            if (!first.bounds.Intersects(second.bounds)) return false;
            var pair = (a, b);
            if (!startingOverlaps.TryGetValue(pair, out bool overlap)) {
                overlap = Intersects(a, b, first.start, second.start, first.meshToWorld,
                    first.geometry != null && second.geometry != null ? second.meshToWorld.inverse : default);
                startingOverlaps.Add(pair, overlap);
            }
            return overlap;
        }

        private bool Intersects(int a, int b, Pose first, Pose second, Matrix4x4 firstMesh, Matrix4x4 secondInverse) {
            var shapeA = shapes[a];
            var shapeB = shapes[b];
            if (shapeA.geometry != null && shapeB.geometry != null)
                return Surface(shapeA.geometry).Crosses(Surface(shapeB.geometry), secondInverse * firstMesh);
            return Physics.ComputePenetration(shapeA.collider, first.position, first.rotation,
                shapeB.collider, second.position, second.rotation, out _, out float depth) && depth > .001f;
        }

        private MeshSurface Surface(Mesh geometry) {
            if (!surfaces.TryGetValue(geometry, out var surface)) {
                surface = new MeshSurface(geometry);
                surfaces.Add(geometry, surface);
            }
            return surface;
        }

        private static int LongestAxis(Bounds bounds) {
            Vector3 extents = bounds.extents;
            return extents.x > extents.y ? (extents.x > extents.z ? 0 : 2) : (extents.y > extents.z ? 1 : 2);
        }

        internal static Bounds TransformBounds(Matrix4x4 transform, Bounds bounds) {
            Vector3 x = Abs(transform.MultiplyVector(Vector3.right * bounds.extents.x));
            Vector3 y = Abs(transform.MultiplyVector(Vector3.up * bounds.extents.y));
            Vector3 z = Abs(transform.MultiplyVector(Vector3.forward * bounds.extents.z));
            return new Bounds(transform.MultiplyPoint3x4(bounds.center), 2 * (x + y + z));
        }

        private static Vector3 Abs(Vector3 point) => new(Mathf.Abs(point.x), Mathf.Abs(point.y), Mathf.Abs(point.z));

        // Unity penetration queries require one convex shape. Test the surfaces
        // of two concave body meshes through their local bounding hierarchies.
        internal sealed class MeshSurface {
            private readonly struct Triangle {
                internal readonly Vector3 a, b, c;
                internal readonly Bounds bounds;
                internal Triangle(Vector3 a, Vector3 b, Vector3 c) {
                    this.a = a; this.b = b; this.c = c;
                    bounds = new Bounds(a, Vector3.zero);
                    bounds.Encapsulate(b);
                    bounds.Encapsulate(c);
                }
            }

            private sealed class Region {
                public Bounds bounds;
                public int start, count;
                public Region left, right;
            }

            private readonly Triangle[] triangles;
            private readonly Region root;

            internal MeshSurface(Mesh mesh) {
                var vertices = mesh.vertices;
                var indices = mesh.triangles;
                triangles = new Triangle[indices.Length / 3];
                for (int i = 0; i < triangles.Length; i++)
                    triangles[i] = new Triangle(vertices[indices[i * 3]], vertices[indices[i * 3 + 1]], vertices[indices[i * 3 + 2]]);
                if (triangles.Length != 0) root = Build(0, triangles.Length);
            }

            private Region Build(int start, int count) {
                var bounds = triangles[start].bounds;
                for (int i = start + 1; i < start + count; i++) bounds.Encapsulate(triangles[i].bounds);
                var region = new Region { bounds = bounds, start = start, count = count };
                if (count <= 8) return region;
                int axis = LongestAxis(bounds);
                Array.Sort(triangles, start, count, Comparer<Triangle>.Create((a, b) => a.bounds.center[axis].CompareTo(b.bounds.center[axis])));
                region.left = Build(start, count / 2);
                region.right = Build(start + count / 2, count - count / 2);
                return region;
            }

            internal bool Crosses(MeshSurface other, Matrix4x4 toOther) =>
                root != null && other.root != null && RegionsCross(root, other.root, other, toOther);

            private bool RegionsCross(Region a, Region b, MeshSurface other, Matrix4x4 map) {
                if (!TransformBounds(map, a.bounds).Intersects(b.bounds)) return false;
                if (a.left != null && (b.left == null || a.count >= b.count))
                    return RegionsCross(a.left, b, other, map) || RegionsCross(a.right, b, other, map);
                if (b.left != null) return RegionsCross(a, b.left, other, map) || RegionsCross(a, b.right, other, map);
                for (int i = a.start; i < a.start + a.count; i++) {
                    var source = triangles[i];
                    var mapped = new Triangle(map.MultiplyPoint3x4(source.a), map.MultiplyPoint3x4(source.b), map.MultiplyPoint3x4(source.c));
                    for (int j = b.start; j < b.start + b.count; j++) {
                        var target = other.triangles[j];
                        if (!mapped.bounds.Intersects(target.bounds)) continue;
                        if (CrossesInterior(mapped.a, mapped.b, target) || CrossesInterior(mapped.b, mapped.c, target) ||
                            CrossesInterior(mapped.c, mapped.a, target) || CrossesInterior(target.a, target.b, mapped) ||
                            CrossesInterior(target.b, target.c, mapped) || CrossesInterior(target.c, target.a, mapped)) return true;
                    }
                }
                return false;
            }

            private static bool CrossesInterior(Vector3 a, Vector3 b, Triangle face) {
                var line = b - a;
                var first = face.b - face.a;
                var second = face.c - face.a;
                var cross = Vector3.Cross(line, second);
                float scale = Vector3.Dot(first, cross);
                if (Mathf.Abs(scale) < 1e-10f) return false;
                var offset = a - face.a;
                float u = Vector3.Dot(offset, cross) / scale;
                var normal = Vector3.Cross(offset, first);
                float v = Vector3.Dot(line, normal) / scale;
                float t = Vector3.Dot(second, normal) / scale;
                const float margin = .0001f;
                return t > margin && t < 1 - margin && u > margin && v > margin && u + v < 1 - margin;
            }
        }
    }
}
