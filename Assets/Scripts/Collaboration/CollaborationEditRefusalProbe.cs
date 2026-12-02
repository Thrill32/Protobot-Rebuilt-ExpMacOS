#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DG.Tweening;
using Protobot.Builds;
using Protobot.Collaboration;
using Protobot.SelectionSystem;
using Protobot.StateSystems;
using Protobot.Tools;
using Protobot.UI;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using Debug = UnityEngine.Debug;
using InputEvent = Protobot.InputEvents.InputEvent;
using Object = UnityEngine.Object;

namespace Protobot {
    public static class CollaborationEditRefusalProbe {
        public static async Task<(int parts, long revision, string transport)> RunAsync() {
            Require(LocalPreferences.ProfileDirectory != null, "Use a fresh collaboration profile.");
            await Until(() => Time.frameCount >= 20 && PartsManager.partTypes != null, "Main did not start.");
            Require(!CollaborationSession.IsShared, "Run this smoke without an existing connection.");
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            if (Keyboard.current == null) InputSystem.AddDevice<Keyboard>();
            if (Mouse.current == null) InputSystem.AddDevice<Mouse>();
            GameObject.Find("Launch Canvas")?.SetActive(false);
            GameObject.Find("Splash Screen")?.SetActive(false);
            SceneBuild.GenerateBuild(SceneBuild.DefaultBuild);
            const string partId = "CCHL-1x2-5";
            var ids = Enumerable.Range(0, 3).Select(index =>
                PartsManager.GeneratePart(partId, Vector3.right * (12 * index), Quaternion.identity)
                    .GetComponent<SavedObject>().ConnectionId).ToArray();
            var catalog = CollaborationScene.Catalog;
            var seed = new Bootstrap { room = "edit-fixture", catalog = catalog, document = CollaborationScene.CaptureDocument(catalog) };
            var directory = Path.Combine(LocalPreferences.ProfileDirectory, "room-data");
            Require(!Directory.Exists(directory), "Use a fresh profile for the disposable room.");
            string helper = CollaborationArguments.Get("--edit-refusal-helper", CollaborationHost.HelperPath);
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
                Set(session, "displayName", "Main editor");
                Set(session, "endpoint", ready.url);
                Set(session, "room", seed.room);
                Set(session, "networkRoute", 1);
                Set(session, "transport", CollaborationTransport.LongPolling);
                await (Task)Invoke(session, "JoinAsync");
                var client = Get<CollaborationClient>(session, "client");
                Require(client?.IsConnected == true && client.IsDurable, "Main did not join the disposable helper.");
                using var original = Get<HttpClient>(client, "http");
                var trace = new LatencyHandler();
                using var delayed = new HttpClient(trace);
                Set(client, "http", delayed);
                using var peer = new CollaborationClient(ready.url, seed.room, catalog, CollaborationTransport.LongPolling);
                using var originalPeer = Get<HttpClient>(peer, "http");
                Set(peer, "http", new HttpClient(new LatencyHandler()));
                await peer.JoinAsync("Independent peer");
                await Until(() => trace.EventReads > 0, "Main did not switch to the latency fixture.");

                var keyboard = Object.FindFirstObjectByType<KeyboardTransformTool>();
                keyboard.enabled = false; // Keep camera and pointer motion deterministic.
                var selection = Get<SelectionManager>(keyboard, "selectionManager");
                var grab = Get<InputEvent>(keyboard, "grabInput");
                var rotate = Get<InputEvent>(keyboard, "rotateInput");
                var placement = Object.FindFirstObjectByType<Placement>();
                placement.enabled = false;
                var type = PartsManager.GetPartType(partId);
                var generator = type.GetComponent<PartGenerator>();
                var (first, second) = generator.ReadIdParameters(partId.Split('-'));
                generator.param1.value = first;
                generator.param2.value = second;
                var placementData = new PartPlacementData(generator, type, placement.transform);
                var scene = PartsManager.FindLoadedObjects().ToDictionary(body => body.GetComponent<SavedObject>().ConnectionId);
                var a = scene[ids[0]];
                var b = scene[ids[1]];
                var c = scene[ids[2]];
                var startA = a.transform.position;
                var startB = b.transform.rotation;
                var startC = c.transform.position;
                var moved = Vector3.up * 3;
                var rotated = Quaternion.AngleAxis(30, Vector3.up);
                long initial = seed.document.revision;

                void Select(GameObject body) =>
                    selection.SetCurrent(new ObjectSelection { gameObject = body, individual = true }, true, true);
                void Begin(GameObject body, bool rotation = false) {
                    Select(body);
                    PressTransform(keyboard, rotation ? rotate : grab, rotation);
                }
                void Preview(Vector3 offset, Quaternion rotation) {
                    Invoke(keyboard, "SetTarget", offset, rotation);
                    Get<Tween>(keyboard, "smoothingTween").Goto(.04f);
                }
                void Confirm() => Invoke(keyboard, "Finish", true);
                void Place(Vector3 position, VersionRef[] dependencies = null) {
                    if (!placement.placing) placement.StartPlacing(placementData);
                    Require(placement.placing, "The catalog preview could not start.");
                    Invoke(placement, "ApplyPose", new Pose(position, Quaternion.identity));
                    Set(placement, "targetDependencies", dependencies ?? Array.Empty<VersionRef>());
                    Invoke(placement, "Place");
                }
                async Task PeerMove(string id, LeaseResponse reservation = null) {
                    var part = peer.Snapshot.parts.Single(candidate => candidate.id == id);
                    part.position[2] += 2;
                    var lease = reservation ?? await peer.ReserveAsync(new[] { id });
                    var result = await peer.SubmitAsync(peer.CreateTransaction("SetPoses", new[] { part }, lease: lease.token));
                    Require(result.accepted, "The independent peer edit was refused.");
                }
                Task Settled(long revision) => Until(() => {
                    if (CollaborationSession.HasPending || !CollaborationSession.CanEdit || peer.Snapshot.revision < revision) return false;
                    Require(CollaborationSession.CommittedRevision == revision && DocumentModel.Hash(peer.Snapshot) == CollaborationSession.CommittedHash,
                        "The clients diverged or an edit produced an unexpected revision.");
                    return true;
                }, "The clients did not settle at revision " + revision);

                trace.HoldCommit = Signal();
                Begin(a);
                Require(Get<bool>(keyboard, "active") && trace.LeaseReplies == 0, "G waited for the lease.");
                Preview(moved, Quaternion.identity);
                Require(!Close(a.transform.position, startA) && trace.LeaseReplies == 0, "G did not show movement before the lease reply.");
                Confirm();
                Require(Close(a.transform.position, startA + moved) && CollaborationSession.HasPending &&
                    CollaborationSession.CommittedRevision == initial, "Confirmation hid the G prediction or changed the accepted build.");
                await Until(() => trace.Commits == 1, "The first commit did not reach the transport.");
                Begin(a);
                Require(!Get<bool>(keyboard, "active") && Notification().Contains("earlier edit"), "A dependent G was allowed to start.");
                Begin(b, rotation: true);
                Require(Get<bool>(keyboard, "active") && CollaborationSession.HasPending, "Independent R was blocked by pending G.");
                Preview(Vector3.zero, rotated);
                Require(Quaternion.Angle(b.transform.rotation, startB) > 1, "R did not show rotation immediately.");
                Confirm();
                var catalogPose = new Vector3(40, 4, 0);
                Place(catalogPose, CollaborationSession.Versions(new[] { ids[0] }));
                Require(GameObject.Find("Pending shared parts") == null && Notification().Contains("earlier edit"), "Placement used a pending target.");
                Place(catalogPose);
                var display = GameObject.Find("Pending shared parts");
                Require(display != null && display.GetComponentInChildren<MeshRenderer>() != null &&
                    display.GetComponentInChildren<Collider>() == null && PartsManager.FindLoadedObjects().Count == 3,
                    "Catalog placement was missing, pickable, or entered the live build.");
                placement.CancelPlacement();
                var builds = Object.FindFirstObjectByType<BuildsManager>();
                builds.buildPath = Path.Combine(LocalPreferences.ProfileDirectory, "accepted-while-pending.pbb");
                Require(await (Task<bool>)Invoke(builds, "SaveAsync", false), "Saving the accepted build while predictions are pending failed.");
                var saved = BuildsManager.ParsePath(builds.buildPath);
                Require(saved.parts.Length == 3 && saved.parts.Single(part => part.connectionId == ids[0]).GetPos() == startA,
                    "Save used an unaccepted transform or catalog part.");
                StateSystem.instance.Undo();
                trace.HoldCommit.TrySetResult(true);
                trace.HoldCommit = null;
                var settled = Settled(initial + 3);
                while (!settled.IsCompleted) {
                    Require(Close(a.transform.position, startA + moved) &&
                        Quaternion.Angle(b.transform.rotation, rotated * startB) < .05f, "A prediction jumped during acceptance.");
                    bool materialized = PartsManager.FindLoadedObjects().Any(body => Close(body.transform.position, catalogPose));
                    Require(materialized || display != null && display.activeInHierarchy, "Catalog placement disappeared before acceptance.");
                    await Task.Yield();
                }
                await settled;
                Require(trace.Commits == 3 && PartsManager.FindLoadedObjects().Count == 4 &&
                    Close(a.transform.position, startA + moved) && Quaternion.Angle(b.transform.rotation, rotated * startB) < .05f,
                    "The three independent predictions or the pending Undo did not settle correctly.");
                Debug.Log("Optimistic smoke: immediate G and R, independent transforms and catalog placement, dependent input, accepted Save and no placement gap.");

                var peerLease = await peer.ReserveAsync(new[] { ids[0] });
                trace.HoldDeniedLease = Signal();
                Begin(a);
                Require(Get<bool>(keyboard, "active"), "The second lease request blocked local G before the reply.");
                Preview(moved, Quaternion.identity);
                Confirm();
                await PeerMove(ids[2]);
                await Until(() => CollaborationSession.CommittedRevision == initial + 4, "Main did not apply the unrelated peer edit.");
                Require(Close(a.transform.position, startA + 2 * moved), "The unrelated peer edit removed the local prediction.");
                trace.HoldDeniedLease.TrySetResult(true);
                trace.HoldDeniedLease = null;
                await Settled(initial + 4);
                Require(trace.LeaseDenial == "parts-reserved" && trace.Commits == 3 && Close(a.transform.position, startA + moved) &&
                    Close(c.transform.position, startC + 2 * Vector3.forward) && Notification().Contains("Another edit is using"),
                    "Denied lease rollback changed the peer edit or failed to explain the reversal.");
                await peer.ReleaseAsync(peerLease.token);

                CollaborationScene.BeginReads();
                CollaborationScene.Read(c);
                var target = CollaborationScene.EndReads();
                trace.HoldCommit = Signal();
                Place(catalogPose + Vector3.right * 4, target);
                placement.CancelPlacement();
                Require(GameObject.Find("Pending shared parts") != null, "The stale-target placement had no visible prediction.");
                await PeerMove(ids[2]);
                await Until(() => CollaborationSession.CommittedRevision == initial + 5, "Main did not apply the target change.");
                trace.HoldCommit.TrySetResult(true);
                trace.HoldCommit = null;
                await Settled(initial + 5);
                Require(trace.ReceiptDenial == "stale-entity" && trace.Commits == 4 &&
                    GameObject.Find("Pending shared parts") == null && PartsManager.FindLoadedObjects().Count == 4 &&
                    Close(c.transform.position, startC + 4 * Vector3.forward) && Notification().Contains("room changed"),
                    "Stale placement did not roll back independently with the refusal reason.");
                Debug.Log("Optimistic smoke: denied lease and stale placement reverted with reasons while preserving the peer's accepted changes.");

                trace.DropReply = true;
                Begin(a);
                Preview(moved, Quaternion.identity);
                Confirm();
                await Settled(initial + 6);
                Require(client.IsConnected && client.PendingCount == 0 && trace.Commits == 5 && trace.ReceiptReads == 1 &&
                    trace.ReceiptQuery.Contains(trace.LastOperation) && peer.Snapshot.parts.Single(part => part.id == ids[0]).version == 3 &&
                    Close(a.transform.position, startA + 2 * moved), "The lost reply did not resolve its original operation exactly once.");
                StateSystem.instance.Undo();
                await Settled(initial + 7);
                Require(trace.Commits == 6 && Close(a.transform.position, startA + moved) && Close(c.transform.position, startC + 4 * Vector3.forward),
                    "Personal Undo did not use the authority's accepted history.");

                trace.HoldEvents = Signal();
                trace.DropReply = true;
                trace.DropReceiptRead = true;
                var reconnectPose = catalogPose + 8 * Vector3.right;
                Place(reconnectPose);
                placement.CancelPlacement();
                await Until(() => !client.IsConnected, "An unavailable receipt did not pause editing.");
                Require(client.PendingCount == 1 && trace.Commits == 7 && trace.ReceiptReads == 2 &&
                    GameObject.Find("Pending shared parts") != null && CollaborationSession.CommittedRevision == initial + 7,
                    "An ambiguous placement was replayed, discarded prematurely, or counted as accepted.");
                trace.HoldEvents.TrySetResult(true);
                trace.HoldEvents = null;
                await (Task)Invoke(session, "ReconnectAsync");
                await Settled(initial + 8);
                Require(client.PendingCount == 0 && client.RecoveryMessages.Any(message => message.StartsWith("Recovered accepted edit")) &&
                    GameObject.Find("Pending shared parts") == null &&
                    PartsManager.FindLoadedObjects().Count(body => Close(body.transform.position, reconnectPose)) == 1,
                    "Reconnect did not settle the original placement receipt and clean up its preview.");
                var result = (peer.Snapshot.parts.Length, CollaborationSession.CommittedRevision, client.ActiveTransport);
                await peer.LeaveAsync();
                Invoke(session, "Detach");
                await Get<Task>(session, "hostShutdown");
                Debug.Log("Optimistic editing smoke passed in Main with two clients and 250 ms simulated round-trip latency. Lost reply recovered by receipt with one commit.");
                return result;
            }
            finally {
                authority.StandardInput.Close();
                if (!authority.HasExited && !await Task.Run(() => authority.WaitForExit(7000))) authority.Kill();
                if (output != null) await output;
                await errors;
            }
        }

