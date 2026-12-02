using System;
using System.Collections;
using System.Collections.Generic;
using Protobot.Outlining;
using UnityEngine;
using UnityEngine.UI;

namespace Protobot {
    [Serializable]
    public class Parameter {
        [Serializable]
        private struct OptionLabel {
            public string value;
            public string label;
        }

        public string name;
        public string value;
        [SerializeField] private OptionLabel[] optionLabels = Array.Empty<OptionLabel>();
        
        [Header("Custom")]
        public bool custom;
        public string customUnit;
        public string customDefault;
        public Vector2 customLimits;

        public string GetOptionLabel(string option) {
            foreach (var entry in optionLabels) {
                if (entry.value == option && !string.IsNullOrEmpty(entry.label)) return entry.label;
            }
            return option;
        }
    }
    
    public abstract class PartGenerator : MonoBehaviour {
        public Parameter param1;
        public Parameter param2;
        public bool UsesParams => param1.name.Length > 0;
        public virtual bool UsesTwoParams => param2.name.Length > 0;
        
        public void InitParamValues() {
            if (!UsesParams) return;

            param1.value = param1.custom ? param1.customDefault : GetParam1Options()[0];

            if (UsesTwoParams)
                param2.value = param2.custom ? param2.customDefault : GetParam2Options()[0];
        }
        
        public abstract List<string> GetParam1Options();
        public abstract List<string> GetParam2Options();

        public virtual (string first, string second) ReadIdParameters(string[] values) =>
            (values.Length >= 2 ? values[1] : "", values.Length == 3 ? values[2] : "");

        public virtual string GetId() {
            var partType = GetComponent<PartType>();
            var id = partType.id;
            
            if (UsesParams) {
                id += "-" + param1.value;

                if (UsesTwoParams)
                    id += "-" + param2.value;
            }

            return id;
        }

        public void SetId(GameObject obj) {
            var savedObj = obj.GetComponent<SavedObject>();

            if (savedObj == null)
                savedObj = obj.AddComponent<SavedObject>();
            
            savedObj.id = GetId();
            OwnedPartMaterials.CaptureDefaults(obj);
        }
        public abstract Mesh GetMesh();
        public abstract GameObject Generate(Vector3 position, Quaternion rotation);

        internal GameObject GenerateWithState(Vector3 position, Quaternion rotation, string state) {
            if (this is PlatePartGenerator plate) return plate.Generate(position, rotation, state);
            var body = Generate(position, rotation);
            if (body != null && state != null) body.GetComponent<SavedObject>().state = state;
            StructuralClearance.Apply(body, state);
            return body;
        }

        public virtual bool FlipPlacement => TryGetPartData(out var data) && data != null && data.flipPlacement;

        public virtual bool TryGetPartData(out PartData partData) {
            partData = null;
            return false;
        }

        // Describe an attachment in generated-part coordinates without spawning a part.
        public virtual bool TryGetPlacementHole(out Pose pose, out float depth) {
            pose = Pose.identity;
            depth = 0;
            if (!TryGetPartData(out var data) || data == null) return false;
            var hole = data.placementHole != null ? data.placementHole : data.primaryHole;
            // A variant must never inherit another variant's prefab-space pivot.
            if (hole != null && !hole.transform.IsChildOf(data.transform)) hole = null;
            if (hole == null) {
                foreach (var candidate in data.GetComponentsInChildren<HoleCollider>(true)) {
                    if (hole == null || data.transform.InverseTransformPoint(candidate.transform.position).sqrMagnitude <
                        data.transform.InverseTransformPoint(hole.transform.position).sqrMagnitude)
                        hole = candidate;
                }
            }
            if (hole == null) return false;
            pose = new Pose(data.transform.InverseTransformPoint(hole.transform.position),
                Quaternion.Inverse(data.transform.rotation) * hole.transform.rotation);
            depth = hole.transform.TransformVector(Vector3.forward).magnitude;
            return true;
        }
        
        public void RemoveDataScripts(GameObject obj) {
            if (obj.TryGetComponent(out PartData partData)) 
                Destroy(partData);
        }
    }
}
