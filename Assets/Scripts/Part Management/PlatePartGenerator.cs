using System;
using System.Collections.Generic;
using System.Linq;
using Parts_List;
using UnityEngine;
using UnityEngine.Rendering;

namespace Protobot {
    public class PlatePartGenerator : PartGenerator {
        private const string ClearancePrefix = "hs-clearance:";
        private const float ClearanceDiameter = .375f;
        [SerializeField] private GameObject plateTemplate;
        [SerializeField] private HoleCollider plateHole;
        
        [SerializeField] private Material material;
        
        private List<string> EmptyList => new List<string>{" "};
        public override List<string> GetParam1Options() => EmptyList;

        public override List<string> GetParam2Options() => EmptyList;

        private int Length => int.Parse(param1.value);
        private int Width => int.Parse(param2.value);
        
        private int HoleCount => Length * Width;

        public override bool TryGetPlacementHole(out Pose pose, out float depth) {
            var position = plateHole.transform.localPosition;
            position.x = GetPos((Length - 1) / 2, Length);
            position.y = GetPos((Width - 1) / 2, Width);
            pose = new Pose(position, plateHole.transform.rotation);
            depth = plateHole.transform.TransformVector(Vector3.forward).magnitude;
            return true;
        }

        private float GetPos(int val, int max) => 0.5f * ((-max + 1) / 2f + val);

        public override Mesh GetMesh() => GetMesh(new HashSet<Vector2Int>());

        private Mesh GetMesh(HashSet<Vector2Int> clearances) {
            CombineInstance[] combine = new CombineInstance[HoleCount];
            var stock = plateTemplate.GetComponent<MeshFilter>();
            var drilled = clearances.Count > 0 ? CreateClearanceTile(plateHole.transform.localScale.z) : null;
            var i = 0;
            for (var x = 0; x < Length; x++) {
                for (var y = 0; y < Width; y++) {
                    var px = GetPos(x, Length);
                    var py = GetPos(y, Width);
                    bool enlarged = clearances.Contains(HoleKey(new Vector3(px, py, 0)));
                    combine[i].mesh = enlarged ? drilled : stock.sharedMesh;
                    var tMatrix = enlarged ? Matrix4x4.identity : stock.transform.localToWorldMatrix;
                    tMatrix[0, 3] = px;
                    tMatrix[1, 3] = py;
                    tMatrix[2, 3] = 0; // resets Z pos
                    
                    combine[i].transform = tMatrix;

                    i++;
                }
            }
            
            var newMesh = new Mesh {
                indexFormat = IndexFormat.UInt32
            };
            
            newMesh.CombineMeshes(combine);
            newMesh.RecalculateNormals();
            if (drilled != null) {
                if (Application.isPlaying) Destroy(drilled); else DestroyImmediate(drilled);
            }
            return newMesh;
        }

        public override GameObject Generate(Vector3 position, Quaternion rotation) => Generate(position, rotation, null);

        internal GameObject Generate(Vector3 position, Quaternion rotation, string state) {
            var newPart = new GameObject("Plate (" + Length + "x" + Width + ")");
            
            var clearances = ReadClearances(state);
            Mesh mesh = GetMesh(clearances);
            newPart.AddComponent<MeshFilter>().sharedMesh = mesh;
            newPart.AddComponent<MeshCollider>().sharedMesh = mesh;
            
            newPart.AddComponent<MeshRenderer>().material = material;
            
            GenerateHoles(newPart, clearances);

            newPart.transform.position = position;
            newPart.transform.rotation = rotation;
    
            var partList = newPart.AddComponent<PartName>();

            partList.name = newPart.name;
            partList.weightInGrams = Length * Width * .53f;
            
            RemoveDataScripts(newPart);
            SetId(newPart);
            newPart.GetComponent<SavedObject>().state = state;
            
            return newPart;
        }
        
