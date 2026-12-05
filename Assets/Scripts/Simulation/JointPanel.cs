using System;
using System.Globalization;
using System.Linq;
using Protobot.Builds;
using UnityEngine;
using UnityEngine.UI;
using static Protobot.Simulation.SimulationPanel;

namespace Protobot.Simulation {
    internal sealed class JointPanel {
        private readonly SimulationTool tool;
        private readonly RectTransform panel;
        private readonly Text kindLabel, axisLabel, frameLabel, partLabel, selectedLabel, feedback, limitsLabel;
        private readonly Button apply, drive, remove, next, pickOther;
        private readonly InputField minimum, maximum;
        private MechanismJointKind kind;
        private SavedObject frame, part, other;
        private Pose framePick, partPick;
        private string message;
        private int axis = 2, index;
        private bool world, pickingFrame, pickingOther;

        internal JointPanel(SimulationTool tool, RectTransform parent) {
            this.tool = tool;
            panel = Rect("Joints", parent, Vector2.up, Vector2.up, new Vector2(0, -66), new Vector2(730, 174));
            kindLabel = Button(panel, "Joint Type", "", 14, 0, 112, CycleKind).GetComponentInChildren<Text>();
            axisLabel = Button(panel, "Joint Axis", "", 132, 0, 76, () => { axis = (axis + 1) % 3; Refresh(); }).GetComponentInChildren<Text>();
            Button(panel, "Pick Frame", "Pick frame", 214, 0, 100, () => { pickingFrame = true; pickingOther = false; message = null; Refresh(); });
            Button(panel, "World Frame", "World frame", 320, 0, 100, () => {
                world = true; frame = null; pickingFrame = pickingOther = false; message = null; Refresh();
            });
            Button(panel, "Pick Moving Part", "Pick moving part", 426, 0, 124, () => { pickingFrame = pickingOther = false; message = null; Refresh(); });
            apply = Button(panel, "Add Joint", "Add joint", 558, 0, 110, Add);
            frameLabel = Label(panel, "Parent", "", 13, new Vector2(14, -32), new Vector2(330, 24), false);
            partLabel = Label(panel, "Child", "", 13, new Vector2(330, -32), new Vector2(370, 24), false);
            limitsLabel = Label(panel, "Limits", "", 13, new Vector2(14, -62), new Vector2(240, 26), false);
            minimum = Limit("Minimum", 248);
            maximum = Limit("Maximum", 366);
            pickOther = Button(panel, "Pick Second Output", "Pick second output", 14, -62, 154, () => {
                pickingFrame = false;
                pickingOther = true;
                message = null;
                Refresh();
            });
            selectedLabel = Label(panel, "Existing Joint", "", 13, new Vector2(14, -96), new Vector2(359, 24), false);
            next = Button(panel, "Next Joint", "Next", 378, -96, 64, () => { index++; Refresh(); });
            drive = Button(panel, "Drive Joint", "Drive", 448, -96, 84, Drive);
            remove = Button(panel, "Remove Joint", "Remove", 538, -96, 94, Remove);
            feedback = Label(panel, "Joint Feedback", "", 13, new Vector2(14, -131), new Vector2(700, 24), false);
            SetVisible(false);
        }

        internal bool Visible => panel.gameObject.activeSelf;

        internal void SetVisible(bool visible, SavedObject selected = null) {
            panel.gameObject.SetActive(visible);
            if (!visible) {
                frame = part = other = null;
                message = null;
                return;
            }
            kind = MechanismJointKind.Hinge;
            world = false;
            axis = 2;
            frame = null;
            part = selected;
            partPick = part == null ? default : new Pose(part.transform.position, part.transform.rotation);
            pickingFrame = true;
            pickingOther = false;
            index = 0;
            minimum.SetTextWithoutNotify("");
            maximum.SetTextWithoutNotify("");
            Refresh();
        }

        internal void Resize(float width) => panel.localScale = Vector3.one * Mathf.Min(1, width / 730);

        internal void Pick(RaycastHit hit) {
            var body = hit.collider == null ? null : hit.collider.GetComponentInParent<SavedObject>();
            if (body == null) return;
            var pose = hit.collider.TryGetComponent<HoleCollider>(out var hole)
                ? new Pose(hole.transform.position, hole.transform.rotation)
                : new Pose(hit.point, body.transform.rotation);
            if (pickingFrame) {
                frame = body;
                framePick = pose;
                world = false;
                pickingFrame = false;
            }
            else if (pickingOther) { other = body; pickingOther = false; }
            else {
                part = body;
                partPick = pose;
                index = 0;
            }
            message = null;
            Refresh();
        }

