using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Protobot.Collaboration;
using Protobot.Tools;
using Protobot.UI;
using UnityEngine;

namespace Protobot {
    public sealed partial class CollaborationSession {
        private const int MaxPredictions = 8;
        private const string PendingTargetMessage = "Wait for the earlier edit to finish before using its parts.";
        private readonly List<OptimisticEdit> optimisticEdits = new();
        private OptimisticEdit optimisticGesture;
        private bool drainingOptimisticEdits;

        private sealed class OptimisticEdit {
            public CollaborationClient Connection;
            public long Epoch;
            public string[] SourceIds = Array.Empty<string>();
            public VersionRef[] Expected;
            public List<GameObject> Bodies;
            public Task<LeaseResponse> Reservation;
            public HashSet<string> PreviewIds;
            public long PreviewSequence;
            public float NextPreview, NextRenew;
            public bool SendingPreview, Renewing;
            public Part[] Writes;
            public HashSet<string> WriteIds;
            public ChainRecord[] Routes = Array.Empty<ChainRecord>();
            public List<GameObject> StagedParts;
            public GameObject Display;
            public string OperationId;
            public bool Visible = true;
            public bool AuthorityAccepted, Applied;
            public string Lease => Reservation?.Status == TaskStatus.RanToCompletion ? Reservation.Result.token : null;
            public bool HasUnresolvedReceipt => OperationId != null && Connection.HasPendingOperation(OperationId);
            public bool NeedsReconciliation => HasUnresolvedReceipt || AuthorityAccepted && Visible;
        }

        private bool HasOptimisticEdits => optimisticGesture != null || optimisticEdits.Count > 0;
        internal static bool HasConfirmedPrediction => IsShared && instance.optimisticEdits.Count > 0;
        internal static bool CanOptimisticallyEdit => !IsShared || instance.client.IsConnected && !instance.busy &&
            instance.client.Participant.role != "viewer" && !instance.submitting && !instance.reserving && instance.lease == null &&
            instance.committed.revision >= instance.lastSubmittedRevision;

        private bool IsPredictedPart(string id) =>
            optimisticGesture?.SourceIds.Contains(id) == true ||
            optimisticEdits.Any(edit => edit.Visible && edit.WriteIds.Contains(id));

        internal static bool ReadsPredictedParts(VersionRef[] dependencies) => IsShared &&
            dependencies?.Any(target => instance.IsPredictedPart(target.id)) == true;

        internal static bool CanUseCatalogTarget(VersionRef[] dependencies, bool targetWasPredicted) {
            if (!IsShared) return true;
            if (ReadsPredictedParts(dependencies)) return instance.EditLimit(PendingTargetMessage);
            if (targetWasPredicted) return instance.EditLimit("Position the part again to refresh its attachment to the accepted build.");
            return true;
        }

        internal static bool BeginOptimisticPose(List<GameObject> bodies, bool copy) {
            var session = instance;
            if (!CanOptimisticallyEdit || session.optimisticGesture != null) return false;
            var saved = CollaborationScene.Bodies(bodies);
            var ids = saved.Select(body => body.GetComponent<SavedObject>().ConnectionId).ToArray();
            if (ids.Any(session.IsPredictedPart)) return session.EditLimit(PendingTargetMessage);
            if (ids.Length == 0) return false;
            if (session.optimisticEdits.Count >= MaxPredictions) return session.EditLimit("Wait for a pending edit to finish.");
            int routes = copy ? session.CompleteRoutes(ids.ToHashSet(StringComparer.Ordinal)).Count() : 0;
            if (!CheckEditBudget(ids.Length, ids.Length + (copy ? ids.Length : 0) + routes, copy ? ids.Length : 0, routes) ||
                copy && !CheckCustomCopyCapacity(saved.Select(body => body.GetComponent<CustomModel>())
                    .Where(model => model != null).Select(model => model.Snapshot()))) return false;
            var edit = new OptimisticEdit {
                Connection = session.client, Epoch = session.client.ConnectionEpoch, SourceIds = ids, Bodies = saved,
                Expected = Versions(ids), PreviewIds = ids.OrderBy(id => id, StringComparer.Ordinal)
                    .Take(CollaborationProtocol.PreviewPartCount(ids.Length)).ToHashSet(StringComparer.Ordinal)
            };
            session.optimisticGesture = edit;
            edit.Reservation = session.RequestOptimisticLease(edit);
            _ = session.ObserveOptimisticLease(edit);
            return edit.Visible;
        }

