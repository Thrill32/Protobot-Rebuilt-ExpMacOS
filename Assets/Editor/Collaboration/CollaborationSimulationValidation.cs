using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization.Formatters.Binary;
using System.Threading;
using System.Threading.Tasks;
using Protobot;
using Protobot.Builds;
using Protobot.Collaboration;
using Protobot.SelectionSystem;
using Protobot.Simulation;
using Protobot.Tools;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using Object = UnityEngine.Object;

namespace ProtobotEditorTools {
    public static class CollaborationSimulationValidation {
        private const string Key = "Protobot.CollaborationSimulationSmoke";
        private static int frames;
        public static void Smoke() {
            CollaborationSetup.ExportCatalog();
            EditorSceneManager.OpenScene("Assets/Scenes/Main.unity", OpenSceneMode.Single);
            SessionState.SetBool(Key, true);
            EditorApplication.EnterPlaymode();
        }
        public static void MovingSupportsSmoke() {
            SessionState.SetBool(Key + ".MovingSupports", true);
            Smoke();
        }
        public static void LinkageSmoke() {
            SessionState.SetBool(Key + ".Linkage", true);
            Smoke();
        }
        public static void DynamicsSmoke() {
            SessionState.SetBool(Key + ".Dynamics", true);
            Smoke();
        }
        [InitializeOnLoadMethod]
        private static void Resume() { if (SessionState.GetBool(Key, false)) { frames = 0; EditorApplication.update += Tick; } }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Devices() {
            if (!SessionState.GetBool(Key, false)) return;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            InputSystem.settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            if (Keyboard.current == null) InputSystem.AddDevice<Keyboard>();
            if (Mouse.current == null) InputSystem.AddDevice<Mouse>();
        }
        private static async void Tick() {
            if (!EditorApplication.isPlaying || EditorApplication.isCompiling || ++frames < 20) return;
            EditorApplication.update -= Tick;
            SessionState.SetBool(Key, false);
            try {
                bool movingSupports = SessionState.GetBool(Key + ".MovingSupports", false);
                SessionState.SetBool(Key + ".MovingSupports", false);
                bool linkage = SessionState.GetBool(Key + ".Linkage", false);
                SessionState.SetBool(Key + ".Linkage", false);
                bool dynamics = SessionState.GetBool(Key + ".Dynamics", false);
                SessionState.SetBool(Key + ".Dynamics", false);
                if (movingSupports || linkage || dynamics) await CheckPrivatePose(linkage || dynamics, dynamics);
                else {
                    await Check();
                    Debug.Log("Collaboration simulation validation passed: shared chain add/remove/history, atomic Alt/paste/import chain copies, rigid-set Move, private mouse/timeline/playback, no preview ghosts or reservations, accepted file saves, mouse and Set pose commits, compound personal undo/redo, remote edit invalidation, stale graph rejection, contention and disconnect recovery.");
                }
                EditorApplication.Exit(0);
            }
            catch (Exception error) { Debug.LogException(error); EditorApplication.Exit(1); }
        }
        private static async Task CheckPrivatePose(bool linkage, bool dynamics) {
            GameObject.Find("Splash Screen")?.SetActive(false);
            GameObject driver;
            SavedObject frame = null;
            if (linkage) {
                SceneBuild.GenerateBuild(SceneBuild.DefaultBuild);
                frame = PartsManager.GeneratePart("CCHL-1x2-5", Vector3.zero, Quaternion.identity).GetComponent<SavedObject>();
                driver = PartsManager.GeneratePart("CCHL-1x2-5", Vector3.right, Quaternion.identity);
            }
            else driver = MovingSupportValidation.OpenDrivechain();
            string driverId = driver.GetComponent<SavedObject>().ConnectionId;
            var session = Object.FindFirstObjectByType<CollaborationSession>();
            var catalog = CollaborationScene.Catalog;
            Set(session, "port", "0");
            await (Task)Invoke(session, "HostAsync");
            var client = Get<CollaborationClient>(session, "client");
            Require(client?.IsConnected == true, "Could not host the moving supports fixture with the selected catalog.");
            string endpoint = Get<string>(session, "endpoint");
            using var peer = new CollaborationClient(endpoint, "team", catalog, CollaborationTransport.LongPolling);
            await peer.JoinAsync("Simulation observer");
            var baseline = WireJson.Clone(peer.Snapshot);
            Require(baseline.catalogHash == catalog.hash && client.Snapshot.catalogHash == catalog.hash, "Room and clients have different catalogs.");

            var bundled = WireJson.Decode<CatalogManifest>(Resources.Load<TextAsset>("Collaboration/catalog").bytes);
            if (bundled.hash != catalog.hash) {
                using var mismatched = new CollaborationClient(endpoint, "team", bundled, CollaborationTransport.LongPolling);
                try {
                    await mismatched.JoinAsync("Different catalog");
                    throw new InvalidOperationException("The helper accepted the new fingerprint for the original room.");
                }
                catch (CollaborationException error) when (error.Code == "catalog-or-room-mismatch") { }
            }

            int ghosts = 0;
            peer.Presence += batch => {
                if (batch.previews.Any(frame => frame.author == client.Participant.id)) Interlocked.Increment(ref ghosts);
            };
            var tool = Object.FindFirstObjectByType<SimulationTool>();
            var parts = PartsManager.FindLoadedObjects().ToDictionary(body => body.GetComponent<SavedObject>().ConnectionId);
            var carried = linkage ? baseline.parts.Where(part => part.id == driverId).ToArray() : baseline.parts.Where(part => part.catalogId.StartsWith("SHFT-Normal-", StringComparison.Ordinal) &&
                part.position[0] > 4.9 && Math.Abs(part.position[1] - 11.767) < .01).ToArray();
            Require(carried.Length == (linkage ? 1 : 3), "The helper did not materialize the expected moving parts.");
            var manager = Object.FindFirstObjectByType<BuildsManager>();
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".pbb");
            var owned = Get<CollaborationHost>(session, "host");
            try {
                if (linkage) {
                    var pivot = new Pose(Vector3.zero, Quaternion.identity);
                    Require(MechanismJoints.Add(MechanismJointData.At(MechanismJointKind.Fixed, null, frame, pivot)),
                        "Could not ground the private linkage.");
                    Require(MechanismJoints.Add(MechanismJointData.At(MechanismJointKind.Hinge, frame,
                        parts[driverId].GetComponent<SavedObject>(), pivot)), "Could not author a private joint.");
                }
                tool.Activate();
                Require(tool.Begin(parts[driverId]), "Could not start the shared simulation preview.");
                if (dynamics) {
                    Require(tool.Current.SetBodyDynamics(parts[driverId], new DynamicsBodyProperties(.4, Vector3.zero, Vector3.one * .04f)),
                        "The dynamics fixture could not set its inertia.");
                    Require(tool.BeginDynamics(new DynamicsSettings(1.5, 80, 1, .4, 0, 0, 0, 0, Vector3.zero)), tool.Current.DynamicsStatus);
                    Require(tool.Current.AdvanceDynamics(.25) && tool.Current.AdvanceDynamics(.25), tool.Current.DynamicsStatus);
                    Require(Vector3.Distance(parts[driverId].transform.position, Position(carried[0])) > .1f, "The private dynamic load did not move.");
                }
                else foreach (double seconds in new[] { .5, -.75, 1.25 }) {
                    tool.Seek(seconds);
                    Require(!tool.Current.HasConflict && carried.All(part =>
                        Vector3.Distance(parts[part.id].transform.position, Position(part)) > .1f),
                        tool.Current.ConflictStatus ?? "A supported shaft stayed at its accepted position.");
                }
                manager.buildPath = path;
                Require(await (Task<bool>)Invoke(manager, "SaveAsync", false), "Could not save during the private preview.");
                var snapshot = BuildsManager.ParsePath(path);
                if (linkage) Require(snapshot.joints?.Length == 2, "Local room save dropped the private joint definitions.");
                var saved = snapshot.parts.ToDictionary(part => part.connectionId);
                Require(carried.All(part => Vector3.Distance(saved[part.id].GetPos(), Position(part)) < .001f),
                    "A private support pose leaked into the save.");
                await Task.Delay(250);
                Require(DocumentModel.Hash(peer.Snapshot) == DocumentModel.Hash(baseline) && ghosts == 0 && !CollaborationSession.HasReservation,
                    "Support scrubbing leaked to the peer.");
                var expected = carried.Select(part => CollaborationScene.CaptureLive(parts[part.id])).ToArray();
                var button = Object.FindObjectsByType<UnityEngine.UI.Button>(FindObjectsInactive.Include, FindObjectsSortMode.None).Single(control => control.name == (dynamics ? "Set Dynamics Pose" : "Set Pose"));
                Require(button.interactable, "Set Pose is unavailable for the shared moving supports.");
                button.onClick.Invoke();
                await Accepted(baseline.revision + 1, expected);
                Protobot.StateSystems.StateSystem.instance.Undo();
                await Accepted(baseline.revision + 2, carried);
                Protobot.StateSystems.StateSystem.instance.Redo();
                await Accepted(baseline.revision + 3, expected);

                async Task Accepted(long revision, Part[] poses) {
                    await Until(() => client.Snapshot.revision == revision && !CollaborationSession.HasPending && tool.Current == null);
                    await peer.WaitForRevisionAsync(revision);
                    Require(DocumentModel.Hash(client.Snapshot) == DocumentModel.Hash(peer.Snapshot), "Accepted support poses diverged between clients.");
                    var remote = peer.Snapshot.parts.ToDictionary(part => part.id);
                    foreach (var pose in poses)
                        Require(Vector3.Distance(Position(pose), Position(remote[pose.id])) < .001f &&
                            Quaternion.Angle(Rotation(pose), Rotation(remote[pose.id])) < .08f,
                            "The peer received the wrong supported shaft pose.");
                }
                Debug.Log($"{(dynamics ? "Dynamics" : linkage ? "Linkage" : "Moving-support")} collaboration passed with room catalog {catalog.hash}; bundled catalog {bundled.hash}. Two clients joined. Private scrub/save, Set Pose, Undo and Redo passed.");
            }
            finally {
                await peer.LeaveAsync();
                Invoke(session, "Detach");
                await Get<Task>(session, "hostShutdown");
                await owned.StopAsync();
                File.Delete(path);
            }
        }

