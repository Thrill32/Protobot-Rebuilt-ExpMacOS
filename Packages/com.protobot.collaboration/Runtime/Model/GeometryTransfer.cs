using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Runtime.Serialization.Json;

namespace Protobot.Collaboration {
    [Serializable] public sealed class GeometryLimits {
        public int version = GeometryTransfer.LimitsVersion;
        public int modelBytes = GeometryTransfer.DefaultBytes;
        public int roomBytes = GeometryTransfer.DefaultBytes;
        public int DecodedBytes => GeometryTransfer.MaxMaterializedBytes;
        public int LiveInstanceBytes => GeometryTransfer.MaxSceneGeometryBytes;
        public int UnusedBytes => modelBytes;
        public int UnusedAssets => GeometryTransfer.MaxUnusedAssets;
        public bool AllowsPreviousClient => modelBytes <= GeometryTransfer.PreviousMaxBytes && roomBytes <= GeometryTransfer.PreviousMaxBytes;

        public bool IsValid => version == GeometryTransfer.LimitsVersion && modelBytes > 0 && modelBytes <= roomBytes && roomBytes <= GeometryTransfer.MaxRoomBytes;

        public void RequireModel(long size, long retained = 0) =>
            GeometryTransfer.RequireCapacity("asset-byte-limit", size, 0, modelBytes, Math.Max(0, roomBytes - retained));
        public void RequireRetained(long addition, long retained = 0) =>
            GeometryTransfer.RequireCapacity("asset-room-quota", addition, retained, roomBytes, Math.Max(0, roomBytes - retained));
    }

    [Serializable] public sealed class GeometryUsage {
        public long retainedBytes, decodedBytes, unusedBytes;
        public int assets, unusedAssets;

        public void RequireUpload(GeometryLimits limits, long encoded, long decoded) {
            limits.RequireModel(encoded, retainedBytes);
            limits.RequireRetained(encoded, retainedBytes);
            long remaining = limits.roomBytes - retainedBytes;
            GeometryTransfer.RequireCapacity("asset-materialization-quota", decoded, decodedBytes, limits.DecodedBytes, remaining);
            DocumentModel.Require(assets < DocumentModel.MaxAssets, "asset-room-quota");
            GeometryTransfer.RequireCapacity("asset-unused-quota", encoded, unusedBytes, limits.UnusedBytes, remaining);
            DocumentModel.Require(unusedAssets < limits.UnusedAssets, "asset-unused-quota");
        }
    }

    // Geometry and hydrated local files have independent bounds. Ordinary messages stay at 4 MiB.
    public static class GeometryTransfer {
        public const int MiB = 1024 * 1024;
        public const int LimitsVersion = 2;
        public const int PreviousLimitsVersion = 1;
        public const int LegacyMaxAssetBytes = 8 * MiB;
        public const int PreviousMaxBytes = 64 * MiB;
        public const int DefaultBytes = 128 * MiB;
        public const int MaxAssetBytes = 256 * MiB;
        public const int MaxRoomBytes = 256 * MiB;
        public const int MaxSceneGeometryBytes = 128 * MiB;
        public const int MaxMaterializedBytes = 128 * MiB;
        public const int MaxUnusedAssets = 16;
        public const int BufferBytes = 64 * 1024;

        public static GeometryLimits ServerLimits(Capabilities capabilities) {
            if (capabilities.geometryLimits != null) {
                DocumentModel.Require(capabilities.geometryLimits.IsValid, "geometry-limits-unsupported");
                return capabilities.geometryLimits;
            }
            if (capabilities.geometryLimitsVersion == 0)
                return new GeometryLimits { modelBytes = LegacyMaxAssetBytes, roomBytes = PreviousMaxBytes };
            DocumentModel.Require(capabilities.geometryLimitsVersion == PreviousLimitsVersion &&
                capabilities.geometryAssetBytes > 0 && capabilities.geometryAssetBytes <= PreviousMaxBytes, "geometry-limits-unsupported");
            return new GeometryLimits { modelBytes = capabilities.geometryAssetBytes, roomBytes = PreviousMaxBytes };
        }
        public static int ServerAssetLimit(Capabilities capabilities) => ServerLimits(capabilities).modelBytes;

