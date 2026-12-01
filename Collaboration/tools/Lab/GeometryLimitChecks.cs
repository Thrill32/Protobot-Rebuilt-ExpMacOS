using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Protobot.Collaboration;
using Protobot.Collaboration.Server;

internal static partial class Program {
    private static async Task GeometryLimitChecks(string directory) {
        const int mib = 1024 * 1024;
        const int boundary = 128 * mib;
        var limits = new GeometryLimits();
        Check(limits.modelBytes == boundary && limits.roomBytes == boundary, "defaults are exactly 128 MiB each");
        limits.RequireModel(boundary);
        limits.RequireRetained(boundary - 1, 1);
        Reject(() => limits.RequireModel(boundary + 1L), "asset-byte-limit");
        Reject(() => limits.RequireRetained(boundary, 1), "asset-room-quota");

        string install = Path.Combine(directory, "install"), state = Path.Combine(directory, "state");
        string profiles = Path.Combine(install, "profiles"), data = Path.Combine(state, "data");
        Directory.CreateDirectory(profiles); Directory.CreateDirectory(state);
        File.WriteAllText(Path.Combine(profiles, "cad.json"), System.Text.Json.JsonSerializer.Serialize(new { schema = 1, name = "cad", kind = "server", stateDirectory = state }));
        RoomRegistry.Initialize(data, "key");
        string config = Path.Combine(data, "server.json"), adminFile = Path.Combine(data, "admin.json");
        var a = HostedSeed("team-cad");
        var b = HostedSeed("compatibility");
        var c = HostedSeed("capacity");
        using (var registry = new RoomRegistry(config)) { registry.Create(a); registry.Create(b); registry.Create(c); }
        async Task<(int code, string output, string error)> Command(string room, string authority, params string[] flags) =>
            await RunCli(new[] { "room-limits", "--install-dir", install, "--profile", "cad", "--room", room, "--admin-file", authority }
                .Concat(flags).ToArray());
        var shown = await Command(a.room, adminFile);
        Check(shown.code == 0 && JsonNode.Parse(shown.output)["modelBytes"].GetValue<int>() == boundary &&
            JsonNode.Parse(shown.output)["retainedBytes"].GetValue<int>() == boundary, "managed CLI shows default limits");
        foreach (string path in new[] { Path.Combine(data, "creator.json"), Path.Combine(data, "rooms", a.room, "owner.json") }) {
            var refused = await Command(a.room, path, "--retained-mib", "200");
            string secret = JsonNode.Parse(File.ReadAllBytes(path))["credential"].GetValue<string>();
            Check(refused.code != 0 && !(refused.output + refused.error).Contains(secret), "owner and creator files cannot change limits or leak credentials");
        }
        var forged = RoomRegistry.Read<ServerAdministration>(adminFile);
        forged.credential = RoomRegistry.Hash("wrong server credential");
        string forgedPath = Path.Combine(directory, "forged-admin.json");
        RoomRegistry.WriteNew(forgedPath, forged);
        var denied = await Command(a.room, forgedPath, "--retained-mib", "200");
        Check(denied.code != 0 && denied.error.Contains("server-admin-required") &&
            !(denied.error + denied.output).Contains(forged.credential), "wrong admin credential is denied without disclosure");
        if (!OperatingSystem.IsWindows()) {
            string publicFile = Path.Combine(directory, "public-admin.json");
            File.Copy(adminFile, publicFile);
            File.SetUnixFileMode(publicFile, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
            Check((await Command(a.room, publicFile, "--retained-mib", "200")).code != 0, "real admin credential requires a private file");
        }
        Check((await Command(a.room, adminFile, "--model-mib", "200")).code != 0 &&
            (await Command(a.room, adminFile, "--retained-mib", "257")).code != 0 &&
            (await Command(a.room, adminFile, "--model-mib", "0")).code != 0, "inconsistent, above-ceiling and zero limits are refused");
        Check((await Command(a.room, adminFile, "--retained-mib", "224")).code == 0 &&
            (await Command(a.room, adminFile, "--model-mib", "192")).code == 0, "admin can raise each limit independently");
        Check((await Command(b.room, adminFile, "--model-mib", "4", "--retained-mib", "64")).code == 0, "configure a room safe for v1 players");

        var asset = LargeAsset("limit fixture");
        var encoded = GeometryTransfer.Encode(asset);
        Check(encoded.LongLength == GeometryTransfer.EncodedSize(asset) && encoded.Length > 4 * mib, "client measures the actual canonical encoding");
        string memberId, hash;
        await using (var server = new CollaborationServer(null, multiRoomConfig: config)) {
            await server.StartAsync();
            Check((await Command(a.room, adminFile, "--retained-mib", "225")).code != 0, "running server holds the registry lock");
            var room = server.Registry.Resolve(a.room); var compat = server.Registry.Resolve(b.room); var capacity = server.Registry.Resolve(c.room);
            Check(room.Capabilities.geometryLimits.roomBytes == 224 * mib && room.Capabilities.geometryLimits.modelBytes == 192 * mib &&
                capacity.Capabilities.geometryLimits.roomBytes == boundary, "restart loads room-scoped limits");
            async Task<(int code, byte[] bytes)> LegacyJoin(Bootstrap seed, Room selected, int version) =>
                await HostingRequest(server.Url, "/rooms/" + seed.room + "/join", method: HttpMethod.Post, body: WireJson.Encode(new JoinRequest {
                    room = seed.room, name = "Older player", password = seed.password, catalogHash = seed.catalog.hash, geometryLimitsVersion = version,
                    expectedGeneration = selected.Capabilities.generation, roomIdentity = selected.Capabilities.roomIdentity
                }));
            var legacy = await LegacyJoin(a, room, 1);
            Check(legacy.code == 409 && WireJson.Decode<WireError>(legacy.bytes).error == "geometry-limits-client-required" &&
                room.Capabilities.geometryAssetBytes == 64 * mib, "old reader can parse capabilities and receives a specific admission refusal");
            Check((await LegacyJoin(b, compat, 1)).code == 200 && (await LegacyJoin(b, compat, 0)).code == 409,
                "previous player can join a compatible room within the existing protocol requirements");

            // Use a valid small JSON object plus whitespace to hit the HTTP byte boundary precisely.
            var api = capacity.Join(new JoinRequest { name = "Boundary", catalogHash = c.catalog.hash, password = c.password });
            var small = Asset("boundary");
            using var http = new HttpClient();
            async Task<HttpResponseMessage> Put(int length) {
                using var request = new HttpRequestMessage(HttpMethod.Put, server.Url + "/rooms/" + c.room + "/assets/" + small.hash);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", api.token);
                request.Headers.ExpectContinue = true;
                request.Content = new PaddedGeometryContent(GeometryTransfer.Encode(small), length);
                return await http.SendAsync(request);
            }
            using (var overflow = await Put(boundary + 1)) {
                var error = WireJson.Decode<WireError>(await overflow.Content.ReadAsByteArrayAsync());
                Check(!overflow.IsSuccessStatusCode && error.error == "asset-byte-limit" &&
                    error.geometryDetail.addition == boundary + 1L && error.geometryDetail.limit == boundary, "HTTP rejects one byte over default before decoding");
            }
            using (var exact = await Put(boundary)) Check(exact.IsSuccessStatusCode, "HTTP accepts valid geometry at the exact default body boundary");
            Check(capacity.AssetLength(api.token, small.hash) == GeometryTransfer.Encode(small).Length, "only canonical bytes count as retained");

            using var limited = new CollaborationClient(server.Url, b.room, b.catalog, CollaborationTransport.LongPolling);
            await limited.JoinAsync("Limited editor", b.password);
            try { await limited.UploadAssetAsync(asset); throw new Exception("Expected model quota refusal"); }
            catch (CollaborationException error) {
                var detail = error.GeometryDetail;
                Check(error.Code == "asset-byte-limit" && detail?.addition == encoded.Length && detail.limit == 4 * mib &&
                    detail.remainingRoomBytes == 64 * mib && compat.Diagnostics().usage.assets.used == 0, "client reports exact size, limit and remaining capacity before upload");
            }

            using var editor = new CollaborationClient(server.Url, a.room, a.catalog, CollaborationTransport.WebSocket);
            memberId = (await editor.JoinAsync("Model editor", a.password)).resumeToken;
            Check(editor.GeometryAssetByteLimit == 192 * mib && editor.GeometryRoomByteLimit == 224 * mib, "updated client negotiates both overrides");
            await editor.UploadAssetAsync(asset);
            await editor.UploadAssetAsync(asset);
            var parts = Enumerable.Range(0, 40).Select(i => Custom("copy-" + i, asset)).ToArray();
            Check((await editor.SubmitAsync(editor.CreateTransaction("AddParts", parts,
                assetWrites: new[] { GeometryTransfer.Reference(asset) }))).accepted, "copies reference one upload");
            await editor.WaitForRevisionAsync(1);
            var used = room.Diagnostics().usage;
            Check(used.retainedGeometryBytes.used == encoded.Length && used.assets.used == 1 &&
                used.liveInstanceArrayBytes.used == 40 * GeometryTransfer.MaterializedBytes(asset) && used.unusedUploads.used == 0,
                "copies share stored bytes and each charge the live-instance budget");
            hash = DocumentModel.Hash(room.Snapshot);

            // A second room can take the same cost. A third cannot spend a fresh per-room quota after the process budget is full.
            var replacement = new RoomExport { catalog = b.catalog, document = new Document { catalogHash = b.catalog.hash,
                assets = new[] { asset }, parts = new[] { Custom("replacement-model", asset) } } };
            replacement.document.parts[0].version = 1;
            Reject(() => compat.Replace(b.ownerCredential, ReplacementRequest(compat, b.ownerCredential, replacement)), "asset-byte-limit");
            Check(compat.Revision == 0, "replacement enforces the target room policy atomically");
            var rawB = compat.Join(new JoinRequest { name = "Capacity editor", catalogHash = b.catalog.hash, password = b.password });
            var rawC = capacity.Join(new JoinRequest { name = "Capacity editor", catalogHash = c.catalog.hash, password = c.password });
            var smaller = LargeAsset("short encoded values");
            smaller.vertices = Enumerable.Repeat(1.0, smaller.vertices.Length).ToArray();
            smaller.hash = DocumentModel.GeometryHash(smaller);
            var secondBytes = GeometryTransfer.Encode(smaller);
            room.PutAsset(room.Join(new JoinRequest { name = "Unused upload", catalogHash = a.catalog.hash, password = a.password }).token, smaller.hash, secondBytes);
            compat.PutAsset(rawB.token, smaller.hash, secondBytes); capacity.PutAsset(rawC.token, smaller.hash, secondBytes);
            var copies = Enumerable.Range(0, 40).Select(i => Custom("other-copy-" + i, smaller)).ToArray();
            Check(compat.Commit(rawB.token, Tx(compat.Snapshot, "AddParts", copies, assets: new[] { GeometryTransfer.Reference(smaller) })).accepted,
                "a second room independently consumes shared process capacity");
            var overflowEdit = capacity.Commit(rawC.token, Tx(capacity.Snapshot, "AddParts", copies, assets: new[] { GeometryTransfer.Reference(smaller) }));
            Check(!overflowEdit.accepted && overflowEdit.error == "server-geometry-quota" && capacity.Revision == 0,
                "a third room over the process live-instance cap refuses the edit before publication");
        }
        Check((await Command(a.room, adminFile, "--model-mib", "4")).error.Contains("geometry-limits-below-usage") &&
            (await Command(a.room, adminFile, "--model-mib", "6", "--retained-mib", "6")).error.Contains("geometry-limits-below-usage"),
            "reductions cannot strand retained geometry");

        string archive = Path.Combine(directory, "limits-room.zip"), restoredRoot = Path.Combine(directory, "restored-registry");
        RoomBackup.Backup(Path.Combine(data, "rooms", a.room), archive);
        RoomRegistry.Initialize(restoredRoot);
        string restoredConfig = Path.Combine(restoredRoot, "server.json");
        var restored = await RunCli("room", "restore", "--config", restoredConfig, "--admin-file", Path.Combine(restoredRoot, "admin.json"), "--input", archive);
        Check(restored.code == 0, "admin restores the room including its limits");
        foreach (string registryPath in new[] { config, restoredConfig }) {
            using var registry = new RoomRegistry(registryPath);
            var room = registry.Resolve(a.room);
            var member = room.Join(new JoinRequest { resumeToken = memberId, catalogHash = a.catalog.hash });
            Check(room.Capabilities.geometryLimits.modelBytes == 192 * mib && room.Capabilities.geometryLimits.roomBytes == 224 * mib &&
                DocumentModel.Hash(room.Snapshot) == hash && room.GetAsset(member.token, asset.hash).SequenceEqual(encoded),
                "restart and restore preserve policy, geometry bytes, hash and membership");
            Check(room.Commit(member.token, Tx(room.Snapshot, "Undo", Array.Empty<Part>(), sequence: member.sequence + 1)).accepted && room.Snapshot.parts.Length == 0,
                "limit changes and archive round trips preserve personal undo");
            if (registryPath == restoredConfig) {
                var portable = new RoomExport { catalog = a.catalog, document = new Document { catalogHash = a.catalog.hash } };
                room.Replace(a.ownerCredential, ReplacementRequest(room, a.ownerCredential, portable));
            }
        }
        using (var registry = new RoomRegistry(restoredConfig))
            Check(registry.Resolve(a.room).Capabilities.geometryLimits.roomBytes == 224 * mib,
                "successful project replacement retains the override on restart");
    }

    private sealed class PaddedGeometryContent : HttpContent {
        private readonly byte[] bytes;
        private readonly int size;
        public PaddedGeometryContent(byte[] bytes, int size) { this.bytes = bytes; this.size = size; }
        protected override bool TryComputeLength(out long length) { length = size; return true; }
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext context) {
            await stream.WriteAsync(bytes);
            var padding = Enumerable.Repeat((byte)' ', GeometryTransfer.BufferBytes).ToArray();
            for (int offset = bytes.Length; offset < size; offset += padding.Length)
                await stream.WriteAsync(padding.AsMemory(0, Math.Min(size - offset, padding.Length)));
        }
    }
}
