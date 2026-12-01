using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace Protobot {
    internal static class SheetClearanceMesh {
        private const float FaceTolerance = .001f;
        private const float RayMargin = .025f;
        private const int Sides = 32;
        private const float Radius = StructuralClearance.Diameter * .5f;

        internal struct Patch {
            internal Pose frame;
            internal float back, front;
        }

        // Use the physical panel faces. The marker only identifies which wall to sample.
        internal static bool TryMeasure(HoleCollider hole, out Patch patch) {
            patch = default;
            var body = hole.holeData?.part;
            var square = HoleShapes.instance.GetShapeMesh("square");
            var circle = HoleShapes.instance.GetShapeMesh("circle");
            if (body == null || hole.holeType != HoleCollider.HoleType.Normal || hole.holeData.shape != square && hole.holeData.shape != circle ||
                Mathf.Abs(hole.holeData.size.x - hole.holeData.size.y) > .004f || hole.holeData.size.x < .15f || hole.holeData.size.x > .19f ||
                !body.TryGetComponent<MeshFilter>(out var filter) || !body.TryGetComponent<MeshCollider>(out var collider) ||
                filter.sharedMesh == null || !filter.sharedMesh.isReadable || filter.sharedMesh.subMeshCount != 1 ||
                collider.convex || filter.sharedMesh != collider.sharedMesh) return false;

            var bore = hole.transform;
            var center = bore.position;
            var axis = bore.forward;
            float extent = hole.WorldHalfDepth + RayMargin;
            float front = 0, back = 0;
            // The cut must lie wholly on one planar wall. Probe the rim and the material around the stock bore.
            for (int i = 0; i < Sides; i++) {
                var ray = Radial(i);
                if (!Probe(ray * (Radius + FaceTolerance), i == 0) ||
                    !Probe(ray * .15f, false)) return false;
            }
            if (front - back <= FaceTolerance || front - back > 2 * extent) return false;
            patch = new Patch {
                frame = new Pose(bore.localPosition, bore.localRotation),
                back = back,
                front = front
            };
            return true;

            bool Probe(Vector2 offset, bool first) {
                var point = center + bore.right * offset.x + bore.up * offset.y;
                if (!collider.Raycast(new Ray(point + axis * extent, -axis), out var outer, 2 * RayMargin) ||
                    !collider.Raycast(new Ray(point - axis * extent, axis), out var inner, 2 * RayMargin) ||
                    Vector3.Dot(outer.normal, axis) < .999f || Vector3.Dot(inner.normal, axis) > -.999f) return false;
                float upper = extent - outer.distance, lower = inner.distance - extent;
                if (first) { front = upper; back = lower; }
                return Mathf.Abs(upper - front) <= FaceTolerance && Mathf.Abs(lower - back) <= FaceTolerance;
            }
        }

        internal static Mesh Cut(Mesh stock, IEnumerable<Patch> patches) {
            var positions = stock.vertices;
            var normals = stock.normals;
            var uv = stock.uv;
            var triangles = new List<int>(stock.triangles);
            var vertices = positions.Select((position, i) => new Vertex {
                position = position, normal = normals.Length == positions.Length ? normals[i] : Vector3.zero,
                uv = uv.Length == positions.Length ? uv[i] : Vector2.zero
            }).ToList();
            foreach (var patch in patches) {
                var frame = patch.frame;
                var rotation = frame.rotation;
                var center = frame.position;
                var right = rotation * Vector3.right;
                var up = rotation * Vector3.up;
                var axis = rotation * Vector3.forward;
                var planes = new Plane[Sides + 2];
                planes[0] = new Plane(axis, center + axis * (patch.front + FaceTolerance));
                planes[1] = new Plane(-axis, center + axis * (patch.back - FaceTolerance));
                float apothem = Radius * Mathf.Cos(Mathf.PI / Sides);
                for (int i = 0; i < Sides; i++) {
                    var radial = (Radial(i) + Radial(i + 1)).normalized;
                    var outward = right * radial.x + up * radial.y;
                    planes[i + 2] = new Plane(outward, center + outward * apothem);
                }
                var halfSize = (Abs(right) + Abs(up)) * Radius + Abs(axis) * ((patch.front - patch.back) * .5f + FaceTolerance);
                var cutBounds = new Bounds(center + axis * ((patch.front + patch.back) * .5f), 2 * halfSize);
                var remaining = new List<int>(triangles.Count);
                for (int i = 0; i < triangles.Count; i += 3) {
                    var a = vertices[triangles[i]];
                    var b = vertices[triangles[i + 1]];
                    var c = vertices[triangles[i + 2]];
                    var lower = Vector3.Min(a.position, Vector3.Min(b.position, c.position));
                    var upper = Vector3.Max(a.position, Vector3.Max(b.position, c.position));
                    if (!cutBounds.Intersects(new Bounds((lower + upper) * .5f, upper - lower)) ||
                        planes.Any(plane => Outside(plane, a) && Outside(plane, b) && Outside(plane, c))) {
                        remaining.Add(triangles[i]); remaining.Add(triangles[i + 1]); remaining.Add(triangles[i + 2]);
                        continue;
                    }
                    // Keep the portions outside each plane, then further clip only the still-inside polygon.
                    var inside = new List<Vertex> { a, b, c };
                    foreach (var plane in planes) {
                        if (inside.Count < 3) break;
                        var outside = new List<Vertex>();
                        inside = Split(inside, plane, outside);
                        Append(outside, remaining);
                    }
                }
                triangles = remaining;
                AppendBore(patch);
            }
            var mesh = new Mesh { name = stock.name + " with HS clearance", indexFormat = IndexFormat.UInt32 };
            mesh.SetVertices(vertices.Select(vertex => vertex.position).ToList());
            mesh.SetTriangles(triangles, 0);
            mesh.SetUVs(0, vertices.Select(vertex => vertex.uv).ToList());
            if (normals.Length == positions.Length) mesh.SetNormals(vertices.Select(vertex => vertex.normal).ToList());
            else mesh.RecalculateNormals();
            return mesh;

            void Append(IReadOnlyList<Vertex> coordinates, List<int> output) {
                if (coordinates.Count < 3) return;
                int start = vertices.Count;
                vertices.AddRange(coordinates);
                for (int i = 1; i < coordinates.Count - 1; i++) {
                    if (Vector3.Cross(coordinates[i].position - coordinates[0].position,
                        coordinates[i + 1].position - coordinates[0].position).sqrMagnitude < 1e-16f) continue;
                    output.Add(start); output.Add(start + i); output.Add(start + i + 1);
                }
            }
            void AppendBore(Patch patch) {
                var frame = patch.frame;
                for (int i = 0; i < Sides; i++) {
                    var a = Radial(i);
                    var b = Radial(i + 1);
                    var normal = frame.rotation * (Vector3)(-a - b).normalized;
                    Append(new[] { At(b, patch.back, normal), At(a, patch.back, normal), At(a, patch.front, normal), At(b, patch.front, normal) }, triangles);
                }
                Vertex At(Vector2 point, float z, Vector3 normal) => new() {
                    position = frame.position + frame.rotation * new Vector3(point.x * Radius, point.y * Radius, z), normal = normal, uv = point
                };
            }
        }

        private static List<Vertex> Split(List<Vertex> vertices, Plane plane, List<Vertex> outside) {
            var inside = new List<Vertex>();
            var previous = vertices[^1];
            float priorDistance = plane.GetDistanceToPoint(previous.position);
            foreach (var current in vertices) {
                float distance = plane.GetDistanceToPoint(current.position);
                if ((priorDistance > 0) != (distance > 0)) {
                    var cut = Vertex.Lerp(previous, current, priorDistance / (priorDistance - distance));
                    inside.Add(cut); outside.Add(cut);
                }
                (distance > 0 ? outside : inside).Add(current);
                previous = current;
                priorDistance = distance;
            }
            return inside;
        }

        private static bool Outside(Plane plane, Vertex vertex) => plane.GetDistanceToPoint(vertex.position) > 0;
        private static Vector3 Abs(Vector3 vector) => new(Mathf.Abs(vector.x), Mathf.Abs(vector.y), Mathf.Abs(vector.z));

        private static Vector2 Radial(int i) {
            float angle = (i % Sides) * (2 * Mathf.PI / Sides);
            return new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
        }

        private struct Vertex {
            internal Vector3 position, normal;
            internal Vector2 uv;

            internal static Vertex Lerp(Vertex a, Vertex b, float t) => new() {
                position = Vector3.LerpUnclamped(a.position, b.position, t),
                normal = Vector3.LerpUnclamped(a.normal, b.normal, t).normalized,
                uv = Vector2.LerpUnclamped(a.uv, b.uv, t)
            };
        }
    }
}
