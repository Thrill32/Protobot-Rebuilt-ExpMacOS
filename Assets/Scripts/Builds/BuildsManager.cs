using System;
using Protobot.Collaboration;
using System.IO;
using System.Runtime.Serialization.Formatters.Binary;
using System.Threading.Tasks;
using UnityEngine;

using Protobot.UI;
using Protobot.InputEvents;

namespace Protobot.Builds {
    public class BuildsManager : MonoBehaviour {
        [SerializeField] private InputEvent saveInput;

        [SerializeField] private UnsavedChangesUI unsavedChangesMenu;
        
        /// <summary>
        /// Stores the path where the current build is located
        /// </summary>
        public string buildPath = "";
        
        /// <summary>
        /// Stores the currently saved data for the loaded build
        /// </summary>
        private BuildData savedBuildData;
        private string savedCollaborationHash;
        private Action attemptContinuation;

        private string attemptPath = "";
        private BuildData attemptData;
        
        public BuildDataUnityEvent OnLoadBuild;
        public BuildDataUnityEvent OnSaveBuild;

        private bool avoidingQuit = false;
        private bool forceQuit = false;

        private bool IsNotSaved => buildPath == "";
        public bool IsFileOperationInProgress { get; private set; }
        private const string LastDirectoryKey = "buildFileDirectory";
        private const string TransferDirectoryKey = "selectionFileDirectory";

        private string DialogDirectory => string.IsNullOrEmpty(buildPath)
            ? LocalPreferences.GetString(LastDirectoryKey, "") : Path.GetDirectoryName(buildPath);

        private void Awake() {
            saveInput.performed += Save;
        }

        public void Start() {
            buildPath = "";
            
            SceneBuild.OnGenerateBuild += (data) => {
                OnLoadBuild.Invoke(data);
            };
            

            Application.wantsToQuit += () => {
                if (IsFileOperationInProgress || NativeFileDialogs.IsOpen) return false;
                avoidingQuit = HasUnsavedChanges() && !forceQuit;
                if (avoidingQuit) {
                    unsavedChangesMenu.Enable(IsNotSaved);
                }

                return !avoidingQuit;
            };

            unsavedChangesMenu.OnPressDiscard += () => {
                if (avoidingQuit) 
                    Quit();
                else
                    LoadAttempt();
            };

            unsavedChangesMenu.OnPressSave += () => {
                if (avoidingQuit)
                    SaveAndQuit();
                else
                    SaveAndLoadAttempt();
            };
            
            foreach (var startupPath in CollaborationArguments.StartupFiles) {
                _ = OpenPathAsync(startupPath);
                break;
            }
        }

        public string GetFileName() => PathToFileName(buildPath);
        
        public static string PathToFileName(string path) => string.IsNullOrEmpty(path) ? "" : Path.GetFileName(path.Replace('\\', '/'));
        
        public async void Save() => await SaveAsync();

        public async void SaveAs() => await SaveAsync(true);

        // Selection exports always ask for a path and never mark the open project saved.
        public async Task<bool> SaveSelectionAsAsync(BuildData snapshot) {
            if (snapshot?.parts == null || snapshot.parts.Length == 0 || IsFileOperationInProgress || NativeFileDialogs.IsOpen) return false;
            IsFileOperationInProgress = true;
            try {
                string name = string.IsNullOrEmpty(buildPath) ? "Selected Parts" : Path.GetFileNameWithoutExtension(buildPath) + " Selection";
                var path = await NativeFileDialogs.SaveFileAsync("Save Selected Parts As", LocalPreferences.GetString(TransferDirectoryKey, DialogDirectory), name, "pbb");
                if (string.IsNullOrEmpty(path) || this == null) return false;
                if (!IsBuildPath(path)) path += ".pbb";
                snapshot.name = Path.GetFileNameWithoutExtension(path);
                snapshot.fileName = Path.GetFileName(path);
                await Task.Run(() => WriteBuild(path, snapshot));
                if (this == null) return false;
                LocalPreferences.SetString(TransferDirectoryKey, Path.GetDirectoryName(path) ?? "");
                InteractionFeedback.Notify("Selected parts saved to " + Path.GetFileName(path));
                return true;
            }
            catch (Exception exception) {
                Debug.LogWarning("Could not save selected parts: " + exception.Message);
                InteractionFeedback.Notify("Could not save selected parts: " + exception.Message);
                return false;
            }
            finally { IsFileOperationInProgress = false; }
        }

