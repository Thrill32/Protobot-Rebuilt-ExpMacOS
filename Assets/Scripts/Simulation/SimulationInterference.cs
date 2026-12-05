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
            public MeshSurface surface;
            public Matrix4x4 meshToWorld;
        }

        private readonly Shape[] shapes;
        private readonly (int a, int b)[] pairs;
        private readonly (Pose pose, Matrix4x4 mesh, Bounds bounds)[] evaluated;

        internal SimulationInterference(Shape[] shapes) {
            this.shapes = shapes;
            evaluated = new (Pose, Matrix4x4, Bounds)[shapes.Length];
            Place(_ => new Pose(Vector3.zero, Quaternion.identity));
            var candidates = new List<(int, int)>();
            for (int i = 0; i < shapes.Length; i++) for (int j = 0; j < i; j++) {
                var a = shapes[i];
                var b = shapes[j];
                if (a.node == b.node || !a.moves && !b.moves || Overlap(i, j)) continue;
                candidates.Add((i, j));
            }
            pairs = candidates.ToArray();
        }

        internal bool Check(Func<GameObject, Pose> displacement, out string message) {
            Place(displacement);
            foreach (var (a, b) in pairs) {
                if (!Overlap(a, b)) continue;
                message = $"Interference between {MechanismSimulation.PartLabel(shapes[a].body)} and {MechanismSimulation.PartLabel(shapes[b].body)}.";
                return false;
            }
            message = null;
            return true;
        }

        private void Place(Func<GameObject, Pose> displacement) {
            for (int i = 0; i < shapes.Length; i++) {
                var shape = shapes[i];
                var motion = displacement(shape.body);
                var transform = Matrix4x4.TRS(motion.position, motion.rotation, Vector3.one);
                evaluated[i] = (new Pose(transform.MultiplyPoint3x4(shape.start.position), motion.rotation * shape.start.rotation),
                    transform * shape.meshToWorld, TransformBounds(transform, shape.bounds));
            }
        }

        private bool Overlap(int a, int b) {
            var first = evaluated[a];
            var second = evaluated[b];
            if (!first.bounds.Intersects(second.bounds)) return false;
            var shapeA = shapes[a];
            var shapeB = shapes[b];
            if (shapeA.surface != null && shapeB.surface != null)
                return shapeA.surface.Crosses(shapeB.surface, second.mesh.inverse * first.mesh);
            return Physics.ComputePenetration(shapeA.collider, first.pose.position, first.pose.rotation,
                shapeB.collider, second.pose.position, second.pose.rotation, out _, out float depth) && depth > .001f;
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
                Vector3 extents = bounds.extents;
                int axis = extents.x > extents.y ? (extents.x > extents.z ? 0 : 2) : (extents.y > extents.z ? 1 : 2);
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
