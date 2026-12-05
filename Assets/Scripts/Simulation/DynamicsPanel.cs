using System;
using System.Globalization;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;
using static Protobot.Simulation.SimulationPanel;

namespace Protobot.Simulation {
    internal sealed class DynamicsPanel {
        private readonly SimulationTool tool;
        private readonly RectTransform panel, parameters, run;
        private readonly Text feedback, result, timing, summary, assumptions, bodyLabel, playLabel, rateLabel, copyLabel, interferenceLabel, setupDirectionLabel, runDirectionLabel;
        private readonly Button apply, setPose, cartridge, copy, setupDirection, runDirection;
        private readonly RectTransform progress;
        private readonly InputField stall, rpm, drive, defaultMass, gravity, dry, viscous, external, wormFriction, duration;
        private readonly InputField mass, inertiaX, inertiaY, inertiaZ;
        private int bodyIndex;
        private bool checkInterference = true;
        private readonly int[] cartridges = { 100, 200, 600 };
        private int cartridgeIndex = 1;
        private MechanismSimulation defaultsFor;

        internal DynamicsPanel(SimulationTool tool, RectTransform parent) {
            this.tool = tool;
            panel = Rect("Dynamics", parent, Vector2.up, Vector2.up, new Vector2(0, -65), new Vector2(730, 354));
            parameters = Rect("Dynamics Parameters", panel, Vector2.up, Vector2.up, Vector2.zero, new Vector2(730, 354));
            stall = Number(parameters, "Stall torque (N·m)", 14, 0, "");
            rpm = Number(parameters, "No-load speed (rpm)", 190, 0, "");
            drive = Number(parameters, "Command (−1 to 1)", 366, 0, "1", 65);
            setupDirection = Button(parameters, "Dynamics Setup Direction", "Forward", 437, -21, 86, ReverseSetup);
            setupDirectionLabel = setupDirection.GetComponentInChildren<Text>();
            drive.onValueChanged.AddListener(_ => RefreshSetupDirection());
            defaultMass = Number(parameters, "Fallback mass per part (kg)", 542, 0, "");
            gravity = Number(parameters, "Gravity Y (m/s²)", 14, -55, "-9.80665");
            dry = Number(parameters, "Dry friction (N·m)", 190, -55, "0");
            viscous = Number(parameters, "Viscous friction (N·m·s/rad)", 366, -55, "0");
            external = Number(parameters, "Applied torque (N·m)", 542, -55, "0");
            wormFriction = Number(parameters, "Worm friction coefficient", 14, -110, "0");
            bodyLabel = Label(parameters, "Mass Override Part", "", 13, new Vector2(190, -115), new Vector2(340, 28), false);
            Button(parameters, "Next Mass Override Part", "Next part", 596, -115, 104, NextBody);
            mass = Number(parameters, "Part mass (kg)", 14, -168, "");
            inertiaX = Number(parameters, "Inertia X (kg·m²)", 190, -168, "");
            inertiaY = Number(parameters, "Inertia Y (kg·m²)", 366, -168, "");
            inertiaZ = Number(parameters, "Inertia Z (kg·m²)", 542, -168, "");
            cartridge = Button(parameters, "VEX Motor Cartridge", "", 166, -226, 212, CycleCartridge);
            apply = Button(parameters, "Set Part Mass", "Set part mass", 14, -226, 144, ApplyMass);
            duration = Number(parameters, "Run duration (s)", 387, -213, "5");
            Button(parameters, "Start Dynamics", "Start dynamics", 548, -226, 152, Start);
            feedback = Label(parameters, "Missing Inputs", "", 13, new Vector2(14, -267), new Vector2(686, 46), false);
            feedback.horizontalOverflow = HorizontalWrapMode.Wrap;
            interferenceLabel = Button(parameters, "Dynamics Body Interference", "", 14, -316, 184, () => {
                checkInterference = !checkInterference;
                Refresh();
            }).GetComponentInChildren<Text>();

            run = Rect("Dynamics Playback", panel, Vector2.up, Vector2.up, Vector2.zero, new Vector2(730, 228));
            playLabel = Button(run, "Play Dynamics", "Play", 14, 0, 78, tool.TogglePlayback).GetComponentInChildren<Text>();
            runDirection = Button(run, "Dynamics Direction", "Forward", 100, 0, 88, tool.TogglePlaybackDirection);
            runDirectionLabel = runDirection.GetComponentInChildren<Text>();
            Button(run, "Reset Dynamics", "Reset", 196, 0, 72, tool.ResetMotion);
            Button(run, "Cancel Dynamics", "Cancel", 276, 0, 78, tool.Cancel);
            setPose = Button(run, "Set Dynamics Pose", "Set pose", 362, 0, 90, tool.Commit);
            rateLabel = Button(run, "Dynamics Playback Speed", "", 460, 0, 116, tool.CycleDynamicsRate).GetComponentInChildren<Text>();
            copy = Button(run, "Copy Dynamics Summary", "Copy summary", 584, 0, 132, CopySummary);
            copyLabel = copy.GetComponentInChildren<Text>();

            result = Label(run, "Dynamics State", "", 14, new Vector2(14, -37), new Vector2(692, 39), false);
            result.horizontalOverflow = HorizontalWrapMode.Wrap;
            timing = Label(run, "Dynamics Time", "", 13, new Vector2(14, -76), new Vector2(692, 22), false);
            var bar = Rect("Run Progress", run, Vector2.up, Vector2.up, new Vector2(14, -101), new Vector2(692, 5));
            Background(bar, new Color(.23f, .27f, .32f)).raycastTarget = false;
            progress = Rect("Elapsed", bar, Vector2.up, Vector2.up, Vector2.zero, new Vector2(0, 5));
            Background(progress, new Color(.18f, .67f, 1)).raycastTarget = false;
            summary = Label(run, "Dynamics Summary", "", 13, new Vector2(14, -115), new Vector2(692, 60), false);
            assumptions = Label(run, "Dynamics Assumptions", "", 12, new Vector2(14, -178), new Vector2(692, 40), false);
            assumptions.horizontalOverflow = HorizontalWrapMode.Wrap;
            Open(false);
        }

