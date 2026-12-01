using System.Linq;

namespace Protobot.Collaboration.Server {
    public sealed partial class Room {
        public void AuthorizeDiagnostics(string credential) {
            lock (gate) {
                // Inspection also works after storage failure and never touches presence.
                if (ownerHash != null && credential != null && credential.Length < 256 && TokenHash(credential) == ownerHash) return;
                DocumentModel.Require(credential != null && credential.Length < 256 && sessions.TryGetValue(TokenHash(credential), out var member) &&
                    !member.revoked && member.participant.role == "owner", "owner-required");
                DocumentModel.Require(sessions[TokenHash(credential)].sessionGeneration == document.generation, "room-replaced");
            }
        }
        public RoomDiagnostic Diagnostics() {
            lock (gate) {
                var used = MeasureGeometryUsage();
                var geometry = GeometryUsage;
                return DiagnosticExport.Room(new RoomDiagnostic { room = Name, generation = document.generation, catalogHash = catalog.hash,
                    documentHash = diagnosticHash, revision = document.revision, status = IsHealthy ? "ready" : "room-storage-failed-restart-required",
                    usage = new RoomUsage {
                        participants = new ResourceMetric(ActiveCount(), 10), memberships = new ResourceMetric(members.Count, 1000),
                        assets = new ResourceMetric(assetBytes.Count, DocumentModel.MaxAssets),
                        largestModelBytes = new ResourceMetric(assetBytes.Values.Select(bytes => (long)bytes.Length).DefaultIfEmpty().Max(), geometryLimits.modelBytes),
                        retainedGeometryBytes = new ResourceMetric(geometry.bytes, geometryLimits.roomBytes),
                        decodedArrayBytes = new ResourceMetric(geometry.arrays, geometryLimits.DecodedBytes),
                        liveInstanceArrayBytes = new ResourceMetric(geometry.instances, geometryLimits.LiveInstanceBytes),
                        unusedUploads = new ResourceMetric(used.unusedAssets, geometryLimits.UnusedAssets), unusedUploadBytes = new ResourceMetric(used.unusedBytes, geometryLimits.UnusedBytes),
                        parts = new ResourceMetric(document.parts.Length, DocumentModel.MaxParts), chains = new ResourceMetric(document.chains.Length, DocumentModel.MaxChains),
                        historyBytes = new ResourceMetric(historyBytes, 64L * 1024 * 1024), receipts = new ResourceMetric(receiptCount, 20000),
                        journalEvents = new ResourceMetric(events.Count, 20000), historyEntries = members.Values.Sum(m => (long)m.history.Count)
                    } });
            }
        }
    }
}
