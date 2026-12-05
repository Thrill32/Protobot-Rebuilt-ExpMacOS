using System;

namespace Protobot.Simulation {
    /// <summary>Quasistatic rope inputs, using Protobot inches and newtons.</summary>
    public readonly struct RopeMaterial {
        public double SlackAtStart { get; }
        public double Stiffness { get; }
        public double AppliedTension { get; }

        public RopeMaterial(double slackAtStart, double stiffness, double appliedTension) {
            SlackAtStart = slackAtStart;
            Stiffness = stiffness;
            AppliedTension = appliedTension;
        }

        internal bool Valid => double.IsFinite(SlackAtStart) && SlackAtStart >= 0 &&
            double.IsFinite(Stiffness) && Stiffness >= 0 && double.IsFinite(AppliedTension) && AppliedTension >= 0 &&
            (Stiffness > 0 || AppliedTension == 0) && Extension <= 96;
        internal double Extension => Stiffness > 0 ? AppliedTension / Stiffness : 0;
    }
}