        internal bool Visible => panel.gameObject.activeSelf;
        internal bool Running => tool.Current?.IsDynamics == true;

        internal void Open(bool show) {
            panel.gameObject.SetActive(show);
            if (!show) { if (tool.Current == null) defaultsFor = null; return; }
            bodyIndex = 0;
            if (tool.Current != defaultsFor) {
                defaultsFor = tool.Current;
                cartridgeIndex = 1;
                checkInterference = true;
                drive.SetTextWithoutNotify("1");
                stall.SetTextWithoutNotify("");
                rpm.SetTextWithoutNotify("");
                LoadMotor();
            }
            ReadBody();
            Refresh();
        }

        internal void Resize(float width) => panel.localScale = Vector3.one * Mathf.Min(1, width / 730);

        internal void Refresh() {
            if (!Visible || tool.Current == null) return;
            var model = tool.Current;
            parameters.gameObject.SetActive(!Running);
            run.gameObject.SetActive(Running);
            cartridge.gameObject.SetActive(model.HasDynamicsCartridge);
            cartridge.GetComponentInChildren<Text>().text = $"VEX cartridge · {cartridges[cartridgeIndex]} rpm";
            interferenceLabel.text = checkInterference ? "Body interference on" : "Body interference off";
            apply.interactable = CurrentBody != null;
            if (!Running) RefreshSetupDirection();
            RefreshDisplay();
        }

