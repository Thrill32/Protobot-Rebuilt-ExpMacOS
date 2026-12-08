using System;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;

namespace Protobot.Collaboration {
    public static class CollaborationProtocol {
        public const string Version = "0.9.0-alpha";
        public const int ShortPollingVersion = 1;
        public const int MirrorVersion = 1;
        public const int PreviousLargeEditsVersion = 1;
        public const int LargeEditsVersion = 2;

        // An event can carry one reliable edit alongside the aggregate preview and the participant list.
        public const int MaxReliableEditBytes = 3 * 1024 * 1024;
        public const int MaxEditRequestBytes = MaxReliableEditBytes - 1024;
        public const int MaxLeaseRequestBytes = 192 * 1024;
        public const int MaxPreviewRequestBytes = 256 * 1024;
        public const int MaxRoomPreviewBytes = 768 * 1024;
        public const int LargePreviewParts = 128;

        public static int PreviewPartCount(int reservedParts) =>
            reservedParts > DocumentModel.PreviousReservationPartLimit ? LargePreviewParts : reservedParts;

        public static int PreviewIntervalMilliseconds(int reservedParts) =>
            reservedParts > DocumentModel.PreviousReservationPartLimit ? 500 : 100;
    }
    // Public fields and arrays are deliberate: this schema is also consumed by Unity.
    [Serializable] public sealed class Part {
        public string id;
        public long version;
        public string catalogId;
        public string state;
        public double[] position = new double[3];
        public double[] rotation = new double[] { 0, 0, 0, 1 };
        public bool hasPaint;
        [System.Runtime.Serialization.OptionalField] public bool mirrored;
        public double[] color = new double[] { 1, 1, 1 };
        // CUSTOM parts reference immutable document geometry and own an ordered
        // mounting layout. Catalog parts leave both fields empty.
        public string assetHash;
        public CustomMount[] mounts = Array.Empty<CustomMount>();
    }
    [Serializable] public sealed class Document {
        public int schema = 2;
        public string generation = Guid.NewGuid().ToString("N");
        public string catalogHash;
        public long revision;
        public Part[] parts = Array.Empty<Part>();
        public VersionRef[] tombstones = Array.Empty<VersionRef>();
        public ChainRecord[] chains = Array.Empty<ChainRecord>();
        public VersionRef[] chainTombstones = Array.Empty<VersionRef>();
        public GeometryAsset[] assets = Array.Empty<GeometryAsset>();
    }
    [Serializable, System.Runtime.Serialization.DataContract] public sealed class GeometryAsset {
        [System.Runtime.Serialization.DataMember] public string hash;
        [System.Runtime.Serialization.DataMember] public string name;
        [System.Runtime.Serialization.DataMember] public double[] vertices = Array.Empty<double>();
        [System.Runtime.Serialization.DataMember] public int[] triangles = Array.Empty<int>();
        [System.Runtime.Serialization.DataMember(EmitDefaultValue = false)] public CustomAppearance appearance;
    }
    [Serializable] public sealed class CustomMount {
        public double[] position = new double[3];
        public double[] rotation = new double[] { 0, 0, 0, 1 };
        public double diameter, depth;
        public bool threaded;
    }
    [Serializable] public sealed class ChainRecord {
        public string id;
        public long version;
        public string[] members = Array.Empty<string>();
        public int routeVersion;
        public int[] wraps;
        // The existing route transaction also carries open ropes. Members of a
        // rope are ordered drum, guides, then the load or fixed attachment.
        [System.Runtime.Serialization.OptionalField] public RopeRecord rope;
    }
    [Serializable] public sealed class RopeRecord {
        public const string DrumId = "WDRM";
        public const string PulleyId = "PULY";
        public float[] start, end;
        public float length;
    }
    [Serializable] public sealed class VersionRef { public string id; public long version; }
    [Serializable] public sealed class ParameterRule {
        public bool used;
        public bool custom;
        public bool integer;
        public double min, max;
        public string[] options = Array.Empty<string>();
    }
    [Serializable] public sealed class CatalogVariant {
        public string first;
        public ParameterRule second = new ParameterRule();
    }
    [Serializable] public sealed class CatalogEntry {
        public string id;
        public ParameterRule first = new ParameterRule();
        public ParameterRule second = new ParameterRule();
        public CatalogVariant[] variants = Array.Empty<CatalogVariant>();
    }
    [Serializable] public sealed class CatalogManifest {
        public int protocol = 1;
        public string hash;
        public CatalogEntry[] entries = Array.Empty<CatalogEntry>();
    }
    [Serializable] public sealed class Transaction {
        public int protocol = 1;
        public string generation;
        public string operationId = Guid.NewGuid().ToString("N");
        public long sequence;
        public string kind;
        public string lease;
        // Optional for results whose dependency is the complete mechanism graph.
        public long? expectedRevision;
        public VersionRef[] expected = Array.Empty<VersionRef>();
        public Part[] writes = Array.Empty<Part>();
        public string[] deletes = Array.Empty<string>();
        public VersionRef[] expectedChains = Array.Empty<VersionRef>();
        public ChainRecord[] chainWrites = Array.Empty<ChainRecord>();
        public string[] chainDeletes = Array.Empty<string>();
        public GeometryAsset[] assetWrites = Array.Empty<GeometryAsset>();
    }
    [Serializable] public sealed class Receipt {
        public string operationId;
        public bool accepted;
        public string error;
        public long revision;
    }
    [Serializable] public sealed class AcceptedEdit {
        public long revision;
        public string author;
        public Transaction transaction;
        public string hash;
    }
    [Serializable] public sealed class JoinRequest {
        [System.Runtime.Serialization.OptionalField] public int geometryLimitsVersion = GeometryTransfer.LimitsVersion;
        [System.Runtime.Serialization.OptionalField] public int customAppearanceVersion = CustomAppearance.Version;
        [System.Runtime.Serialization.OptionalField] public int mirrorVersion = CollaborationProtocol.MirrorVersion;
        [System.Runtime.Serialization.OptionalField] public int largeEditsVersion = CollaborationProtocol.LargeEditsVersion;
        [System.Runtime.Serialization.OptionalField] public string expectedGeneration, roomIdentity, resynchronizeFromGeneration;
        public int protocol = 1;
        public string version = CollaborationProtocol.Version;
        public string room;
        public string catalogHash;
        public string name;
        public string password;
        public string resumeToken;
        public string ownerCredential;
        public bool viewer;
    }
    [Serializable] public sealed class Participant { public string id, name, role; }
    [Serializable] public sealed class Membership {
        public Participant participant;
        public bool active, revoked;
    }
    [Serializable] public sealed class MembershipList { public Membership[] memberships = Array.Empty<Membership>(); }
    [Serializable] public sealed class RemoveParticipant { public string participantId; }
    [Serializable] public sealed class RemovalResult { public string participantId; public bool alreadyRevoked; }
    [Serializable] public sealed class JoinResponse {
        [System.Runtime.Serialization.OptionalField] public string room;
        public string token;
        public string resumeToken;
        public long sequence;
        public Participant participant;
        public string incarnation;
        public Document document;
    }
    [Serializable] public sealed class LeaseRequest { public string token; public string[] ids = Array.Empty<string>(); }
    [Serializable] public sealed class LeaseResponse { public string token; public int lifetimeMilliseconds; }
    [Serializable] public sealed class Preview {
        public string lease;
        public string author;
        public long sequence;
        public Part[] parts = Array.Empty<Part>();
    }
    [Serializable] public sealed class EventBatch {
        public AcceptedEdit[] edits = Array.Empty<AcceptedEdit>();
        public Preview[] previews = Array.Empty<Preview>();
        public Participant[] participants = Array.Empty<Participant>();
        public long transientVersion;
    }
    [Serializable] public sealed class Capabilities {
        public int protocol = 1;
        public string version = CollaborationProtocol.Version;
        public string[] transports = new[] { "websocket", "long-polling" };
        public bool durable = false;
        // Optional additive capability; absent on earlier 0.7 helpers.
        [System.Runtime.Serialization.OptionalField] public bool participantAdministration;
        [System.Runtime.Serialization.OptionalField] public bool geometryTransfer = true;
        [System.Runtime.Serialization.OptionalField] public int geometryLimitsVersion, geometryAssetBytes;
        [System.Runtime.Serialization.OptionalField] public GeometryLimits geometryLimits;
        [System.Runtime.Serialization.OptionalField] public int customAppearanceVersion;
        [System.Runtime.Serialization.OptionalField] public int mirrorVersion;
        [System.Runtime.Serialization.OptionalField] public int largeEditsVersion;
        [System.Runtime.Serialization.OptionalField] public bool multiRoom;
        [System.Runtime.Serialization.OptionalField] public int registryVersion;
        [System.Runtime.Serialization.OptionalField] public int diagnosticsVersion;
        [System.Runtime.Serialization.OptionalField] public int shortPollingVersion;
        [System.Runtime.Serialization.OptionalField] public int roomCreationVersion;
        [System.Runtime.Serialization.OptionalField] public int roomDirectoryVersion;
        [System.Runtime.Serialization.OptionalField] public string roomDirectoryPolicy;
        [System.Runtime.Serialization.OptionalField] public int roomReplacementVersion;
        [System.Runtime.Serialization.OptionalField] public int editorRoomReplacementVersion;
        [System.Runtime.Serialization.OptionalField] public bool allowEditorProjectReplacement;
        [System.Runtime.Serialization.OptionalField] public string roomIdentity;
        [System.Runtime.Serialization.OptionalField] public string roomCreationPolicy;
        [System.Runtime.Serialization.OptionalField] public string serverId;
        public string room, generation, catalogHash;
    }
    [Serializable] public sealed class Bootstrap {
        [System.Runtime.Serialization.OptionalField] public bool allowEditorProjectReplacement;
        public string room = "team";
        public string password;
        public string ownerCredential;
        public CatalogManifest catalog;
        public Document document;
    }
    [Serializable] public sealed class Ready {
        [System.Runtime.Serialization.OptionalField] public int editorRoomReplacementVersion;
        public string type = "ready";
        public string url, room, version = CollaborationProtocol.Version;
        [System.Runtime.Serialization.OptionalField] public bool multiRoom;
        [System.Runtime.Serialization.OptionalField] public int registryVersion;
        public bool durable, recovered;
        public long revision;
    }
    [Serializable] public sealed class GeometryUploadResult { public int storedBytes; }
    [Serializable] public sealed class WireError {
        public string error;
        [System.Runtime.Serialization.OptionalField] public GeometryLimitDetail geometryDetail;
    }

