using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace Protobot.Collaboration.Server {
    public sealed partial class Room {
        private Dictionary<string, byte[]> assetBytes = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        private long minimumCursor;
        private Dictionary<string, string> assetNames = new Dictionary<string, string>(StringComparer.Ordinal);
        private Dictionary<string, long> assetArrayBytes = new Dictionary<string, long>(StringComparer.Ordinal);
        private void IndexAsset(GeometryAsset asset) { assetNames.Add(asset.hash, asset.name); assetArrayBytes.Add(asset.hash, GeometryTransfer.MaterializedBytes(asset)); }
        public void AuthorizeAsset(string token, string hash, bool upload) {
            lock (gate) {
                if (upload) Editor(token); else Authenticate(token);
                DocumentModel.Require(DocumentModel.ValidAssetHash(hash), "invalid-asset-hash");
            }
        }
        public int AssetLength(string token, string hash) {
            lock (gate) { AuthorizeAsset(token, hash, false); DocumentModel.Require(assetBytes.ContainsKey(hash), "missing-asset"); return assetBytes[hash].Length; }
        }
        public byte[] GetAsset(string token, string hash) => ReadAsset(token, hash).ToArray();
        internal ReadOnlyMemory<byte> ReadAsset(string token, string hash) {
            lock (gate) {
                AuthorizeAsset(token, hash, false);
                DocumentModel.Require(assetBytes.TryGetValue(hash, out var bytes), "missing-asset");
                return bytes; // Immutable canonical encoding; the HTTP adapter streams it in place.
            }
        }
        internal GeometryUsage GeometryUsageSnapshot(string token) {
            lock (gate) { Authenticate(token); return MeasureGeometryUsage(); }
        }
        private GeometryUsage MeasureGeometryUsage() {
            var used = new GeometryUsage { assets = assetBytes.Count, decodedBytes = assetArrayBytes.Values.Sum() };
            var referenced = DocumentModel.Assets(document).Select(a => a.hash).ToHashSet(StringComparer.Ordinal);
            foreach (var item in assetBytes) {
                used.retainedBytes += item.Value.Length;
                if (!referenced.Contains(item.Key)) { used.unusedAssets++; used.unusedBytes += item.Value.Length; }
            }
            return used;
        }
        internal void RequireUploadLength(long length) {
            lock (gate) geometryLimits.RequireModel(length, assetBytes.Values.Sum(bytes => (long)bytes.Length));
        }
        internal GeometryLimits ConfigureGeometry(int? modelBytes, int? roomBytes) {
            lock (gate) {
                if (modelBytes == null && roomBytes == null) return WireJson.Clone(geometryLimits);
                var limits = new GeometryLimits {
                    modelBytes = modelBytes ?? geometryLimits.modelBytes, roomBytes = roomBytes ?? geometryLimits.roomBytes
                };
                DocumentModel.Require(limits.IsValid, "invalid-room-geometry-limits");
                var used = MeasureGeometryUsage();
                DocumentModel.Require(used.retainedBytes <= limits.roomBytes && used.unusedBytes <= limits.UnusedBytes &&
                    assetBytes.Values.All(bytes => bytes.Length <= limits.modelBytes), "geometry-limits-below-usage");
                var info = WireJson.Clone(roomInfo); info.geometryLimits = limits;
                Persist(() => store.ConfigurePolicy(info, geometryOverride: true));
                roomInfo = info; geometryLimits = limits;
                return WireJson.Clone(limits);
            }
        }
        public void PutAsset(string token, string hash, byte[] bytes) => PutAsset(token, hash, new ArraySegment<byte>(bytes));
        internal int PutAsset(string token, string hash, ArraySegment<byte> bytes) {
            AuthorizeAsset(token, hash, true);
            RequireUploadLength(bytes.Count);
            var asset = GeometryTransfer.Decode(bytes);
            DocumentModel.Require(asset.hash == hash, "asset-hash-mismatch");
            // Bound the canonical form separately from the wire body.
            var canonical = GeometryTransfer.Encode(asset);
            lock (gate) {
                AuthorizeAsset(token, hash, true);
                var used = MeasureGeometryUsage();
                long decoded = GeometryTransfer.MaterializedBytes(asset);
                geometryLimits.RequireModel(canonical.Length, used.retainedBytes);
                if (assetBytes.TryGetValue(hash, out var existing)) return existing.Length;
                used.RequireUpload(geometryLimits, canonical.Length, decoded);
                using var capacity = processBudget?.Reserve(canonical.Length, decoded, 0);
                Persist(() => store.PutAsset(hash, canonical, asset.appearance != null));
                assetBytes.Add(hash, canonical); IndexAsset(asset); capacity?.Commit();
                return canonical.Length;
            }
        }
    }
    public sealed partial class RoomStore {
        private void InsertAsset(string hash, byte[] bytes, SqliteTransaction transaction) =>
            Execute("INSERT INTO assets VALUES($hash,$data)", transaction, ("$hash", hash), ("$data", bytes));
        internal void PutAsset(string hash, byte[] bytes, bool appearance) {
            bool upgradeAppearance = appearance && StorageVersion < 4;
            using var transaction = db.BeginTransaction();
            InsertAsset(hash, bytes, transaction);
            if (upgradeAppearance) Execute("PRAGMA user_version=4;", transaction);
            Finish(transaction, "asset");
        }
        private static void ValidateStoredAssets(RoomArchive archive) {
            var metadata = archive.assetMetadata;
            var limits = archive.info.geometryLimits ?? new GeometryLimits();
            var retained = archive.document.assets.ToDictionary(a => a.hash, StringComparer.Ordinal);
            foreach (var reference in retained.Values) {
                GeometryTransfer.ValidateReference(reference);
                DocumentModel.Require(metadata.TryGetValue(reference.hash, out var asset) && asset.name == reference.name, "missing-asset");
            }
            foreach (var part in archive.members.Values.SelectMany(m => m.history).SelectMany(h => h.before.Concat(h.after)))
                DocumentModel.Require(part.catalogId != "CUSTOM" || retained.ContainsKey(part.assetHash), "missing-history-asset");
            GeometryTransfer.RequireSceneBudget(archive.document, hash => metadata[hash].arrayBytes);
            var unused = archive.assets.Where(a => !retained.ContainsKey(a.Key)).ToArray();
            DocumentModel.Require(metadata.Values.Sum(a => a.arrayBytes) <= limits.DecodedBytes, "asset-materialization-quota");
            DocumentModel.Require(archive.assets.Values.Sum(b => (long)b.Length) <= limits.roomBytes &&
                unused.Length <= limits.UnusedAssets && unused.Sum(a => (long)a.Value.Length) <= limits.UnusedBytes, "asset-room-quota");
        }
        private void Migrate(RoomArchive archive) {
            // Load/replay/validate v1 completely before touching it. All changes commit in one SQLite transaction.
            var converted = WireJson.Clone(GeometryTransfer.References(archive.document)); converted.schema = 2;
            foreach (var asset in archive.document.assets) {
                archive.assets.Add(asset.hash, GeometryTransfer.Encode(asset));
                archive.assetMetadata.Add(asset.hash, (asset.name, GeometryTransfer.MaterializedBytes(asset)));
            }
            archive.document = converted;
            ValidateStoredAssets(archive);
            using var transaction = db.BeginTransaction();
            Execute("CREATE TABLE assets(hash TEXT PRIMARY KEY,data BLOB NOT NULL)", transaction);
            foreach (var asset in archive.assets) InsertAsset(asset.Key, asset.Value, transaction);
            // Old journal receipts/costs/history stay intact; geometry is replaced with hash references.
            foreach (var edit in archive.events) {
                edit.transaction.assetWrites = DocumentModel.AssetWrites(edit.transaction).Select(GeometryTransfer.Reference).ToArray();
                Execute("UPDATE journal SET data=$data WHERE revision=$revision", transaction, ("$data", WireJson.Encode(edit)), ("$revision", edit.revision));
            }
            // This migration checkpoint fences earlier event cursors. Clients join a consistent new snapshot.
            Execute("DELETE FROM checkpoints", transaction); Checkpoint(converted, transaction);
            archive.info.migrationRevision = converted.revision;
            Execute("UPDATE info SET data=$data WHERE id=1", transaction, ("$data", WireJson.Encode(archive.info)));
            Execute("UPDATE state SET checkpoint_revision=$revision WHERE id=1; PRAGMA user_version=2;", transaction, ("$revision", converted.revision));
            Finish(transaction, "migration"); checkpointRevision = converted.revision; checkpointBytes = 0;
        }
    }
}