        private void GenerateHoles(GameObject obj, HashSet<Vector2Int> clearances) {
            for (var x = 0; x < Length; x++) {
                for (var y = 0; y < Width; y++) {
                    var pos = plateHole.transform.localPosition;
                    pos.x = GetPos(x, Length); // correctly positions hole
                    pos.y = GetPos(y, Width); // correctly positions hole

                    var rot = plateHole.transform.rotation;

                    var hole = Instantiate(plateHole, pos, rot, obj.transform);
                    if (clearances.Contains(HoleKey(pos))) {
                        var round = HoleShapes.instance.GetShapeMesh("circle");
                        var size = Vector2.one * ClearanceDiameter;
                        hole.transform.localScale = new Vector3(size.x, size.y, hole.transform.localScale.z);
                        hole.GetComponent<MeshCollider>().sharedMesh = round;
                        hole.holeData.shape = round;
                        hole.holeData.size = size;
                    }
                }
            }
        }

        internal static bool TryAddHighStrengthClearance(HoleData hole, out string state) {
            state = null;
            var saved = hole?.part != null ? hole.part.GetComponent<SavedObject>() : null;
            if (saved == null || saved.nameId != "PLTE" || hole.source == null || hole.source.parent != saved.transform) return false;
            var clearances = ReadClearances(saved.state);
            if (!clearances.Add(HoleKey(saved.GeometryLocal(hole.source.localPosition)))) return false;
            state = ClearancePrefix + string.Join(";", clearances.OrderBy(key => key.x).ThenBy(key => key.y).Select(key => $"{key.x},{key.y}"));
            return true;
        }

        private static Vector2Int HoleKey(Vector3 position) => new(Mathf.RoundToInt(4 * position.x), Mathf.RoundToInt(4 * position.y));

        private static HashSet<Vector2Int> ReadClearances(string state) {
            var clearances = new HashSet<Vector2Int>();
            if (state?.StartsWith(ClearancePrefix, StringComparison.Ordinal) != true) return clearances;
            foreach (var coordinate in state.Substring(ClearancePrefix.Length).Split(';')) {
                var values = coordinate.Split(',');
                if (values.Length == 2 && int.TryParse(values[0], out int x) && int.TryParse(values[1], out int y))
                    clearances.Add(new Vector2Int(x, y));
            }
            return clearances;
        }

        private static Mesh CreateClearanceTile(float thickness) {
            const int sides = 32;
            var profile = new Vector3[4 * sides];
            var vertices = new List<Vector3>(16 * sides);
            var triangles = new List<int>(24 * sides);
            for (int i = 0; i < sides; i++) {
                float angle = i * (2 * Mathf.PI / sides);
                var ray = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                var inner = ray * (ClearanceDiameter * .5f);
                var outer = ray * (.25f / Mathf.Max(Mathf.Abs(ray.x), Mathf.Abs(ray.y)));
                float z = thickness * .5f;
                profile[i] = new Vector3(inner.x, inner.y, -z);
                profile[i + sides] = new Vector3(outer.x, outer.y, -z);
                profile[i + sides * 2] = new Vector3(inner.x, inner.y, z);
                profile[i + sides * 3] = new Vector3(outer.x, outer.y, z);
            }
            for (int i = 0; i < sides; i++) {
                int next = (i + 1) % sides;
                Quad(i, next, next + sides, i + sides);
                Quad(i + 2 * sides, i + 3 * sides, next + 3 * sides, next + 2 * sides);
                Quad(i, i + 2 * sides, next + 2 * sides, next);
                Quad(i + sides, next + sides, next + 3 * sides, i + 3 * sides);
            }
            var mesh = new Mesh { vertices = vertices.ToArray(), triangles = triangles.ToArray() };
            mesh.RecalculateNormals();
            return mesh;

            void Quad(int a, int b, int c, int d) {
                int first = vertices.Count;
                vertices.Add(profile[a]); vertices.Add(profile[b]); vertices.Add(profile[c]); vertices.Add(profile[d]);
                triangles.Add(first); triangles.Add(first + 1); triangles.Add(first + 2);
                triangles.Add(first); triangles.Add(first + 2); triangles.Add(first + 3);
            }
        }
    }
}
