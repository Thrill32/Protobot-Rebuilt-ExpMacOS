using System.Linq;
using UnityEngine;
using Protobot.InputEvents;

namespace Protobot {
    public class PivotCameraFocusObject : MonoBehaviour {
        [SerializeField] private PivotCamera cam; 
        [SerializeField] private ObjectLink refObj;
        [SerializeField] private InputEvent input;

        private void Awake() {
            input.performed += Execute;
        }

        public void Execute() {
            var selected = refObj.obj;
            var candidates = selected != null
                ? selected.GetConnectedObjects(includeObj: true, onlyParts: true, includeConnections: !refObj.individual)
                : PartsManager.FindLoadedObjects();
            var bodies = candidates
                .Where(obj => obj != null)
                .SelectMany(obj => obj.GetComponentsInChildren<SavedObject>())
                .Select(saved => saved.gameObject)
                .Where(obj => !obj.IsDeleted() && obj.layer != Placement.PLACEMENT_LAYER)
                .Distinct();
            cam.Frame(MeshCombiner.GetRenderers(bodies));
        }
    }
}