        public async Task<BuildData> ReadImportAsync(string path = null) {
            if (IsFileOperationInProgress || NativeFileDialogs.IsOpen) return null;
            IsFileOperationInProgress = true;
            try {
                if (string.IsNullOrEmpty(path)) {
                    var paths = await NativeFileDialogs.OpenFileAsync("Import Build", LocalPreferences.GetString(TransferDirectoryKey, DialogDirectory), "pbb");
                    if (paths == null || paths.Length == 0 || string.IsNullOrEmpty(paths[0]) || this == null) return null;
                    path = paths[0];
                }
                var build = await Task.Run(() => ParsePath(path));
                if (build == null || this == null) return null;
                LocalPreferences.SetString(TransferDirectoryKey, Path.GetDirectoryName(path) ?? "");
                return build;
            }
            catch (Exception exception) {
                Debug.LogWarning("Could not import build: " + exception.Message);
                InteractionFeedback.Notify("Could not import build: " + exception.Message);
                return null;
            }
            finally { IsFileOperationInProgress = false; }
        }

        public async void SaveAndQuit() {
            if (!await SaveAsync()) return;
            // Editing can continue while the disk write is pending.
            if (HasUnsavedChanges()) unsavedChangesMenu.Enable(IsNotSaved);
            else Quit();
        }

        private async Task<bool> SaveAsync(bool saveAs = false) {
            if (IsFileOperationInProgress || NativeFileDialogs.IsOpen) return false;
            IsFileOperationInProgress = true;
            try {
                if (!await CollaborationSession.WaitForSaveAsync()) return false;
                var path = buildPath;
                if (saveAs || string.IsNullOrEmpty(path)) {
                    var name = string.IsNullOrEmpty(path) ? "Untitled" : Path.GetFileNameWithoutExtension(path);
                    path = await NativeFileDialogs.SaveFileAsync("Save Build File", DialogDirectory, name, "pbb");
                    if (string.IsNullOrEmpty(path) || this == null) return false;
                }
                var data = CollaborationSession.SaveSnapshot();
                var sharedHash = CollaborationSession.CommittedHash;
                await Task.Run(() => WriteBuild(path, data));
                if (this == null) return false;
                buildPath = path;
                savedBuildData = data;
                savedCollaborationHash = sharedHash;
                RememberDirectory(path);
                OnSaveBuild?.Invoke(data);
                return true;
            }
            catch (Exception exception) {
                Debug.LogError("Could not save build: " + exception.Message);
                return false;
            }
            finally {
                IsFileOperationInProgress = false;
            }
        }

        public void Quit() {
            forceQuit = true;
            Application.Quit();
        }

        public void AttemptQuit() {
            Application.Quit();
        }

        private bool HasUnsavedChanges() {
            var sceneBuild = CollaborationSession.SaveSnapshot();
            
            if (IsNotSaved) {
                return sceneBuild.parts.Length > 0;
            }

            if (CollaborationSession.IsShared && savedCollaborationHash != null)
                return savedCollaborationHash != CollaborationSession.CommittedHash;
            return savedBuildData == null || !sceneBuild.CompareData(savedBuildData);
        }

        public async void OpenBuild() {
            if (IsFileOperationInProgress || NativeFileDialogs.IsOpen) return;
            IsFileOperationInProgress = true;
            try {
                var paths = await NativeFileDialogs.OpenFileAsync("Open Build File", DialogDirectory, "pbb");
                if (paths == null || paths.Length == 0 || string.IsNullOrEmpty(paths[0]) || this == null) return;
                await ReadAndAttemptLoadAsync(paths[0]);
            }
            catch (Exception exception) {
                Debug.LogError("Could not open build: " + exception.Message);
            }
            finally {
                IsFileOperationInProgress = false;
            }
        }

        public async Task<bool> OpenPathAsync(string path) {
            if (IsFileOperationInProgress || NativeFileDialogs.IsOpen) return false;
            IsFileOperationInProgress = true;
            try {
                return await ReadAndAttemptLoadAsync(path);
            }
            catch (Exception exception) {
                Debug.LogError("Could not open build: " + exception.Message);
                return false;
            }
            finally {
                IsFileOperationInProgress = false;
            }
        }

        private async Task<bool> ReadAndAttemptLoadAsync(string path) {
            var build = await Task.Run(() => ParsePath(path));
            if (build == null || this == null) return false;
            RememberDirectory(path);
            AttemptLoad(build, path);
            return true;
        }

        private static bool IsBuildPath(string path) => !string.IsNullOrEmpty(path) &&
            string.Equals(Path.GetExtension(path), ".pbb", StringComparison.OrdinalIgnoreCase);

        private static void RememberDirectory(string path) => LocalPreferences.SetString(LastDirectoryKey, Path.GetDirectoryName(path) ?? "");
        
