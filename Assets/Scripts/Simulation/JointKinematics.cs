using System;
using System.Collections.Generic;
using System.Linq;
using Protobot.Builds;
using UnityEngine;

namespace Protobot.Simulation {
    /// <summary>Solves a graph of rigid bodies in joint coordinates. Non-tree joints close the loops.</summary>
    internal sealed class JointKinematics {
        internal const float PositionTolerance = .0003f;
        private const double Step = .06;
        private const double Difference = .0004;
        private static readonly Pose Identity = new(Vector3.zero, Quaternion.identity);

        internal sealed class Joint {
            public string id, label;
            public int parent, child;
            public MechanismJointKind kind;
            public Vector3 center, axis;
            public double minimum = double.NegativeInfinity, maximum = double.PositiveInfinity;
        }

        private readonly Joint[] joints;
        private readonly (int joint, int from, int to, bool reverse)[] tree;
        private readonly int[] loops, variables;
        private int[] free;
        private readonly int root, driver;
        private readonly Pose[] poses;
        private double[] accepted, pending;
        private string[] pendingFree = Array.Empty<string>();
        internal IReadOnlyList<string> FreeJoints { get; private set; } = Array.Empty<string>();
        internal IEnumerable<Joint> OtherJoints => variables.Where(i => i != driver).Select(i => joints[i]);
        internal double Position(string id) => accepted[Array.FindIndex(joints, joint => joint.id == id)];

        internal JointKinematics(Joint[] joints, int bodyCount, int root, int driver) {
            this.joints = joints;
            this.root = root;
            this.driver = driver;
            poses = new Pose[bodyCount];
            accepted = new double[joints.Length];
            var visit = new Queue<int>();
            var reached = new HashSet<int> { root };
            var edges = new List<(int joint, int from, int to, bool reverse)>();
            var neighbors = Enumerable.Range(0, joints.Length).SelectMany(i => new[] {
                (body: joints[i].parent, joint: i), (body: joints[i].child, joint: i)
            }).ToLookup(edge => edge.body, edge => edge.joint);
            visit.Enqueue(root);
            while (visit.Count != 0) {
                var from = visit.Dequeue();
                foreach (int i in neighbors[from]) {
                    var joint = joints[i];
                    bool reverse = joint.child == from;
                    int to = reverse ? joint.parent : joint.child;
                    if (!reached.Add(to)) continue;
                    edges.Add((i, from, to, reverse));
                    visit.Enqueue(to);
                }
            }
            tree = edges.ToArray();
            var used = tree.Select(edge => edge.joint).ToHashSet();
            loops = Enumerable.Range(0, joints.Length).Where(i => !used.Contains(i)).ToArray();
            variables = Enumerable.Range(0, joints.Length).Where(i => joints[i].kind != MechanismJointKind.Fixed).ToArray();
        }

        internal double MinimumInput => joints[driver].minimum;
        internal double MaximumInput => joints[driver].maximum;
        internal Pose Motion(int node) => poses[node];
        internal void Accept() {
            accepted = pending;
            FreeJoints = pendingFree;
        }

        internal void Reset() {
            Array.Clear(accepted, 0, accepted.Length);
            pending = null;
            FreeJoints = Array.Empty<string>();
        }

        internal bool Evaluate(double target, IEnumerable<(string id, double position)> inputs, out string conflict) {
            var prescribed = new Dictionary<int, double> { [driver] = target };
            foreach (var (id, position) in inputs) {
                int index = Array.FindIndex(joints, joint => joint.id == id);
                if (index >= 0 && index != driver) prescribed[index] = position;
            }
            foreach (var (index, position) in prescribed) {
                var joint = joints[index];
                if (double.IsFinite(position) && position >= joint.minimum - 1e-6 && position <= joint.maximum + 1e-6) continue;
                conflict = joint.label + " reached its travel limit.";
                return false;
            }
            free = variables.Where(index => !prescribed.ContainsKey(index)).ToArray();
            conflict = null;
            pending = (double[])accepted.Clone();
            if (loops.Length == 0) {
                foreach (var (index, position) in prescribed) pending[index] = position;
                Place(pending);
                pendingFree = free.Select(index => joints[index].id).ToArray();
                return true;
            }
            double steps = Math.Max(1, Math.Ceiling(prescribed.Max(entry => Math.Abs(entry.Value - accepted[entry.Key])) / Step));
            if (steps > 8192) {
                conflict = "Scrub this linkage in smaller steps.";
                return false;
            }
            for (int i = 1; i <= (int)steps; i++) {
                foreach (var (index, position) in prescribed)
                    pending[index] = accepted[index] + (position - accepted[index]) * (i / steps);
                if (CloseLoop(pending)) continue;
                conflict = prescribed.Count > 1 ? "The prescribed joint positions do not close the linkage." :
                    "The linkage cannot close at this position. A joint reached its limit or the mechanism cannot pass through this configuration.";
                return false;
            }
            pendingFree = FindFreeJoints();
            Place(pending);
            return true;
        }

