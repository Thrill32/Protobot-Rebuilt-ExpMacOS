using System;
using System.Collections.Generic;
using System.Linq;
using Protobot.Builds;
using Protobot.StateSystems;

namespace Protobot.Simulation {
    public static class MechanismJoints {
        private static MechanismJointData[] joints = Array.Empty<MechanismJointData>();

        internal static bool HasJoints => joints.Length > 0;

        public static MechanismJointData[] Capture(ISet<string> members) => joints
            .Where(joint => members.Contains(joint.child) && (string.IsNullOrEmpty(joint.parent) || members.Contains(joint.parent)))
            .Select(joint => joint.Copy()).ToArray();

        internal static IEnumerable<MechanismJointData> ForPart(SavedObject body) => body == null
            ? Enumerable.Empty<MechanismJointData>() : joints.Where(joint => joint.child == body.ConnectionId);

        internal static void Load(MechanismJointData[] data) =>
            joints = data?.Select(joint => joint.Copy()).ToArray() ?? Array.Empty<MechanismJointData>();

        public static bool Add(MechanismJointData data) {
            if (!CollaborationSession.CanPreview || data == null || !data.Valid() || joints.Any(joint => joint.id == data.id)) return false;
            var members = PartsManager.FindLoadedObjects().Select(body => body.GetComponent<SavedObject>().ConnectionId).ToHashSet();
            if (!members.Contains(data.child) || !string.IsNullOrEmpty(data.parent) && !members.Contains(data.parent)) return false;
            Edit(joints.Append(data.Copy()).ToArray());
            return true;
        }

        public static bool Remove(string id) {
            if (!CollaborationSession.CanPreview || joints.All(joint => joint.id != id)) return false;
            Edit(joints.Where(joint => joint.id != id).ToArray());
            return true;
        }

        private static void Edit(MechanismJointData[] replacement) {
            if (!CollaborationSession.IsShared) StateSystem.AddElement(new JointState(joints));
            joints = replacement;
            if (!CollaborationSession.IsShared) StateSystem.AddState(new JointState(joints));
        }

        private sealed class JointState : IElement {
            private readonly MechanismJointData[] snapshot;
            public JointState(MechanismJointData[] snapshot) { this.snapshot = snapshot; }
            public void Load() => joints = snapshot;
        }
    }
}