    [Serializable] public sealed class GeometryLimitDetail {
        public long addition, used, limit;
        public long? remainingRoomBytes;
        internal bool IsValid => addition > 0 && addition <= int.MaxValue && used >= 0 && used <= limit &&
            limit > 0 && limit <= GeometryTransfer.MaxRoomBytes &&
            (remainingRoomBytes == null || remainingRoomBytes >= 0 && remainingRoomBytes <= GeometryTransfer.MaxRoomBytes);
    }

    public sealed class CollaborationException : Exception {
        public GeometryLimitDetail GeometryDetail { get; set; }
        public string Code { get; }
        // Local exception metadata only; HTTP guidance is optional Retry-After.
        public int RetryAfterMilliseconds { get; }
        public int HttpStatusCode { get; }
        public CollaborationException(string code, int retryAfterMilliseconds = 0, int httpStatusCode = 0) : base(code) {
            Code = code; RetryAfterMilliseconds = Math.Max(0, Math.Min(60000, retryAfterMilliseconds));
            HttpStatusCode = httpStatusCode >= 100 && httpStatusCode <= 599 ? httpStatusCode : 0;
        }
    }

    public static class WireJson {
        public const int MaxMessageBytes = 4 * 1024 * 1024;
        public static byte[] Encode<T>(T value) {
            using (var stream = new MemoryStream()) {
                Write(stream, new DataContractJsonSerializer(typeof(T)), value);
                return stream.ToArray();
            }
        }
        internal static void Write<T>(Stream stream, DataContractJsonSerializer serializer, T value) {
#if UNITY_5_3_OR_NEWER
            using (var writer = new WireNumberWriter(JsonReaderWriterFactory.CreateJsonWriter(stream, Encoding.UTF8, false)))
                serializer.WriteObject(writer, value);
#else
            serializer.WriteObject(stream, value);
#endif
        }
        public static T Decode<T>(byte[] bytes) {
            if (bytes == null || bytes.Length > MaxMessageBytes) throw new CollaborationException("message-too-large");
#if UNITY_5_3_OR_NEWER
            using (var reader = new WireNumberReader(JsonReaderWriterFactory.CreateJsonReader(bytes, System.Xml.XmlDictionaryReaderQuotas.Max)))
                return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(reader);
#else
            using (var stream = new MemoryStream(bytes))
                return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(stream);
#endif
        }
        public static T Clone<T>(T value) => Decode<T>(Encode(value));
        public static string Text<T>(T value) => Encoding.UTF8.GetString(Encode(value));
    }
}
