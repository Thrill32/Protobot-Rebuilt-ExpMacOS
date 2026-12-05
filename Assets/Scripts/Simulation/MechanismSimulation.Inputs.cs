using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Protobot.Simulation {
    public enum MechanismInputMode { Free, Held, Driven }

    public sealed partial class MechanismSimulation {
        public sealed class InputControl {
            public string Id { get; internal set; }
            public string Label { get; internal set; }
            public bool Linear { get; internal set; }
            public double Position { get; internal set; }
            public MechanismInputMode Mode { get; internal set; }
        }

        private readonly List<InputControl> inputControls = new();
        public IReadOnlyList<InputControl> Inputs => inputControls;
        private readonly Dictionary<string, Node> inputNodes = new();
        private readonly Dictionary<string, double> inputTargets = new();
        private HashSet<Node> freeTransmissionNodes;
        public string MobilityStatus { get; private set; }

        private void ConfigureInputs(IEnumerable<Port> ports) {
            if (linkage != null) foreach (var joint in linkage.OtherJoints) {
                if (routedWinches.Any(rope => rope.guideId == joint.id)) continue;
                inputControls.Add(new InputControl {
                    Id = joint.id, Label = joint.label, Linear = joint.kind == Builds.MechanismJointKind.Slider
                });
            }
            foreach (var group in ports.Where(port => CanDrive(port) && port.node != transmissionInput && !port.node.authored)
                         .GroupBy(port => port.node)) {
                var port = group.OrderBy(candidate => candidate.motor != null ? 0 : candidate.shaft != null ? 1 : 2).First();
                string id = port.body.GetComponent<SavedObject>().ConnectionId;
                if (inputNodes.ContainsKey(id)) continue;
                inputNodes.Add(id, group.Key);
                inputControls.Add(new InputControl { Id = id, Label = PartLabel(port.body), Linear = group.Key.linear });
            }
            RefreshInputControls();
        }

        public bool SetInput(string id, MechanismInputMode mode, double position = 0) => SetInputs(new[] { (id, mode, position) });

        public bool SetInputs(IEnumerable<(string id, MechanismInputMode mode, double position)> changes,
            double? primaryPosition = null) {
            var requested = changes.ToArray();
            if (requested.Length == 0 || requested.Select(change => change.id).Distinct().Count() != requested.Length ||
                primaryPosition.HasValue && !double.IsFinite(primaryPosition.Value)) return false;
            var controls = requested.Select(change => inputControls.FirstOrDefault(input => input.Id == change.id)).ToArray();
            for (int i = 0; i < requested.Length; i++) {
                var (_, mode, position) = requested[i];
                if (controls[i] == null || !Enum.IsDefined(typeof(MechanismInputMode), mode) ||
                    mode == MechanismInputMode.Driven && (!double.IsFinite(position) || Math.Abs(position) > 1e6)) return false;
            }
            var previousTargets = inputTargets.ToArray();
            var previousModes = controls.Select(control => control.Mode).ToArray();
            for (int i = 0; i < requested.Length; i++) {
                var (id, mode, position) = requested[i];
                if (mode == MechanismInputMode.Free) inputTargets.Remove(id);
                else inputTargets[id] = mode == MechanismInputMode.Held ? controls[i].Position : position;
                controls[i].Mode = mode;
                if (inputNodes.ContainsKey(id) && acceptedCoordinates == null) StartContactCoordinates();
            }
            Evaluate(primaryPosition.HasValue ? primaryPosition.Value / (DriverRotates ? 90 : 1) : Time);
            if (!HasConflict) return true;
            inputTargets.Clear();
            foreach (var (id, position) in previousTargets) inputTargets.Add(id, position);
            for (int i = 0; i < controls.Length; i++) controls[i].Mode = previousModes[i];
            return false;
        }

        private IEnumerable<(string id, double position)> AuthoredInputTargets() {
            foreach (var input in inputControls)
                if (!inputNodes.ContainsKey(input.Id) && inputTargets.TryGetValue(input.Id, out double value))
                    yield return (input.Id, input.Linear ? value : value * Mathf.Deg2Rad);
        }

        private void RefreshInputControls() {
            foreach (var control in inputControls) {
                if (inputNodes.TryGetValue(control.Id, out var node)) control.Position = Coordinate(node, Time);
                else control.Position = linkage.Position(control.Id) * (control.Linear ? 1 : Mathf.Rad2Deg);
            }
            var free = inputControls.Where(input => input.Mode == MechanismInputMode.Free &&
                (inputNodes.TryGetValue(input.Id, out var node) ? freeTransmissionNodes?.Contains(node) == true :
                    linkage.FreeJoints.Contains(input.Id))).ToArray();
            MobilityStatus = free.Length == 0 ? null : "Free motion at " +
                string.Join(", ", free.Take(3).Select(input => input.Label)) + (free.Length > 3 ? $" and {free.Length - 3} more" : "") +
                ". Tool 5 keeps the previous free coordinates.";
        }

        private void ResetInputControls() {
            inputTargets.Clear();
            foreach (var control in inputControls) control.Mode = MechanismInputMode.Free;
        }
    }
}
