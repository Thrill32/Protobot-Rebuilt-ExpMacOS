#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Protobot.Builds;
using Protobot.Collaboration;
using Protobot.SelectionSystem;
using Protobot.StateSystems;
using Protobot.Tools;
using Protobot.UI;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.UI;
using Debug = UnityEngine.Debug;
using InputEvent = Protobot.InputEvents.InputEvent;
using Object = UnityEngine.Object;

namespace Protobot {
    // Explicit disposable-room validation for Main in the editor and development players.
    public static class CollaborationEditRefusalProbe {
        public static async Task<(int parts, long revision, string transport)> RunAsync() {
            Require(LocalPreferences.ProfileDirectory != null, "Edit refusal validation requires a disposable collaboration profile.");
            await Until(() => Time.frameCount >= 20 && PartsManager.partTypes != null);
            Require(!CollaborationSession.IsShared, "Run edit refusal validation without an existing connection.");
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            if (Keyboard.current == null) InputSystem.AddDevice<Keyboard>();
            if (Mouse.current == null) InputSystem.AddDevice<Mouse>();
            GameObject.Find("Launch Canvas")?.SetActive(false);
            GameObject.Find("Splash Screen")?.SetActive(false);
            string helper = CollaborationArguments.Get("--edit-refusal-helper", CollaborationHost.HelperPath);
            string fixture = CollaborationArguments.Get("--edit-refusal-build", "Notes/Drivechain1.pbb");
            var build = BuildsManager.ParsePath(Path.GetFullPath(fixture));
            Require(build != null, "Pass the absolute path to the fixture using --edit-refusal-build.");
            SceneBuild.GenerateBuild(build);
            var catalog = CollaborationScene.Catalog;
            var document = CollaborationScene.CaptureDocument(catalog);
            var originalParts = document.parts;
            document.parts = originalParts.Concat(Enumerable.Range(1, 3).SelectMany(block => originalParts.Select(part => {
                var copy = WireJson.Clone(part);
                copy.id = Guid.NewGuid().ToString("N");
                copy.position[0] += 80 * block;
                return copy;
            }))).ToArray();
            Require(document.parts.Length >= 800 && document.parts.Length <= DocumentModel.MaxParts, "Expected a representative large fixture.");
            var seed = new Bootstrap { room = "edit-fixture", catalog = catalog, document = document };
            var directory = Path.Combine(LocalPreferences.ProfileDirectory, "room-data");
            Require(!Directory.Exists(directory), "Use a fresh profile for the disposable room.");
            using var authority = Process.Start(new ProcessStartInfo(helper,
                "serve --bootstrap-stdin --listen http://127.0.0.1:0 --data-dir " + CollaborationHost.Quote(directory)) {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
            });
            var errors = authority.StandardError.ReadToEndAsync();
            Task<string> output = null;
            try {
                await authority.StandardInput.WriteLineAsync(Encoding.UTF8.GetString(LocalJson.Encode(seed)));
                await authority.StandardInput.FlushAsync();
                var line = authority.StandardOutput.ReadLineAsync();
                Require(await Task.WhenAny(line, Task.Delay(30000)) == line && await line != null, "Disposable helper did not start.");
                var ready = WireJson.Decode<Ready>(Encoding.UTF8.GetBytes(await line));
                output = authority.StandardOutput.ReadToEndAsync();
                var session = Object.FindFirstObjectByType<CollaborationSession>();
                Set(session, "displayName", "Fixture editor");
                Set(session, "endpoint", ready.url);
                Set(session, "room", seed.room);
                Set(session, "networkRoute", 1);
                Set(session, "transport", CollaborationArguments.Get("--collab-transport") == "websocket" ? CollaborationTransport.WebSocket : CollaborationTransport.LongPolling);
                await (Task)Invoke(session, "JoinAsync");
                var client = Get<CollaborationClient>(session, "client");
                Require(client?.IsConnected == true && client.IsDurable, "Main failed to join the disposable helper.");
                using var peer = new CollaborationClient(ready.url, seed.room, catalog, CollaborationTransport.ShortPolling);
                await peer.JoinAsync("Fixture peer");
                using var sha = SHA256.Create();
                string helperId = DocumentModel.Hex(sha.ComputeHash(File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(helper), "Server.dll"))));
                Debug.Log($"Edit fixture: Unity {Application.unityVersion}, app {Application.version}, helper {ready.version}, server assembly {helperId}, catalog {catalog.hash}, transports {client.ActiveTransport}/{peer.ActiveTransport}, parts {document.parts.Length}.");

