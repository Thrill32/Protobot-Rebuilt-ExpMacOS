using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DG.Tweening;
using UnityEngine;

namespace Protobot.Simulation {
    /// <summary>Rigid fastener assemblies coupled by shaft, gear, rack, chain and winch motion.</summary>
    public sealed partial class MechanismSimulation {
        public sealed class Track {
            public GameObject body;
            public Vector3 center, axis;
            public Pose start;
            public double ratio;
            public bool rotates, linear, showInTimeline = true;
            internal bool winchLoad;
            internal int nodeIndex = -1;
            public string Label => PartLabel(body);
            public double Period => linear || ratio == 0 ? double.PositiveInfinity : 4 / Math.Abs(ratio);
            public double LinearSpeed => 90 * ratio;
        }
        private sealed class Port {
            public GameObject body;
            public Vector3 center, axis, contactCenter;
            public Shaft shaft;
            public Motor motor;
            public SimulationPart gear;
            public HoleCollider clamp;
            public Node node;
            public bool explicitLinear;
            public bool Linear => explicitLinear || gear != null && gear.IsLinear;
        }
        private sealed class Edge {
            public Port from, to;
            public double factor;
            public Node frame;
            public string clutchId;
            public bool axialSlip;
            public Dictionary<Node, double> terms;
            public Port Rack => from.gear?.IsLinear == true ? from : to.gear?.IsLinear == true ? to : null;
        }
        private sealed class Node {
            public readonly List<GameObject> bodies = new();
            public readonly List<Edge> edges = new();
            public bool assigned, linear, moving, authored, grounded;
            public int index;
            public Node carrier;
            public readonly List<Journal> journals = new();
            public Vector3 center, axis;
            public double ratio;
        }
        public readonly List<Track> tracks = new();
        private readonly List<(ChainLoop route, Port first, Edge link, double distancePerTurn)> chains = new();
        private WinchMotion winch;
        private Node winchDrum, winchPulley;
        private Port winchPawl;
        private Track[] poseOrder = Array.Empty<Track>();
        public double Time { get; private set; }
        public double LoopDuration { get; private set; } = 4;
        public bool HasFiniteLoop { get; private set; } = true;
        public bool HasConflict => ConflictStatus != null;
        public string ConflictStatus { get; private set; }
        public bool IsValid => tracks.All(t => Live(t.body)) && RoutedWinchesValid &&
            (winch == null || winch.route != null && winch.route.isActiveAndEnabled && (!HasWinchPawl || Live(winch.pawl)));
        public bool HasMotion => WinchStatus == null && tracks.Any(t => t.rotates);
        public bool HasWinch => winch != null || routedWinches.Count != 0;
        public bool HasWinchPawl => winch?.HasPawl == true;
        public bool PawlEngaged => winch?.PawlEngaged == true;
        public double TimelineStart => winch?.MinTime ?? (linkage == null ? 0 : Math.Max(-4, linkage.MinimumInput / LinkageUnits));
        public double TimelineEnd => winch?.MaxTime ?? (linkage == null ? LoopDuration : Math.Min(4, linkage.MaximumInput / LinkageUnits));
        public double RopeTravel => winch == null ? RoutedTravel : Time * winch.PayoutSpeed;
        public Vector3 WinchTravelAxis => winch?.axis ?? routedWinches.FirstOrDefault()?.guide ?? Vector3.zero;
        public string WinchStatus { get; private set; }
        public GameObject Driver { get; private set; }
        public bool DriverRotates { get; private set; }
        public Vector3 DriverAxis { get; private set; }
        public float InitialDriverAngle { get; private set; }
        public string GlobalAngleReference { get; private set; }
        public double DriverDegrees => Time * 90;
        public double GlobalDriverDegrees => PositiveTurn(InitialDriverAngle + DriverDegrees);
        public static bool IsDriver(GameObject body) => IsMechanicalDriver(body) || body != null &&
            MechanismJoints.ForPart(body.GetComponent<SavedObject>()).Any(joint => joint.CanDrive);

