using System;
using System.Globalization;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;
using static Protobot.Simulation.SimulationPanel;

namespace Protobot.Simulation {
    internal sealed class SimulationInputPanel {
        private readonly SimulationTool tool;
        private readonly RectTransform panel;
        private readonly Text label, feedback, primaryLabel;
        private readonly Button previous, next, free, hold, drive, apply;
        private readonly InputField target, primary;
        private readonly Dictionary<string, (MechanismInputMode mode, double position)> draft = new();
        private int index;

        internal SimulationInputPanel(SimulationTool tool, RectTransform parent) {
            this.tool = tool;
            panel = Rect("Input Positions", parent, Vector2.up, Vector2.up, new Vector2(0, -66), new Vector2(730, 149));
            label = Label(panel, "Selected Input", "", 14, new Vector2(14, 0), new Vector2(480, 28), false);
            previous = Button(panel, "Previous Input", "Previous", 506, 0, 94, () => Move(-1));
            next = Button(panel, "Next Input", "Next", 606, 0, 100, () => Move(1));
            free = Button(panel, "Free Input", "Free", 14, -35, 82, () => Set(MechanismInputMode.Free));
            hold = Button(panel, "Hold Input", "Hold here", 102, -35, 104, () => Set(MechanismInputMode.Held));
            target = Number("Input Target", 228, -35, 124);
            drive = Button(panel, "Drive Input", "Set position", 358, -35, 112, () => Set(MechanismInputMode.Driven));
            apply = Button(panel, "Apply Inputs", "Apply positions", 564, -35, 142, Apply);
            primaryLabel = Label(panel, "Primary label", "", 13, new Vector2(14, -67), new Vector2(202, 26), false);
            primary = Number("Primary Target", 228, -67, 124);
            feedback = Label(panel, "Mobility", "", 13, new Vector2(14, -97), new Vector2(692, 44), false);
            feedback.horizontalOverflow = HorizontalWrapMode.Wrap;
            Open(false);
        }

        internal bool Visible => panel.gameObject.activeSelf;

        internal void Open(bool visible) {
            panel.gameObject.SetActive(visible);
            draft.Clear();
            if (!visible) return;
            primary.SetTextWithoutNotify("");
            index = 0;
            Refresh(true);
        }

        private InputField Number(string name, int x, int y, int width) {
            var rect = Rect(name, panel, Vector2.up, Vector2.up, new Vector2(x, y), new Vector2(width, 28));
            var input = rect.gameObject.AddComponent<InputField>();
            input.targetGraphic = Background(rect, new Color(.15f, .19f, .24f));
            input.textComponent = Label(rect, "Value", "", 13, new Vector2(8, 0), new Vector2(width - 16, 28), false);
            input.contentType = InputField.ContentType.DecimalNumber;
            return input;
        }

        private MechanismSimulation.InputControl Current => tool.Current is { } model && index < model.Inputs.Count ?
            model.Inputs[index] : null;

        private void Move(int delta) {
            int count = tool.Current.Inputs.Count;
            index = (index + delta + count) % count;
            Refresh(true);
        }

        internal void Resize(float width) => panel.localScale = Vector3.one * Mathf.Min(1, width / 730);

        internal void Refresh(bool updateValue = false) {
            if (!Visible) return;
            var input = Current;
            previous.interactable = next.interactable = tool.Current?.Inputs.Count > 1;
            free.interactable = hold.interactable = drive.interactable = target.interactable = input != null;
            label.text = input == null ? "No additional joints in this mechanism" :
                $"{index + 1}/{tool.Current.Inputs.Count}   {input.Label}  ·  {input.Mode}  ·  {input.Position:0.###} {(input.Linear ? "in" : "°")}";
            primaryLabel.text = tool.Current?.DriverRotates == true ? "Primary target (°), optional" : "Primary target (in), optional";
            apply.interactable = draft.Count > 0;
            if (input != null) {
                bool changed = draft.TryGetValue(input.Id, out var requested);
                if (changed) label.text += "  ·  pending " + requested.mode.ToString().ToLowerInvariant();
                if (updateValue) target.SetTextWithoutNotify((changed ? requested.position : input.Position).ToString("0.####", CultureInfo.InvariantCulture));
            }
            feedback.text = tool.Current?.ConflictStatus ?? (draft.Count == 0
                ? tool.Current?.MobilityStatus ?? "Positions are measured from the accepted pose."
                : $"{draft.Count} pending input {(draft.Count == 1 ? "change" : "changes")}.");
        }

        private void Set(MechanismInputMode mode) {
            var input = Current;
            if (input == null) return;
            double value = 0;
            if (mode == MechanismInputMode.Driven && (!double.TryParse(target.text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
                !double.IsFinite(value) || Math.Abs(value) > 1e6)) {
                feedback.text = "Enter a finite position within ±1,000,000.";
                return;
            }
            draft[input.Id] = (mode, mode == MechanismInputMode.Driven ? value : input.Position);
            Refresh(true);
        }

        private void Apply() {
            double? primaryPosition = null;
            if (!string.IsNullOrWhiteSpace(primary.text)) {
                if (!double.TryParse(primary.text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value)) {
                    feedback.text = "Enter a finite primary position.";
                    return;
                }
                primaryPosition = value;
            }
            if (tool.SetInputs(draft.Select(entry => (entry.Key, entry.Value.mode, entry.Value.position)), primaryPosition)) {
                draft.Clear();
                primary.SetTextWithoutNotify("");
            }
            Refresh(true);
        }
    }
}