        private bool IsCurrent(OptimisticEdit edit) => client == edit.Connection && client.ConnectionEpoch == edit.Epoch;

        private async Task<LeaseResponse> RequestOptimisticLease(OptimisticEdit edit) {
            await releasePending;
            DocumentModel.Require(edit.Visible && IsCurrent(edit) && client.IsConnected, "disconnected");
            return await client.ReserveAsync(edit.SourceIds);
        }

        private async Task ObserveOptimisticLease(OptimisticEdit edit) {
            try {
                await edit.Reservation;
                if (!edit.Visible || !IsCurrent(edit)) return;
                edit.NextRenew = Time.realtimeSinceStartup + 3;
                edit.NextPreview = Time.realtimeSinceStartup;
            }
            catch (Exception error) {
                if (edit.Visible && IsCurrent(edit)) RevertPrediction(edit, WireFailure.Code(error));
            }
        }

        internal static void CancelOptimisticPose() {
            if (!IsShared || instance.optimisticGesture == null) return;
            var edit = instance.optimisticGesture;
            instance.optimisticGesture = null;
            instance.HidePrediction(edit, restore: true);
        }

        internal static void ConfirmOptimisticPose(List<GameObject> copies) {
            var session = instance;
            var edit = session.optimisticGesture;
            if (edit == null) { ObjectDuplicator.DiscardCopies(copies); return; }
            session.optimisticGesture = null;
            try {
                if (!session.IsCurrent(edit) || !session.client.IsConnected) {
                    session.RevertPrediction(edit, "event-stream-disconnected");
                    return;
                }
                var accepted = session.committed.parts.ToDictionary(part => part.id);
                var moved = edit.Bodies.Select(body => CollaborationScene.PredictPose(body, accepted[body.GetComponent<SavedObject>().ConnectionId])).ToArray();
                if (copies.Count == 0 && moved.All(part => DocumentModel.SamePart(part, accepted[part.id]))) {
                    session.HidePrediction(edit, restore: true);
                    return;
                }
                edit.Routes = session.CaptureCopiedRoutes(edit.Bodies, copies);
                edit.Writes = moved.Concat(CollaborationScene.Bodies(copies).Select(body => CollaborationScene.CaptureLive(body))).ToArray();
                if (copies.Count > 0) session.StagePrediction(edit, copies);
                session.QueuePrediction(edit);
            }
            catch (Exception error) { session.RevertPrediction(edit, WireFailure.Code(error)); }
            finally { ObjectDuplicator.DiscardCopies(copies); }
        }

        public static void PlaceCatalog(GameObject temporary, VersionRef[] dependencies = null) {
            var session = instance;
            var temporaryParts = new List<GameObject> { temporary };
            try {
                if (!IsShared || !CanOptimisticallyEdit || session.optimisticGesture != null || !CheckPlacementBudget(1)) return;
                if (session.optimisticEdits.Count >= MaxPredictions) { session.EditLimit("Wait for a pending edit to finish."); return; }
                if (!CanUseCatalogTarget(dependencies, targetWasPredicted: false)) return;
                var edit = new OptimisticEdit {
                    Connection = session.client, Epoch = session.client.ConnectionEpoch,
                    Writes = new[] { CollaborationScene.CaptureLive(temporary) },
                    Expected = dependencies ?? Array.Empty<VersionRef>()
                };
                session.StagePrediction(edit, temporaryParts);
                session.QueuePrediction(edit);
            }
            catch (Exception error) { session?.Report(error); }
            finally { ObjectDuplicator.DiscardCopies(temporaryParts); }
        }