        private static bool IsMechanicalDriver(GameObject body) => body != null &&
            (body.GetComponent<Motor>() != null || body.GetComponent<Shaft>() != null || body.GetComponent<SimulationPart>() != null);
        public static string PartLabel(GameObject body) {
            if (body == null) return "Removed part";
            if (body.TryGetComponent<SimulationPart>(out var part)) {
                if (part.kind == DriveKind.Sprocket) return $"{part.teeth}T sprocket";
                if (part.kind == DriveKind.Bevel) return $"{part.teeth}T bevel gear";
                if (part.kind == DriveKind.Worm) return "Worm";
                if (part.kind == DriveKind.Rack) return "Rack";
                if (part.kind != DriveKind.Attachment) return $"{part.teeth}T gear";
            }
            if (body.GetComponent<Motor>() != null) return "Motor";
            if (body.GetComponent<Shaft>() != null) return "Shaft";
            var id = body.GetComponent<SavedObject>()?.nameId;
            return id switch {
                "CLMP" or "LWHSC" => "Shaft collar", "SPKT" => "Sprocket", "HDCK" => "Hand crank", "LKBR" => "Lock bar",
                _ => body.name.Replace("(Clone)", "")
            };
        }
        public static MechanismSimulation Create(GameObject driver, string jointId = null) {
            if (!IsDriver(driver)) return null;
            var bodies = UnityEngine.Object.FindObjectsByType<SavedObject>(FindObjectsSortMode.None)
                .OrderBy(s => s.ConnectionId, StringComparer.Ordinal).Select(s => s.gameObject).Where(Live).ToList();
            foreach (var body in bodies) body.transform.DOComplete();
            Physics.SyncTransforms();
            foreach (var detector in UnityEngine.Object.FindObjectsByType<HoleDetector>(FindObjectsSortMode.None)) detector.RefreshOverlaps();
            var savedBodies = MechanismJoints.HasJoints
                ? bodies.Select(body => body.GetComponent<SavedObject>()).GroupBy(saved => saved.ConnectionId, StringComparer.Ordinal)
                    .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal)
                : new Dictionary<string, SavedObject>(StringComparer.Ordinal);
            var authored = MechanismJoints.Capture(savedBodies.Keys.ToHashSet());
            var parent = bodies.ToDictionary(b => b, b => b);
            GameObject Root(GameObject body) { while (parent[body] != body) { parent[body] = parent[parent[body]]; body = parent[body]; } return body; }
            void Union(GameObject a, GameObject b) { if (parent.ContainsKey(a) && parent.ContainsKey(b)) parent[Root(b)] = Root(a); }
            foreach (var body in bodies) {
                var owner = body.transform.parent != null ? body.transform.parent.GetComponentInParent<SavedObject>() : null;
                if (owner != null) Union(owner.gameObject, body);
            }
            // Fastener joints are rigid. Bare shafts may rotate in bearings.
            foreach (var body in bodies) {
                var fastener = body.GetComponent<ConnectingPart>();
                if (fastener is not (Screw or FixedFastener) || !fastener.CanFormConnection) continue;
                var attached = fastener.GetAttachedParts();
                if (attached == null) continue;
                var pivotFollowers = authored.Length == 0 ? null : AuthoredPivotFollowers(body.transform, attached, authored, savedBodies);
                foreach (var follower in attached)
                    if (follower != null && pivotFollowers?.Contains(follower) != true) Union(body, follower);
            }
            var ports = new List<Port>();
            foreach (var body in bodies.Where(IsMechanicalDriver)) {
                var p = new Port { body = body, shaft = body.GetComponent<Shaft>(), motor = body.GetComponent<Motor>(), gear = body.GetComponent<SimulationPart>() };
                if (p.shaft != null) { p.center = body.transform.position; p.axis = body.transform.forward; }
                else if (p.motor != null && p.motor.ShaftHole != null) { p.center = p.motor.ShaftHole.transform.position; p.axis = p.motor.ShaftHole.transform.forward; }
                else if (p.gear != null) {
                    p.contactCenter = p.gear.ContactCenter;
                    p.clamp = p.gear.ClampBore;
                    p.center = p.clamp != null ? p.clamp.transform.position : p.gear.Center;
                    p.axis = p.clamp != null ? p.clamp.transform.forward : p.Linear ? p.gear.Travel : p.gear.Axis;
                }
                else continue;
                ports.Add(p);
            }
            var shafts = ports.Where(p => p.shaft != null).ToArray();
            var hubs = ports.Where(p => p.gear != null && !p.Linear).ToArray();
            var bores = shafts.ToDictionary(shaft => shaft, shaft => shaft.shaft.GetSimulationBores().ToArray());
            var splines = new List<(Port shaft, Port hub)>();
            foreach (var shaft in shafts) {
                foreach (var bore in bores[shaft].Where(bore => KeysShaft(shaft, bore))) {
                    var hub = hubs.FirstOrDefault(port => port.body == bore.holeData.part);
                    if (hub != null && bore.holeType == HoleCollider.HoleType.Normal && authored.Any(joint =>
                        IsKeyedGuide(joint, shaft, hub, savedBodies))) {
                        if (!splines.Contains((shaft, hub))) splines.Add((shaft, hub));
                        continue;
                    }
                    Union(shaft.body, bore.holeData.part);
                    if (hub?.clamp != bore) continue;
                    hub.center = shaft.center;
                    hub.axis = shaft.axis * Mathf.Sign(Vector3.Dot(hub.axis, shaft.axis));
                }
                if (shaft.shaft.IsHighStrength)
                    foreach (var follower in shaft.shaft.GetKeyedFollowers(shaft.shaft.GetGrippingClamps()))
                        if (!splines.Any(pair => pair.shaft == shaft && pair.hub.body == follower)) Union(shaft.body, follower);
            }
            var nodes = bodies.GroupBy(Root).ToDictionary(g => g.Key, g => {
                var node = new Node(); node.bodies.AddRange(g); return node;
            });
            foreach (var port in ports) port.node = port.motor != null ? new Node() : nodes[Root(port.body)];
            var links = new List<Edge>();
            Edge Link(Port a, Port b, double factor, bool axialSlip = false, string clutch = null) {
                var edge = new Edge { from = a, to = b, factor = factor, axialSlip = axialSlip, clutchId = clutch };
                links.Add(edge);
                a.node.edges.Add(edge);
                b.node.edges.Add(new Edge { from = b, to = a, factor = 1 / factor });
                return edge;
            }
            foreach (var (shaft, hub) in splines)
                Link(shaft, hub, Math.Sign(Vector3.Dot(shaft.axis, hub.axis)), axialSlip: true);
            foreach (var clutch in authored.Where(joint => joint.kind == Builds.MechanismJointKind.Clutch)) {
                var input = ports.FirstOrDefault(port => port.body == savedBodies[clutch.parent].gameObject);
                var output = ports.FirstOrDefault(port => port.body == savedBodies[clutch.child].gameObject);
                if (input == null || output == null || input.Linear || output.Linear || input.node == output.node ||
                    !SameAxis(input.center, input.axis, output.center, output.axis)) continue;
                Link(input, output, Math.Sign(Vector3.Dot(input.axis, output.axis)), axialSlip: true, clutch: clutch.id);
            }
            var motors = ports.Where(p => p.motor != null).ToArray();
            var sockets = new Dictionary<Port, Port>();
            foreach (var shaft in shafts) {
                var compatible = motors.Where(motor => bores[shaft].Contains(motor.motor.ShaftHole) &&
                    (!shaft.shaft.IsHighStrength || shaft.shaft.IsSeatedIn(motor.motor))).ToArray();
                foreach (var motor in compatible) Link(motor, shaft, Math.Sign(Vector3.Dot(motor.axis, shaft.axis)));
                if (compatible.Length == 1) sockets[shaft] = compatible[0];
            }
            var gears = ports.Where(p => p.gear != null && p.gear.CanMesh).ToArray();
            for (int i = 0; i < gears.Length; i++) for (int j = i + 1; j < gears.Length; j++)
                if (GearSnapping.TryTransmission(gears[i].gear, gears[j].gear, out double factor)) Link(gears[i], gears[j], factor);
            var differentials = new List<(Port carrier, Port left, Port right)>();
            foreach (var differential in authored.Where(joint => joint.kind == Builds.MechanismJointKind.Differential)) {
                Port Endpoint(string id) => ports.FirstOrDefault(port => port.body == savedBodies[id].gameObject);
                var carrier = Endpoint(differential.parent);
                var left = Endpoint(differential.child);
                var right = Endpoint(differential.other);
                if (new[] { carrier, left, right }.Any(port => port == null || port.Linear) ||
                    new[] { carrier.node, left.node, right.node }.Distinct().Count() != 3 ||
                    !SameAxis(carrier.center, carrier.axis, left.center, left.axis) ||
                    !SameAxis(carrier.center, carrier.axis, right.center, right.axis)) {
                    if (differential.MemberIds.Contains(driver.GetComponent<SavedObject>().ConnectionId))
                        return new MechanismSimulation { Driver = driver,
                            ConflictStatus = "A differential needs three independent coaxial rotary parts." };
                    continue;
                }
                carrier.node.edges.Add(new Edge { from = carrier, to = left, factor = 1 });
                carrier.node.edges.Add(new Edge { from = carrier, to = right, factor = 1 });
                left.node.edges.Add(new Edge { from = left, to = carrier, factor = 1 });
                right.node.edges.Add(new Edge { from = right, to = carrier, factor = 1 });
                // The side gears' signed sum equals twice the carrier motion.
                differentials.Add((carrier, left, right));
            }
            Node NodeOf(GameObject body) => parent.ContainsKey(body) ? nodes[Root(body)] : null;
            var allNodes = nodes.Values.Concat(motors.Select(motor => motor.node)).ToArray();
            for (int i = 0; i < allNodes.Length; i++) allNodes[i].index = i;
            var result = new MechanismSimulation { Driver = driver, differentials = differentials };
            var source = result.AttachExplicit(driver, jointId, authored, savedBodies, NodeOf, allNodes.Length, ports.FirstOrDefault(p => p.body == driver));
            if (source == null) return result.HasConflict ? result : null;
            result.DriverRotates = !source.Linear;
            result.DriverAxis = source.axis;
            // A motor's housing is stationary. Its output angle follows the connected
            // shaft, including the shaft's initial phase, rather than the casing.
            var angleFrame = source.motor != null
                ? source.node.edges.FirstOrDefault(e => e.to.shaft != null)?.to.body.transform ?? source.motor.ShaftHole.transform
                : driver.transform;
            var reference = Mathf.Abs(Vector3.Dot(source.axis, Vector3.up)) < .9f ? Vector3.up : Vector3.forward;
            var radial = Mathf.Abs(Vector3.Dot(source.axis, angleFrame.up)) < .9f ? angleFrame.up : angleFrame.forward;
            result.InitialDriverAngle = Vector3.SignedAngle(Vector3.ProjectOnPlane(reference, source.axis),
                Vector3.ProjectOnPlane(radial, source.axis), source.axis);
            result.GlobalAngleReference = reference == Vector3.up ? "+Y" : "+Z";
            foreach (var chain in UnityEngine.Object.FindObjectsByType<ChainLoop>(FindObjectsSortMode.None)) {
                if (!chain.TryContour(out var contour, out _)) continue;
                var chainPorts = contour.parts.Select(g => ports.FirstOrDefault(p => p.body == g.gameObject)).ToArray();
                if (chainPorts.Any(p => p == null)) continue;
                Edge first = null;
                for (int i = 1; i < chainPorts.Length; i++) {
                    var a = chainPorts[0]; var b = chainPorts[i];
                    var link = Link(a, b, (double)a.gear.teeth / b.gear.teeth * contour.RotationSign(i) / contour.RotationSign(0));
                    first ??= link;
                }
                if (first != null) result.chains.Add((chain, chainPorts[0], first,
                    chainPorts[0].gear.teeth * chainPorts[0].gear.chainPitch * contour.RotationSign(0)));
            }
            AddJournals(shafts, bores, sockets, NodeOf);
            var queue = new Queue<Node>();
            void Assign(Node node, Port anchor, double ratio) {
                node.assigned = true; node.center = anchor.center; node.axis = anchor.axis; node.linear = anchor.Linear; node.ratio = ratio; queue.Enqueue(node);
            }
            Assign(source.node, source, source.Linear ? 1 / 90.0 : 1);
            while (queue.Count > 0) {
                var current = queue.Dequeue();
                foreach (var edge in current.edges) {
                    float sign = Vector3.Dot(current.axis, edge.from.axis);
                    if (current.linear != edge.from.Linear || Mathf.Abs(sign) < .995f ||
                        (!current.linear && Vector3.ProjectOnPlane(edge.from.center - current.center, current.axis).magnitude > .025f)) continue;
                    double next = current.ratio * Math.Sign(sign) * edge.factor;
                    var target = edge.to.node;
                    if (!target.assigned) Assign(target, edge.to, next);
                }
            }
            result.ResolveFrames(allNodes);
            if (!result.ResolveTransmission(links, source)) return result;
            result.FindDynamicsMotor(source);
            foreach (var node in nodes.Values.Where(n => n.moving)) foreach (var body in node.bodies) {
                var saved = body.GetComponent<SavedObject>();
                result.tracks.Add(new Track { body = body, center = node.center, axis = node.axis, linear = node.linear,
                    start = new Pose(body.transform.position, body.transform.rotation), ratio = node.ratio, rotates = true,
                    nodeIndex = node.index,
                    showInTimeline = node.ratio != 0 && body.GetComponent<ConnectingPart>() is not (Screw or FixedFastener) &&
                        saved.nameId != "NUT" && saved.nameId != "WSHR" });
            }
            var drivenRopes = UnityEngine.Object.FindObjectsByType<RopeRoute>(FindObjectsSortMode.None)
                .Select(route => (route, data: route.Data))
                .Select(entry => (entry.route, entry.data, drum: ports.FirstOrDefault(port => CanDrive(port) && port.node.ratio != 0 &&
                    port.body.GetComponent<SavedObject>().ConnectionId == entry.data.start.part))).Where(entry => entry.drum != null).ToArray();
            foreach (var (route, data, drum) in drivenRopes) {
                if (result.TryAddGeneralRope(route, data, drum, NodeOf, authored, savedBodies, drivenRopes.Length > 1)) {
                    if (result.WinchStatus != null) break;
                }
                else if (drivenRopes.Length == 1) result.AddWinch(route, data, drum, NodeOf, ports, shafts);
                else {
                    result.WinchStatus = "A routed winch needs a live load and pulleys.";
                    break;
                }
            }
            result.HasFiniteLoop = !result.HasWinch && !result.HasAuthoredJoints && !result.tracks.Any(t => t.linear);
            if (result.HasFiniteLoop) {
                result.HasFiniteLoop = false;
                for (int turns = 1; turns <= 10000; turns++) {
                    if (!result.tracks.All(t => Math.Abs(t.ratio * turns - Math.Round(t.ratio * turns)) < .0001)) continue;
                    result.LoopDuration = turns * 4; result.HasFiniteLoop = true; break;
                }
            }
            result.poseOrder = result.tracks.OrderBy(track => Depth(track.body.transform)).ToArray();
            result.interferenceBodies = bodies.ToDictionary(body => body, NodeOf);
            result.ConfigureInputs(ports);
            if (result.linkage != null) {
                if (result.EvaluateLinkage(0)) result.linkage.Accept();
                result.RefreshInputControls();
            }
            return result;
        }

