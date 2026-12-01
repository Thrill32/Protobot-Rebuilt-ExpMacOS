using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace Protobot {
    /// <summary>Parameter rules shared by placement, pick-part and existing-part edits.</summary>
    public static class PartParameterEditing {
        public static bool Load(PartGenerator generator, string id) {
            if (generator == null) return false;
            var (first, second) = generator.ReadIdParameters(id.Split('-'));
            generator.InitParamValues();
            if (generator.UsesParams && first.Length > 0) generator.param1.value = first;
            if (generator.UsesTwoParams && second.Length > 0) generator.param2.value = second;
            Normalize(generator);
            return true;
        }

        public static void Normalize(PartGenerator generator) {
            if (!generator.UsesParams) return;
            Normalize(generator.param1, generator.GetParam1Options());
            // Shaft type controls the legal length even before GetMesh is called.
            if (generator is ShaftPartGenerator)
                generator.param2.customLimits.y = generator.param1.value == "Normal" ? 12f : 24f;
            if (generator.UsesTwoParams) Normalize(generator.param2, generator.GetParam2Options());
        }

        private static void Normalize(Parameter parameter, List<string> options) {
            if (parameter.custom) {
                if (!float.TryParse(parameter.value, out float value))
                    float.TryParse(parameter.customDefault, out value);
                value = Mathf.Clamp(value, parameter.customLimits.x, parameter.customLimits.y);
                if (parameter.customUnit == "Holes") value = Mathf.Round(value);
                parameter.value = value.ToString(CultureInfo.CurrentCulture);
            }
            else if (options != null && options.Count > 0 && !options.Contains(parameter.value))
                parameter.value = options[0];
        }

        public static bool Step(PartGenerator generator, int index, int direction) {
            if (!generator.UsesParams || (index == 1 && !generator.UsesTwoParams)) return false;
            var parameter = index == 0 ? generator.param1 : generator.param2;
            string before = generator.GetId();
            if (parameter.custom) {
                if (!float.TryParse(parameter.value, out float value)) return false;
                float increment = parameter.customUnit == "Holes" ? 1f : .5f;
                parameter.value = (value + direction * increment).ToString(CultureInfo.CurrentCulture);
            }
            else {
                var options = index == 0 ? generator.GetParam1Options() : generator.GetParam2Options();
                if (options == null || options.Count == 0) return false;
                parameter.value = options[Mathf.Clamp(options.IndexOf(parameter.value) + direction, 0, options.Count - 1)];
            }
            Normalize(generator);
            return before != generator.GetId();
        }

        // Recreate the part through its normal generator, so holes, colliders,
        // detectors, part-list metadata and its saved ID all match its new shape.
        public static GameObject Replace(GameObject original, PartGenerator generator,
            Vector3? holeAnchor = null, Vector3? localHole = null, string plateState = null) {
            var saved = original.GetComponent<SavedObject>();
            var state = plateState ?? saved.state;
            var replacement = generator is PlatePartGenerator plate
                ? plate.Generate(original.transform.position, original.transform.rotation, state)
                : generator.Generate(original.transform.position, original.transform.rotation);
            if (replacement == null) return null;
            replacement.GetComponent<SavedObject>().SetMirrored(saved.Mirrored);
            if (holeAnchor.HasValue && localHole.HasValue) {
                var hole = replacement.GetComponentsInChildren<HoleCollider>()
                    .OrderBy(candidate => (replacement.transform.InverseTransformPoint(candidate.transform.position) - localHole.Value).sqrMagnitude)
                    .FirstOrDefault();
                if (hole != null) replacement.transform.position += holeAnchor.Value - hole.transform.position;
            } else if (original.TryGetComponent(out Shaft shaft) && replacement.TryGetComponent(out Shaft resized) &&
                       shaft.ShaftLength != resized.ShaftLength && shaft.IsHighStrength == resized.IsHighStrength &&
                       shaft.TryGetSeatedMotor(out var motor)) {
                var insertion = motor.GetShaftDisplacement(resized.ShaftLength, resized.IsHighStrength, shaft);
                if (insertion != null) {
                    CollaborationScene.Read(motor.gameObject);
                    replacement.transform.SetPositionAndRotation(insertion.translation.Position, insertion.rotation.Orientation);
                }
            }
            replacement.GetComponent<SavedObject>().state = state;
            replacement.GetComponent<SavedObject>().ConnectionId = saved.ConnectionId;
            if (saved.hasPaint)
                PartColors.ApplyPaint(replacement, PartColors.GetColor(original));
            else if (!PartColors.IsDefault(original) && original.TryGetComponent<Renderer>(out var oldRenderer) &&
                replacement.TryGetComponent<Renderer>(out var newRenderer)) {
                OwnedPartMaterials.CaptureGenerated(replacement);
                var color = oldRenderer.sharedMaterial.color;
                color.a = newRenderer.sharedMaterial.color.a;
                newRenderer.sharedMaterial.color = color;
            }
            return replacement;
        }
    }
}