        public static void RequireCapacity(string code, long addition, long used, long limit, long? remainingRoom = null) {
            if (addition <= limit - used) return;
            throw new CollaborationException(code) { GeometryDetail = new GeometryLimitDetail {
                addition = addition, used = used, limit = limit, remainingRoomBytes = remainingRoom
            } };
        }
        public static bool HasAppearance(Document document) => DocumentModel.Assets(document).Any(asset => asset?.appearance != null);
        public static void RequireAppearanceSupport(bool hasAppearance, int version) {
            DocumentModel.Require(!hasAppearance || version == CustomAppearance.Version, "appearance-helper-required");
        }
        public static bool HasGeometry(GeometryAsset asset) => asset?.vertices != null && asset.vertices.Length > 0;
        public static GeometryAsset Reference(GeometryAsset asset) => new GeometryAsset { hash = asset.hash, name = asset.name };
        public static void ValidateReference(GeometryAsset asset) {
            DocumentModel.Require(asset != null && DocumentModel.ValidAssetHash(asset.hash) && asset.name != null && asset.name.Length >= 1 &&
                asset.name.Length <= 200 && asset.vertices != null && asset.vertices.Length == 0 && asset.triangles != null && asset.triangles.Length == 0 && asset.appearance == null, "invalid-asset-reference");
        }
        public static long MaterializedBytes(GeometryAsset asset) => asset.appearance?.ResourceBytes(asset.vertices.Length, asset.triangles.Length) ??
            ((long)(asset.vertices?.Length ?? 0) * sizeof(double) + (long)(asset.triangles?.Length ?? 0) * sizeof(int));
        public static Document CloneDocument(Document document) {
            var assets = DocumentModel.Assets(document);
            DocumentModel.Require(assets.Sum(MaterializedBytes) <= MaxMaterializedBytes, "asset-materialization-quota");
            var copy = WireJson.Clone(References(document));
            copy.assets = assets.Select(asset => new GeometryAsset { hash = asset.hash, name = asset.name, vertices = asset.vertices.ToArray(), triangles = asset.triangles.ToArray(), appearance = asset.appearance?.Copy() }).ToArray();
            return copy;
        }
        public static Document References(Document document) {
            // Geometry arrays are immutable; clone only the bounded metadata here.
            var assets = document.assets;
            var copy = new Document { schema = document.schema, generation = document.generation, catalogHash = document.catalogHash, revision = document.revision,
                parts = document.parts, tombstones = document.tombstones, chains = document.chains, chainTombstones = document.chainTombstones,
                assets = (assets ?? Array.Empty<GeometryAsset>()).Select(Reference).ToArray() };
            return copy;
        }
        private static GeometryAsset Canonical(GeometryAsset asset) {
            DocumentModel.ValidateAssetContent(asset);
            // The established geometry hash uses IEEE float coordinates. Store exactly those values.
            return new GeometryAsset { hash = asset.hash, name = asset.name,
                vertices = asset.vertices.Select(v => v == 0 ? 0.0 : (double)(float)v).ToArray(), triangles = asset.triangles, appearance = asset.appearance };
        }
        public static long EncodedSize(GeometryAsset asset, CancellationToken cancellation = default) =>
            LocalJson.Measure(Canonical(asset), cancellation);
        public static byte[] Encode(GeometryAsset asset) => Encode(asset, MaxAssetBytes);
        public static byte[] Encode(GeometryAsset asset, int maximum, CancellationToken cancellation = default) {
            DocumentModel.Require(maximum > 0 && maximum <= MaxAssetBytes, "asset-byte-limit");
            return LocalJson.Encode(Canonical(asset), maximum, cancellation);
        }
        public static GeometryAsset Decode(byte[] bytes) => Decode(bytes == null ? default : new ArraySegment<byte>(bytes));
        public static GeometryAsset Decode(ArraySegment<byte> bytes) {
            var asset = LocalJson.Decode<GeometryAsset>(bytes, MaxAssetBytes);
            DocumentModel.ValidateAssetContent(asset); return asset;
        }
        // Count every live instance, including copies that share one encoded asset.
        public static void RequireSceneBudget(Document document, Func<string, long> arrayBytes, long additionalBytes = 0) =>
            RequireCapacity("asset-scene-quota", additionalBytes,
                document.parts.Where(p => p.catalogId == "CUSTOM").Sum(p => arrayBytes(p.assetHash)), MaxSceneGeometryBytes);
        public static void RequireHydrated(Document document, GeometryLimits limits = null) {
            limits ??= new GeometryLimits { modelBytes = MaxAssetBytes, roomBytes = MaxRoomBytes };
            var assets = DocumentModel.Assets(document);
            DocumentModel.Require(assets.All(HasGeometry), "missing-asset");
            RequireCapacity("asset-materialization-quota", assets.Sum(MaterializedBytes), 0, limits.DecodedBytes);
            var byHash = assets.ToDictionary(a => a.hash);
            RequireSceneBudget(document, hash => MaterializedBytes(byHash[hash]));
            long retained = 0;
            foreach (var asset in assets) {
                long size = EncodedSize(asset);
                limits.RequireModel(size, retained);
                limits.RequireRetained(size, retained);
                retained += size;
            }
        }
    }