                using var oldHttp = Get<HttpClient>(client, "http");
                var trace = new EditTrace();
                using var traced = new HttpClient(trace);
                Set(client, "http", traced);
                var keyboard = Object.FindFirstObjectByType<KeyboardTransformTool>();
                keyboard.enabled = false;
                var selection = Get<SelectionManager>(keyboard, "selectionManager");
                var input = Get<InputEvent>(keyboard, "grabInput");
                input.rebindAction.action.Disable();
                input.defaultAction.Enable();
                var parts = PartsManager.FindLoadedObjects();
                var body = parts.First(part => part.TryGetGroup(out System.Collections.Generic.List<GameObject> _));
                string id = body.GetComponent<SavedObject>().ConnectionId;
                selection.SetCurrent(new ObjectSelection { gameObject = body, individual = true }, true, true);
                int moves = 0;
                async Task ConfirmMove() {
                    await Until(() => Get<bool>(keyboard, "active"));
                    Invoke(keyboard, "SetTarget", Vector3.up * ++moves, Quaternion.identity);
                    Invoke(keyboard, "CompleteConfirmation");
                }
                Task Move() { Invoke(keyboard, "BeginSelection", false); return ConfirmMove(); }

                long initial = document.revision;
                await Move(); await Applied(peer, initial + 1);
                Debug.Log("Single G: " + trace.Outcome);
                trace.Hold = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                await Move();
                await Until(() => trace.Commits == 2 && peer.Snapshot.revision == initial + 2);
                PressG(true);
                Require(input.IsCurrentlyPressed, "The rapid G input did not reach the input device.");
                input.Update();
                Require(!input.IsPressed && !Get<bool>(keyboard, "active") && trace.Commits == 2 && client.PendingCount == 1,
                    "A rapid second G passed the local pending-edit gate.");
                Require(Notification() == "The previous edit is still being confirmed. Wait for it to finish, then try again.",
                    "The pending edit did not explain why the next G was blocked.");
                Debug.Log($"Rapid second G: expanded=1 planned mutations=1 commit requests=0 local; toast='{Notification()}'.");
                trace.Hold.TrySetResult(true); trace.Hold = null;
                await Applied(peer, initial + 2);
                input.Update();
                Require(!input.IsPressed && trace.Commits == 2, "The blocked G automatically replayed after the acknowledgement.");
                // Drive the busy-to-ready handoff within one input frame.
                Set(session, "submitting", true);
                try { PressG(false); input.Update(); }
                finally { Set(session, "submitting", false); }
                Require(CollaborationSession.CanEdit, "The previous edit did not settle before a fresh G.");
                Action beginGrab = () => Invoke(keyboard, "BeginSelection", false);
                input.performed += beginGrab;
                try {
                    PressG(true);
                    Require(input.IsCurrentlyPressed, "The handoff G input did not reach the input device.");
                    input.Update();
                    Require(input.IsPressed && CollaborationSession.HasReservation, "A fresh G at the ready transition was suppressed.");
                }
                finally { input.performed -= beginGrab; }
                Debug.Log($"First G at the ready transition: input delivered={input.IsPressed}.");
                PressG(false);
                input.Update();
                await ConfirmMove(); await Applied(peer, initial + 3);
                Debug.Log("Explicit second G after acknowledgement: " + trace.Outcome);