        private void AddWinch(RopeRoute route, Builds.RopeRouteData data, Port drum, Func<GameObject, Node> nodeOf,
            List<Port> ports, Port[] shafts) {
            WinchStatus = "Winch preview needs one redirect pulley.";
            if (data.pulleys.Length != 1) return;
            var parts = RopeRoute.Resolve(data);
            WinchStatus = "Attach the winch rope to a live pulley and load.";
            if (parts.Any(part => part == null || nodeOf(part.gameObject) == null) || !parts[1].TryGetComponent<RopeGroove>(out var pulley)) return;
            WinchStatus = "Mount the winch drum on the driving shaft.";
            if (drum.node.linear || !shafts.Any(shaft => shaft.node == drum.node && ShaftThrough(shaft, drum.center, drum.axis, .001f)) ||
                Mathf.Abs(Vector3.Dot(drum.axis, drum.node.axis)) < .99999f ||
                Vector3.ProjectOnPlane(drum.center - drum.node.center, drum.axis).magnitude > .001f) return;
            var load = nodeOf(parts[^1].gameObject);
            var pulleyNode = nodeOf(pulley.gameObject);
            WinchStatus = "The redirect must spin freely and the load must be free to travel.";
            if (load.moving || load.journals.Count != 0 || load == pulleyNode || pulleyNode.assigned || pulleyNode.bodies.Count != 1 ||
                shafts.Any(shaft => ShaftThrough(shaft, pulley.Center, pulley.Axis) && shaft.node == load)) return;

            var ratchets = ports.Where(port => port.node == drum.node && port.body.GetComponent<SavedObject>().id == WinchMotion.RatchetId &&
                Vector3.ProjectOnPlane(port.center - drum.center, drum.axis).magnitude < .025f).ToArray();
            var pawl = ports.FirstOrDefault(port => !port.node.assigned && port.node != load && port.node != pulleyNode &&
                port.body.GetComponent<SavedObject>().id == WinchMotion.PawlId &&
                shafts.Any(shaft => shaft.node == port.node && ShaftThrough(shaft, port.center, port.axis)) &&
                ratchets.Any(ratchet => WinchMotion.ReachesRatchet(port.gear, ratchet.gear)));
            winch = WinchMotion.Create(route, data, parts, drum.node.ratio * Math.Sign(Vector3.Dot(drum.axis, drum.node.axis)),
                pawl?.body, out var reason);
            WinchStatus = reason;
            if (winch == null) return;
            winchDrum = drum.node;
            winchPulley = pulleyNode;
            winchPawl = pawl;
            tracks.RemoveAll(track => track.body == pulley.gameObject);
            tracks.Add(new Track { body = pulley.gameObject, center = winch.pulleyCenter, axis = winch.pulleyAxis,
                start = new Pose(pulley.transform.position, pulley.transform.rotation), ratio = winch.pulleyRatio, rotates = true });
            foreach (var body in load.bodies)
                tracks.Add(new Track { body = body, axis = winch.axis, start = new Pose(body.transform.position, body.transform.rotation),
                    ratio = winch.inchesPerDegree, linear = true, winchLoad = true, rotates = true, showInTimeline = body == parts[^1].gameObject });
        }