        private static TaskCompletionSource<bool> Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
        private static async Task Until(Func<bool> predicate, string message) {
            var timer = Stopwatch.StartNew();
            while (!predicate()) {
                if (timer.Elapsed.TotalSeconds > 25) throw new TimeoutException(message);
                await Task.Delay(10);
            }
        }
        private static bool Close(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < .001f;
        private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        private static string Notification() => (string)typeof(InteractionFeedback)
            .GetField("notification", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null) ?? "";
        private static T Get<T>(object target, string name) => (T)target.GetType().GetField(name, PrivateInstance).GetValue(target);
        private static void Set(object target, string name, object value) => target.GetType().GetField(name, PrivateInstance).SetValue(target, value);
        private static object Invoke(object target, string name, params object[] args) => target.GetType().GetMethod(name, PrivateInstance).Invoke(target, args);
        private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

        private static void PressTransform(KeyboardTransformTool tool, InputEvent input, bool rotate) {
            input.rebindAction.action.Disable();
            input.defaultAction.Enable();
            void Begin() => Invoke(tool, "BeginSelection", rotate);
            input.performed += Begin;
            try {
                PressKey(rotate ? Key.R : Key.G);
                Require(input.IsCurrentlyPressed, "The keyboard binding did not receive the press.");
                input.Update();
            }
            finally {
                PressKey(Key.None);
                input.Update();
                input.performed -= Begin;
            }
        }

        private static void PressKey(Key key) {
            foreach (var device in InputSystem.devices.OfType<Keyboard>())
                InputSystem.QueueStateEvent(device, key == Key.None ? new KeyboardState() : new KeyboardState(key));
            typeof(InputSystem).GetMethod("Update", BindingFlags.Static | BindingFlags.NonPublic,
                null, new[] { typeof(InputUpdateType) }, null).Invoke(null, new object[] { InputUpdateType.Dynamic });
        }

        private sealed class LatencyHandler : DelegatingHandler {
            public int Commits, LeaseReplies, ReceiptReads, EventReads;
            public string LastOperation, LeaseDenial, ReceiptDenial, ReceiptQuery;
            public volatile bool DropReply, DropReceiptRead;
            public volatile TaskCompletionSource<bool> HoldCommit, HoldDeniedLease, HoldEvents;

            public LatencyHandler() : base(new HttpClientHandler { UseProxy = false }) { }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation) {
                string path = request.RequestUri.AbsolutePath;
                bool commit = path.EndsWith("/commit", StringComparison.Ordinal);
                bool lease = path.EndsWith("/lease", StringComparison.Ordinal);
                bool events = path.EndsWith("/events", StringComparison.Ordinal);
                if (events) Interlocked.Increment(ref EventReads);
                if (path.EndsWith("/receipt", StringComparison.Ordinal)) {
                    ReceiptQuery = request.RequestUri.Query;
                    Interlocked.Increment(ref ReceiptReads);
                    if (DropReceiptRead) throw new HttpRequestException("Fixture interrupted the receipt lookup.");
                }
                if (commit) {
                    LastOperation = WireJson.Decode<Transaction>(await request.Content.ReadAsByteArrayAsync()).operationId;
                    Interlocked.Increment(ref Commits);
                    var hold = HoldCommit;
                    if (hold != null) await hold.Task;
                }
                await Task.Delay(125, cancellation);
                var response = await base.SendAsync(request, cancellation);
                await Task.Delay(125, cancellation);
                if (events && HoldEvents is { } eventGate) {
                    await eventGate.Task;
                    if (cancellation.IsCancellationRequested) { response.Dispose(); cancellation.ThrowIfCancellationRequested(); }
                }
                if (lease) {
                    if (!response.IsSuccessStatusCode) {
                        LeaseDenial = WireFailure.Code(WireJson.Decode<WireError>(await response.Content.ReadAsByteArrayAsync()).error);
                        var hold = HoldDeniedLease;
                        if (hold != null) await hold.Task;
                    }
                    Interlocked.Increment(ref LeaseReplies);
                }
                if (commit) {
                    ReceiptDenial = WireFailure.Code(WireJson.Decode<Receipt>(await response.Content.ReadAsByteArrayAsync()).error);
                    if (DropReply) {
                        DropReply = false;
                        response.Dispose();
                        throw new HttpRequestException("Fixture dropped the reply after the authority committed.");
                    }
                }
                return response;
            }
        }
    }
}
#endif