        internal void RefreshDisplay() {
            if (!Visible || !Running) return;
            var model = tool.Current;
            double elapsed = model.DynamicsElapsed;
            setPose.interactable = tool.CanSetPose;
            copy.interactable = elapsed > 0;
            playLabel.text = tool.IsPlaying ? "Pause" : elapsed >= tool.DynamicsRunDuration - 1e-8 ? "Run again" :
                elapsed > 0 ? "Resume" : "Play";
            runDirection.interactable = model.CanReverseDynamics;
            runDirectionLabel.text = DirectionLabel(model.DynamicsCommand);
            rateLabel.text = $"Playback {tool.DynamicsPlaybackRate:0.##}×";
            if (tool.IsPlaying) copyLabel.text = "Copy summary";
            result.text = model.DynamicsStatus;
            timing.text = $"{elapsed:0.00} / {tool.DynamicsRunDuration:0.##} s simulated" +
                (model.DynamicsBehind ? "  ·  Solving slower than playback speed" : "");
            progress.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, 692 * Mathf.Clamp01((float)(elapsed / tool.DynamicsRunDuration)));
            summary.text = Statistics(model, tool.IsPlaying ? "Now" : "Final");
            assumptions.text = model.DynamicsAssumptions;
        }

        private static string Statistics(MechanismSimulation model, string latest) =>
            $"Shaft speed (rpm)   {latest} {model.DynamicsSpeedRpm:0.##}    Peak {model.DynamicsPeakRpm:0.##}    Mean |speed| {model.DynamicsMeanRpm:0.##}\n" +
            $"Motor torque (N·m)   {latest} {model.DynamicsMotorTorque:0.###}    Peak {model.DynamicsPeakTorque:0.###}    Mean |torque| {model.DynamicsMeanTorque:0.###}\n" +
            $"Net shaft rotation   {model.DynamicsNetDegrees / 360:0.###} turns";

        private void CopySummary() {
            var model = tool.Current;
            if (model == null || model.DynamicsElapsed <= 0) return;
            GUIUtility.systemCopyBuffer = $"Dynamics · {MechanismSimulation.PartLabel(model.Driver)}\n" +
                $"{model.DynamicsStatus}\n{model.DynamicsElapsed:0.###} s simulated\n{Statistics(model, tool.IsPlaying ? "Now" : "Final")}\n{model.DynamicsAssumptions}";
            copyLabel.text = "Copied";
        }

        private GameObject CurrentBody => tool.Current?.tracks.ElementAtOrDefault(bodyIndex)?.body;

        private void NextBody() {
            var count = tool.Current?.tracks.Count ?? 0;
            if (count == 0) return;
            bodyIndex = (bodyIndex + 1) % count;
            ReadBody();
            Refresh();
        }

        private void LoadMotor() {
            if (tool.Current == null || !tool.Current.TryDynamicsMotor(cartridges[cartridgeIndex], out double speed,
                out double torque, out double sign)) return;
            Put(stall, torque);
            Put(rpm, speed);
            Put(drive, sign);
        }

        private void CycleCartridge() {
            int index = (cartridgeIndex + 1) % cartridges.Length;
            var previousCommand = drive.text;
            cartridgeIndex = index;
            LoadMotor();
            drive.SetTextWithoutNotify(previousCommand);
            ReadBody();
            Refresh();
        }

        private void ReadBody() {
            var body = CurrentBody;
            bodyLabel.text = body == null ? "No parts in this preview" : $"Mass and inertia for {MechanismSimulation.PartLabel(body)}";
            if (tool.Current != null && tool.Current.TryDynamicsBody(body, 0, out var data, out string source)) {
                Put(mass, data.MassKg);
                Put(inertiaX, data.PrincipalInertia.x);
                Put(inertiaY, data.PrincipalInertia.y);
                Put(inertiaZ, data.PrincipalInertia.z);
                feedback.text = source == "Manual override" ? source : source + " · box inertia estimate";
            }
            else {
                foreach (var field in new[] { mass, inertiaX, inertiaY, inertiaZ }) field.SetTextWithoutNotify("");
                feedback.text = "Enter mass and inertia for this part or supply a fallback mass.";
            }
            if (string.IsNullOrWhiteSpace(stall.text)) feedback.text += " Enter a motor curve, or zero torque and rpm for an unpowered input.";
            else if (tool.Current?.HasDynamicsCartridge == true && cartridges[cartridgeIndex] != 100)
                feedback.text += " Cartridge torque scaled from the VEX 100 rpm specification.";
        }

