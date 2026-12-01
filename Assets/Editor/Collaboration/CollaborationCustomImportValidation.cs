using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Protobot;
using System.Reflection;
using System.Threading;
using Protobot.Collaboration;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEditor;
using UnityEditor.SceneManagement;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace ProtobotEditorTools {
    public static class CollaborationCustomImportValidation {
        private const string SmokeKey = "Protobot.CollaborationGeometryLimits";
        private static int frames;

        public static void RoomSmoke() {
            EditorSceneManager.OpenScene("Assets/Scenes/Main.unity", OpenSceneMode.Single);
            SessionState.SetBool(SmokeKey, true);
            EditorApplication.EnterPlaymode();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)] private static void InputDevices() {
            if (!SessionState.GetBool(SmokeKey, false)) return;
            if (Keyboard.current == null) InputSystem.AddDevice<Keyboard>();
            if (Mouse.current == null) InputSystem.AddDevice<Mouse>();
        }

        [InitializeOnLoadMethod] private static void ResumeRoomSmoke() {
            if (SessionState.GetBool(SmokeKey, false)) { frames = 0; EditorApplication.update += RunRoomSmoke; }
        }

        private static async void RunRoomSmoke() {
            if (!EditorApplication.isPlaying || EditorApplication.isCompiling || ++frames < 20) return;
            EditorApplication.update -= RunRoomSmoke;
            SessionState.SetBool(SmokeKey, false);
            try {
                await CheckRoomImport();
                Debug.Log("Collaboration room limits passed in Main. The fixture refused an over-capacity OBJ, then accepted it after an admin override and helper restart. A late join hydrated both geometry hashes.");
                EditorApplication.Exit(0);
            }
            catch (Exception error) { Debug.LogException(error); EditorApplication.Exit(1); }
        }

        [Serializable] private sealed class OwnerFile {
            public int schema;
            public string room, credential;
        }
        private static string Argument(string flag) {
            var args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, flag);
            Require(index >= 0 && index + 1 < args.Length, "Missing validation argument " + flag);
            return args[index + 1];
        }

        private static async Task CheckRoomImport() {
            string data = Argument("--geometry-validation-data"), helper = Argument("--geometry-validation-helper");
            string room = Argument("--geometry-validation-room"), config = Path.Combine(data, "server.json");
            Require(DocumentModel.ValidId(room), "Invalid validation room ID.");
            string source = Path.Combine(LocalPreferences.ProfileDirectory, "quota-import.obj");
            CollaborationValidation.WriteLargeModel(source);
            var owner = WireJson.Decode<OwnerFile>(File.ReadAllBytes(Path.Combine(data, "rooms", room, "owner.json")));
            Require(owner.schema == 1 && owner.room == room, "Fixture owner file is missing or invalid.");
            var session = Object.FindFirstObjectByType<CollaborationSession>();
            var tool = Object.FindFirstObjectByType<CustomModelTool>();
            var catalog = CollaborationScene.Catalog;
            object Invoke(string name) => typeof(CollaborationSession).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(session, null);
            FieldInfo Field(string name) => typeof(CollaborationSession).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Process Start(params string[] args) => Process.Start(new ProcessStartInfo(helper,
                string.Join(" ", args.Select(value => "\"" + value.Replace("\"", "\\\"") + "\""))) {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
            });

            async Task Override(string retained) {
                using var command = Start("room-limits", "--config", config, "--room", room, "--admin-file", Path.Combine(data, "admin.json"),
                    "--model-mib", "64", "--retained-mib", retained);
                command.StandardInput.Close();
                var stdout = command.StandardOutput.ReadToEndAsync();
                var stderr = command.StandardError.ReadToEndAsync();
                await Task.Run(() => command.WaitForExit()); await stdout;
                Require(command.ExitCode == 0, "Could not configure the copied fixture. " + await stderr);
            }

            Process server = null;
            Task<string> errors = null, output = null;
            async Task<CreatedRoom> Listen(string address) {
                server = Start("serve", "--multi-room", "--config", config, "--listen", address);
                server.StandardInput.Close(); errors = server.StandardError.ReadToEndAsync();
                var line = server.StandardOutput.ReadLineAsync();
                Require(await Task.WhenAny(line, Task.Delay(60000)) == line, "Copied fixture helper readiness timed out.");
                string text = await line;
                Require(text != null, "Copied fixture helper failed: " + (text == null ? await errors : ""));
                output = server.StandardOutput.ReadToEndAsync();
                var ready = WireJson.Decode<Ready>(Encoding.UTF8.GetBytes(text));
                using var http = new HttpClient();
                var caps = WireJson.Decode<Capabilities>(await http.GetByteArrayAsync(ready.url + "/capabilities"));
                var selected = WireJson.Decode<Capabilities>(await http.GetByteArrayAsync(ready.url + "/rooms/" + room + "/capabilities"));
                return new CreatedRoom { origin = ready.url, serverId = caps.serverId, room = room, generation = selected.roomIdentity,
                    catalogHash = selected.catalogHash, ownerCredential = owner.credential, confirmed = true };
            }
            async Task Stop() {
                if (server == null) return;
                if (!server.HasExited) server.Kill();
                await Task.Run(() => server.WaitForExit());
                await errors; if (output != null) await output;
                server.Dispose(); server = null;
            }
            async Task Join(CreatedRoom record) {
                Field("room").SetValue(session, room); Field("endpoint").SetValue(session, record.origin);
                Field("ownerJoin").SetValue(session, record); Field("transport").SetValue(session, CollaborationTransport.LongPolling);
                await (Task)Invoke("JoinAsync");
                Require(CollaborationSession.IsShared, "Main could not join the copied fixture. " + Field("status").GetValue(session));
            }

            try {
                await Override("64");
                var first = await Listen("http://127.0.0.1:0");
                await Join(first);
                var client = (CollaborationClient)Field("client").GetValue(session);
                var accepted = client.Snapshot;
                long retained = (await client.ResourcesAsync()).selectedRoom.usage.retainedGeometryBytes.used;
                int before = Object.FindObjectsByType<CustomModel>(FindObjectsSortMode.None).Length;
                Require(before > 0 && accepted.assets.Length == 1, "Main did not hydrate the fixture's existing custom geometry.");
                await tool.ImportPathAsync(source, 1);
                string status = (string)Field("status").GetValue(session);
                Require(CollaborationSession.CommittedRevision == accepted.revision && Object.FindObjectsByType<CustomModel>(FindObjectsSortMode.None).Length == before &&
                    (await client.ResourcesAsync()).selectedRoom.usage.retainedGeometryBytes.used == retained &&
                    status.Contains("retained bytes remaining") && status.Contains((64L * GeometryTransfer.MiB - retained).ToString("N0")),
                    "Over-capacity import did not report remaining bytes with an unchanged scene. " + status);
                Invoke("Detach");
                await Stop();

                await Override("192");
                var updated = await Listen(first.origin);
                await Join(updated);
                Require(CollaborationSession.CustomGeometryByteLimit == 64 * GeometryTransfer.MiB &&
                    CollaborationSession.CustomGeometryRoomByteLimit == 192 * GeometryTransfer.MiB &&
                    CollaborationSession.CommittedHash == DocumentModel.Hash(accepted), "Restart lost effective limits or changed existing room content.");
                await tool.ImportPathAsync(source, 1);
                Require(CollaborationSession.CommittedRevision == accepted.revision + 1 &&
                    Object.FindObjectsByType<CustomModel>(FindObjectsSortMode.None).Length == before + 1, "Real OBJ import did not settle in Main. " + Field("status").GetValue(session));
                using var late = new CollaborationClient(updated.origin, room, catalog, CollaborationTransport.ShortPolling);
                await late.JoinAsync("Geometry validation peer", ownerCredential: owner.credential, viewer: true);
                Require(late.Snapshot.assets.Length == 2 && late.Snapshot.assets.Any(asset => asset.hash == accepted.assets[0].hash) &&
                    late.Snapshot.assets.Any(asset => asset.name == "quota-import" && asset.vertices.Length == 270000) &&
                    DocumentModel.Hash(late.Snapshot) == CollaborationSession.CommittedHash, "Late peer did not hydrate the original and newly imported geometry.");
            }
            finally {
                if (CollaborationSession.IsShared) Invoke("Detach");
                await Stop();
            }
        }

        // Mono wraps bounded stream errors differently from .NET. Run this in Unity.
        public static void Validate() {
            var asset = new GeometryAsset { name = "Custom import limit regression",
                vertices = new[] { -1.0, -1, -1, 1, -1, -1, 0, 1, 0 }, triangles = new[] { 0, 1, 2 } };
            asset.hash = DocumentModel.GeometryHash(asset);
            byte[] bytes = GeometryTransfer.Encode(asset);
            Require(LocalJson.Encode(asset, bytes.Length).SequenceEqual(bytes), "Exact bounded serialization changed geometry.");
            try { LocalJson.Encode(asset, bytes.Length - 1); throw new Exception("Oversized serialization succeeded."); }
            catch (CollaborationException error) {
                Require(error.Code == "local-serialization-limit" && WireFailure.Code(error) == error.Code,
                    "Unity obscured the geometry limit behind serializer exception text.");
            }
            // Force overflow during array serialization, while Mono's generated
            // contract writer is still inside reflection (rather than final flush).
            asset.vertices = Enumerable.Repeat(1.0, 30000).ToArray();
            try { LocalJson.Encode(asset, 1024); throw new Exception("Mid-array serialization exceeded its limit."); }
            catch (CollaborationException error) { Require(error.Code == "local-serialization-limit", "Mid-array limit error was wrapped."); }
            Debug.Log("Custom import limit validation passed: exact byte boundary and actionable Mono serializer rejection.");
        }
        // Optional diagnosis against an untouched player's managed assembly. The
        // value is local fixture text, never a server reply or user document.
        public static void TraceOriginalSerializer() {
            var args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, "--original-collaboration-assembly");
            Require(index >= 0 && index + 1 < args.Length, "Supply the preserved original assembly.");
            var original = Assembly.Load(System.IO.File.ReadAllBytes(args[index + 1]));
            Debug.Log("Original serializer assembly MVID: " + original.ManifestModule.ModuleVersionId);
            var type = original.GetType("Protobot.Collaboration.GeometryAsset");
            var asset = Activator.CreateInstance(type);
            type.GetField("name").SetValue(asset, "Original array serialization regression");
            type.GetField("hash").SetValue(asset, new string('0', 64));
            type.GetField("vertices").SetValue(asset, Enumerable.Repeat(1.0, 2934000).ToArray());
            type.GetField("triangles").SetValue(asset, Enumerable.Range(0, 978000).ToArray());
            var encode = original.GetType("Protobot.Collaboration.LocalJson").GetMethod("Encode").MakeGenericMethod(type);
            try { encode.Invoke(null, new object[] { asset, GeometryTransfer.LegacyMaxAssetBytes, CancellationToken.None }); }
            catch (TargetInvocationException error) {
                Debug.Log("Original bounded serializer failure: " + error.InnerException);
                return;
            }
            throw new Exception("Original bounded serializer unexpectedly succeeded.");
        }
        private static void Require(bool value, string message) { if (!value) throw new Exception(message); }
    }
}