                var peerLease = await peer.ReserveAsync(new[] { id });
                Invoke(keyboard, "BeginSelection", false);
                await Until(() => !Get<bool>(session, "reserving"));
                Require(trace.LeaseDenial == "parts-reserved" && client.IsConnected && trace.Commits == 3 && !Get<bool>(keyboard, "active"),
                    "Overlapping G did not fail at the authority's reservation boundary.");
                Require(Notification() == "Another edit is using one or more of these parts. Wait for it to finish, then try again.",
                    "The reservation refusal did not identify the conflicting edit.");
                Debug.Log($"Overlapping G: expanded=1 planned mutations=1 lease HTTP {trace.LeaseStatus} code={trace.LeaseDenial}, commit requests=0, toast='{Notification()}'.");
                var peerPart = peer.Snapshot.parts.Single(part => part.id == id);
                peerPart.position[1] += 3;
                Require((await peer.SubmitAsync(peer.CreateTransaction("SetPoses", new[] { peerPart }, lease: peerLease.token))).accepted, "The winning peer lost its lease.");
                await Applied(peer, initial + 4);

                selection.SetCurrent(new MultiSelection(null, parts), true, true);
                await Move(); await Applied(peer, initial + 5);
                Require(trace.Expanded == parts.Count && trace.Mutations == parts.Count, "Grouped G lost expanded bodies.");
                Debug.Log("Grouped G: " + trace.Outcome);
                StateSystem.instance.Undo(); await Applied(peer, initial + 6);
                StateSystem.instance.Redo(); await Applied(peer, initial + 7);

                selection.SetCurrent(new ObjectSelection { gameObject = body, individual = true }, true, true);
                var beforeRefusal = CollaborationSession.CommittedHash;
                var pose = body.transform.position;
                Invoke(keyboard, "BeginSelection", false);
                await Until(() => Get<bool>(keyboard, "active"));
                Set(session, "broadcastReservationPreview", false);
                await client.ReleaseAsync(Get<string>(session, "lease"));
                await ConfirmMove();
                await Until(() => !CollaborationSession.HasPending && !CollaborationSession.HasReservation);
                Require(trace.ReceiptDenial == "lease-expired" && trace.Commits == 7 && client.IsConnected &&
                    CollaborationSession.CommittedHash == beforeRefusal && body.transform.position == pose,
                    "A refused receipt changed the accepted revision, local pose, or connection.");
                Require(Notification() == "This edit lost its reservation. Start the edit again to reserve the parts.",
                    "The rejected commit did not explain the lost reservation.");
                Debug.Log($"Released lease before G confirmation: {trace.Outcome}; toast='{Notification()}'.");

