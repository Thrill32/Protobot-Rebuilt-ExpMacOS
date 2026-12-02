using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Protobot;
using Protobot.Builds;
using Protobot.Collaboration;
using Protobot.SelectionSystem;
using Protobot.StateSystems;
using Protobot.Transformations;
using Protobot.UI;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace ProtobotEditorTools {
    public static class SpacerHardwareValidation {
        private const string SmokeKey = "Protobot.SpacerHardwareSmoke";
        private const string NewType = "Nylon 3/8 OD";
        private const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance;
        private static readonly string[] NylonSizes = { "1/8in", "1/4in", "3/8in", "1/2in" };
        private static readonly string[] HighStrengthSizes = { "1/16in", "1/8in", "1/4in", "1/2in" };
        private static readonly string[] PlasticSizes = { "4.6mm", "8mm" };
        private static int frames;

        public static void Smoke() {
            EditorSceneManager.OpenScene("Assets/Scenes/Main.unity", OpenSceneMode.Single);
            SessionState.SetBool(SmokeKey, true);
            EditorApplication.EnterPlaymode();
        }

        [InitializeOnLoadMethod]
        private static void Resume() {
            if (!SessionState.GetBool(SmokeKey, false)) return;
            frames = 0;
            EditorApplication.update += Tick;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Devices() {
            if (!SessionState.GetBool(SmokeKey, false)) return;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            InputSystem.settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            if (Mouse.current == null) InputSystem.AddDevice<Mouse>();
            if (Keyboard.current == null) InputSystem.AddDevice<Keyboard>();
        }

        private static async void Tick() {
            if (!EditorApplication.isPlaying || EditorApplication.isCompiling || ++frames < 15) return;
            EditorApplication.update -= Tick;
            SessionState.SetBool(SmokeKey, false);
            try {
                await Check();
                Debug.Log("Spacer hardware passed: catalog labels and saved values, imported dimensions, both rotated seating faces, size edits, clipboard with undo/redo, and mixed-build save/reopen.");
                EditorApplication.Exit(0);
            }
            catch (Exception error) {
                Debug.LogException(error);
                EditorApplication.Exit(1);
            }
        }

        private static async Task Check() {
            GameObject.Find("Launch Canvas")?.SetActive(false);
            GameObject.Find("Splash Screen")?.SetActive(false);
            var menu = Object.FindFirstObjectByType<AddPartsUI>(FindObjectsInactive.Include);
            var placement = Object.FindFirstObjectByType<Placement>();
            var ui = Object.FindFirstObjectByType<AddPropertiesUI>();
            var manager = Object.FindFirstObjectByType<BuildsManager>();
            var selection = Reference<SelectionManager>(ui, "selectionManager");
            var type = Reference<Dropdown>(Reference<ParamDisplay>(ui, "param1Display"), "dropdown");
            var size = Reference<Dropdown>(Reference<ParamDisplay>(ui, "param2Display"), "dropdown");

            menu.DisplayListGroup("Motion");
            var row = menu.partUIsContainer.GetComponentsInChildren<PartDisplayUI>(true)
                .Single(candidate => candidate.gameObject.activeSelf && candidate.partType?.id == "SPCR");
            var generator = row.partType.GetComponent<PartGenerator>();
            Require(generator.GetId() == "SPCR-Nylon-1/8in", "The runtime Spacer default changed.");
            var nylon = AssetDatabase.LoadAssetAtPath<Material>("Assets/Materials/Nylon.mat");
            var blackPlastic = AssetDatabase.LoadAssetAtPath<Material>("Assets/Materials/Black Plastic.mat");
            var legacyIds = CheckCatalog();
            var args = Environment.GetCommandLineArgs();
            int legacyArg = Array.IndexOf(args, "--spacer-legacy-build");
            if (legacyArg >= 0) {
                Require(await manager.OpenPathAsync(args[legacyArg + 1]), "Opening the pre-change Spacer build failed.");
            } else {
                for (int i = 0; i < legacyIds.Length; i++)
                    PartsManager.GeneratePart(legacyIds[i], new Vector3(2 * i, 0, 0), Quaternion.identity);
            }
            var legacy = PartsManager.FindLoadedObjects().Where(body => Saved(body).nameId == "SPCR").ToArray();
            Require(legacy.Select(body => Saved(body).id).ToHashSet().SetEquals(legacyIds), "An existing Spacer ID changed or could not load.");
            foreach (var body in legacy) {
                var bounds = body.GetComponent<MeshFilter>().sharedMesh.bounds;
                float diameter = Saved(body).id.Split('-')[1] switch { "Nylon" => .5f, "High Strength" => .39f, _ => .32f };
                Near(bounds.size.x, diameter, "Existing Spacer diameter");
                Near(bounds.size.y, diameter, "Existing Spacer diameter");
                var variant = generator.GetComponentsInChildren<PartData>().Single(part =>
                    Saved(body).id == $"SPCR-{part.param1Value}-{part.param2Value}");
                Require(body.GetComponent<MeshFilter>().sharedMesh == variant.GetComponent<MeshFilter>().sharedMesh,
                    "An existing Spacer ID resolved to a different mesh.");
                Require(variant.GetComponent<MeshRenderer>().sharedMaterial == (variant.param1Value == "Nylon" ? nylon : blackPlastic),
                    "An existing Spacer type changed its default material.");
            }

            row.ToggleCurrent(true);
            int frame = Time.frameCount;
            while (Time.frameCount == frame) await Task.Yield();
            Require(placement.CurrentPartPlacement?.partGenerator == generator && type.value == 0 &&
                Labels(type).SequenceEqual(new[] { "1/2 in OD Nylon", "3/8 in OD Nylon", "High Strength", "Classic Plastic" }) &&
                Labels(size).SequenceEqual(NylonSizes), "The Motion → Spacer row shows the wrong types, sizes or default.");
            type.value = 3;
            Require(generator.GetId() == "SPCR-Plastic-4.6mm" && Labels(size).SequenceEqual(PlasticSizes), "Classic Plastic changed its value or sizes.");
            type.value = 2;
            Require(generator.GetId() == "SPCR-High Strength-1/16in" && Labels(size).SequenceEqual(HighStrengthSizes), "High Strength changed its value or sizes.");
            type.value = 0;
            Require(generator.GetId() == "SPCR-Nylon-1/8in", "The original nylon label now writes a different saved ID.");
            type.value = 1;
            Require(Labels(size).SequenceEqual(NylonSizes), "The 3/8-inch OD Size options are incorrect.");

            var standoffRule = placement.GetComponent<StandoffPlaceDisplacement>();
            var cast = Reference<MouseCast>(standoffRule, "mouseCast");
            var marker = Reference<HoleFace>(standoffRule, "currentHoleFace");
            var camera = cast.GetComponent<Camera>();
            var rotation = Quaternion.Euler(21, 34, 43);
            var plate = PartsManager.GeneratePart("PLTE-3-3", new Vector3(40, 41, 42), rotation);
            var holes = plate.GetComponentsInChildren<HoleCollider>();
            var mounted = new GameObject[NylonSizes.Length];
            for (int i = 0; i < NylonSizes.Length; i++) {
                size.value = i;
                string id = $"SPCR-{NewType}-{NylonSizes[i]}";
                float length = (i + 1) * .125f;
                var preview = placement.CurrentPartPlacement;
                Require(generator.GetId() == id, "The size dropdown submitted the wrong ID for " + id);
                Near(preview.attachmentDepth, length, "Preview hole depth");
                Near(preview.attachmentPose.position, Vector3.zero, "Centered preview pivot");
                Near(preview.attachmentPose.rotation * Vector3.forward, Vector3.forward, "Preview bore axis");
                CheckBounds(placement.GetComponent<MeshFilter>().sharedMesh.bounds, length);

                var target = holes[i];
                var axis = i % 2 == 0 ? target.transform.forward : -target.transform.forward;
                var center = target.transform.position;
                camera.transform.SetPositionAndRotation(center + axis * 5, Quaternion.LookRotation(-axis, target.transform.up));
                InputSystem.Update();
                InputState.Change(Mouse.current.position, (Vector2)camera.WorldToScreenPoint(center));
                Physics.SyncTransforms();
                Require(cast.gameObject == target.gameObject && !MouseInput.overUI, "Pointer missed the rotated mounting hole for " + id);
                marker.gameObject.SetActive(true);
                marker.Set(target.holeData, axis);
                Require(standoffRule.TryGetDisplacement(preview, out _), "Spacer did not use the existing hardware snap rule.");
                Invoke(placement, "UpdatePosition");
                var before = PartsManager.FindLoadedObjects().ToHashSet();
                Invoke(placement, "Place");
                var body = PartsManager.FindLoadedObjects().Single(part => !before.Contains(part));
                mounted[i] = body;
                Require(Saved(body).id == id, "Placement generated the wrong ID for " + id);
                Near(body.transform.forward, axis, "Rotated bore axis");
                var seat = center + axis * (target.holeData.depth * .5f);
                Near(body.transform.TransformPoint(Vector3.back * length * .5f), seat, "Rotated mounting face");
                CheckMesh(body, length, blackPlastic);
                marker.gameObject.SetActive(false);
            }
            placement.CancelPlacement();

            var original = mounted[0];
            selection.SetCurrent(new ObjectSelection { gameObject = original, individual = true }, true);
            Invoke(ui, "ObserveSelection");
            Require(type.value == 1 && size.value == 0, "Editing a placed 3/8-inch OD spacer showed the wrong properties.");
            size.value = 1;
            var edited = selection.current.gameObject;
            Require(Saved(edited).id == $"SPCR-{NewType}-1/4in" && Saved(edited).ConnectionId == Saved(original).ConnectionId &&
                original.IsDeleted(), "Changing the placed size lost identity or failed to replace the body.");
            Near(edited.transform.position, original.transform.position, "Centered editing pivot");
            Require(Quaternion.Angle(edited.transform.rotation, original.transform.rotation) < .02f, "Resizing changed the rotation.");
            CheckMesh(edited, .25f, blackPlastic);
            StateSystem.instance.Undo();
            Require(selection.current.gameObject == original && edited.IsDeleted(), "Undo did not restore the original size.");
            StateSystem.instance.Redo();
            Require(selection.current.gameObject == edited && original.IsDeleted(), "Redo did not restore the edited size.");
            StateSystem.instance.Undo();

            await CheckCopy(original, placement, selection);
            await CheckReopen(manager);
        }

        private static string[] CheckCatalog() {
            var catalog = WireJson.Decode<CatalogManifest>(Resources.Load<TextAsset>("Collaboration/catalog").bytes);
            var entry = catalog.entries.Single(candidate => candidate.id == "SPCR");
            Require(entry.first.options.SequenceEqual(new[] { "Nylon", NewType, "High Strength", "Plastic" }) &&
                entry.second.options.SequenceEqual(NylonSizes), "The collaboration catalog lost the default sizes or internal values.");
            var legacy = new[] { ("Nylon", NylonSizes), ("High Strength", HighStrengthSizes), ("Plastic", PlasticSizes) };
            foreach (var (type, sizes) in legacy.Append((NewType, NylonSizes))) {
                Require(entry.variants.Single(variant => variant.first == type).second.options.SequenceEqual(sizes),
                    "Wrong collaboration sizes for " + type);
                foreach (var size in sizes)
                    DocumentModel.ValidatePart(new Part { id = Guid.NewGuid().ToString("N"), catalogId = $"SPCR-{type}-{size}" }, catalog);
            }
            return legacy.SelectMany(variant => variant.Item2.Select(size => $"SPCR-{variant.Item1}-{size}")).ToArray();
        }

        private static void CheckMesh(GameObject body, float length, Material defaultMaterial) {
            var mesh = body.GetComponent<MeshFilter>().sharedMesh;
            var collider = body.GetComponent<MeshCollider>();
            Require(mesh.isReadable && collider.sharedMesh == mesh && !collider.convex && !collider.isTrigger,
                "Spacer lost its hollow body collider.");
            Require(body.GetComponent<MeshRenderer>().sharedMaterial == defaultMaterial, "Spacer did not use its black default material.");
            Near(body.transform.localScale, Vector3.one, "Spacer body scale");
            CheckBounds(mesh.bounds, length);
            var hole = body.GetComponentsInChildren<HoleCollider>().Single();
            Require(hole.gameObject.layer == HoleCollider.HOLE_COLLISIONS_LAYER && hole.CompareTag("HoleCollider") &&
                hole.holeData.part == body && hole.holeType == HoleCollider.HoleType.Normal && !hole.twoSided,
                "Wrong Spacer bore ownership, layer or behavior.");
            Near(hole.transform.localPosition, Vector3.zero, "Spacer bore center");
            Near(hole.transform.forward, body.transform.forward, "Spacer bore axis");
            Near(hole.holeData.depth, length, "Spacer bore depth");
            Near(hole.holeData.size.x, .2f, "Nylon snapping diameter");
            Physics.SyncTransforms();
            var root = body.transform;
            Require(!collider.Raycast(new Ray(root.position - root.forward, root.forward), out _, 2), "Body collider blocked the bore.");
            Require(collider.Raycast(new Ray(root.position, root.right), out var wall, .125f), "The bore wall has no inward-facing collision.");
            Near(wall.distance, .097f, "Physical bore radius");
            foreach (int sign in new[] { -1, 1 }) {
                var end = root.position + sign * root.forward;
                for (int angle = 0; angle < 360; angle += 45) {
                    var radial = Quaternion.AngleAxis(angle, root.forward) * root.right;
                    Require(collider.Raycast(new Ray(end + .14f * radial, -sign * root.forward), out var face, 2),
                        "Missing annular seating face at " + angle + " degrees.");
                    Near(root.InverseTransformPoint(face.point).z, sign * length * .5f, "Physical seating face");
                    Require(!collider.Raycast(new Ray(end + .09f * radial, -sign * root.forward), out _, 2),
                        "Seating triangles blocked the shaft bore at " + angle + " degrees.");
                }
            }
            Debug.Log($"Spacer measured in inches {Saved(body).id}, mesh bounds {mesh.bounds.size:F6}, bore diameter {2 * wall.distance:F6}");
        }

        private static void CheckBounds(Bounds bounds, float length) {
            Near(bounds.center, Vector3.zero, "Spacer mesh center");
            Near(bounds.size, new Vector3(.375f, .375f, length), "Imported Spacer dimensions");
        }

        private static async Task CheckCopy(GameObject source, Placement placement, SelectionManager selection) {
            var transfer = Object.FindFirstObjectByType<BuildTransferTool>();
            var clipboard = GUIUtility.systemCopyBuffer;
            try {
                Require(await transfer.CopySelectedAsync() && await transfer.PasteAsync(), "Clipboard copy/paste failed for the new Spacer.");
                var before = PartsManager.FindLoadedObjects().ToHashSet();
                Invoke(placement, "ApplyPose", new Pose(Vector3.one * 60, source.transform.rotation));
                Invoke(placement, "Place");
                var copy = PartsManager.FindLoadedObjects().Single(body => !before.Contains(body));
                Require(Saved(copy).id == Saved(source).id && Saved(copy).ConnectionId != Saved(source).ConnectionId &&
                    selection.current.gameObject == copy, "Clipboard paste lost the variant or failed to create a new selected instance.");
                Require(copy.GetComponent<MeshFilter>().sharedMesh == source.GetComponent<MeshFilter>().sharedMesh, "Copy changed the mesh.");
                StateSystem.instance.Undo();
                Require(copy.IsDeleted() && !source.IsDeleted(), "Undo did not remove only the copy.");
                StateSystem.instance.Redo();
                Require(!copy.IsDeleted(), "Redo did not restore the copy.");
            }
            finally { GUIUtility.systemCopyBuffer = clipboard; }
        }

        private static async Task CheckReopen(BuildsManager manager) {
            var expected = PartsManager.FindLoadedObjects().Where(body => Saved(body).nameId == "SPCR").ToDictionary(body => Saved(body).ConnectionId,
                body => (id: Saved(body).id, pose: new Pose(body.transform.position, body.transform.rotation),
                    mesh: body.GetComponent<MeshFilter>().sharedMesh, color: PartColors.GetColor(body)));
            string path = Path.Combine(Path.GetTempPath(), "Protobot spacers " + Guid.NewGuid().ToString("N") + ".pbb");
            try {
                manager.buildPath = path;
                var save = (Task<bool>)Invoke(manager, "SaveAsync", false);
                Require(await save && File.Exists(path) && manager.CurrentBuildIsSaved, "Saving the mixed Spacer build failed.");
                manager.CreateNewBuild();
                Require(await manager.OpenPathAsync(path) && manager.CurrentBuildIsSaved, "Reopening the mixed Spacer build failed.");
                foreach (var body in PartsManager.FindLoadedObjects().Where(body => Saved(body).nameId == "SPCR")) {
                    Require(expected.Remove(Saved(body).ConnectionId, out var prior) && Saved(body).id == prior.id &&
                        body.GetComponent<MeshFilter>().sharedMesh == prior.mesh, "Reopening changed a Spacer identity or mesh.");
                    Near(body.transform.position, prior.pose.position, "Reopened Spacer position");
                    Require(Quaternion.Angle(body.transform.rotation, prior.pose.rotation) < .02f, "Reopening changed a Spacer rotation.");
                    Require(PartColors.GetColor(body) == prior.color, "Reopening changed a Spacer color.");
                }
                Require(expected.Count == 0, "Reopening lost a Spacer.");
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        }

        private static SavedObject Saved(GameObject body) => body.GetComponent<SavedObject>();
        private static string[] Labels(Dropdown dropdown) => dropdown.options.Select(option => option.text).ToArray();
        private static T Reference<T>(Object target, string field) where T : Object =>
            (T)new SerializedObject(target).FindProperty(field).objectReferenceValue;
        private static object Invoke(object target, string method, params object[] args) =>
            target.GetType().GetMethod(method, PrivateInstance).Invoke(target, args);
        private static void Near(float actual, float expected, string label) =>
            Require(Mathf.Abs(actual - expected) < .0005f, $"{label} measured {actual:F6}, expected {expected:F6}.");
        private static void Near(Vector3 actual, Vector3 expected, string label) =>
            Require(Vector3.Distance(actual, expected) < .0005f, $"{label} measured {actual:F6}, expected {expected:F6}.");
        private static void Require(bool condition, string message) {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
