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
        private readonly Text feedback, result, assumptions, bodyLabel;
        private readonly Button play, apply, setPose, cartridge;
        private readonly InputField stall, rpm, drive, defaultMass, gravity, dry, viscous, external, wormFriction;
        private readonly InputField mass, inertiaX, inertiaY, inertiaZ;
        private int bodyIndex;
        private readonly int[] cartridges = { 100, 200, 600 };
        private int cartridgeIndex = 1;
        private MechanismSimulation defaultsFor;

        internal DynamicsPanel(SimulationTool tool, RectTransform parent) {
            this.tool = tool;
            panel = Rect("Dynamics", parent, Vector2.up, Vector2.up, new Vector2(0, -65), new Vector2(730, 330));
            parameters = Rect("Dynamics Parameters", panel, Vector2.up, Vector2.up, Vector2.zero, new Vector2(730, 302));
            stall = Number(parameters, "Stall torque (N·m)", 14, 0, "");
            rpm = Number(parameters, "No-load speed (rpm)", 190, 0, "");
            drive = Number(parameters, "Command (−1 to 1)", 366, 0, "1");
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
            Button(parameters, "Start Dynamics", "Start dynamics", 548, -226, 152, Start);
            feedback = Label(parameters, "Missing Inputs", "", 13, new Vector2(14, -263), new Vector2(686, 46), false);
            feedback.horizontalOverflow = HorizontalWrapMode.Wrap;

            run = Rect("Dynamics Playback", panel, Vector2.up, Vector2.up, Vector2.zero, new Vector2(730, 140));
            play = Button(run, "Play Dynamics", "Play", 14, 0, 80, tool.TogglePlayback);
            Button(run, "Reset Dynamics", "Reset", 102, 0, 80, tool.ResetMotion);
            setPose = Button(run, "Set Dynamics Pose", "Set pose", 190, 0, 96, tool.Commit);
            Button(run, "Cancel Dynamics", "Cancel", 294, 0, 90, tool.Cancel);
            result = Label(run, "Dynamics State", "", 14, new Vector2(14, -39), new Vector2(686, 35), false);
            result.horizontalOverflow = HorizontalWrapMode.Wrap;
            assumptions = Label(run, "Dynamics Assumptions", "", 13, new Vector2(14, -79), new Vector2(686, 43), false);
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
            apply.interactable = CurrentBody != null;
            setPose.interactable = tool.CanSetPose;
            play.GetComponentInChildren<Text>().text = tool.IsPlaying ? "Pause" : "Play";
            result.text = $"{model.DynamicsStatus}  ·  {model.DynamicsElapsed:0.00} s  ·  {model.DynamicsSpeedRpm:0.##} rpm  ·  {model.DynamicsMotorTorque:0.####} N·m";
            assumptions.text = model.DynamicsAssumptions;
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
            if (!tool.BeginDynamics(settings)) feedback.text = tool.Current.DynamicsStatus;
            Refresh();
        }

        private static bool Read(InputField input, out double result) =>
            double.TryParse(input.text, NumberStyles.Float, CultureInfo.InvariantCulture, out result) && double.IsFinite(result);

        private static InputField Number(Transform parent, string name, int x, int y, string initial) {
            Label(parent, name + " label", name, 12, new Vector2(x, y), new Vector2(170, 21), false);
            var rect = Rect(name, parent, Vector2.up, Vector2.up, new Vector2(x, y - 21), new Vector2(157, 28));
            var input = rect.gameObject.AddComponent<InputField>();
            input.targetGraphic = Background(rect, new Color(.15f, .19f, .24f));
            input.textComponent = Label(rect, "Value", "", 13, new Vector2(8, 0), new Vector2(141, 28), false);
            input.contentType = InputField.ContentType.Standard;
            input.characterLimit = 32;
            input.SetTextWithoutNotify(initial);
            return input;
        }
    }
}