        private void StagePrediction(OptimisticEdit edit, List<GameObject> parts) {
            // Render the generated catalog part (including its materials) while keeping
            // its staging objects inactive and outside picking, physics and the build.
            edit.Display = new GameObject("Pending shared parts");
            try {
                foreach (var renderer in MeshCombiner.GetRenderers(parts)) {
                    var display = new GameObject(renderer.name);
                    display.transform.SetParent(edit.Display.transform, false);
                    display.transform.SetPositionAndRotation(renderer.transform.position, renderer.transform.rotation);
                    display.transform.localScale = renderer.transform.lossyScale;
                    display.layer = renderer.gameObject.layer;
                    display.AddComponent<MeshFilter>().sharedMesh = renderer.GetComponent<MeshFilter>().sharedMesh;
                    var visual = display.AddComponent<MeshRenderer>();
                    visual.sharedMaterials = renderer.sharedMaterials;
                    visual.shadowCastingMode = renderer.shadowCastingMode;
                    visual.receiveShadows = renderer.receiveShadows;
                }
                edit.StagedParts = new List<GameObject>(parts);
                foreach (var part in edit.StagedParts) part.SetActive(false);
                parts.Clear();
            }
            catch {
                edit.Display.SetActive(false);
                Destroy(edit.Display);
                throw;
            }
        }

        private void QueuePrediction(OptimisticEdit edit) {
            edit.WriteIds = edit.Writes.Select(part => part.id).ToHashSet(StringComparer.Ordinal);
            optimisticEdits.Add(edit);
            status = "Confirming shared edit…";
            if (!drainingOptimisticEdits) _ = DrainOptimisticEdits();
        }

        private async Task DrainOptimisticEdits() {
            drainingOptimisticEdits = true;
            try {
                while (optimisticEdits.Count > 0 && client?.IsConnected == true) {
                    var edit = optimisticEdits[0];
                    // Reconnect owns the old presentation and the receipt of any already-sent edit.
                    if (!IsCurrent(edit) || edit.OperationId != null) break;
                    try {
                        if (!edit.Visible) continue;
                        if (edit.Reservation != null) await edit.Reservation;
                        if (!IsCurrent(edit)) break;
                        if (!edit.Visible || !client.IsConnected) continue;
                        // The authority fences each author's monotonic sequence.
                        // Reservations and previews can proceed while this FIFO waits.
                        string kind = edit.Reservation == null ? "AddParts" : edit.StagedParts != null ? "TransformAndCopy" : "SetPoses";
                        var tx = CreateTransaction(kind, edit.Writes, dependencies: edit.Expected, token: edit.Lease, chainWrites: edit.Routes);
                        edit.OperationId = tx.operationId;
                        var receipt = await edit.Connection.SubmitWithReceiptRecoveryAsync(tx);
                        if (!IsCurrent(edit)) break;
                        if (receipt.accepted) {
                            edit.AuthorityAccepted = true;
                            while (edit.Visible && IsCurrent(edit) && client.IsConnected && committed.revision < receipt.revision)
                                await Task.Yield();
                            if (edit.Applied) status = "Accepted revision " + receipt.revision;
                        }
                        else if (edit.Visible) RevertPrediction(edit, receipt.error);
                    }
                    catch (Exception error) {
                        if (IsCurrent(edit) && edit.Visible && !edit.HasUnresolvedReceipt)
                            RevertPrediction(edit, WireFailure.Code(error));
                    }
                    finally {
                        if (IsCurrent(edit) && !edit.NeedsReconciliation) {
                            HidePrediction(edit, restore: true);
                            optimisticEdits.Remove(edit);
                        }
                    }
                    if (edit.NeedsReconciliation) break;
                }
            }
            finally { drainingOptimisticEdits = false; }
        }

        private void BeforePredictionApply(AcceptedEdit accepted) {
            var changed = accepted.transaction.writes.Select(part => part.id).Concat(accepted.transaction.deletes).ToHashSet(StringComparer.Ordinal);
            if (optimisticGesture != null && optimisticGesture.SourceIds.Any(changed.Contains))
                RevertPrediction(optimisticGesture, "stale-entity");
            foreach (var edit in optimisticEdits.ToArray()) {
                if (edit.Visible && edit.OperationId != accepted.transaction.operationId && edit.SourceIds.Any(changed.Contains))
                    RevertPrediction(edit, "stale-entity");
            }
        }

        private void SettlePrediction(AcceptedEdit accepted) {
            var edit = optimisticEdits.FirstOrDefault(candidate => candidate.OperationId == accepted.transaction.operationId);
            if (edit == null) return;
            edit.Applied = true;
            HidePrediction(edit, restore: false);
        }