        private static void Put(InputField field, double value) =>
            field.SetTextWithoutNotify(value.ToString("G7", CultureInfo.InvariantCulture));

        private void ReverseSetup() {
            if (!Read(drive, out double command) || Math.Abs(command) > 1) return;
            Put(drive, -command);
            RefreshSetupDirection();
        }

        private void RefreshSetupDirection() {
            bool valid = Read(drive, out double command) && Math.Abs(command) <= 1;
            setupDirection.interactable = valid && command != 0;
            setupDirectionLabel.text = DirectionLabel(valid ? command : 0);
        }

        private static string DirectionLabel(double command) => command < 0 ? "Reverse" : command > 0 ? "Forward" : "Motor off";

        private void ApplyMass() {
            if (!Read(mass, out double kg) || !Read(inertiaX, out double x) || !Read(inertiaY, out double y) || !Read(inertiaZ, out double z)) {
                feedback.text = "Enter a positive mass and three positive principal inertias.";
                return;
            }
            var center = tool.Current.TryDynamicsBody(CurrentBody, 0, out var estimate, out _) ? estimate.CenterOfMassInches : Vector3.zero;
            if (!tool.Current.SetBodyDynamics(CurrentBody, new DynamicsBodyProperties(kg, center, new Vector3((float)x, (float)y, (float)z)))) {
                feedback.text = "Enter a positive mass and three positive principal inertias.";
                return;
            }
            feedback.text = "Manual override saved for this preview.";
        }

        private void Start() {
            var fields = new[] { stall, rpm, drive, defaultMass, dry, viscous, external, wormFriction, gravity };
            var values = new double[fields.Length];
            for (int i = 0; i < fields.Length; i++) {
                if (fields[i] == defaultMass && string.IsNullOrWhiteSpace(fields[i].text)) continue;
                if (Read(fields[i], out values[i])) continue;
                feedback.text = "Enter a value for " + fields[i].name + ".";
                return;
            }
            var settings = new DynamicsSettings(values[0], values[1], values[2], values[3], values[4],
                values[5], values[6], values[7], new Vector3(0, (float)values[8], 0));
            if (!Read(duration, out double seconds) || seconds < .1 || seconds > 120) {
                feedback.text = "Enter a run duration from 0.1 to 120 seconds.";
                return;
            }
            copyLabel.text = "Copy summary";
            if (!tool.BeginDynamics(settings, seconds, checkInterference)) feedback.text = tool.Current.DynamicsStatus;
            Refresh();
        }

        private static bool Read(InputField input, out double result) =>
            double.TryParse(input.text, NumberStyles.Float, CultureInfo.InvariantCulture, out result) && double.IsFinite(result);

        private static InputField Number(Transform parent, string name, int x, int y, string initial, int width = 157) {
            Label(parent, name + " label", name, 12, new Vector2(x, y), new Vector2(170, 21), false);
            var rect = Rect(name, parent, Vector2.up, Vector2.up, new Vector2(x, y - 21), new Vector2(width, 28));
            var input = rect.gameObject.AddComponent<InputField>();
            input.targetGraphic = Background(rect, new Color(.15f, .19f, .24f));
            input.textComponent = Label(rect, "Value", "", 13, new Vector2(8, 0), new Vector2(width - 16, 28), false);
            input.contentType = InputField.ContentType.Standard;
            input.characterLimit = 32;
            input.SetTextWithoutNotify(initial);
            return input;
        }
    }
}