        private static async Task Check() {
            SceneBuild.GenerateBuild(SceneBuild.DefaultBuild);
            GameObject.Find("Splash Screen")?.SetActive(false);
            var center = new Vector3(100, 30, -50);
            var rotation = Quaternion.Euler(23, 37, 11);
            var axis = rotation * Vector3.forward;
            var parts = new List<GameObject>();
            GameObject Part(string id, Vector3 point) {
                var body = PartsManager.GeneratePart(id, point, rotation); parts.Add(body); return body;
            }
            var shaft = Part("SHFT-Normal-6", center);
            var gear = Part("GEAR-Normal-12T", center).GetComponent<SimulationPart>();
            gear.transform.position += center - gear.Center;
            var output = Part("GEAR-High Strength v2-36T", center).GetComponent<SimulationPart>();
            var outputCenter = center + rotation * Vector3.right * (gear.Radius + output.Radius);
            output.transform.position += outputCenter - output.Center;
            Part("SHFT-Normal-6", outputCenter);
            var collar = Part("CLMP-Normal-Normal", center + axis);
            var clamp = collar.GetComponentsInChildren<HoleCollider>().First(h => h.holeType == HoleCollider.HoleType.Clamp);
            collar.transform.position += center + axis - clamp.transform.position;
            var bearing = Part("BRNG-Normal", center - axis);
            var motor = Part("MOTR-11W", center - axis * 2);
            motor.transform.rotation = Quaternion.FromToRotation(motor.GetComponent<Motor>().ShaftHole.transform.forward, axis) * motor.transform.rotation;
            motor.transform.position += center - axis * 2 - motor.GetComponent<Motor>().ShaftHole.transform.position;
            var sprocketA = Part("SPKT-Normal-10T", center + rotation * Vector3.right * 20);
            var sprocketB = Part("SPKT-Normal-40T", center + rotation * Vector3.right * 24);
            Physics.SyncTransforms();
            string shaftId = shaft.GetComponent<SavedObject>().ConnectionId;
            string gearId = gear.GetComponent<SavedObject>().ConnectionId;
            string outputId = output.GetComponent<SavedObject>().ConnectionId;
            string motorId = motor.GetComponent<SavedObject>().ConnectionId;
            string bearingId = bearing.GetComponent<SavedObject>().ConnectionId;
            string sprocketAId = sprocketA.GetComponent<SavedObject>().ConnectionId;
            string sprocketBId = sprocketB.GetComponent<SavedObject>().ConnectionId;
            var catalog = CollaborationScene.Catalog;
            var session = Object.FindFirstObjectByType<CollaborationSession>();
            Set(session, "port", "0");
            await (Task)Invoke(session, "HostAsync");
            var connection = Get<CollaborationClient>(session, "client");
            Require(connection?.IsConnected == true, "Could not host simulation fixture.");
            using var peer = new CollaborationClient(Get<string>(session, "endpoint"), "team", catalog, CollaborationTransport.LongPolling);
            await peer.JoinAsync("Simulation observer");
            var selection = Get<SelectionManager>(Object.FindFirstObjectByType<KeyboardTransformTool>(), "selectionManager");
            var tool = Object.FindFirstObjectByType<SimulationTool>();
            GameObject Body(string id) => PartsManager.FindLoadedObjects().Single(b => b.GetComponent<SavedObject>().ConnectionId == id);
            Document Document() => Get<Document>(session, "committed");
            async Task Accepted(long revision) {
                await Until(() => Document().revision == revision && !CollaborationSession.HasPending && CollaborationSession.CanPreview);
                await peer.WaitForRevisionAsync(revision);
                Require(DocumentModel.Hash(Document()) == DocumentModel.Hash(peer.Snapshot), "Simulation transaction diverged.");
            }
            async Task History(bool redo = false) {
                long revision = Document().revision + 1;
                if (redo) Protobot.StateSystems.StateSystem.instance.Redo(); else Protobot.StateSystems.StateSystem.instance.Undo();
                await Accepted(revision);
            }
            void Begin() {
                SimulationTool.ExitForEdit();
                selection.SetCurrent(new ObjectSelection { gameObject = Body(shaftId), individual = true }, true, true);
                EventSystem.current.SetSelectedGameObject(null);
                tool.Activate();
                Require(tool.Current != null && tool.Current.tracks.Count >= 4, "Tool 5 did not discover the whole drivetrain.");
            }
            void Matches(Document expected) {
                foreach (var part in expected.parts) {
                    var live = CollaborationScene.CaptureLive(Body(part.id));
                    Require(Vector3.Distance(Body(part.id).transform.position, Position(part)) < .001f && Quaternion.Angle(Rotation(live), Rotation(part)) < .001f, "Incorrect materialized mechanism pose: " + part.catalogId);
                }
            }

            // The actual C-key path owns endpoint reservations and publishes the logical connection atomically.
            selection.SetCurrent(new MultiSelection(null, new List<GameObject> { Body(sprocketAId), Body(sprocketBId) }) { individual = true }, true, true);
            long next = Document().revision + 1;
            tool.ChainSelected();
            await Accepted(next);
            var chain = DocumentModel.Chains(Document()).Single();
            Require(chain.members.ToHashSet().SetEquals(new[] { sprocketAId, sprocketBId }) &&
                Object.FindObjectsByType<ChainLoop>(FindObjectsSortMode.None).Single().ConnectionId == chain.id, "Shared chain did not materialize with its accepted identity.");
            await History();
            Require(DocumentModel.Chains(Document()).Length == 0 && Object.FindObjectsByType<ChainLoop>(FindObjectsSortMode.None).Length == 0, "Chain undo left a live connection.");
            await History(true);
            Require(DocumentModel.Chains(Document()).Single().id == chain.id && Object.FindObjectsByType<ChainLoop>(FindObjectsSortMode.None).Single().ConnectionId == chain.id,
                "Chain redo did not restore its stable identity.");
            selection.SetCurrent(new MultiSelection(null, new List<GameObject> { Body(sprocketAId), Body(sprocketBId) }) { individual = true }, true, true);
            next = Document().revision + 1; tool.ChainSelected(); await Accepted(next);
            Require(DocumentModel.Chains(Document()).Length == 0 && Object.FindObjectsByType<ChainLoop>(FindObjectsSortMode.None).Length == 0, "Shared C-key did not remove an existing chain.");
            await History();
            Require(DocumentModel.Chains(Document()).Single().id == chain.id, "Undoing chain removal did not restore the accepted connection.");

            // Explicit route edits use the same stable entity, endpoint leases and personal history.
            var explicitRoute = Object.FindObjectsByType<ChainLoop>(FindObjectsSortMode.None).Single().Data;
            explicitRoute.routeVersion = 1; explicitRoute.wraps = new[] { 0, 0 };
            next = Document().revision + 1; CollaborationSession.SetChainRoute(explicitRoute); await Accepted(next);
            Require(DocumentModel.Chains(Document()).Single().id == chain.id && DocumentModel.Chains(Document()).Single().routeVersion == 1,
                "Editing a shared route changed its identity or lost metadata");
            await History(); Require(DocumentModel.Chains(Document()).Single().routeVersion == 0, "Shared route undo lost the legacy route");
            await History(true); Require(DocumentModel.Chains(Document()).Single().routeVersion == 1, "Shared route redo lost explicit metadata");

            // The real Alt transform/copy path retains contained chain topology:
            // originals move while the new chain joins only the stationary copies.
            var keyboard = Object.FindFirstObjectByType<KeyboardTransformTool>();
            keyboard.enabled = false; // Batch Mode has no focused game window; drive confirmation explicitly.
            var altBaseline = WireJson.Clone(Document());
            var altBaselineIds = altBaseline.parts.Select(p => p.id).ToHashSet();
            selection.SetCurrent(new MultiSelection(null, new List<GameObject> { Body(sprocketAId), Body(sprocketBId) }) { individual = true }, true, true);
            foreach (var device in InputSystem.devices.OfType<Keyboard>()) InputSystem.QueueStateEvent(device, new KeyboardState(UnityEngine.InputSystem.Key.LeftAlt));
            UpdateInput();
            Invoke(keyboard, "BeginSelection", false);
            await Until(() => Get<bool>(keyboard, "active"));
            Require(Get<List<GameObject>>(keyboard, "duplicates").Count == 2, "Alt chain copy did not create both private part copies.");
            Invoke(keyboard, "SetTarget", Vector3.up * 5, Quaternion.identity);
            next = Document().revision + 1; Invoke(keyboard, "CompleteConfirmation");
            foreach (var device in InputSystem.devices.OfType<Keyboard>()) InputSystem.QueueStateEvent(device, new KeyboardState());
            UpdateInput();
            keyboard.enabled = true;
            await Accepted(next);
            var altCopyIds = Document().parts.Where(p => !altBaselineIds.Contains(p.id)).Select(p => p.id).ToHashSet();
            var altChain = DocumentModel.Chains(Document()).Single(c => c.id != chain.id);
            Require(altCopyIds.Count == 2 && altChain.members.All(altCopyIds.Contains) && altChain.routeVersion == 1 && altChain.wraps.SequenceEqual(new[] { 0, 0 }) &&
                Document().parts.Where(p => new[] { sprocketAId, sprocketBId }.Contains(p.id)).All(p => p.position[1] > altBaseline.parts.Single(old => old.id == p.id).position[1] + 4.9),
                "Alt transform/copy did not atomically move originals and connect only its copies.");
            await History();
            Require(Document().parts.Length == altBaseline.parts.Length && DocumentModel.Chains(Document()).Single().id == chain.id, "Alt chain-copy undo left copied entities.");
            Matches(altBaseline);
            await History(true);
            Require(DocumentModel.Chains(Document()).Any(c => c.id == altChain.id), "Alt chain-copy redo lost its stable chain identity.");
            await History();
            Matches(altBaseline);

            // Clipboard paste and build import remap both endpoint IDs and create
            // the copied chain in the same accepted edit as its new parts.
            var placement = Object.FindFirstObjectByType<Placement>();
            var transfer = Object.FindFirstObjectByType<BuildTransferTool>();
            selection.SetCurrent(new MultiSelection(null, new List<GameObject> { Body(sprocketAId), Body(sprocketBId) }) { individual = true }, true, true);
            var chainBuild = BuildTransfer.Capture(selection.current);
            Require(chainBuild?.parts.Length == 2 && chainBuild.chains?.Length == 1, "Chain transfer fixture did not capture both endpoints and topology.");
            string importPath = Path.Combine(Path.GetTempPath(), "collaboration-chain-import-" + Guid.NewGuid().ToString("N") + ".pbb");
            string clipboard = GUIUtility.systemCopyBuffer;
            try {
                using (var file = File.Create(importPath)) new BinaryFormatter().Serialize(file, chainBuild);
                var baselineIds = Document().parts.Select(p => p.id).ToHashSet();
                int baselineParts = baselineIds.Count;
                Require(await transfer.CopySelectedAsync() && await transfer.PasteAsync(), "Shared chain clipboard workflow did not start.");
                Set(placement, "currentDisplacement", new Protobot.Transformations.Displacement(center + rotation * Vector3.right * 40, rotation));
                next = Document().revision + 1; Invoke(placement, "Place"); await Accepted(next);
                var pastedIds = Document().parts.Where(p => !baselineIds.Contains(p.id)).Select(p => p.id).ToHashSet();
                var pastedChain = DocumentModel.Chains(Document()).Single(c => c.id != chain.id);
                Require(Document().parts.Length == baselineParts + 2 && pastedIds.Count == 2 && pastedChain.members.All(pastedIds.Contains) &&
                    pastedChain.routeVersion == 1 && pastedChain.wraps.SequenceEqual(new[] { 0, 0 }) &&
                    Object.FindObjectsByType<ChainLoop>(FindObjectsSortMode.None).Any(loop => loop.ConnectionId == pastedChain.id),
                    "Pasted chain was not atomically remapped to its new parts.");
                await History();
                Require(Document().parts.Length == baselineParts && DocumentModel.Chains(Document()).Single().id == chain.id,
                    "Undoing chain paste left copied parts or topology.");
                await History(true);
                Require(DocumentModel.Chains(Document()).Any(c => c.id == pastedChain.id), "Redoing chain paste lost its stable chain identity.");
                await History();

                Require(await transfer.ImportBuildAsync(importPath), "Shared build import with a chain did not start.");
                Set(placement, "currentDisplacement", new Protobot.Transformations.Displacement(center - rotation * Vector3.right * 40, rotation));
                next = Document().revision + 1; Invoke(placement, "Place"); await Accepted(next);
                var importedIds = Document().parts.Where(p => !baselineIds.Contains(p.id)).Select(p => p.id).ToHashSet();
                Require(importedIds.Count == 2 && DocumentModel.Chains(Document()).Any(c => c.id != chain.id && c.members.All(importedIds.Contains)) &&
                    BuildTransfer.SelectedBodies(selection.current).Select(b => b.GetComponent<SavedObject>().ConnectionId).ToHashSet().SetEquals(importedIds),
                    "Imported chain build was not accepted and selected as one remapped set.");
                await History();
                Require(Document().parts.Length == baselineParts && DocumentModel.Chains(Document()).Single().id == chain.id,
                    "Undoing chain import did not restore its complete baseline.");
            }
            finally {
                GUIUtility.systemCopyBuffer = clipboard;
                if (File.Exists(importPath)) File.Delete(importPath);
                if (placement.placing) placement.CancelPlacement();
            }

            // Existing Move math publishes a selected rigid set as one edit, without moving the motor.
            var start = WireJson.Clone(Document());
            selection.SetCurrent(new MultiSelection(null, new List<GameObject> { Body(shaftId), Body(gearId) }) { individual = true }, true, true);
            Get<MoveToolManager>(keyboard, "moveToolManager").StartMoving();
            await Until(() => placement.placing);
            var source = selection.current.gameObject.transform;
            var pivotPosition = source.position;
            var turn = Quaternion.AngleAxis(90, Vector3.forward);
            Set(placement, "currentDisplacement", new Protobot.Transformations.Displacement(pivotPosition + Vector3.up * 3, turn * source.rotation));
            next = Document().revision + 1;
            Invoke(placement, "Place");
            await Accepted(next);
            foreach (var id in new[] { shaftId, gearId }) {
                var original = start.parts.Single(p => p.id == id);
                Require(Vector3.Distance(Body(id).transform.position, pivotPosition + Vector3.up * 3 + turn * (Position(original) - pivotPosition)) < .001f &&
                    Quaternion.Angle(Body(id).transform.rotation, turn * Rotation(original)) < .001f, "Move applied a selection pivot twice or omitted a body.");
            }
            Require(DocumentModel.SamePart(start.parts.Single(p => p.id == motorId), Document().parts.Single(p => p.id == motorId)), "Move changed the stationary motor.");
            await History(); Matches(start);

            var selectedFace = Get<HoleFace>(selection.GetComponent<HoleFaceResponseSelector>(), "selectHoleFace");
            var hole = Body(gearId).GetComponentsInChildren<HoleCollider>().First();
            selection.SetCurrent(new HoleSelection { gameObject = selectedFace.gameObject, holeFace = selectedFace, holeData = hole.holeData,
                faceDirection = hole.transform.forward, individual = true }, true, true);
            Get<MoveToolManager>(keyboard, "moveToolManager").StartMoving();
            await Until(() => placement.placing);
            selectedFace.Refresh();
            Set(placement, "currentDisplacement", new Protobot.Transformations.Displacement(selectedFace.position + Vector3.up * 2, selectedFace.transform.rotation));
            next = Document().revision + 1; Invoke(placement, "Place"); await Accepted(next);
            Require(Vector3.Distance(Body(gearId).transform.position, Position(start.parts.Single(p => p.id == gearId)) + Vector3.up * 2) < .001f, "Hole Move tried to publish its marker as a part.");
            await History(); Matches(start);

            // The legacy shaft-position controller must use the same reserved, resolved-pose path.
            var holder = new GameObject("Shared shaft button validation");
            var shaftLink = holder.AddComponent<SerializedObjectLink>(); Set(shaftLink, "serializedObj", Body(shaftId));
            var motorLink = holder.AddComponent<SerializedObjectLink>(); Set(motorLink, "serializedObj", Body(motorId));
            var shaftButtons = holder.AddComponent<NewMoveShaftTool>();
            Set(shaftButtons, "shaftObjLink", shaftLink); Set(shaftButtons, "targetObjLink", motorLink); Set(shaftButtons, "curShaft", Body(shaftId));
            var motorTransform = Body(motorId).transform;
            var shaftTarget = motorTransform.position - motorTransform.right * .5f + motorTransform.forward * (shaftButtons.GetShaftLength() + .85f);
            next = Document().revision + 1; shaftButtons.SetShaftPosition(false); await Accepted(next);
            Require(Vector3.Distance(Body(shaftId).transform.position, shaftTarget) < .001f && Vector3.Dot(Body(shaftId).transform.forward, motorTransform.forward) > .9999f,
                "Shaft button did not publish its resolved motor attachment pose.");
            await History(); Matches(start);
            next = Document().revision + 1; shaftButtons.SetShaftPosition(true); await Accepted(next);
            Require(Vector3.Dot(Body(shaftId).transform.forward, motorTransform.forward) < -.9999f, "Reverse shaft button did not publish its direction.");
            await History(); Matches(start); Object.Destroy(holder);

            int ghostFrames = 0;
            peer.Presence += batch => { if (batch.previews.Any(p => p.author == connection.Participant.id)) Interlocked.Increment(ref ghostFrames); };
            Begin();
            var baseline = WireJson.Clone(Document());
            tool.Seek(1);
            Require(Quaternion.Angle(Body(shaftId).transform.rotation, Rotation(baseline.parts.Single(p => p.id == shaftId))) > 80, "Mouse preview did not rotate the shaft locally.");
            Require(Quaternion.Angle(Body(outputId).transform.rotation, Rotation(baseline.parts.Single(p => p.id == outputId))) > 20, "Gear ratio did not propagate locally.");
            Require(!CollaborationSession.HasReservation && BuildTransfer.Capture(selection.current) == null, "Private simulation took a lease or leaked into clipboard export.");
            var manager = Object.FindFirstObjectByType<BuildsManager>();
            string savedPath = Path.Combine(LocalPreferences.ProfileDirectory ?? Path.GetTempPath(), "private-animation-" + Guid.NewGuid().ToString("N") + ".pbb");
            manager.buildPath = savedPath;
            Require(await (Task<bool>)Invoke(manager, "SaveAsync", false), "Save during local animation failed.");
            Require(manager.CurrentBuildIsSaved, "Private animation dirtied the saved accepted document.");
            var saved = BuildsManager.ParsePath(savedPath);
            Require(Quaternion.Angle(saved.parts.Single(p => p.connectionId == shaftId).GetRot(), Rotation(baseline.parts.Single(p => p.id == shaftId))) < .001f,
                "File save included a private animation pose.");
            Require(saved.chains.Single().members.ToHashSet().SetEquals(chain.members), "Accepted chain was omitted from the local file snapshot.");
            await Task.Delay(350);
            Require(peer.Snapshot.revision == baseline.revision && DocumentModel.Hash(peer.Snapshot) == DocumentModel.Hash(baseline) && ghostFrames == 0,
                "Animation preview was published before confirmation.");
            tool.Cancel(); Matches(baseline);
            Require(Document().revision == baseline.revision, "Cancel changed shared history.");

            // Confirm through the actual mouse-input path, rather than calling the network API directly.
            Begin(); tool.Seek(1);
            var expected = tool.Current.tracks.Where(t => t.rotates).Select(t => CollaborationScene.CaptureLive(t.body)).ToArray();
            var point = new Vector2(Screen.width * .6f, Screen.height * .55f);
            Point(point); Set(tool, "lastPointer", point); Set(tool, "beganFrame", -1);
            Require(!MouseInput.overUI, "Mouse confirmation point is covered by UI.");
            Point(point, true);
            Invoke(tool, "ReadInput", Mouse.current, Keyboard.current);
            Point(point);
            await Accepted(baseline.revision + 1);
            Require(tool.Current == null && !tool.IsCommitting, "Mouse confirmation kept an active private preview.");
            foreach (var part in expected) Require(Quaternion.Angle(Rotation(part), Rotation(peer.Snapshot.parts.Single(p => p.id == part.id))) < .001f, "Mouse confirmation lost a drivetrain result.");
            Require(DocumentModel.SamePart(baseline.parts.Single(p => p.id == motorId), Document().parts.Single(p => p.id == motorId)) &&
                DocumentModel.SamePart(baseline.parts.Single(p => p.id == bearingId), Document().parts.Single(p => p.id == bearingId)), "Simulation moved stationary housings or bearings.");
            var confirmed = WireJson.Clone(Document());
            await History(); Matches(baseline);
            await History(true); Matches(confirmed);
            await History();

            Begin(); tool.TogglePlayback();
            await Task.Delay(60);
            Invoke(tool, "ReadInput", Mouse.current, Keyboard.current);
            Require(tool.IsPlaying && tool.AnimationVisible && tool.Current.Time > 0, "Timeline playback did not advance locally.");
            tool.TogglePlayback(); tool.ResetMotion(); Matches(Document());
            tool.Seek(.5);
            long beforeTimeline = Document().revision;
            await Task.Delay(200);
            Require(peer.Snapshot.revision == beforeTimeline && ghostFrames == 0, "Timeline scrub/playback leaked over the network.");
            var setPose = Object.FindObjectsByType<UnityEngine.UI.Button>(FindObjectsInactive.Include, FindObjectsSortMode.None).Single(b => b.name == "Set Pose");
            Require(setPose.interactable, "Timeline Set pose is unavailable.");
            setPose.onClick.Invoke();
            await Accepted(beforeTimeline + 1);
            Require(tool.Current == null, "Timeline Set pose did not finish its preview.");

            // A teammate may edit during the private preview. Restore it before applying their result.
            Begin(); tool.Seek(.75);
            var remote = WireJson.Clone(peer.Snapshot.parts.Single(p => p.id == shaftId));
            var remoteRotation = Quaternion.AngleAxis(15, Body(shaftId).transform.forward) * Rotation(remote);
            remote.rotation = new double[] { remoteRotation.x, remoteRotation.y, remoteRotation.z, remoteRotation.w };
            var hold = await peer.ReserveAsync(new[] { shaftId });
            var remoteReceipt = await peer.SubmitAsync(peer.CreateTransaction("SetPoses", new[] { remote }, lease: hold.token));
            await Accepted(remoteReceipt.revision);
            Require(tool.Current == null && Vector3.Distance(Body(shaftId).transform.position, Position(remote)) < .001f, "Remote edit did not invalidate the local simulation safely.");
            tool.Cancel(); Matches(Document());

            // Even an unrelated create can change the discovered graph; a frozen old result must reject.
            Begin(); tool.Seek(.5);
            long oldRevision = Document().revision;
            var frozen = tool.Current.tracks.Select(t => CollaborationScene.CaptureLive(t.body)).ToArray();
            var oldVersions = CollaborationSession.Versions(frozen.Select(p => p.id));
            var extra = WireJson.Clone(remote); extra.id = Guid.NewGuid().ToString("N"); extra.position[0] += 50;
            var added = await peer.SubmitAsync(peer.CreateTransaction("AddParts", new[] { extra }));
            await Accepted(added.revision);
            Require(tool.Current == null && !await CollaborationSession.CommitResolvedPosesAsync(frozen, oldVersions, oldRevision), "Stale mechanism graph was committed.");
            Require(Document().revision == added.revision, "Rejected stale mechanism changed history.");
            Matches(Document());

            hold = await peer.ReserveAsync(new[] { shaftId });
            Begin(); tool.Seek(.5); next = Document().revision;
            tool.Commit();
            await Until(() => tool.Current == null && !CollaborationSession.HasPending);
            Require(Document().revision == next, "A denied simulation reservation partly changed the mechanism.");
            Matches(Document()); await peer.ReleaseAsync(hold.token);

            Begin(); tool.Seek(.5);
            connection.Suspend("Simulation test: disconnect during private preview.");
            await Until(() => !SimulationTool.HasPreview && !SimulationTool.IsActive);
            Matches(Document());
            await (Task)Invoke(session, "ReconnectAsync");
            Require(connection.IsConnected, "Simulation disconnect prevented reconnect.");
            Matches(Document());
            Require(ghostFrames == 0, "Private simulation sent ghost frames.");
            // Materialize a real signed inner-idler route through atomic shared placement.
            var advanced = ChainContourValidation.AdvancedFixture();
            foreach (var part in advanced) part.transform.position += Vector3.right * 300;
            var routed = ChainLoop.FromData(ChainContourValidation.Route(advanced)); string routeId = routed.ConnectionId;
            var routeData = routed.Data;
            next = Document().revision + 1;
            CollaborationSession.PlaceCopies(advanced.Select(p => p.gameObject).ToList(), temporaryChains: new List<GameObject> { routed.gameObject });
            await Accepted(next);
            var acceptedRoute = DocumentModel.Chains(Document()).Single(c => c.id == routeId);
            Require(acceptedRoute.routeVersion == 1 && DocumentModel.RouteKey(acceptedRoute.members, 1, acceptedRoute.wraps) ==
                DocumentModel.RouteKey(routeData.members, 1, routeData.wraps) &&
                Object.FindObjectsByType<ChainLoop>(FindObjectsSortMode.None).Single(c => c.ConnectionId == routeId).TryContour(out _, out _),
                "Remote canonical materialization lost the inner route");
            await History(); Require(!DocumentModel.Chains(Document()).Any(c => c.id == routeId), "Signed route undo left topology");
            await History(true); Require(DocumentModel.Chains(Document()).Any(c => c.id == routeId && c.wraps.Contains(1)), "Signed route redo lost identity/wraps");
            var idlerId = routeData.members[1]; var idlerPose = WireJson.Clone(peer.Snapshot.parts.Single(p => p.id == idlerId));
            var displaced = WireJson.Clone(idlerPose); displaced.position[2] += .2;
            hold = await peer.ReserveAsync(new[] { idlerId });
            var displacedReceipt = await peer.SubmitAsync(peer.CreateTransaction("SetPoses", new[] { displaced }, lease: hold.token));
            await Accepted(displacedReceipt.revision); await peer.ReleaseAsync(hold.token);
            ChainLoop.ApplyRecords(DocumentModel.Chains(Document()));
            routed = Object.FindObjectsByType<ChainLoop>(FindObjectsSortMode.None).Single(c => c.ConnectionId == routeId);
            Require(!routed.TryContour(out _, out _), "Invalid accepted plane still transmitted motion");
            idlerPose.version = peer.Snapshot.parts.Single(p => p.id == idlerId).version;
            hold = await peer.ReserveAsync(new[] { idlerId });
            var restoredRoute = await peer.SubmitAsync(peer.CreateTransaction("SetPoses", new[] { idlerPose }, lease: hold.token));
            await Accepted(restoredRoute.revision); await peer.ReleaseAsync(hold.token);
            Require(routed.ConnectionId == routeId && routed.TryContour(out _, out _), "Remote invalidation/restoration lost the logical route identity");

            await peer.LeaveAsync();
            var owned = Get<CollaborationHost>(session, "host");
            Invoke(session, "Detach"); await Get<Task>(session, "hostShutdown"); await owned.StopAsync();
            File.Delete(savedPath);
        }
        private static Vector3 Position(Part part) => new((float)part.position[0], (float)part.position[1], (float)part.position[2]);
        private static Quaternion Rotation(Part part) => new((float)part.rotation[0], (float)part.rotation[1], (float)part.rotation[2], (float)part.rotation[3]);
        private static void Point(Vector2 point, bool down = false) {
            foreach (var mouse in InputSystem.devices.OfType<Mouse>()) {
                var state = new MouseState { position = point };
                if (down) state = state.WithButton(MouseButton.Left);
                InputSystem.QueueStateEvent(mouse, state);
            }
            typeof(InputSystem).GetMethod("Update", BindingFlags.NonPublic | BindingFlags.Static, null,
                new[] { typeof(InputUpdateType) }, null).Invoke(null, new object[] { InputUpdateType.Dynamic });
        }
        private static void UpdateInput() => typeof(InputSystem).GetMethod("Update", BindingFlags.NonPublic | BindingFlags.Static, null,
            new[] { typeof(InputUpdateType) }, null).Invoke(null, new object[] { InputUpdateType.Dynamic });
        private static async Task Until(Func<bool> predicate) {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (!predicate()) { if (watch.Elapsed.TotalSeconds > 15) throw new TimeoutException("Collaboration simulation scenario timed out."); await Task.Delay(20); }
        }
        private static T Get<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(target);
        private static void Set(object target, string name, object value) => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(target, value);
        private static object Invoke(object target, string name, params object[] args) => target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(target, args);
        private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    }
}
