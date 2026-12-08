using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Parts_List;
using Protobot;
using Protobot.Builds;
using Protobot.Tools;
using Protobot.UI;
using UnityEngine;

public class PartListOutput : MonoBehaviour {
    [SerializeField] private string partsList;
    private float totalWeight;
    private bool saving;

    public delegate void WeightUpdated(float newWeight);
    public event WeightUpdated OnWeightUpdated;

    public void CalculatePartsList() {
        var parts = FindObjectsByType<SavedObject>(FindObjectsSortMode.None)
            .Where(part => !part.gameObject.IsDeleted() && !string.IsNullOrEmpty(part.id) && part.id != "Error")
            .Select(part => {
                var info = part.GetComponent<PartName>();
                float weight = info != null ? info.GetWeight() : 0f;
                string label = info != null && !string.IsNullOrWhiteSpace(info.name)
                    ? info.name : PartsManager.GetPartType(part.id)?.name ?? part.id;
                if (part.id != CustomModel.PartId && label != part.id) label += $" [{part.id}]";
                return (label, weight: float.IsFinite(weight) && weight > 0f ? weight : 0f);
            }).ToArray();

        totalWeight = parts.Sum(part => part.weight);
        var report = new StringBuilder()
            .AppendLine($"Parts: {parts.Length}")
            .AppendLine($"Estimated weight of parts with known weights: {totalWeight:F6} lbs")
            .AppendLine($"Parts without a weight estimate: {parts.Count(part => part.weight == 0f)}")
            .AppendLine()
            .AppendLine("HS means High Strength. A number in parentheses after a structural part indicates its hole count.")
            .AppendLine();
        foreach (var group in parts.GroupBy(part => part.label)
            .OrderByDescending(group => group.Count()).ThenBy(group => group.Key, StringComparer.Ordinal)) {
            float weight = group.Sum(part => part.weight);
            int missing = group.Count(part => part.weight == 0f);
            report.Append($"{group.Key} x{group.Count()}");
            if (weight > 0f) report.Append($" ({weight:F6} lbs)");
            if (missing > 0) report.Append($" [{missing} without weight]");
            report.AppendLine();
        }
        partsList = report.ToString();
        OnWeightUpdated?.Invoke(totalWeight);
    }

    public async void SavePartsListToFile() {
        if (NativeFileDialogs.IsOpen || saving) return;
        if (KeyboardTransformTool.IsCapturingInput) {
            InteractionFeedback.Notify("Finish the current transform before exporting the parts list.");
            return;
        }
        saving = true;
        try {
            // Capture before opening the picker, while the placed parts still
            // match what the user saw. Shared placement ghosts are render-only.
            CalculatePartsList();
            var text = partsList;
            string fileLocation = await GetFileLocationAsync();
            if (string.IsNullOrEmpty(fileLocation) || this == null) return;
            await Task.Run(() => File.WriteAllText(fileLocation, text));
            InteractionFeedback.Notify("Parts list exported.");
        }
        catch (Exception exception) {
            Debug.LogError("Could not save parts list: " + exception.Message);
            InteractionFeedback.Notify("Could not save parts list: " + exception.Message);
        }
        finally { saving = false; }
    }

    public float GetTotalWeight() => totalWeight;

    public Task<string> GetFileLocationAsync() =>
        NativeFileDialogs.SaveFileAsync("Save Parts List", "", "Parts", "txt");
}