        private InputField Limit(string name, int x) {
            var rect = Rect(name, panel, Vector2.up, Vector2.up, new Vector2(x, -62), new Vector2(108, 26));
            var input = rect.gameObject.AddComponent<InputField>();
            input.targetGraphic = Background(rect, new Color(.15f, .19f, .24f));
            input.textComponent = Label(rect, "Value", "", 13, new Vector2(6, 0), new Vector2(96, 26), false);
            input.placeholder = Label(rect, "Placeholder", name, 13, new Vector2(6, 0), new Vector2(96, 26), false);
            input.contentType = InputField.ContentType.DecimalNumber;
            return input;
        }

        private void CycleKind() {
            kind = (MechanismJointKind)(((int)kind + 1) % 5);
            if (kind == MechanismJointKind.Fixed) {
                frame = null;
                world = true;
                pickingFrame = false;
            }
            message = null;
            Refresh();
        }

        private MechanismJointData[] Existing() => MechanismJoints.ForPart(part).ToArray();

        private void Refresh() {
            var existing = Existing();
            index = existing.Length == 0 ? 0 : index % existing.Length;
            kindLabel.text = kind == MechanismJointKind.Fixed ? "Fixed" : kind.ToString();
            axisLabel.text = "Axis " + "XYZ"[axis];
            frameLabel.text = "Frame  " + (world ? "World" : frame != null ? MechanismSimulation.PartLabel(frame.gameObject) : "—");
            partLabel.text = "Moving part  " + (part != null ? MechanismSimulation.PartLabel(part.gameObject) : "—");
            bool differential = kind == MechanismJointKind.Differential;
            pickOther.gameObject.SetActive(differential);
            bool movable = kind is MechanismJointKind.Hinge or MechanismJointKind.Slider;
            limitsLabel.text = movable ? $"Travel limits ({(kind == MechanismJointKind.Hinge ? "degrees" : "inches")}, optional)" : "";
            minimum.gameObject.SetActive(movable);
            maximum.gameObject.SetActive(movable);
            apply.interactable = part != null && (world ? kind is not (MechanismJointKind.Clutch or MechanismJointKind.Differential) :
                frame != null && frame != part) && (!differential || other != null && other != part && other != frame);
            selectedLabel.text = existing.Length == 0 ? "No joints on this moving part" :
                $"Joint {index + 1} of {existing.Length}  ·  {existing[index].kind}" +
                (existing[index].limited ? $"  [{existing[index].minimum:g}, {existing[index].maximum:g}]" : "");
            next.interactable = existing.Length > 1;
            drive.interactable = existing.Length > 0 && existing[index].CanDrive;
            remove.interactable = existing.Length > 0;
            feedback.text = message ?? (differential
                ? (pickingOther ? "Pick the second side shaft." :
                    "Frame is the carrier. The moving part is the first side shaft. Second shaft  " +
                    (other == null ? "—" : MechanismSimulation.PartLabel(other.gameObject)))
                : pickingFrame ? "Pick a frame or bore in the viewport, or choose World frame." :
                "Pick the moving part. A bore pick uses its center and axis.");
        }

        private void Add() {
            if (part == null || !world && (frame == null || frame == part)) return;
            float min = 0, max = 0;
            bool limited = kind is (MechanismJointKind.Hinge or MechanismJointKind.Slider) && (minimum.text.Length > 0 || maximum.text.Length > 0);
            if (limited && (!float.TryParse(minimum.text, NumberStyles.Float, CultureInfo.InvariantCulture, out min) ||
                !float.TryParse(maximum.text, NumberStyles.Float, CultureInfo.InvariantCulture, out max) || min > 0 || max < 0 ||
                kind == MechanismJointKind.Hinge && (min <= -180 || max >= 180))) {
                message = "Enter two limits containing zero. Hinge limits must lie between −180° and 180°.";
                Refresh();
                return;
            }
            var pose = world ? partPick : framePick;
            pose.rotation *= axis switch {
                0 => Quaternion.Euler(0, 90, 0),
                1 => Quaternion.Euler(-90, 0, 0),
                _ => Quaternion.identity
            };
            var joint = kind == MechanismJointKind.Differential
                ? MechanismJointData.Differential(frame, part, other, pose)
                : MechanismJointData.At(kind, world ? null : frame, part, pose, limited, min, max);
            bool added = MechanismJoints.Add(joint);
            if (added) index = Existing().Length - 1;
                        message = added ? CollaborationSession.IsShared ? "Private joint added. Set pose shares the resulting poses." : "Joint added." :
                "The joint could not be added.";
            Refresh();
        }

        private void Drive() {
            var choices = Existing();
            if (choices.Length == 0) return;
            var body = part.gameObject;
            string id = choices[index].id;
            tool.ToggleJoints();
            tool.Begin(body, id);
        }

        private void Remove() {
            var choices = Existing();
            if (choices.Length == 0) return;
            MechanismJoints.Remove(choices[index].id);
            message = "Joint removed.";
            Refresh();
        }
    }
}