    public static class LocalJson {
        // Maximum room asset budget + ordinary metadata/catalog overhead. Never used for event decoding.
        public const int MetadataBytes = 8 * GeometryTransfer.MiB;
        public const int MaxBytes = GeometryTransfer.MaxRoomBytes + MetadataBytes;
        public static byte[] Encode<T>(T value, int maximum = MaxBytes, CancellationToken cancellation = default) {
            return Encode(value, maximum, cancellation, wireNumbers: false);
        }
        internal static byte[] EncodeWire<T>(T value, int maximum, CancellationToken cancellation) =>
            Encode(value, maximum, cancellation, wireNumbers: true);
        private static byte[] Encode<T>(T value, int maximum, CancellationToken cancellation, bool wireNumbers) {
            cancellation.ThrowIfCancellationRequested();
            using (var stream = new LimitedStream(maximum, cancellation)) {
                try {
                    var serializer = Serializer<T>();
                    if (wireNumbers) WireJson.Write(stream, serializer, value);
                    else serializer.WriteObject(stream, value);
                    return stream.ToArray();
                }
                // Mono's serializer can wrap exceptions thrown by the output stream.
                // Preserve our own bounded-write failure without exposing serializer text.
                catch (Exception) when (stream.Exceeded) { throw new CollaborationException("local-serialization-limit"); }
            }
        }
        public static T Decode<T>(byte[] bytes, int maximum = MaxBytes) =>
            Decode<T>(bytes == null ? default : new ArraySegment<byte>(bytes), maximum);
        internal static T Decode<T>(ArraySegment<byte> bytes, int maximum) {
            DocumentModel.Require(bytes.Array != null && bytes.Count <= maximum, "local-serialization-limit");
            using (var stream = new MemoryStream(bytes.Array, bytes.Offset, bytes.Count)) return (T)Serializer<T>().ReadObject(stream);
        }
        public static T Clone<T>(T value) => Decode<T>(Encode(value));
        private static DataContractJsonSerializer Serializer<T>() => new DataContractJsonSerializer(typeof(T), new DataContractJsonSerializerSettings { MaxItemsInObjectGraph = int.MaxValue });
        internal static long Measure<T>(T value, CancellationToken cancellation) {
            using (var stream = new CountingStream(cancellation)) {
                Serializer<T>().WriteObject(stream, value);
                return stream.Length;
            }
        }
        private sealed class CountingStream : Stream {
            private readonly CancellationToken cancellation;
            private long length;
            public CountingStream(CancellationToken cancellation) { this.cancellation = cancellation; }
            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => length;
            public override long Position { get => length; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) { cancellation.ThrowIfCancellationRequested(); length += count; }
            public override void WriteByte(byte value) { cancellation.ThrowIfCancellationRequested(); length++; }
        }
        private sealed class LimitedStream : MemoryStream {
            private readonly int maximum;
            private readonly CancellationToken cancellation;
            public bool Exceeded { get; private set; }
            public LimitedStream(int limit, CancellationToken cancellation) { maximum = limit; this.cancellation = cancellation; }
            public override void Write(byte[] buffer, int offset, int count) {
                cancellation.ThrowIfCancellationRequested();
                RequireSpace(count); base.Write(buffer, offset, count);
            }
            public override void WriteByte(byte value) { cancellation.ThrowIfCancellationRequested(); RequireSpace(1); base.WriteByte(value); }
            private void RequireSpace(int count) {
                if (Length + count <= maximum) return;
                Exceeded = true;
                throw new CollaborationException("local-serialization-limit");
            }
        }
    }
}
