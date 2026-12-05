using System;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace Protobot.Simulation {
    internal static class VexDynamicsDefaults {
        internal const double MetersPerInch = .0254;
        private const double KilogramsPerPound = .45359237;
        private static readonly ConditionalWeakTable<Mesh, MeshVolume> volumes = new();

        internal static bool TryMotor(string id, int cartridgeRpm, out double rpm, out double torque) {
            rpm = torque = 0;
            if (id == "MOTR-5.5W") {
                rpm = 200;
                torque = .5;
                return true;
            }
            if (id is not ("MOTR" or "MOTR-11W") || cartridgeRpm is not (100 or 200 or 600)) return false;
            rpm = cartridgeRpm;
            // VEX quotes stall torque at 100 RPM. Scale by gear ratio for the other cartridges.
            torque = 2.1 * 100 / rpm;
            return true;
        }

        internal static bool TryBody(GameObject body, double fallbackMass, out DynamicsBodyProperties result, out string source) {
            result = default;
            source = null;
            if (body == null) return false;
            string id = body.GetComponent<SavedObject>()?.id ?? "";
            double mass = id switch {
                "MOTR" or "MOTR-11W" => .155,
                "MOTR-5.5W" => .114,
                "BRAN" => .285,
                "BTRY" => .350,
                "OMNI-V2-2.00in" => .090,
                "OMNI-V1-2.75in" or "OMNI-2.75in" => .070,
                "OMNI-V2-3.25in" => .060,
                "OMNI-V1-4.00in" or "OMNI-4.00in" => .105,
                "TWHL-V1-2.75in" or "TWHL-2.75in" => .050,
                "TWHL-V2-2.75in" => .044,
                "TWHL-V2-3.25in" => .058,
                "TWHL-V1-4.00in" or "TWHL-4.00in" => .090,
                "TWHL-V2-4.00in" => .074,
                "MECN" or "MECN-4" => .186,
                "GEAR-High Strength v2-36T" => .00544,
                "GEAR-High Strength v2-60T" => .015,
                "GEAR-High Strength-84T" or "GEAR-High Strength v2-84T" => .035,
                "BRNG-Normal" => .05 * KilogramsPerPound / 10,
                "BRNG-Low Profile" => .03 * KilogramsPerPound / 10,
                "BRNG-Collar Retainer" => .04 * KilogramsPerPound / 10,
                "WBRK" => .190 * KilogramsPerPound,
                "WDRM" => .024 * KilogramsPerPound,
                "WRAT" => .012 * KilogramsPerPound,
                "WPAW" => .002 * KilogramsPerPound,
                "PULY" => .006 * KilogramsPerPound,
                _ => 0
            };

            var transform = body.transform;
            var inverse = Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one).inverse;
            Bounds? box = null;
            double estimated = 0;
            bool complete = true, assumedAluminum = false;
            foreach (var renderer in PartColors.Renderers(body)) {
                var filter = renderer.GetComponent<MeshFilter>();
                var geometry = filter.sharedMesh;
                var local = inverse * filter.transform.localToWorldMatrix;
                var bounds = SimulationInterference.TransformBounds(local, geometry.bounds);
                if (box is not Bounds combined) box = bounds;
                else { combined.Encapsulate(bounds); box = combined; }
                if (mass > 0 || !complete) continue;
                var density = Density(id, renderer, out bool aluminum);
                assumedAluminum |= aluminum;
                var volume = density > 0 && geometry.isReadable ? volumes.GetValue(geometry, MeasureVolume).CubicInches : 0;
                if (volume <= 0) { complete = false; continue; }
                estimated += volume * Math.Abs(local.determinant) * density * Math.Pow(MetersPerInch, 3);
            }
            if (box is not Bounds localBounds || localBounds.size.sqrMagnitude < 1e-7f) return false;

            if (mass > 0) source = id.StartsWith("BRNG-", StringComparison.Ordinal) ? "VEX pack weight per bearing" : "VEX published mass";
            else if (complete && estimated > 0) { mass = estimated; source = assumedAluminum ? "CAD volume × assumed aluminum density" : "CAD volume × material density"; }
            else if ((mass = EstimateChannel(id)) > 0) source = "Scaled VEX aluminum channel mass";
            else if ((mass = EstimateSpacer(id, localBounds.size)) > 0) source = "Spacer dimensions × material density";
            else { mass = fallbackMass; source = "Assumed mass"; }
            var meters = localBounds.size * (float)MetersPerInch;
            var square = Vector3.Scale(meters, meters);
            var inertia = (float)(mass / 12) * new Vector3(square.y + square.z, square.x + square.z, square.x + square.y);
            result = new DynamicsBodyProperties(mass, localBounds.center, inertia);
            if (result.Valid) return true;
            source = null;
            return false;
        }

        private static double EstimateChannel(string id) {
            var fields = id.Split('-');
            if (fields.Length != 3 || fields[0] != "CCHL" ||
                !int.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out int holes) || holes <= 0) return 0;
            double referenceWeight = fields[1] switch { "1x2" => .157, "1x3" => .235, "1x5" => .298, _ => 0 };
            // The width parameter counts half-inch hole pitches in Protobot. The
            // catalog geometry doesn't encode physical stock material for these channels.
            return referenceWeight * KilogramsPerPound * holes / 35;
        }

        private static double EstimateSpacer(string id, Vector3 dimensions) {
            double radiusX = dimensions.x / 2, radiusY = dimensions.y / 2;
            double area = Math.PI * radiusX * radiusY;
            // The 3/8-inch nylon variant's authored .194-inch physical bore
            // differs from its .200-inch snapping bore.
            double boreArea;
            double density;
            if (id.StartsWith("SPCR-Nylon 3/8 OD-", StringComparison.Ordinal)) {
                boreArea = Math.PI * .097 * .097 * (dimensions.x * dimensions.y) / (.375 * .375);
                density = 1140;
            }
            else if (id.StartsWith("SPCR-High Strength-", StringComparison.Ordinal)) {
                boreArea = .25 * .25 * (dimensions.x * dimensions.y) / (.39 * .39);
                density = 1410;
            }
            else return 0;
            return Math.Max(0, area - boreArea) * dimensions.z * density * Math.Pow(MetersPerInch, 3);
        }

        // Standard engineering densities in kg/m³. Finish colors only identify the
        // catalog's original Unity material. User paint changes its color, not its name.
        private static double Density(string id, MeshRenderer renderer, out bool assumedAluminum) {
            assumedAluminum = false;
            if (id.StartsWith("SHFT-", StringComparison.Ordinal) || id.StartsWith("SCRW-", StringComparison.Ordinal)) return 7850;
            if (id is "CLMP-Clamping-High Strength" or "CLMP-Clamping-Low Profile HS") return 1350;
            if (id.StartsWith("SPCR-High Strength-", StringComparison.Ordinal) ||
                id.StartsWith("SPKT-High Strength-", StringComparison.Ordinal) ||
                id.StartsWith("MCMS-Rack", StringComparison.Ordinal)) return 1410;
            if (id.StartsWith("GEAR-Normal-", StringComparison.Ordinal)) return 1410;
            if (id is "GEAR-High Strength v2-24T" || id.StartsWith("GEAR-Metal-", StringComparison.Ordinal)) return 7850;
            if (id.StartsWith("GEAR-High Strength", StringComparison.Ordinal) && id.EndsWith("-12T", StringComparison.Ordinal)) return 7850;
            if (id.StartsWith("GEAR-High Strength", StringComparison.Ordinal)) return 1410;
            if (id.StartsWith("MCMS-Bevel Gear", StringComparison.Ordinal) ||
                id.StartsWith("MCMS-Worm and Wheel", StringComparison.Ordinal)) return 1410;
            if (id is "Error" or "" || renderer.GetComponentInParent<CustomModel>() != null) return 0;
            bool structural = id.Split('-')[0] is "CCHL" or "UCHL" or "ANGL" or "PLTE" or "RAIL" or "RAILS" or "BSPT" or "GSET";
            var names = renderer.sharedMaterials.Select(material => material == null ? "" : material.name.Split(" (", StringSplitOptions.None)[0]).ToArray();
            assumedAluminum = structural && names.Contains("Metal Color");
            var materials = names.Select(name => MaterialDensity(name, structural)).Distinct().ToArray();
            return materials.Length == 1 ? materials[0] : 0;
        }

        private static double MaterialDensity(string name, bool structural) => name switch {
            "Metal Color" when structural => 2680,
            "Silver Aluminum" => 2680,
            "Silver Steel" or "Gold Steel" => 7850,
            "Teflon" => 2200,
            "Nylon" => 1140,
            _ => 0
        };

        private sealed class MeshVolume {
            internal double CubicInches;
        }

        private static MeshVolume MeasureVolume(Mesh mesh) {
            var vertices = mesh.vertices;
            var indices = mesh.triangles;
            Vector3 relativeTo = mesh.bounds.center;
            double signed = 0;
            Vector3 areaNormal = Vector3.zero;
            double surface = 0;
            for (int i = 0; i < indices.Length; i += 3) {
                var a = vertices[indices[i]] - relativeTo;
                var b = vertices[indices[i + 1]] - relativeTo;
                var c = vertices[indices[i + 2]] - relativeTo;
                var area = Vector3.Cross(b - a, c - a);
                signed += Vector3.Dot(a, area);
                areaNormal += area;
                surface += area.magnitude;
            }
            var box = mesh.bounds.size;
            double volume = Math.Abs(signed) / 6;
            // Some CAD exports use split normals or duplicate vertices. Test the
            // net oriented area and volume without depending on shared vertex indices.
            if (areaNormal.magnitude > surface * .002 || volume > box.x * box.y * box.z * 1.02) volume = 0;
            return new MeshVolume { CubicInches = volume };
        }
    }
}
