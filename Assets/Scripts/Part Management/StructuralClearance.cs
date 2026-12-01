using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Protobot {
    internal static class StructuralClearance {
        internal const float Diameter = .375f;
        private const string Prefix = "hs-sheet-clearance:";

        private static bool IsSheet(string family) => family is "ANGL" or "CCHL" or "UCHL" or "RAIL" or "RAILS" or "BSPT" or "GSET";

        internal static bool StateChanged(string id, string before, string after) =>
            id != null && (id.StartsWith("PLTE-", StringComparison.Ordinal) || IsSheet(id.Split('-')[0])) &&
            (before ?? "") != (after ?? "");

        internal static bool TryAdd(HoleData selection, out string state) {
            state = null;
            if (selection?.part == null || selection.source == null ||
                !selection.part.TryGetComponent<SavedObject>(out var saved) || !saved.gameObject.activeInHierarchy || saved.gameObject.IsDeleted()) return false;
            if (saved.nameId == "PLTE") return PlatePartGenerator.TryAddHighStrengthClearance(selection, out state);
            if (!IsSheet(saved.nameId) || !selection.source.TryGetComponent<HoleCollider>(out var hole)) return false;
            var keys = Read(saved.state);
            Physics.SyncTransforms();
            if (!keys.Add(Key(hole, saved)) || !SheetClearanceMesh.TryMeasure(hole, out _)) return false;
            state = Prefix + string.Join(";", keys.OrderBy(key => key, StringComparer.Ordinal));
            return true;
        }

        internal static void Apply(GameObject body, string state) {
            if (body == null || state?.StartsWith(Prefix, StringComparison.Ordinal) != true ||
                !body.TryGetComponent<SavedObject>(out var saved) || !IsSheet(saved.nameId)) return;
            var keys = Read(state);
            Physics.SyncTransforms();
            var cuts = body.GetComponentsInChildren<HoleCollider>().Where(hole => keys.Contains(Key(hole, saved)))
                .Select(hole => (hole, fits: SheetClearanceMesh.TryMeasure(hole, out var patch), patch)).Where(cut => cut.fits).ToArray();
            if (cuts.Length == 0) return;

            var filter = body.GetComponent<MeshFilter>();
            var collider = body.GetComponent<MeshCollider>();
            var mesh = SheetClearanceMesh.Cut(filter.sharedMesh, cuts.Select(cut => cut.patch));
            filter.sharedMesh = mesh;
            collider.sharedMesh = mesh;
            foreach (var (hole, _, patch) in cuts) {
                var center = patch.frame.position + patch.frame.rotation * new Vector3(0, 0, (patch.back + patch.front) * .5f);
                hole.transform.localPosition = center;
                hole.SetRoundBore(Diameter, patch.front - patch.back);
            }
        }

        private static HashSet<string> Read(string state) => state?.StartsWith(Prefix, StringComparison.Ordinal) == true
            ? state.Substring(Prefix.Length).Split(';').ToHashSet(StringComparer.Ordinal) : new HashSet<string>(StringComparer.Ordinal);

        private static string Key(HoleCollider hole, SavedObject saved) {
            var position = saved.GeometryLocal(hole.transform.localPosition);
            var axis = saved.GeometryLocal(hole.transform.localRotation * Vector3.forward);
            // Opposite faces select the same bore. Including its axis distinguishes two intersecting wall rows.
            var direction = new Vector3Int(Coordinate(axis.x), Coordinate(axis.y), Coordinate(axis.z));
            int firstComponent = direction.x != 0 ? direction.x : direction.y != 0 ? direction.y : direction.z;
            if (firstComponent < 0) direction = -direction;
            static int Coordinate(float value) => Mathf.RoundToInt(value * 10000);
            return $"{Coordinate(position.x)},{Coordinate(position.y)},{Coordinate(position.z)},{direction.x},{direction.y},{direction.z}";
        }
    }
}
