using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using Protobot.Builds;


namespace Protobot.UI {
    public class BuildsListUI : MonoBehaviour {
        private string PrefsKey => "recentBuilds";
        private int sizeLimit = 5;

        [SerializeField] private BuildsManager buildsManager;
        
        [SerializeField] private GameObject buildDisplayPrefab;
        [SerializeField] private List<BuildDisplayUI> loadedDisplays;
        [SerializeField] private RectTransform listContentRect;
        [SerializeField] private TooltipUI pathTooltipTemplate;

        private float displayHeight;
        private TooltipUI pathTooltip;
        private void Start() {
            buildsManager.OnLoadBuild.AddListener(b => AddPath(buildsManager.buildPath));
            buildsManager.OnSaveBuild.AddListener(b => AddPath(buildsManager.buildPath));

            displayHeight = buildDisplayPrefab.GetComponent<RectTransform>().sizeDelta.y + 5;
            if (pathTooltipTemplate != null) {
                var recentCanvas = GetComponentInParent<Canvas>().rootCanvas;
                pathTooltip = Instantiate(pathTooltipTemplate, recentCanvas.transform, false);
            }
            UpdateUI();
        }

        public void AddPath(string path) {
            if (string.IsNullOrWhiteSpace(path)) return;
            var paths = ReadPaths();
            
            if (paths.Contains(path)) {
                paths.Remove(path);
            }
             
            paths.Insert(0, path);
            
            if (paths.Count > sizeLimit)
                paths.RemoveAt(paths.Count - 1);
            
            SavePaths(paths);

            UpdateUI();
        }

        public void SavePaths(List<String> paths) {
            LocalPreferences.SetString(PrefsKey, String.Join("\n", paths));
        }

        public List<string> ReadPaths() => LocalPreferences.GetString(PrefsKey).Split('\n')
            .Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.Ordinal).Take(sizeLimit).ToList();

        public List<string> GetPaths() {
            // Never probe saved network/cloud paths during startup or UI refresh.
            // File.Exists can block the first frame while a volume/provider stalls.
            // OpenPathAsync checks availability on a worker when a file is chosen;
            // keep unavailable entries so they can be retried when reconnected.
            return ReadPaths();
        }

        public void UpdateUI() {
            DestroyLoadedDisplays();
            var buildPaths = GetPaths();
            var names = buildPaths.Select(BuildsManager.PathToFileName).ToArray();
            var duplicateNames = names.GroupBy(name => name, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < buildPaths.Count; i++) {
                BuildDisplayUI newDisplayUI = Instantiate(buildDisplayPrefab, listContentRect, false).GetComponent<BuildDisplayUI>();
                RectTransform rect = newDisplayUI.GetComponent<RectTransform>();

                rect.anchoredPosition = new Vector2(0, i * -displayHeight);

                string label = names[i];
                if (duplicateNames.Contains(label)) {
                    var folder = Path.GetDirectoryName(buildPaths[i].Replace('\\', '/'));
                    if (!string.IsNullOrEmpty(folder)) {
                        var lastFolder = Path.GetFileName(folder);
                        label += " · " + (string.IsNullOrEmpty(lastFolder) ? folder : lastFolder);
                    }
                }
                newDisplayUI.UpdateUI(buildPaths[i], buildsManager, label, pathTooltip);

                loadedDisplays.Add(newDisplayUI);
            }

            listContentRect.sizeDelta = new Vector2(listContentRect.sizeDelta.x, buildPaths.Count * displayHeight);
        }

        public void DestroyLoadedDisplays() {
            foreach (BuildDisplayUI display in loadedDisplays) {
                display.gameObject.SetActive(false);
                Destroy(display.gameObject);
            }

            loadedDisplays.Clear();
        }
    }
}
