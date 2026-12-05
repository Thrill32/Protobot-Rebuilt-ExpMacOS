using System;
using System.Collections.Generic;
using System.Linq;
using Protobot.Builds;
using UnityEngine;

namespace Protobot.Simulation {
    public sealed partial class MechanismSimulation {
        private JointKinematics linkage;

        private static HashSet<GameObject> AuthoredPivotFollowers(Transform pin, List<GameObject> attached,
            MechanismJointData[] authored, IReadOnlyDictionary<string, SavedObject> byId) {
            var followers = new HashSet<GameObject>();
            foreach (var joint in authored) {
                if (joint.kind != MechanismJointKind.Hinge || string.IsNullOrEmpty(joint.parent)) continue;
                var parent = byId[joint.parent];
                var child = byId[joint.child].gameObject;
                if (!attached.Contains(parent.gameObject) || !attached.Contains(child)) continue;
                var pivot = MechanismJointData.WorldFrame(parent, joint.parentFrame);
                // An on-axis fastener can act as the authored pivot pin. Other
                // fasteners in the same assembly remain rigid and can block it.
                if (SameAxis(pin.position, pin.forward, pivot.position, pivot.rotation * Vector3.forward)) followers.Add(child);
            }
            return followers;
        }

        private static bool IsKeyedGuide(MechanismJointData joint, Port shaft, Port hub, IReadOnlyDictionary<string, SavedObject> byId) {
            if (joint.kind != MechanismJointKind.Slider || string.IsNullOrEmpty(joint.parent) ||
                byId[joint.parent].gameObject != shaft.body || byId[joint.child].gameObject != hub.body) return false;
            var frame = MechanismJointData.WorldFrame(byId[joint.parent], joint.parentFrame);
            return SameAxis(shaft.center, shaft.axis, frame.position, frame.rotation * Vector3.forward);
        }

        private Port AttachExplicit(GameObject driver, string jointId, MechanismJointData[] authored,
            IReadOnlyDictionary<string, SavedObject> byId, Func<GameObject, Node> nodeOf, int worldIndex, Port inferred) {
            if (authored.Length == 0) return inferred;
            var sourceId = driver.GetComponent<SavedObject>().ConnectionId;
            var joints = authored.Where(joint => joint.kind is not (MechanismJointKind.Clutch or MechanismJointKind.Differential)).ToArray();
            foreach (var joint in joints.Where(joint => joint.kind == MechanismJointKind.Fixed && string.IsNullOrEmpty(joint.parent)))
                nodeOf(byId[joint.child].gameObject).grounded = true;
            var choices = joints.Where(joint => joint.child == sourceId && joint.CanDrive).ToArray();
            if (choices.Length == 0) return inferred;
            var selected = jointId == null && choices.Length == 1 ? choices[0] : choices.FirstOrDefault(joint => joint.id == jointId);
            if (selected == null) {
                ConflictStatus = "Choose which joint to drive in Joints.";
                return null;
            }

            // Collect through parts before adding the world node. Separate machines can
            // share ground without putting every mechanism in the same solve.
            var component = new HashSet<Node> { nodeOf(driver) };
            var resolved = joints.Select(joint => (
                joint, parent: string.IsNullOrEmpty(joint.parent) ? null : byId[joint.parent].gameObject, child: byId[joint.child].gameObject))
                .Select(entry => (entry.joint, entry.parent, entry.child,
                    a: entry.parent == null ? null : nodeOf(entry.parent), b: nodeOf(entry.child))).ToArray();
            bool changed;
            do {
                changed = false;
                foreach (var entry in resolved)
                    if (entry.a != null && (component.Contains(entry.a) || component.Contains(entry.b)))
                        changed |= component.Add(entry.a) | component.Add(entry.b);
            } while (changed);

            var constraints = new List<JointKinematics.Joint>();
            Port source = null;
            int inputIndex = -1;
            bool rooted = false;
            foreach (var (joint, parent, child, a, b) in resolved.Where(entry => component.Contains(entry.b))) {
                var parentPose = MechanismJointData.WorldFrame(parent == null ? null : parent.GetComponent<SavedObject>(), joint.parentFrame);
                var childPose = MechanismJointData.WorldFrame(child.GetComponent<SavedObject>(), joint.childFrame);
                var axis = parentPose.rotation * Vector3.forward;
                var offset = childPose.position - parentPose.position;
                float phase = joint.kind == MechanismJointKind.Hinge
                    ? Vector3.SignedAngle(parentPose.rotation * Vector3.up, childPose.rotation * Vector3.up, axis)
                    : Vector3.Dot(offset, axis);
                bool aligned = joint.kind == MechanismJointKind.Hinge
                    ? Vector3.Distance(axis, childPose.rotation * Vector3.forward) < .001f
                    : Quaternion.Angle(parentPose.rotation, childPose.rotation) < .1f;
                var separation = joint.kind == MechanismJointKind.Slider ? Vector3.ProjectOnPlane(offset, axis) : offset;
                string label = PartLabel(child) + " " + joint.kind.ToString().ToLowerInvariant();
                if (!aligned || separation.magnitude > .002f || a == b && joint.kind != MechanismJointKind.Fixed ||
                    joint.limited && (phase < joint.minimum - .001f || phase > joint.maximum + .001f)) {
                    ConflictStatus = label + " cannot start. Check its joint frames, rigid fasteners and travel limits.";
                    return null;
                }
                if (a == b) continue;
                rooted |= a == null;
                var constraint = new JointKinematics.Joint {
                    id = joint.id, label = label, kind = joint.kind, parent = a?.index ?? worldIndex, child = b.index,
                    center = parentPose.position, axis = axis
                };
                if (joint.limited) {
                    float units = joint.kind == MechanismJointKind.Hinge ? Mathf.Deg2Rad : 1;
                    constraint.minimum = Math.Min(0, (joint.minimum - phase) * units);
                    constraint.maximum = Math.Max(0, (joint.maximum - phase) * units);
                }
                if (joint == selected) {
                    inputIndex = constraints.Count;
                    source = new Port { body = driver, node = b, center = constraint.center, axis = constraint.axis,
                        explicitLinear = joint.kind == MechanismJointKind.Slider };
                }
                constraints.Add(constraint);
            }
            foreach (var node in component) node.authored = true;
            int root = rooted ? worldIndex : constraints[inputIndex].parent;
            linkage = new JointKinematics(constraints.ToArray(), worldIndex + 1, root, inputIndex);
            return source;
        }

        internal bool HasAuthoredJoints => linkage != null;

        private double LinkageUnits => DriverRotates ? Math.PI / 2 : 1;

        private bool EvaluateLinkage(double seconds) {
            if (linkage == null) return true;
            if (linkage.Evaluate(seconds * LinkageUnits, AuthoredInputTargets(), out string conflict)) return true;
            ConflictStatus = conflict;
            return false;
        }
    }
}
