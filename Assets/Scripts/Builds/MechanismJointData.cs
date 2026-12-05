using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Protobot.Simulation;
using UnityEngine;

namespace Protobot.Builds {
    public enum MechanismJointKind { Fixed, Hinge, Slider, Clutch, Differential }

    [Serializable]
    public sealed class MechanismJointData {
        public string id, parent, child;
        [System.Runtime.Serialization.OptionalField] public string other;
        public MechanismJointKind kind;
        public PlacementAnchorData parentFrame, childFrame;
        public bool limited;
        public float minimum, maximum;

        public bool CanDrive => kind is MechanismJointKind.Hinge or MechanismJointKind.Slider;

        public static MechanismJointData At(MechanismJointKind kind, SavedObject parent, SavedObject child, Pose frame,
            bool limited = false, float minimum = 0, float maximum = 0) => new() {
            id = Guid.NewGuid().ToString("N"), parent = parent == null ? null : parent.ConnectionId, child = child.ConnectionId,
            kind = kind, parentFrame = LocalFrame(parent, frame), childFrame = LocalFrame(child, frame),
            limited = limited, minimum = minimum, maximum = maximum
        };

        public static MechanismJointData Differential(SavedObject carrier, SavedObject left, SavedObject right, Pose frame) {
            var joint = At(MechanismJointKind.Differential, carrier, left, frame);
            joint.other = right.ConnectionId;
            return joint;
        }

        internal IEnumerable<string> MemberIds {
            get {
                yield return child;
                if (!string.IsNullOrEmpty(parent)) yield return parent;
                if (!string.IsNullOrEmpty(other)) yield return other;
            }
        }

        private static PlacementAnchorData LocalFrame(SavedObject body, Pose frame) => body == null
            ? PlacementAnchorData.From(frame, false)
            : PlacementAnchorData.From(new Pose(body.GeometryLocal(body.transform.InverseTransformPoint(frame.position)),
                body.GeometryLocal(Quaternion.Inverse(body.transform.rotation) * frame.rotation)), false);

        internal static Pose WorldFrame(SavedObject body, PlacementAnchorData data) {
            var frame = data.GetPose();
            return body == null ? frame : new Pose(body.transform.TransformPoint(body.GeometryLocal(frame.position)),
                body.transform.rotation * body.GeometryLocal(frame.rotation));
        }

        internal MechanismJointData Copy() => new() {
            id = id, parent = parent, child = child, other = other, kind = kind, limited = limited, minimum = minimum, maximum = maximum,
            parentFrame = PlacementAnchorData.From(parentFrame.GetPose(), false),
            childFrame = PlacementAnchorData.From(childFrame.GetPose(), false)
        };

        internal bool Valid() => !string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(child) && child != parent &&
            Enum.IsDefined(typeof(MechanismJointKind), kind) && ValidFrame(parentFrame) && ValidFrame(childFrame) &&
            (kind != MechanismJointKind.Clutch || !string.IsNullOrEmpty(parent)) &&
            (kind == MechanismJointKind.Differential ? !string.IsNullOrEmpty(parent) && !string.IsNullOrEmpty(other) &&
                other != parent && other != child : string.IsNullOrEmpty(other)) &&
            (!limited || CanDrive && Finite(minimum) && Finite(maximum) && minimum <= maximum &&
                (kind != MechanismJointKind.Hinge || minimum > -180 && maximum < 180));

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private static bool ValidFrame(PlacementAnchorData frame) => frame != null &&
            Finite(frame.x) && Finite(frame.y) && Finite(frame.z) &&
            Mathf.Abs(Quaternion.Dot(frame.GetPose().rotation, frame.GetPose().rotation) - 1) < .001f;

        internal static void Validate(BuildData build) {
            if (build?.joints == null || build.joints.Length == 0) return;
            var parts = (build.parts ?? Array.Empty<ObjectData>()).Where(part => part != null && part.partId != "Error")
                .ToLookup(part => part.connectionId, StringComparer.Ordinal);
            var ids = new HashSet<string>(StringComparer.Ordinal);
            if (build.joints.Length > parts.Count * 8 || build.joints.Any(joint => joint == null || !joint.Valid() ||
                !ids.Add(joint.id) || joint.MemberIds.Any(id => parts[id].Count() != 1)))
                throw new InvalidDataException("The build contains an invalid mechanism joint.");
        }
    }
}