                trace.DropReceipt = true;
                await Move();
                await Until(() => !client.IsConnected && !Get<bool>(session, "submitting") && !CollaborationSession.HasReservation);
                await peer.WaitForRevisionAsync(initial + 8);
                Require(client.PendingCount == 1 && trace.Commits == 8, "Interrupted G did not retain exactly one operation.");
                const string interrupted = "The connection was interrupted before the edit was confirmed. Reconnect to check whether the room accepted it.";
                Invoke(session, "OpenPanel", 0);
                string displayedStatus = Get<Text>(session, "uiStatus").text;
                Invoke(session, "ClosePanel");
                Require(displayedStatus == interrupted && Notification() == interrupted,
                    "An unread commit receipt was shown as a definitive refusal or generic network failure.");
                Debug.Log($"Interrupted G: {trace.Outcome}; pending=1; displayed status='{displayedStatus}', toast='{Notification()}'.");
                await (Task)Invoke(session, "ReconnectAsync");
                await Applied(peer, initial + 8);
                Require(client.PendingCount == 0 && client.RecoveryMessages.Any(message => message.Contains("Recovered accepted edit")),
                    "Explicit reconnect did not resolve the accepted receipt without replay.");
                StateSystem.instance.Undo(); await Applied(peer, initial + 9);
                var result = (document.parts.Length, CollaborationSession.CommittedRevision, client.ActiveTransport);
                await peer.LeaveAsync();
                Invoke(session, "Detach");
                await Get<Task>(session, "hostShutdown");
                Debug.Log("Edit refusal matrix passed with receipt recovery and undo.");
                return result;
            }
            finally {
                authority.StandardInput.Close();
                if (!authority.HasExited && !await Task.Run(() => authority.WaitForExit(7000))) authority.Kill();
                if (output != null) await output;
                await errors;
            }
        }

        private static async Task Applied(CollaborationClient peer, long revision) {
            await Until(() => CollaborationSession.CommittedRevision >= revision && !CollaborationSession.HasPending && CollaborationSession.CanEdit);
            await peer.WaitForRevisionAsync(revision);
            Require(CollaborationSession.CommittedRevision == revision && CollaborationSession.CommittedHash == DocumentModel.Hash(peer.Snapshot),
                "The edit added extra revisions or the participants diverged.");
        }

        private static async Task Until(Func<bool> predicate) {
            var timer = Stopwatch.StartNew();
            while (!predicate()) {
                if (timer.Elapsed.TotalSeconds > 45) throw new TimeoutException("Edit refusal validation timed out.");
                await Task.Delay(20);
            }
        }

        private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        private static string Notification() => (string)typeof(InteractionFeedback)
            .GetField("notification", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        private static T Get<T>(object target, string name) => (T)target.GetType().GetField(name, PrivateInstance).GetValue(target);
        private static void Set(object target, string name, object value) => target.GetType().GetField(name, PrivateInstance).SetValue(target, value);
        private static object Invoke(object target, string name, params object[] args) => target.GetType().GetMethod(name, PrivateInstance).Invoke(target, args);
        private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

        private static void PressG(bool pressed) {
            foreach (var device in InputSystem.devices.OfType<Keyboard>())
                InputSystem.QueueStateEvent(device, pressed ? new KeyboardState(UnityEngine.InputSystem.Key.G) : new KeyboardState());
            typeof(InputSystem).GetMethod("Update", BindingFlags.Static | BindingFlags.NonPublic,
                null, new[] { typeof(InputUpdateType) }, null).Invoke(null, new object[] { InputUpdateType.Dynamic });
        }

        private sealed class EditTrace : DelegatingHandler {
            public int Commits, Expanded, Mutations, LeaseStatus;
            public string Outcome, LeaseDenial, ReceiptDenial;
            public volatile bool DropReceipt;
            public volatile TaskCompletionSource<bool> Hold;

            public EditTrace() : base(new HttpClientHandler { UseProxy = false }) { }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation) {
                string path = request.RequestUri.AbsolutePath;
                bool commit = path.EndsWith("/commit", StringComparison.Ordinal);
                if (commit) {
                    var tx = WireJson.Decode<Transaction>(await request.Content.ReadAsByteArrayAsync());
                    Expanded = tx.writes.Length;
                    Mutations = DocumentModel.MutationCount(tx);
                    Interlocked.Increment(ref Commits);
                }
                var response = await base.SendAsync(request, cancellation);
                if (commit) {
                    var receipt = WireJson.Decode<Receipt>(await response.Content.ReadAsByteArrayAsync());
                    ReceiptDenial = WireFailure.Code(receipt.error);
                    Outcome = $"{(int)response.StatusCode} accepted={receipt.accepted}, revision={receipt.revision}, expanded={Expanded}, mutations={Mutations}, code={ReceiptDenial ?? "none"}";
                    var held = Hold;
                    if (held != null) await held.Task;
                    if (DropReceipt) {
                        response.Dispose();
                        throw new HttpRequestException("Fixture interrupted after the helper replied.");
                    }
                } else if (!response.IsSuccessStatusCode && path.EndsWith("/lease", StringComparison.Ordinal)) {
                    LeaseStatus = (int)response.StatusCode;
                    LeaseDenial = WireFailure.Code(WireJson.Decode<WireError>(await response.Content.ReadAsByteArrayAsync()).error);
                }
                return response;
            }
        }
    }
}
#endif