        private string[] FindFreeJoints() {
            var basis = new List<double[]>();
            var available = new List<string>();
            var columns = Jacobian(pending);
            for (int index = 0; index < free.Length; index++) {
                var column = columns[index];
                double scale = Math.Sqrt(Dot(column, column));
                foreach (var vector in basis) {
                    double component = Dot(vector, column);
                    for (int r = 0; r < column.Length; r++) column[r] -= component * vector[r];
                }
                double remaining = Math.Sqrt(Dot(column, column));
                if (remaining <= .001 * Math.Max(1, scale)) available.Add(joints[free[index]].id);
                else {
                    for (int r = 0; r < column.Length; r++) column[r] /= remaining;
                    basis.Add(column);
                }
            }
            return available.ToArray();
        }

        private void Place(double[] position) {
            poses[root] = Identity;
            foreach (var (index, from, to, reverse) in tree) {
                var joint = joints[index];
                poses[to] = Compose(poses[from], Offset(joint, reverse ? -position[index] : position[index]));
            }
        }

        private double[] Residual(double[] position) {
            Place(position);
            var residual = new double[loops.Length * 6];
            for (int i = 0; i < loops.Length; i++) {
                int index = loops[i];
                var joint = joints[index];
                Pose expected = Compose(poses[joint.parent], Offset(joint, position[index]));
                Pose actual = poses[joint.child];
                var delta = Point(actual, joint.center) - Point(expected, joint.center);
                var rotation = actual.rotation * Quaternion.Inverse(expected.rotation);
                float sign = rotation.w < 0 ? -2 : 2;
                residual[i * 6] = delta.x;
                residual[i * 6 + 1] = delta.y;
                residual[i * 6 + 2] = delta.z;
                residual[i * 6 + 3] = sign * rotation.x;
                residual[i * 6 + 4] = sign * rotation.y;
                residual[i * 6 + 5] = sign * rotation.z;
            }
            return residual;
        }

        private bool CloseLoop(double[] position) {
            double[] residual = Residual(position);
            for (int iteration = 0; iteration < 30; iteration++) {
                if (Closed(residual)) return true;
                var columns = Jacobian(position);
                var normal = new double[free.Length, free.Length];
                var change = new double[free.Length];
                for (int i = 0; i < free.Length; i++) {
                    change[i] = -Dot(columns[i], residual);
                    for (int j = 0; j <= i; j++) normal[i, j] = normal[j, i] = Dot(columns[i], columns[j]);
                    normal[i, i] += 1e-5;
                }
                SolvePositiveDefinite(normal, change);
                double cost = Dot(residual, residual);
                var candidate = (double[])position.Clone();
                bool improved = false;
                for (double step = 1; step >= 1.0 / 128; step /= 2) {
                    for (int i = 0; i < free.Length; i++) {
                        int index = free[i];
                        var joint = joints[index];
                        candidate[index] = Math.Clamp(position[index] + step * change[i], joint.minimum, joint.maximum);
                    }
                    var next = Residual(candidate);
                    if (Dot(next, next) >= cost) continue;
                    Array.Copy(candidate, position, position.Length);
                    residual = next;
                    improved = true;
                    break;
                }
                if (!improved) break;
            }
            return Closed(residual);
        }

        private double[][] Jacobian(double[] position) {
            var columns = new double[free.Length][];
            for (int i = 0; i < free.Length; i++) {
                int index = free[i];
                double current = position[index];
                position[index] = current + Difference;
                var plus = Residual(position);
                position[index] = current - Difference;
                var minus = Residual(position);
                position[index] = current;
                for (int j = 0; j < plus.Length; j++) plus[j] = (plus[j] - minus[j]) / (2 * Difference);
                columns[i] = plus;
            }
            return columns;
        }

        private static bool Closed(double[] residual) {
            for (int i = 0; i < residual.Length; i += 3)
                if (residual[i] * residual[i] + residual[i + 1] * residual[i + 1] + residual[i + 2] * residual[i + 2] >
                    PositionTolerance * PositionTolerance) return false;
            return true;
        }

        private static double Dot(double[] a, double[] b) {
            double value = 0;
            for (int i = 0; i < a.Length; i++) value += a[i] * b[i];
            return value;
        }

        // Cholesky factorization of the damped normal equations, in place.
        private static void SolvePositiveDefinite(double[,] matrix, double[] value) {
            int size = value.Length;
            for (int row = 0; row < size; row++) {
                for (int col = 0; col <= row; col++) {
                    double entry = matrix[row, col];
                    for (int i = 0; i < col; i++) entry -= matrix[row, i] * matrix[col, i];
                    matrix[row, col] = row == col ? Math.Sqrt(entry) : entry / matrix[col, col];
                }
                for (int col = 0; col < row; col++) value[row] -= matrix[row, col] * value[col];
                value[row] /= matrix[row, row];
            }
            for (int row = size - 1; row >= 0; row--) {
                for (int col = row + 1; col < size; col++) value[row] -= matrix[col, row] * value[col];
                value[row] /= matrix[row, row];
            }
        }

        private static Pose Offset(Joint joint, double value) {
            if (joint.kind == MechanismJointKind.Fixed) return Identity;
            if (joint.kind == MechanismJointKind.Slider) return new Pose((float)value * joint.axis, Quaternion.identity);
            var rotation = Quaternion.AngleAxis((float)((value % (2 * Math.PI)) * Mathf.Rad2Deg), joint.axis);
            return new Pose(joint.center - rotation * joint.center, rotation);
        }

        private static Vector3 Point(Pose pose, Vector3 point) => pose.position + pose.rotation * point;
        private static Pose Compose(Pose outer, Pose inner) => new(Point(outer, inner.position), outer.rotation * inner.rotation);
    }
}