        private static bool ShaftThrough(Port shaft, Vector3 center, Vector3 axis, float radialTolerance = .025f) {
            var delta = center - shaft.center;
            return Mathf.Abs(Vector3.Dot(shaft.axis, axis)) > .995f && Vector3.ProjectOnPlane(delta, shaft.axis).magnitude < radialTolerance &&
                Mathf.Abs(Vector3.Dot(delta, shaft.axis)) <= shaft.shaft.WorldHalfLength + .025f;
        }

        public void SetPawlEngaged(bool engaged) {
            if (!HasWinchPawl) return;
            winch.PawlEngaged = engaged;
            Evaluate(Time);
        }

        public bool Advance(double seconds, bool reversePlayback = false) {
            bool reverse = winch?.PayoutSpeed > 0 || routedWinches.Count > 0 && routedWinches[0].solver.PayoutFromDrum(
                routedWinches[0].drum.node.ratio * Vector3.Dot(routedWinches[0].drum.axis, routedWinches[0].drum.node.axis)) > 0;
            reverse ^= reversePlayback;
            double previous = Time;
            Evaluate(Time + (reverse ? -seconds : seconds));
            return !HasConflict && Time != previous && (winch == null || (reverse ? Time > winch.MinTime : Time < winch.MaxTime));
        }
        private static bool Live(GameObject body) => body != null && body.activeInHierarchy && !body.IsDeleted() && body.layer != Placement.PLACEMENT_LAYER;
        // Relative values retain full turns: 360 degrees of a 12T driver is
        // still 120 degrees of motion at its 36T output. Global angles choose
        // the nearest equivalent phase to preserve the current gear cycle.
        public bool TrySetDriverRotation(string text, bool global) {
            if (WinchStatus != null || !DriverRotates || !double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double degrees) ||
                double.IsNaN(degrees) || double.IsInfinity(degrees)) return false;
            double seconds = global ? Time + (PositiveTurn(PositiveTurn(degrees) - GlobalDriverDegrees + 180) - 180) / 90 : degrees / 90;
            // Avoid finite input overflowing a downstream rack's float position.
            if (tracks.Any(t => double.IsInfinity(seconds * 90 * t.ratio) ||
                t.linear && Math.Abs(seconds * 90 * t.ratio) > float.MaxValue)) return false;
            Evaluate(seconds);
            return !HasConflict;
        }
        private static double PositiveTurn(double degrees) => (degrees % 360 + 360) % 360;
        public void Evaluate(double seconds) {
            if (AcceptPose(seconds)) PresentPose();
        }

        private bool AcceptPose(double seconds) {
            if (WinchStatus != null) return false;
            bool atStop = false;
            if (linkage != null && !double.IsNaN(seconds) && !double.IsInfinity(seconds)) {
                double requested = seconds;
                seconds = Math.Clamp(seconds, linkage.MinimumInput / LinkageUnits, linkage.MaximumInput / LinkageUnits);
                atStop = requested != seconds;
            }
            if (winch != null) seconds = Math.Max(winch.MinTime, Math.Min(winch.MaxTime, seconds));
            if (!EvaluateSweep(seconds)) return false;
            Time = seconds;
            linkage?.Accept();
            AcceptContacts();
            AcceptRopePoses();
            if (atStop) ContactStatus = "Joint against its travel stop";
            else if (acceptedCoordinates == null) ContactStatus = null;
            return true;
        }

        private void PresentPose(bool refreshInputs = true) {
            if (refreshInputs) RefreshInputControls();
            foreach (var track in poseOrder) {
                if (track.body == null) continue;
                Pose displacement = Displacement(track, Time);
                track.body.transform.SetPositionAndRotation(Point(displacement, track.start.position), displacement.rotation * track.start.rotation);
            }
            PresentRopePoses();
            foreach (var (route, first, link, distancePerTurn) in chains)
                if (route != null) route.SetTravel((float)(RelativeMotion(first, link.frame).Sum(term => Coordinate(term.node, Time) * term.sign) / 360 * distancePerTurn));
        }
        private Pose Displacement(Track track, double seconds) => track.nodeIndex >= 0 ? motions[track.nodeIndex] :
            Compose(frames[winchDrum.index], LocalMotion(track.center, track.axis, track.linear,
                track.winchLoad ? winch.LoadDisplacement(seconds * winch.PayoutSpeed) : seconds * 90 * track.ratio));
        private static int Depth(Transform transform) { int depth = 0; while (transform.parent != null) { depth++; transform = transform.parent; } return depth; }
        public void Restore() => Restore(preserveInputs: false);

        private void Restore(bool preserveInputs) {
            ClearInterferenceMarker();
            foreach (var track in poseOrder)
                if (track.body != null) track.body.transform.SetPositionAndRotation(track.start.position, track.start.rotation);
            foreach (var (route, _, _, _) in chains)
                if (route != null) route.SetTravel(0);
            Time = 0;
            linkage?.Reset();
            foreach (var rope in routedWinches) rope.solver.Reset();
            ClearRopePreviews();
            ResetContacts();
            if (!preserveInputs) ResetInputControls();
        }
        public bool TryGetOriginal(GameObject body, out Pose pose) {
            var track = tracks.FirstOrDefault(t => t.body == body); pose = track != null ? track.start : default; return track != null;
        }
    }
}