        private void RevertPrediction(OptimisticEdit edit, string code) {
            if (optimisticGesture == edit) {
                optimisticGesture = null;
                KeyboardTransformTool.CancelActive();
            }
            HidePrediction(edit, restore: true);
            status = "Edit reverted. " + FriendlyStatus(code ?? "server-rejected-request");
            InteractionFeedback.Notify(status);
            Debug.LogWarning("Collaboration edit reverted (" + code + "): " + status);
        }

        private void HidePrediction(OptimisticEdit edit, bool restore) {
            if (!edit.Visible) return;
            edit.Visible = false;
            if (edit.Display != null) { edit.Display.SetActive(false); Destroy(edit.Display); }
            if (edit.StagedParts != null) ObjectDuplicator.DiscardCopies(edit.StagedParts);
            if (restore && edit.SourceIds.Length > 0) {
                var ids = edit.SourceIds.ToHashSet(StringComparer.Ordinal);
                CollaborationScene.RestorePoses(committed.parts.Where(part => ids.Contains(part.id)));
            }
            if (!edit.Applied && edit.Reservation != null) {
                var release = ReleaseOptimisticLease(edit);
                releasePending = releasePending.IsCompleted ? release : Task.WhenAll(releasePending, release);
            }
        }

        private async Task ReleaseOptimisticLease(OptimisticEdit edit) {
            try {
                var grant = await edit.Reservation;
                if (IsCurrent(edit) && client.IsConnected) await client.ReleaseAsync(grant.token);
            }
            catch { } // A lost connection leaves the short-lived lease to expire.
        }

        private void StopOptimisticEdits(bool keepUnresolved) {
            if (optimisticGesture != null) KeyboardTransformTool.CancelActive();
            CancelOptimisticPose();
            foreach (var edit in optimisticEdits.ToArray()) {
                if (keepUnresolved && edit.NeedsReconciliation) continue;
                HidePrediction(edit, restore: true);
                optimisticEdits.Remove(edit);
            }
        }

        private void UpdateOptimisticEdits() {
            if (client?.IsConnected != true) return;
            if (!drainingOptimisticEdits && optimisticEdits.Count > 0 && optimisticEdits[0].OperationId == null) _ = DrainOptimisticEdits();
            if (optimisticGesture != null) UpdateOptimisticLease(optimisticGesture, preview: true);
            foreach (var edit in optimisticEdits.ToArray()) UpdateOptimisticLease(edit, preview: false);
        }

        private void UpdateOptimisticLease(OptimisticEdit edit, bool preview) {
            if (!edit.Visible || edit.Lease == null) return;
            float now = Time.realtimeSinceStartup;
            if (!edit.Renewing && now >= edit.NextRenew) {
                edit.NextRenew = now + 3;
                _ = RenewOptimisticLease(edit);
            }
            if (preview && !edit.SendingPreview && now >= edit.NextPreview) {
                edit.NextPreview = now + CollaborationProtocol.PreviewIntervalMilliseconds(edit.SourceIds.Length) / 1000f;
                _ = SendOptimisticPreview(edit);
            }
        }

        private async Task RenewOptimisticLease(OptimisticEdit edit) {
            edit.Renewing = true;
            try { await edit.Connection.ReserveAsync(edit.SourceIds, edit.Lease); }
            catch (Exception error) {
                if (edit.Visible && edit.OperationId == null && IsCurrent(edit) && client.IsConnected)
                    RevertPrediction(edit, WireFailure.Code(error));
            }
            finally { edit.Renewing = false; }
        }

        private async Task SendOptimisticPreview(OptimisticEdit edit) {
            edit.SendingPreview = true;
            try {
                var parts = edit.Bodies.Where(body => body != null && edit.PreviewIds.Contains(body.GetComponent<SavedObject>().ConnectionId))
                    .Select(body => CollaborationScene.CapturePreview(body, new Pose(body.transform.position, body.transform.rotation),
                        edit.Connection.SupportsLargeEdits)).ToArray();
                await edit.Connection.PreviewAsync(new Preview { lease = edit.Lease, sequence = ++edit.PreviewSequence, parts = parts });
            }
            catch (Exception error) {
                if (edit == optimisticGesture && IsCurrent(edit) && client.IsConnected) RevertPrediction(edit, WireFailure.Code(error));
            }
            finally { edit.SendingPreview = false; }
        }
    }
}
