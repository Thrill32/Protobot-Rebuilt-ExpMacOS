using System;
using System.Globalization;
using UnityEngine;
using UnityEngine.UI;
using static Protobot.Simulation.SimulationPanel;

namespace Protobot.Simulation {
    internal sealed class RopeMaterialPanel {
        private readonly SimulationTool tool;
        private readonly RectTransform panel;
        private readonly Text routeLabel, feedback;
        private readonly Button next;
        private readonly InputField slack, stiffness, tension;
        private int route;

        internal RopeMaterialPanel(SimulationTool tool, RectTransform parent) {
            this.tool = tool;
            panel = Rect("Rope Material", parent, Vector2.up, Vector2.up, new Vector2(0, -66), new Vector2(730, 123));
            routeLabel = Label(panel, "Route", "", 14, new Vector2(14, 0), new Vector2(400, 28), false);
            next = Button(panel, "Next Material Route", "Next route", 476, 0, 104, Next);
            Button(panel, "Close Rope Material", "Close", 592, 0, 114, tool.ToggleRopeMaterial);
            slack = Number("Initial slack (in)", 14);
            stiffness = Number("Stiffness (N/in)", 178);
            tension = Number("Tension (N)", 358);
            Button(panel, "Apply Rope Material", "Apply", 592, -61, 114, Apply);
            feedback = Label(panel, "Rope State", "", 13, new Vector2(14, -98), new Vector2(692, 25), false);
            Open(false);
        }

        internal bool Visible => panel.gameObject.activeSelf;

        internal void Open(bool visible) {
            panel.gameObject.SetActive(visible);
            if (!visible) return;
            route = 0;
            Populate();
        }
        internal void Resize(float width) => panel.localScale = Vector3.one * Mathf.Min(1, width / 730);

        internal void Refresh() {
            if (!Visible || tool.Current == null) return;
            var model = tool.Current;
            routeLabel.text = model.MaterialRopeLabel(route);
            next.interactable = model.MaterialRopeCount > 1;
            feedback.text = model.ConflictStatus ?? (model.RopeSlack(route) > .00015 ?
                $"Slack  {model.RopeSlack(route):0.###} in  ·  zero tension" :
                $"Taut  ·  extension  {model.RopeExtension(route):0.###} in");
        }

        private void Next() {
            route = (route + 1) % tool.Current.MaterialRopeCount;
            Populate();
        }

        private void Populate() {
            var material = tool.Current.GetRopeMaterial(route);
            slack.SetTextWithoutNotify(material.SlackAtStart.ToString("G", CultureInfo.InvariantCulture));
            stiffness.SetTextWithoutNotify(material.Stiffness.ToString("G", CultureInfo.InvariantCulture));
            tension.SetTextWithoutNotify(material.AppliedTension.ToString("G", CultureInfo.InvariantCulture));
            Refresh();
        }

        private InputField Number(string name, int x) {
            Label(panel, name + " label", name, 13, new Vector2(x, -32), new Vector2(160, 26), false);
            var rect = Rect(name, panel, Vector2.up, Vector2.up, new Vector2(x, -61), new Vector2(132, 28));
            var input = rect.gameObject.AddComponent<InputField>();
            input.targetGraphic = Background(rect, new Color(.15f, .19f, .24f));
            input.textComponent = Label(rect, "Value", "", 13, new Vector2(8, 0), new Vector2(116, 28), false);
            input.contentType = InputField.ContentType.DecimalNumber;
            return input;
        }

        private void Apply() {
            if (!TryNumber(slack, out double excess) || !TryNumber(stiffness, out double spring) || !TryNumber(tension, out double load)) {
                feedback.text = "Enter numeric values. Use zero stiffness and tension for inextensible rope.";
                return;
            }
            tool.SetRopeMaterial(route, new RopeMaterial(excess, spring, load));
            Refresh();
        }

        private static bool TryNumber(InputField input, out double value) =>
            double.TryParse(input.text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
    }
}