        /// <summary>
        /// Converts a given file path to BuildData
        /// </summary>
        private static readonly byte[] AppearanceMagic = System.Text.Encoding.ASCII.GetBytes("PBB-APPEARANCE\n");

        internal static void WriteBuild(string path, BuildData build) {
            SceneBuild.ValidateCustomModels(build);
            BuildTransfer.ValidateRopes(build);
            MechanismJointData.Validate(build);
            bool appearance = SceneBuild.AppearanceCost(build) > 0;
            using var file = File.Create(path);
            // Older readers stop at the unrecognized header instead of losing imported appearance.
            if (appearance) {
                file.Write(AppearanceMagic, 0, AppearanceMagic.Length);
                file.WriteByte(CustomAppearance.Version);
            }
            new BinaryFormatter().Serialize(file, build);
        }

        public static BuildData ParsePath(string filePath) {
            if (!IsBuildPath(filePath) || !File.Exists(filePath)) return null;
            using var file = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            bool appearance = true;
            foreach (var expected in AppearanceMagic) {
                if (file.ReadByte() == expected) continue;
                appearance = false;
                file.Position = 0;
                break;
            }
            if (appearance && file.ReadByte() != CustomAppearance.Version)
                throw new InvalidDataException("This build uses an unsupported custom-model appearance format.");
            var build = new BinaryFormatter().Deserialize(file) as BuildData;
            if (build?.camera == null)
                throw new InvalidDataException("This file does not contain a valid build.");
            build.parts ??= Array.Empty<ObjectData>();
            SceneBuild.ValidateCustomModels(build);
            BuildTransfer.ValidateRopes(build);
            MechanismJointData.Validate(build);
            if (appearance != (SceneBuild.AppearanceCost(build) > 0))
                throw new InvalidDataException("This build has an invalid custom-model appearance format.");
            return build;
        }
        
        /// <summary>
        /// Sets the attempt variables to be ready once a load call is given
        /// </summary>
        /// <param name="newData"></param>
        /// <param name="newPath"></param>
        public void AttemptLoad(BuildData newData, string newPath) {
            if (newData == null) return;
            SceneBuild.RequireBuildAppearanceCapacity(newData);
            attemptContinuation = null;
            attemptData = newData;
            attemptPath = newPath;

            if (HasUnsavedChanges()) {
                unsavedChangesMenu.Enable(IsNotSaved);
            }
            else {
                LoadAttempt();
            }
        }

        public async void SaveAndLoadAttempt() {
            if (!await SaveAsync()) return;
            if (HasUnsavedChanges()) unsavedChangesMenu.Enable(IsNotSaved);
            else LoadAttempt();
        }

        public void LoadAttempt() {
            if (attemptContinuation != null) {
                var continuation = attemptContinuation;
                attemptContinuation = null;
                continuation();
                return;
            }
            if (attemptData == null) return;
            try { SceneBuild.RequireBuildAppearanceCapacity(attemptData); }
            catch (InvalidDataException error) { InteractionFeedback.Notify(error.Message); return; }
            CollaborationSession.LeaveForFileOpen();
            savedCollaborationHash = null;
            savedBuildData = attemptData;
            buildPath = attemptPath;
            SceneBuild.GenerateBuild(attemptData);

            // Call OutputPartsList to update the weight display after placing a part
                PartListOutput partListOutput = FindObjectOfType<PartListOutput>();
                if (partListOutput != null) {
                    partListOutput.CalculatePartsList(); // Recalculate and notify weight update
                }
        }

        /// <summary>
        /// Loads an empty build with an untitled.pbb
        /// </summary>
        public void CreateNewBuild() {
            if (IsFileOperationInProgress || NativeFileDialogs.IsOpen) return;
            AttemptLoad(SceneBuild.DefaultBuild, "");
        }

        public void RunAfterUnsavedChanges(Action continuation) {
            if (IsFileOperationInProgress || NativeFileDialogs.IsOpen) return;
            avoidingQuit = false;
            attemptContinuation = continuation;
            if (HasUnsavedChanges()) unsavedChangesMenu.Enable(IsNotSaved);
            else LoadAttempt();
        }

        public void BeginJoinedDocument() {
            buildPath = "";
            savedBuildData = null;
            savedCollaborationHash = null;
        }

        public bool CurrentBuildIsSaved => !HasUnsavedChanges();

        public void BeginHostedDocument(string acceptedHash, bool wasSaved) {
            // A local file has no network revision until hosting starts. Preserve
            // its existing clean/dirty state, then compare every accepted edit by hash.
            savedCollaborationHash = wasSaved ? acceptedHash : "unsaved-before-host";
        }
    }
}
