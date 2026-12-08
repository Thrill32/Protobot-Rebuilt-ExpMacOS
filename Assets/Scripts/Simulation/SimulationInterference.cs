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

        private struct Intersection {
            internal Vector3 meshPoint;
            internal Vector3 direction;
            internal float depth;
        }

        private readonly Shape[] shapes;
        private readonly int[] moving;
        private readonly BoundsNode movingTree, stationaryTree;
        private readonly EvaluatedShape[] evaluated;
        private readonly Dictionary<Mesh, MeshSurface> surfaces = new();
        private readonly Dictionary<(int, int), bool> startingOverlaps = new();
        private static readonly Pose Identity = new(Vector3.zero, Quaternion.identity);

        internal static void AddShapes(List<Shape> shapes, GameObject body, int node, bool moves, Pose restore) {
            var baseline = Matrix4x4.TRS(restore.position, restore.rotation, Vector3.one);
            foreach (var collider in body.GetComponentsInChildren<Collider>()) {
                if (!collider.enabled || collider.isTrigger || collider.gameObject.layer == HoleCollider.HOLE_COLLISIONS_LAYER ||
                    collider.GetComponentInParent<SavedObject>()?.gameObject != body) continue;
                var mesh = collider is MeshCollider { convex: false, sharedMesh: { isReadable: true } geometry } ? geometry : null;
                var world = baseline * collider.transform.localToWorldMatrix;
                shapes.Add(new Shape {
                    body = body, node = node, moves = moves, collider = collider,
                    start = new Pose(baseline.MultiplyPoint3x4(collider.transform.position), restore.rotation * collider.transform.rotation),
                    bounds = mesh == null ? TransformBounds(baseline, collider.bounds) : TransformBounds(world, mesh.bounds),
                    geometry = mesh, meshToWorld = world
                });
            }
        }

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

        internal bool Check(Func<GameObject, Pose> displacement, bool locate, out string message,
            out MechanismSimulation.InterferenceLocation? location) {
            location = null;
            Evaluate(displacement);
            foreach (int index in moving) {
                int other = FindOverlap(index, stationaryTree, movingPair: false, out var intersection);
                if (other < 0) other = FindOverlap(index, movingTree, movingPair: true, out intersection);
                if (other < 0) continue;
                if (locate) location = Locate(index, other, intersection);
                message = $"Interference between {MechanismSimulation.PartLabel(shapes[index].body)} and {MechanismSimulation.PartLabel(shapes[other].body)}.";
                return false;
            }
            message = null;
            return true;
        }

        // The route editor needs current overlaps, including those already
        // present before an alignment. Report at most one witness per part pair.
        internal void ListOverlaps(Func<GameObject, Pose> displacement,
            Action<GameObject, GameObject, MechanismSimulation.InterferenceLocation> report) {
            Evaluate(displacement);
            var reported = new HashSet<(int, int)>();
            foreach (int index in moving) {
                Visit(index, stationaryTree, false);
                Visit(index, movingTree, true);
            }

            void Visit(int index, BoundsNode tree, bool movingPair) {
                if (tree == null || !tree.bounds.Intersects(evaluated[index].bounds)) return;
                if (tree.left != null) {
                    Visit(index, tree.left, movingPair);
                    Visit(index, tree.right, movingPair);
                    return;
                }
                int other = tree.shape;
                int a = shapes[index].node, b = shapes[other].node;
                if (a == b || movingPair && other <= index) return;
                var pair = (Math.Min(a, b), Math.Max(a, b));
                if (!reported.Contains(pair) && EvaluatePair(index, other, out var hit)) {
                    reported.Add(pair);
                    report(shapes[index].body, shapes[other].body, Locate(index, other, hit));
                }
            }
        }

        private void Evaluate(Func<GameObject, Pose> displacement) {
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
        }

        private int FindOverlap(int index, BoundsNode tree, bool movingPair, out Intersection intersection) {
            intersection = default;
            if (tree == null || !tree.bounds.Intersects(evaluated[index].bounds)) return -1;
            if (tree.left != null) {
                int found = FindOverlap(index, tree.left, movingPair, out intersection);
                return found >= 0 ? found : FindOverlap(index, tree.right, movingPair, out intersection);
            }
            int other = tree.shape;
            if (movingPair && other <= index || shapes[index].node == shapes[other].node) return -1;
            var first = evaluated[index].motion;
            var second = evaluated[other].motion;
            // Bodies undergoing the same rigid motion cannot gain a new collision.
            if (first.position.Equals(second.position) && first.rotation.Equals(second.rotation)) return -1;
            if (StartedOverlapping(index, other)) return -1;
            return EvaluatePair(index, other, out intersection) ? other : -1;
        }

        private bool EvaluatePair(int index, int other, out Intersection intersection) {
            ref var first = ref evaluated[index];
            ref var second = ref evaluated[other];
            if (shapes[index].geometry != null && shapes[other].geometry != null && !second.inverted) {
                second.inverse = second.mesh.inverse;
                second.inverted = true;
            }
            return Intersects(index, other, first.pose, second.pose, first.mesh, second.inverse, out intersection);
        }

        private bool StartedOverlapping(int a, int b) {
            var first = shapes[a];
            var second = shapes[b];
            if (!first.bounds.Intersects(second.bounds)) return false;
            var pair = (a, b);
            if (!startingOverlaps.TryGetValue(pair, out bool overlap)) {
                overlap = Intersects(a, b, first.start, second.start, first.meshToWorld,
                    first.geometry != null && second.geometry != null ? second.meshToWorld.inverse : default, out _);
                startingOverlaps.Add(pair, overlap);
            }
            return overlap;
        }

        private bool Intersects(int a, int b, Pose first, Pose second, Matrix4x4 firstMesh, Matrix4x4 secondInverse,
            out Intersection intersection) {
            intersection = default;
            var shapeA = shapes[a];
            var shapeB = shapes[b];
            if (shapeA.geometry != null && shapeB.geometry != null)
                return Surface(shapeA.geometry).Crosses(Surface(shapeB.geometry), secondInverse * firstMesh, out intersection.meshPoint);
            return Physics.ComputePenetration(shapeA.collider, first.position, first.rotation,
                shapeB.collider, second.position, second.rotation, out intersection.direction, out intersection.depth) && intersection.depth > .001f;
        }

        private MechanismSimulation.InterferenceLocation Locate(int a, int b, Intersection intersection) {
            var first = evaluated[a];
            var second = evaluated[b];
            if (shapes[a].geometry != null && shapes[b].geometry != null)
                return new MechanismSimulation.InterferenceLocation(second.mesh.MultiplyPoint3x4(intersection.meshPoint), estimated: false);
            if (shapes[a].collider is BoxCollider firstBox && shapes[b].collider is BoxCollider secondBox) {
                var firstBoxToWorld = BoxToWorld(firstBox, first);
                var secondBoxToWorld = BoxToWorld(secondBox, second);
                if (ClipBoxEdges(secondBoxToWorld, firstBoxToWorld.inverse, out var point) ||
                    ClipBoxEdges(firstBoxToWorld, secondBoxToWorld.inverse, out point))
                    return new MechanismSimulation.InterferenceLocation(point, estimated: false);
            }

            // Unity returns a separating vector, not a contact point. Move the
            // first shape by that vector in the query only, then find opposing
            // points on the two nearly touching surfaces.
            var separation = intersection.direction * (intersection.depth + .0001f);
            var seed = (Vector3.Max(first.bounds.min, second.bounds.min) + Vector3.Min(first.bounds.max, second.bounds.max)) * .5f;
            var pointOnSecond = seed;
            for (int i = 0; i < 24; i++) {
                if (!ClosestPoint(a, first, separation, pointOnSecond, out var pointOnFirst) ||
                    !ClosestPoint(b, second, Vector3.zero, pointOnFirst, out var candidate)) break;
                if ((candidate - pointOnFirst).sqrMagnitude <= .002f * .002f)
                    return new MechanismSimulation.InterferenceLocation(candidate, estimated: false);
                // For shallow angles, alternating projections can approach the
                // separated contact slowly. A point on the original overlap is
                // already a surface witness at the rejected pose.
                if (ClosestPoint(a, first, Vector3.zero, candidate, out var original) && (candidate - original).sqrMagnitude < 1e-8f)
                    return new MechanismSimulation.InterferenceLocation(candidate, estimated: false);
                if ((candidate - pointOnSecond).sqrMagnitude < 1e-10f) break;
                pointOnSecond = candidate;
            }
            return new MechanismSimulation.InterferenceLocation(seed, estimated: true);
        }

        private static Matrix4x4 BoxToWorld(BoxCollider box, EvaluatedShape shape) => Matrix4x4.TRS(
            shape.mesh.MultiplyPoint3x4(box.center), shape.pose.rotation, Vector3.Scale(box.size, box.transform.lossyScale));

        // In normalized box space each edge runs from -.5 to .5 along one axis.
        // Clip the source edges against the target volume and report a point on
        // the overlapping segment. Try the obstacle's edges first for a stable
        // marker even when the obstacle is much smaller than the moving body.
        private static bool ClipBoxEdges(Matrix4x4 sourceToWorld, Matrix4x4 worldToTarget, out Vector3 point) {
            var toTarget = worldToTarget * sourceToWorld;
            for (int edgeAxis = 0; edgeAxis < 3; edgeAxis++) {
                var edge = Vector3.zero;
                edge[edgeAxis] = 1;
                for (int corner = 0; corner < 4; corner++) {
                    var start = Vector3.one * -.5f;
                    start[(edgeAxis + 1) % 3] += corner & 1;
                    start[(edgeAxis + 2) % 3] += corner >> 1;
                    if (ClipToUnitBox(toTarget.MultiplyPoint3x4(start), toTarget.MultiplyVector(edge), out float parameter)) {
                        point = sourceToWorld.MultiplyPoint3x4(start + parameter * edge);
                        return true;
                    }
                }
            }
            point = default;
            return false;
        }

        private static bool ClipToUnitBox(Vector3 start, Vector3 span, out float midpoint) {
            midpoint = 0;
            float enter = 0, exit = 1;
            for (int axis = 0; axis < 3; axis++) {
                if (Mathf.Abs(span[axis]) < 1e-7f) {
                    if (Mathf.Abs(start[axis]) > .5f) return false;
                    continue;
                }
                float first = (-.5f - start[axis]) / span[axis];
                float second = (.5f - start[axis]) / span[axis];
                enter = Mathf.Max(enter, Mathf.Min(first, second));
                exit = Mathf.Min(exit, Mathf.Max(first, second));
                if (enter > exit) return false;
            }
            midpoint = (enter + exit) * .5f;
            return true;
        }

        private bool ClosestPoint(int index, EvaluatedShape shape, Vector3 offset, Vector3 query, out Vector3 point) {
            var source = shapes[index];
            if (source.collider is BoxCollider or CapsuleCollider or SphereCollider or MeshCollider { convex: true }) {
                point = Physics.ClosestPoint(query, source.collider, shape.pose.position + offset, shape.pose.rotation);
                return true;
            }
            if (source.geometry != null)
                return Surface(source.geometry).ClosestPoint(Matrix4x4.Translate(offset) * shape.mesh, query, out point);
            point = default;
            return false;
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

            internal bool Crosses(MeshSurface other, Matrix4x4 toOther, out Vector3 point) {
                point = default;
                return root != null && other.root != null && RegionsCross(root, other.root, other, toOther, out point);
            }

            private bool RegionsCross(Region a, Region b, MeshSurface other, Matrix4x4 map, out Vector3 point) {
                point = default;
                if (!TransformBounds(map, a.bounds).Intersects(b.bounds)) return false;
                if (a.left != null && (b.left == null || a.count >= b.count))
                    return RegionsCross(a.left, b, other, map, out point) || RegionsCross(a.right, b, other, map, out point);
                if (b.left != null)
                    return RegionsCross(a, b.left, other, map, out point) || RegionsCross(a, b.right, other, map, out point);
                for (int i = a.start; i < a.start + a.count; i++) {
                    var mapped = TransformTriangle(map, triangles[i]);
                    for (int j = b.start; j < b.start + b.count; j++) {
                        var target = other.triangles[j];
                        if (!mapped.bounds.Intersects(target.bounds)) continue;
                        if (CrossesInterior(mapped.a, mapped.b, target, out point) || CrossesInterior(mapped.b, mapped.c, target, out point) ||
                            CrossesInterior(mapped.c, mapped.a, target, out point) || CrossesInterior(target.a, target.b, mapped, out point) ||
                            CrossesInterior(target.b, target.c, mapped, out point) || CrossesInterior(target.c, target.a, mapped, out point)) return true;
                    }
                }
                return false;
            }

            private static bool CrossesInterior(Vector3 a, Vector3 b, Triangle face, out Vector3 point) {
                point = default;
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
                if (t <= margin || t >= 1 - margin || u <= margin || v <= margin || u + v >= 1 - margin) return false;
                point = a + t * line;
                return true;
            }

            internal bool ClosestPoint(Matrix4x4 map, Vector3 query, out Vector3 point) {
                point = default;
                if (root == null) return false;
                float nearest = float.PositiveInfinity;
                ClosestPoint(root, map, query, ref nearest, ref point);
                return nearest < float.PositiveInfinity;
            }

            private void ClosestPoint(Region region, Matrix4x4 map, Vector3 query, ref float nearest, ref Vector3 point) {
                if (TransformBounds(map, region.bounds).SqrDistance(query) >= nearest) return;
                if (region.left != null) {
                    var first = region.left;
                    var second = region.right;
                    if (TransformBounds(map, first.bounds).SqrDistance(query) > TransformBounds(map, second.bounds).SqrDistance(query))
                        (first, second) = (second, first);
                    ClosestPoint(first, map, query, ref nearest, ref point);
                    ClosestPoint(second, map, query, ref nearest, ref point);
                    return;
                }
                for (int i = region.start; i < region.start + region.count; i++) {
                    var candidate = NearestOnTriangle(TransformTriangle(map, triangles[i]), query);
                    float distance = (candidate - query).sqrMagnitude;
                    if (distance >= nearest) continue;
                    nearest = distance;
                    point = candidate;
                }
            }

            private static Vector3 NearestOnTriangle(Triangle triangle, Vector3 query) {
                var (a, b, c) = (triangle.a, triangle.b, triangle.c);
                var normal = Vector3.Cross(b - a, c - a).normalized;
                var projected = query - Vector3.Dot(query - a, normal) * normal;
                if (normal.sqrMagnitude > 0 && OnLeft(a, b) && OnLeft(b, c) && OnLeft(c, a)) return projected;
                var ab = NearestOnSegment(a, b, query);
                var bc = NearestOnSegment(b, c, query);
                var ca = NearestOnSegment(c, a, query);
                if ((bc - query).sqrMagnitude < (ab - query).sqrMagnitude) ab = bc;
                return (ca - query).sqrMagnitude < (ab - query).sqrMagnitude ? ca : ab;

                bool OnLeft(Vector3 start, Vector3 end) => Vector3.Dot(Vector3.Cross(end - start, projected - start), normal) >= 0;
            }

            private static Vector3 NearestOnSegment(Vector3 start, Vector3 end, Vector3 query) {
                var span = end - start;
                return start + span * Mathf.Clamp01(Vector3.Dot(query - start, span) / Mathf.Max(span.sqrMagnitude, 1e-20f));
            }

            private static Triangle TransformTriangle(Matrix4x4 map, Triangle triangle) => new(
                map.MultiplyPoint3x4(triangle.a), map.MultiplyPoint3x4(triangle.b), map.MultiplyPoint3x4(triangle.c));
        }
    }
}
