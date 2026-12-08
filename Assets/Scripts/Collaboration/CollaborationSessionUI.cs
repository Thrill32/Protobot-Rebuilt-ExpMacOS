using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Protobot.Builds;
using Protobot.Collaboration;
using Protobot.Tools;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Protobot {
    // Runtime-only UI: the production scene and ordinary offline builds need no migration.
    public sealed partial class CollaborationSession {
        private GameObject uiRoot, uiModal, uiTabs, uiHost, uiJoin, uiRecovery, uiConnected, uiLeaveConfirmation;
        private GameObject uiAdministration, uiRemoveConfirmation;
        private Transform uiMembershipRows;
        private Text uiRemoveWarning, uiRemovedNotice;
        private Button uiRefreshMembers, uiConfirmRemove;
        private Membership[] managedMemberships = Array.Empty<Membership>();
        private CollaborationClient administrationClient;
        private bool loadingMembers;
        private string membershipSignature, pendingRemovalId, pendingRemovalName;
        private RectTransform uiCard, uiContent, uiBadge;
        private RectTransform uiBuildTitle;
        private Vector2 uiOriginalTitleSize, uiOriginalTitlePosition;
        private Selectable[] uiTopBarControls;
        private readonly Vector3[] uiEntryCorners = new Vector3[4];
        private CanvasGroup uiFormGroup, uiUtilityGroup;
        private Text uiBadgeText, uiStatus, uiConnection, uiMembers, uiSaveStatus, uiRecoveryNotice, uiLeaveWarning, uiReachability;
        private Text uiDiagnostics, uiTestReport;
        private Button[] uiPageButtons;
        private InputField uiName, uiRoom, uiPassword, uiEndpoint, uiPort;
        private Toggle uiLan, uiViewer;
        private Dropdown uiTransport;
        private bool allowEditorProjectReplacement;
        private Dropdown uiHostEditorReplacement, uiCreateEditorReplacement;
        private Button uiJoinRoom, uiReconnect, uiSave, uiSaveAs, uiLeave, uiConfirmLeave, uiCancelConnection;
        private Transform uiRecoveryRows;
        private ScrollRect uiScroll;
        private int uiTab;
        private bool joinAsViewer, uiDiagnosticsVisible;
        private float nextUIRefresh;
        private string recoverySignature;
        private readonly Color uiAccent = new Color(.14f, .5f, .75f);

        private bool ContainsUIPointer => uiRoot != null && (panel || busy || RectTransformUtility.RectangleContainsScreenPoint(uiBadge, MouseInput.Position));
        internal static bool OwnsUIFocus(GameObject selected) => instance != null && instance.uiRoot != null && selected != null && selected.transform.IsChildOf(instance.uiRoot.transform);

        private void InitializeUI() {
            uiRoot = new GameObject("Collaboration UI", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            var canvas = uiRoot.GetComponent<Canvas>(); canvas.renderMode = RenderMode.ScreenSpaceOverlay; canvas.sortingOrder = 220;
            var scaler = uiRoot.GetComponent<CanvasScaler>(); scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1600, 900); scaler.matchWidthOrHeight = .5f;

            var badge = UIButton(uiRoot.transform, "Collaboration", "Collaboration", () => { if (panel) ClosePanel(); else OpenNavigation(); });
            uiBadge = (RectTransform)badge.transform;
            uiBadge.anchorMin = uiBadge.anchorMax = new Vector2(.5f, 1);
            uiBadge.pivot = new Vector2(0, .5f);
            uiBadge.anchoredPosition = new Vector2(183, -12.5f); uiBadge.sizeDelta = new Vector2(154, 24);
            uiBadgeText = badge.GetComponentInChildren<Text>();
            uiBadgeText.fontSize = 13; uiBadgeText.color = new Color(.72f, .72f, .72f);
            badge.GetComponent<Image>().color = new Color(.16f, .16f, .16f, .9f);
            var buildTitle = FindFirstObjectByType<Protobot.UI.BuildNameText>();
            if (buildTitle) {
                uiBuildTitle = (RectTransform)buildTitle.transform;
                uiOriginalTitleSize = uiBuildTitle.sizeDelta; uiOriginalTitlePosition = uiBuildTitle.anchoredPosition;
                uiTopBarControls = uiBuildTitle.parent.GetComponentsInChildren<Selectable>(true);
            }
            PositionCollaborationButton();

            uiModal = UIRect("Collaboration Window", uiRoot.transform).gameObject;
            UIStretch((RectTransform)uiModal.transform); UIImage(uiModal.transform, new Color(0, 0, 0, .58f));
            uiCard = UIRect("Window", uiModal.transform); uiCard.anchorMin = uiCard.anchorMax = uiCard.pivot = new Vector2(.5f, .5f);
            UIImage(uiCard, new Color(.055f, .065f, .08f, 1));
            var title = UIText(uiCard, "Title", "Collaboration", 23); UIPlace(title.rectTransform, 22, 12, -90, 34, true);
            var subtitle = UIText(uiCard, "Subtitle", "Shared build editing", 13); UIPlace(subtitle.rectTransform, 22, 49, -44, 26, true);
            var close = UIButton(uiCard, "Close", "Close", ClosePanel); UIPlace((RectTransform)close.transform, -86, 14, 66, 32);
            ((RectTransform)close.transform).anchorMin = ((RectTransform)close.transform).anchorMax = Vector2.one;

            uiTabs = UIRow(uiCard, "Pages").gameObject; UIPlace((RectTransform)uiTabs.transform, 22, 83, -44, 36, true);
            uiPageButtons = new Button[6];
            uiPageButtons[0] = UIButton(uiTabs.transform, "Host Tab", "Host", () => SelectUITab(0));
            uiPageButtons[1] = UIButton(uiTabs.transform, "Join Tab", "Join", () => SelectUITab(1));
            uiPageButtons[2] = UIButton(uiTabs.transform, "Recovery Tab", "Local rooms", () => SelectUITab(2));
            uiPageButtons[3] = UIButton(uiTabs.transform, "Create Room Tab", "Create room", () => SelectUITab(3));
            uiPageButtons[5] = UIButton(uiTabs.transform, "Owned Rooms Tab", "Owned rooms", () => SelectUITab(5));
            uiPageButtons[4] = UIButton(uiTabs.transform, "Server Admin Tab", "Server admin", () => SelectUITab(4));
            foreach (var tab in uiPageButtons) tab.GetComponentInChildren<Text>().fontSize = 12;

            var viewport = UIRect("Scroll View", uiCard); viewport.anchorMin = Vector2.zero; viewport.anchorMax = Vector2.one;
            viewport.offsetMin = new Vector2(22, 103); viewport.offsetMax = new Vector2(-22, -130);
            UIImage(viewport, new Color(0, 0, 0, .04f)); viewport.gameObject.AddComponent<RectMask2D>();
            uiContent = UIRect("Content", viewport); uiContent.anchorMin = Vector2.up; uiContent.anchorMax = Vector2.one; uiContent.pivot = Vector2.up; uiContent.sizeDelta = Vector2.zero;
            UILayout(uiContent, 12); var fitter = uiContent.gameObject.AddComponent<ContentSizeFitter>(); fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            uiScroll = viewport.gameObject.AddComponent<ScrollRect>(); uiScroll.viewport = viewport; uiScroll.content = uiContent;
            uiScroll.horizontal = false; uiScroll.movementType = ScrollRect.MovementType.Clamped; uiScroll.scrollSensitivity = 28;
            var scrollTrack = UIRect("Scrollbar", uiCard); scrollTrack.anchorMin = Vector2.right; scrollTrack.anchorMax = Vector2.one;
            scrollTrack.offsetMin = new Vector2(-14, 103); scrollTrack.offsetMax = new Vector2(-7, -130);
            UIImage(scrollTrack, new Color(.1f, .13f, .17f));
            var handle = UIRect("Handle", scrollTrack); UIStretch(handle); var handleImage = UIImage(handle, new Color(.36f, .44f, .53f));
            var scrollbar = scrollTrack.gameObject.AddComponent<Scrollbar>(); scrollbar.handleRect = handle; scrollbar.targetGraphic = handleImage;
            scrollbar.direction = Scrollbar.Direction.BottomToTop; scrollbar.navigation = new Navigation { mode = Navigation.Mode.None };
            uiScroll.verticalScrollbar = scrollbar; uiScroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            var form = UIColumn(uiContent, "Setup"); uiFormGroup = form.gameObject.AddComponent<CanvasGroup>();
            uiHost = UIColumn(form, "Host Page").gameObject; uiJoin = UIColumn(form, "Join Page").gameObject; uiRecovery = UIColumn(form, "Recovery Page").gameObject;

            UIText(uiHost.transform, "Help", "Publish the current accepted build. Each participant saves their own local file; accepted edits are stored for room recovery.");
            // Common settings stay in one place when switching between Host, Join and recovery.
            var settings = UIColumn(form, "Settings"); settings.SetAsFirstSibling();
            var identity = UIRow(settings, "Identity");
            uiName = UIField(UIColumn(identity, "Your name"), "Your name", displayName, 48, value => displayName = value);
            uiRoom = UIField(UIColumn(identity, "Room ID"), "Room ID", room, 80, value => room = value);
            uiPassword = UIField(settings, "Room password (optional)", "", 128, value => password = value, true);
            uiLan = UIToggle(settings, "Allow LAN HTTP", "Allow unencrypted LAN HTTP", value => lan = value);
            uiLan.isOn = lan;
            UIText(settings, "LAN Help", "Leave off for HTTPS or same-computer testing. LAN hosting requires a reachable address and firewall permission.", 12);

            uiPort = UIField(uiHost.transform, "Host port (0 chooses a free port)", port, 5, value => { port = value; portEdited = true; });
            uiHostEditorReplacement = UIDropdown(uiHost.transform, "Allow other editors to replace this room’s project?", new[] { "No", "Yes" }, 0,
                value => { allowEditorProjectReplacement = value == 1; uiCreateEditorReplacement?.SetValueWithoutNotify(value); });
            UIButton(uiHost.transform, "Start Hosting", "Host current build", () => _ = HostAsync(), true);
            UIText(uiJoin.transform, "Help", "Joining opens the room after the normal Save / Discard prompt. Your first local save uses Save As.");
            uiEndpoint = UIField(uiJoin.transform, "Server address", endpoint, 256, value => endpoint = value);
            UIButton(uiJoin.transform, "Paste Invite", "Paste invite from clipboard", PasteInvite);
            uiViewer = UIToggle(uiJoin.transform, "Join as Viewer", "Join as viewer (read-only)", value => joinAsViewer = value);
            UIText(uiJoin.transform, "Viewer Help", "A saved membership keeps its existing role and personal history. Forget it below to join as a new member.", 12);
            uiTransport = UIDropdown(uiJoin.transform, "Connection transport", new[] { "Auto (WebSocket, then requests)", "WebSocket only", "HTTPS / HTTP requests only", "Short polling (proxy compatibility)" }, (int)transport, value => transport = (CollaborationTransport)value);
            uiJoinRoom = UIButton(uiJoin.transform, "Join Room", "Join room", RequestJoin, true);
            UIButton(uiJoin.transform, "Replace As Participant", "Replace online room with this project...", () => _ = InspectParticipantReplacementAsync());
            UIText(uiJoin.transform, "Participant Replacement Help", "Uses your saved membership or the room password without opening the online project. Only owners, or editors allowed by the room's policy, may replace. Confirmation is required.", 12);
            uiParticipantReplacementRecords = UIColumn(uiJoin.transform, "Participant Replacement Attempts");
            UIButton(uiJoin.transform, "Test Connection", "Test server connection (read-only)", () => _ = TestServerAsync());
            uiTestReport = UIText(uiJoin.transform, "Connection Test Results", "", 12);
            UIButton(uiJoin.transform, "Forget Membership", "Forget saved membership for this address / room", () => {
                try { ValidateSettings(true); CollaborationClient.ForgetRecovery(CollaborationRecovery.SessionFile(endpoint, room, CollaborationScene.Catalog.hash)); status = "Saved identity cleared. Join will create a new membership."; }
                catch (Exception error) { Report(error); }
            });

            UIText(uiRecovery.transform, "Help", "Reopen a locally hosted room from its accepted recovery data. This uses Save As and starts a listener only after you choose Resume.");
            UIText(uiRecovery.transform, "Settings Help", "Your name and LAN setting apply. The saved port is reused unless you change the host port on the Host tab.", 12);
            uiRecoveryNotice = UIText(uiRecovery.transform, "Recovery Notice", "");
            uiRecoveryRows = UIColumn(uiRecovery.transform, "Saved Rooms");
            UIButton(uiRecovery.transform, "Refresh Rooms", "Refresh recovered rooms", () => { RefreshRecoveredRooms(); recoverySignature = null; });
            InitializeRoomsUI(form);

            uiConnected = UIColumn(uiContent, "Session Page").gameObject;
            InitializeNetworkUI(uiContent);
            uiConnection = UIText(uiConnected.transform, "Connection", "", 18);
            uiReachability = UIText(uiConnected.transform, "Reachability", "", 13);
            var invite = UIRow(uiConnected.transform, "Invites");
            UIButton(invite, "Copy Invite", "Copy invite", () => { GUIUtility.systemCopyBuffer = CollaborationInvite.Format(endpoint, room); status = "Invite copied. Send the password separately, if required."; });
            UIButton(invite, "Copy Server", "Copy server address", () => { GUIUtility.systemCopyBuffer = endpoint; status = "Server address copied."; });
            uiMembers = UIText(uiConnected.transform, "Participants", "");
            uiRemovedNotice = UIText(uiConnected.transform, "Removed Membership", "Your membership was removed. Shared editing and reconnect are disabled. Continue offline to keep the last received accepted build. This revokes one membership; it does not ban a person.");
            uiAdministration = UIColumn(uiConnected.transform, "Participant Administration").gameObject;
            uiRefreshMembers = UIButton(uiAdministration.transform, "Manage Participants", "Refresh participant management", () => _ = RefreshMembershipsAsync());
            UIText(uiAdministration.transform, "Administration Help", "Owner controls include offline memberships. Removal ends access and personal history for that membership; accepted content stays. Anyone with the room password can create a fresh membership.", 12);
            uiMembershipRows = UIColumn(uiAdministration.transform, "Memberships");
            uiRemoveConfirmation = UIColumn(uiAdministration.transform, "Confirm Participant Removal").gameObject;
            uiRemoveWarning = UIText(uiRemoveConfirmation.transform, "Removal Warning", "");
            var removeActions = UIRow(uiRemoveConfirmation.transform, "Removal Actions");
            uiConfirmRemove = UIButton(removeActions, "Confirm Remove Participant", "Remove membership", () => _ = RemoveMembershipAsync(), true);
            UIButton(removeActions, "Cancel Remove Participant", "Keep membership", () => { pendingRemovalId = null; uiRemoveConfirmation.SetActive(false); });
            uiRemoveConfirmation.SetActive(false);
            uiRefreshResources = UIButton(uiConnected.transform, "Refresh Room Usage", "Refresh room resource usage", () => _ = RefreshResourcesAsync());
            uiResources = UIText(uiConnected.transform, "Room Resources", "", 12);
            uiSaveStatus = UIText(uiConnected.transform, "Local File", "");
            var saves = UIRow(uiConnected.transform, "Local Save");
            uiSave = UIButton(saves, "Save Local", "Save local file", () => { ClosePanel(); FindFirstObjectByType<BuildsManager>().Save(); });
            uiSaveAs = UIButton(saves, "Save Local As", "Save local file as...", () => { ClosePanel(); FindFirstObjectByType<BuildsManager>().SaveAs(); });
            UIText(uiConnected.transform, "Coverage", "Available: " + string.Join(", ", mutations) + ".\nCustom geometry and confirmed mounting-point edits are shared. Simulation previews stay private until confirmation.", 12);
            uiReconnect = UIButton(uiConnected.transform, "Reconnect", "Reconnect", () => _ = ReconnectAsync(), true);
            InitializeResynchronizationUI();
            uiLeave = UIButton(uiConnected.transform, "Leave", "Leave and continue offline...", () => uiLeaveConfirmation.SetActive(true));
            uiLeaveConfirmation = UIColumn(uiConnected.transform, "Confirm Leave").gameObject;
            uiLeaveWarning = UIText(uiLeaveConfirmation.transform, "Warning", "");
            var leaveActions = UIRow(uiLeaveConfirmation.transform, "Actions");
            uiConfirmLeave = UIButton(leaveActions, "Confirm Leave", "Continue offline", () => {
                Detach(); uiLeaveConfirmation.SetActive(false); ClosePanel();
            });
            UIButton(leaveActions, "Cancel Leave", "Stay in room", () => uiLeaveConfirmation.SetActive(false));
            uiLeaveConfirmation.SetActive(false);

            var testing = UIColumn(uiContent, "Testing");
            uiUtilityGroup = testing.gameObject.AddComponent<CanvasGroup>();
            UIButton(testing, "Export Room", "Export current build for CLI...", () => _ = ExportRoomAsync());
            var another = UIButton(testing, "Open Local Player", "Open another local test window", OpenLocalPlayer);
            another.interactable = !Application.isEditor;
            UIText(testing, "Help", Application.isEditor ? "Additional test windows are available in the built desktop app." : "Uses a separate local profile. In that window, choose Join and enter the password if required.", 12);
            UIButton(testing, "Export Diagnostics", "Export diagnostics...", () => _ = ExportDiagnosticsAsync());
            UIButton(testing, "Diagnostics", "Show / hide connection details", () => uiDiagnosticsVisible = !uiDiagnosticsVisible);
            uiDiagnostics = UIText(testing, "Details", "", 12); uiDiagnostics.gameObject.SetActive(false);

            var footer = UIRect("Footer", uiCard); footer.anchorMin = Vector2.zero; footer.anchorMax = Vector2.right;
            footer.pivot = Vector2.zero; footer.anchoredPosition = new Vector2(22, 12); footer.sizeDelta = new Vector2(-44, 78);
            uiStatus = UIText(footer, "Status", status, 13); UIStretch(uiStatus.rectTransform);
            uiCancelConnection = UIButton(footer, "Cancel Connection", "Cancel", () => { CancelConnection(); CancelDiagnosticExport(); CancelRoomOperation(); });
            var cancelRect = (RectTransform)uiCancelConnection.transform;
            cancelRect.anchorMin = cancelRect.anchorMax = cancelRect.pivot = new Vector2(1, .5f);
            cancelRect.anchoredPosition = Vector2.zero; cancelRect.sizeDelta = new Vector2(100, 36);
            uiCancelConnection.gameObject.SetActive(false);
            SelectUITab(0); uiModal.SetActive(false); InitializeNavigation();
        }

        private void OpenPanel(int tab = -1) {
            if (!panel) { CancelTools(); ClearUIFocus(); uiLeaveConfirmation.SetActive(false); pendingRemovalId = null; uiRemoveConfirmation.SetActive(false); ClearReplacementConfirmation(); uiResyncConfirmation.SetActive(false); uiJoinResyncConfirmation.SetActive(false); }
            if (tab >= 0) { advancedNavigation = true; SelectUITab(tab); }
            panel = true; nextUIRefresh = 0; RefreshUI();
        }
        private void ClosePanel() => ClosePanelCore(true);
        private void ClosePanelCore(bool clearPassword) {
            ClearReplacementConfirmation(); uiResyncConfirmation.SetActive(false); uiJoinResyncConfirmation.SetActive(false);
            connectionTest?.Cancel(); CancelDirectory(); CancelDiagnosticExport(); CancelRoomOperation(); ClearRoomKeys();
            if (connectionAttempt != null) { connectionAttempt.ClosePanelRequested = true; CancelConnection(); }
            if (clearPassword) ClearPassword();
            panel = false; ClearUIFocus();
            if (uiModal != null) uiModal.SetActive(busy && advancedNavigation);
            if (uiNavigation != null) uiNavigation.SetActive(busy && !advancedNavigation);
        }
        private void SelectUITab(int tab) {
            if (tab == 2) RefreshRecoveredRooms();
            ClearReplacementConfirmation(); uiResyncConfirmation?.SetActive(false); uiJoinResyncConfirmation?.SetActive(false);
            ClearUIFocus(); uiTab = tab;
            uiHost.SetActive(tab == 0); uiJoin.SetActive(tab == 1); uiRecovery.SetActive(tab == 2);
            uiCreateRoom.SetActive(tab == 3); uiServerAdmin.SetActive(tab == 4); uiOwnedRooms.SetActive(tab == 5);
            uiCreateConfirmation.SetActive(false); ClearRoomKeys();
            if (tab == 5) { createdRoomSignature = null; RefreshCreatedRoomsUI(); }
            if (uiScroll.content) uiScroll.verticalNormalizedPosition = 1;
            if (uiNavigationScroll?.content) uiNavigationScroll.verticalNormalizedPosition = 1;
            for (int i = 0; i < uiPageButtons.Length; i++) uiPageButtons[i].GetComponent<Image>().color = i == tab ? uiAccent : new Color(.15f, .19f, .24f);
            nextUIRefresh = 0; if (panel || busy) RefreshUI();
        }
        private void ClearUIFocus() {
            var selected = EventSystem.current?.currentSelectedGameObject;
            if (selected != null && selected.TryGetComponent<InputField>(out var field)) field.DeactivateInputField();
            EventSystem.current?.SetSelectedGameObject(null);
        }
        private void ClearPassword() { password = ""; if (uiPassword != null) uiPassword.SetTextWithoutNotify(""); uiNavigationPassword?.SetTextWithoutNotify(""); }
        private void ValidateSettings(bool joining) {
            displayName = displayName.Trim(); room = room.Trim();
            if (string.IsNullOrWhiteSpace(displayName) || displayName.Length > 48 || displayName.Any(char.IsControl)) throw new ArgumentException("Enter a name of 1 to 48 characters.");
            if (!DocumentModel.ValidId(room)) throw new ArgumentException("Room ID must use 1 to 80 letters, numbers, hyphens or underscores.");
            if (joining) endpoint = CollaborationInvite.ValidateOrigin(endpoint);
        }
        private void PasteInvite() {
            try {
                CollaborationInvite.Parse(GUIUtility.systemCopyBuffer, out var address, out var roomId);
                endpoint = address; room = roomId;
                uiEndpoint.SetTextWithoutNotify(endpoint); uiRoom.SetTextWithoutNotify(room);
                status = "Invite filled in. Check LAN HTTP if needed, enter the password, then Join.";
            }
            catch (Exception error) { Report(error); }
        }
        private void OpenLocalPlayer() {
            try {
                string address = host?.Url ?? CollaborationInvite.ValidateOrigin(endpoint);
                string profile = Path.Combine(CollaborationRecovery.Root, "TestWindows", Guid.NewGuid().ToString("N"));
                using var child = CollaborationTestWindow.Launch(profile, address, room);
                status = "Opened an independent test window. Its profile will retain its recovery identity.";
            }
            catch (Exception error) { Report(error); }
        }

        private void PositionCollaborationButton() {
            if (!uiBuildTitle || !uiBadge || !uiRoot) return;
            var sourceCanvas = uiBuildTitle.GetComponentInParent<Canvas>();
            var camera = sourceCanvas && sourceCanvas.renderMode != RenderMode.ScreenSpaceOverlay ? sourceCanvas.worldCamera : null;
            var root = (RectTransform)uiRoot.transform;
            Vector2 Point(Vector3 world) {
                var screen = RectTransformUtility.WorldToScreenPoint(camera, world);
                RectTransformUtility.ScreenPointToLocalPointInRectangle(root, screen, null, out var result); return result;
            }
            Rect Bounds(RectTransform rect) {
                rect.GetWorldCorners(uiEntryCorners);
                return Rect.MinMaxRect(Point(uiEntryCorners[0]).x, Point(uiEntryCorners[0]).y,
                    Point(uiEntryCorners[2]).x, Point(uiEntryCorners[2]).y);
            }
            // Fit the filename and entry together between existing top-bar controls.
            // The production scene keeps its original layout; only the runtime title
            // rectangle shrinks or moves when a smaller window needs the space.
            uiBuildTitle.anchoredPosition = uiOriginalTitlePosition;
            var title = Bounds(uiBuildTitle); var bar = Bounds((RectTransform)uiBuildTitle.parent);
            float left = bar.xMin + 8, right = bar.xMax - 8;
            foreach (var control in uiTopBarControls) {
                if (!control || !control.gameObject.activeInHierarchy) continue;
                var bounds = Bounds((RectTransform)control.transform);
                if (Mathf.Abs(bounds.center.y - bar.center.y) > bar.height * .5f) continue;
                if (bounds.center.x < title.center.x) left = Mathf.Max(left, bounds.xMax + 8);
                else right = Mathf.Min(right, bounds.xMin - 8);
            }
            float ratio = uiBuildTitle.lossyScale.x / root.lossyScale.x;
            float width = Mathf.Max(0, right - left);
            float entryWidth = Mathf.Min(154, width);
            float titleWidth = Mathf.Min(uiOriginalTitleSize.x * ratio, Mathf.Max(0, width - entryWidth - 8));
            float groupWidth = titleWidth + entryWidth + 8;
            float titleLeft = Mathf.Clamp(title.center.x - titleWidth * .5f, left, Mathf.Max(left, right - groupWidth));
            uiBuildTitle.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, titleWidth / ratio);
            uiBuildTitle.anchoredPosition += Vector2.right * ((titleLeft + titleWidth * .5f - title.center.x) / ratio);
            uiBadge.anchorMin = uiBadge.anchorMax = new Vector2(.5f, .5f);
            uiBadge.sizeDelta = new Vector2(entryWidth, Mathf.Min(24, bar.height));
            uiBadge.anchoredPosition = new Vector2(titleLeft + titleWidth + 8, bar.center.y);
        }

        private void LateUpdate() { PositionCollaborationButton(); NavigateCollaborationKeyboard(); if (Time.unscaledTime >= nextUIRefresh) { nextUIRefresh = Time.unscaledTime + .25f; RefreshUI(); } }
        private void RefreshUI() {
            if (uiRoot == null) return;
            var canvasRect = (RectTransform)uiRoot.transform;
            uiCard.sizeDelta = new Vector2(Mathf.Min(710, canvasRect.rect.width - 24), Mathf.Min(760, canvasRect.rect.height - 28));
            uiModal.SetActive((panel || busy) && advancedNavigation);
            uiBadgeText.text = IsShared ? $"Collaboration ({Math.Max(1, participants.Length)})" : "Collaboration";
            if (!panel && !busy) { RefreshNavigation(); return; }
            uiTabs.SetActive(!IsShared); uiFormGroup.gameObject.SetActive(!IsShared); uiConnected.SetActive(IsShared);
            uiFormGroup.interactable = !busy; uiFormGroup.blocksRaycasts = !busy;
            RefreshNetworkUI();
            RefreshResynchronizationUI();
            RefreshParticipantReplacementUI();
            uiUtilityGroup.interactable = !busy;
            foreach (var button in uiTabs.GetComponentsInChildren<Button>()) button.interactable = !busy;
            // Connection details use the existing session; changing setup cannot retarget a live client.
            uiName.SetTextWithoutNotify(displayName); uiRoom.SetTextWithoutNotify(room); uiEndpoint.SetTextWithoutNotify(endpoint);
            uiPassword.SetTextWithoutNotify(password); uiLan.SetIsOnWithoutNotify(lan); uiViewer.SetIsOnWithoutNotify(joinAsViewer);
            uiCreateAddress.SetTextWithoutNotify(endpoint); uiAdminAddress.SetTextWithoutNotify(endpoint);
            uiCreationKey.interactable = creationAuthority != 1;
            uiName.transform.parent.parent.gameObject.SetActive(uiTab != 4);
            uiRoom.transform.parent.parent.gameObject.SetActive(uiTab == 0 || uiTab == 1 || uiTab == 3);
            uiPassword.transform.parent.gameObject.SetActive(uiTab == 0 || uiTab == 1 || uiTab == 3);
            if (uiTab == 5) RefreshCreatedRoomsUI();
            uiCancelConnection.gameObject.SetActive(connectionAttempt != null || diagnosticExport != null || roomOperation != null);
            uiCancelConnection.interactable = connectionAttempt != null && !connectionAttempt.Token.IsCancellationRequested || diagnosticExport != null && !diagnosticExport.IsCancellationRequested || roomOperation != null && !roomOperation.IsCancellationRequested;
            uiStatus.rectTransform.offsetMax = new Vector2(connectionAttempt == null && diagnosticExport == null && roomOperation == null ? 0 : -116, 0);
            uiStatus.text = ConnectionStatus();
            uiJoinRoom.interactable = !busy && AdmissionCooldownSeconds == 0;
            if (IsShared) {
                uiConnection.text = $"{room}  |  {(client.IsConnected ? "Connected" : "Disconnected - editing paused")}\nRevision {committed.revision}  |  {client.ActiveTransport ?? "connecting"}  |  {client.Participant.role}";
                uiReachability.text = "Server: " + endpoint + "\n" + (host != null ? host.AllowLan ? "LAN host. Share a reachable LAN address; internet access is not configured." : "Local host. Only players on this computer can connect." : "Connected to a remote host.") + "\n" + (client.IsDurable ? "Room recovery enabled." : "Temporary room. Save accepted content locally.");
                var members = participants.Length == 0 ? new[] { client.Participant } : participants;
                uiMembers.text = $"Participants ({members.Length}/10)\n" + string.Join("\n", members.Select(p => p.name + (p.id == client.Participant.id ? " (you)" : "") + "  -  " + p.role));
                RefreshAdministrationUI(); RefreshResourcesUI();
                uiRemovedNotice.gameObject.SetActive(client.IsMembershipRevoked);
                var builds = FindFirstObjectByType<BuildsManager>();
                bool fileBusy = builds == null || builds.IsFileOperationInProgress || NativeFileDialogs.IsOpen;
                uiSaveStatus.text = "Your local file: " + (string.IsNullOrEmpty(builds?.buildPath) ? "Unsaved - first save uses Save As" : builds.GetFileName() + (builds.CurrentBuildIsSaved ? " - saved" : " - unsaved changes")) + (client.PendingCount > 0 ? $"\n{client.PendingCount} edit(s) awaiting an outcome." : "");
                uiSave.interactable = uiSaveAs.interactable = !busy && !fileBusy && client.PendingCount == 0;
                uiReconnect.gameObject.SetActive(!client.IsConnected && !client.IsMembershipRevoked && !NeedsSceneResynchronization); uiReconnect.interactable = !busy && AdmissionCooldownSeconds == 0;
                uiReconnect.GetComponentInChildren<Text>().text = host != null && !host.IsRunning ? "Restart host and reconnect" : "Reconnect";
                bool reconnecting = !reconnectTask.IsCompleted;
                bool paused = !client.IsConnected || reconnecting;
                uiLeave.interactable = (!busy || reconnecting) && !fileBusy;
                uiLeave.GetComponentInChildren<Text>().text = host != null ? "Stop hosting and continue offline..." : "Leave and continue offline...";
                bool pendingEdits = client.PendingCount > 0;
                string leaveEffect = host != null ? "This disconnects everyone and stops the hosted room. Recovery data stays on this computer. " :
                    pendingEdits && paused ? "Saved room access and pending edit outcomes stay available for a later rejoin. " :
                    "This ends your membership and its personal undo history. ";
                uiLeaveWarning.text = leaveEffect + "The last accepted build stays open with its current file association. Leaving does not save it." +
                    (pendingEdits && !paused ? " Pending edit outcomes are unresolved. Reconnect first to learn whether they were accepted." : "");
                if (client.IsMembershipRevoked) uiLeaveWarning.text = "Your membership is revoked. Continue offline keeps only the last received accepted build. Any pending edit outcomes are unavailable through this membership; check with the owner before recreating them. This does not save a local file.";
                uiConfirmLeave.interactable = uiLeave.interactable && (!pendingEdits || paused);
            }
            string signature = string.Join("|", recoveredRooms.Select(r => r.directory));
            if (signature != recoverySignature) {
                recoverySignature = signature;
                foreach (Transform child in uiRecoveryRows) { child.gameObject.SetActive(false); Destroy(child.gameObject); }
                foreach (var saved in recoveredRooms) {
                    var captured = saved;
                    string date = DateTime.TryParse(saved.createdUtc, out var created) ? created.ToLocalTime().ToString("g") : saved.createdUtc;
                    UIButton(uiRecoveryRows, "Resume " + saved.room, "Resume " + saved.room + "  |  " + date, () => RequestRecovery(captured));
                }
            }
            uiRecoveryNotice.text = (recoveredRooms.Length == 0 ? "No local recovered rooms yet." : recoveredRooms.Length + " local room(s). Use the build that originally hosted each room.") + (unreadableRecovery ? "\nSome records could not be read; their files were retained." : "");
            uiDiagnostics.gameObject.SetActive(uiDiagnosticsVisible);
            if (uiDiagnosticsVisible) uiDiagnostics.text = "Protocol: " + CollaborationProtocol.Version + "\nCatalog: " + CollaborationScene.Catalog.hash + "\nTransport: " + (client?.ActiveTransport ?? transport.ToString()) + "\n" + (LocalPreferences.ProfileDirectory == null ? "Default local profile" : "Isolated local test profile") + "\nLast connection code: " + (lastDiagnostic?.code ?? "none");
            // Tab/arrow navigation stays within the modal, including the first and
            // last fields. A dropdown owns its own option navigation while expanded.
            RefreshNavigation();
            if (!uiRoot.GetComponentsInChildren<Dropdown>().Any(d => d.transform.Find("Dropdown List") != null)) {
                var controls = (advancedNavigation ? uiModal : uiNavigation).GetComponentsInChildren<Selectable>().Where(s => s.IsInteractable() && !(s is Scrollbar) && s.gameObject != uiNavigation).ToArray();
                for (int i = 0; i < controls.Length; i++) {
                    var previous = controls[(i + controls.Length - 1) % controls.Length]; var next = controls[(i + 1) % controls.Length];
                    controls[i].navigation = new Navigation { mode = Navigation.Mode.Explicit, selectOnUp = previous, selectOnLeft = previous, selectOnDown = next, selectOnRight = next };
                }
            }
        }

        private void RefreshAdministrationUI() {
            if (administrationClient != client) {
                administrationClient = client; managedMemberships = Array.Empty<Membership>(); membershipSignature = null;
                pendingRemovalId = null; uiRemoveConfirmation.SetActive(false);
            }
            bool owner = client.Participant.role == "owner" && client.SupportsParticipantAdministration;
            uiAdministration.SetActive(owner);
            if (!owner) return;
            uiRefreshMembers.interactable = !busy && !loadingMembers && client.IsConnected;
            uiConfirmRemove.interactable = !busy && client.IsConnected && pendingRemovalId != null;
            string signature = string.Join("|", managedMemberships.Where(m => !m.revoked).Select(m => m.participant.id + ":" + m.active)) + ":" + busy + ":" + client.IsConnected;
            if (signature == membershipSignature) return;
            membershipSignature = signature;
            foreach (Transform child in uiMembershipRows) { child.gameObject.SetActive(false); Destroy(child.gameObject); }
            foreach (var membership in managedMemberships.Where(m => !m.revoked)) {
                var participant = membership.participant;
                var row = UIColumn(uiMembershipRows, "Member " + participant.id);
                UIText(row, "Identity", participant.name + "  -  " + participant.role + (membership.active ? " (online)" : " (offline)") + "\nID: " + participant.id, 12);
                if (participant.role == "owner") continue;
                var remove = UIButton(row, "Remove " + participant.id, "Remove " + participant.name + "...", () => {
                    pendingRemovalId = participant.id; pendingRemovalName = participant.name;
                    uiRemoveWarning.text = "Remove " + pendingRemovalName + "?\nMembership ID: " + pendingRemovalId + "\nTheir active and saved access will be revoked and their previews canceled. Accepted edits remain. This does not ban the person; the room password still permits a fresh membership.";
                    uiRemoveConfirmation.SetActive(true);
                });
                remove.interactable = !busy && client.IsConnected;
            }
        }

        private async Task RefreshMembershipsAsync() {
            var connection = client;
            if (connection?.IsConnected != true || connection.Participant.role != "owner" || loadingMembers || busy) return;
            long epoch = connection.ConnectionEpoch; loadingMembers = true;
            try {
                var result = await connection.MembershipsAsync();
                if (client != connection || connection.ConnectionEpoch != epoch) return;
                administrationClient = connection; managedMemberships = result.memberships; membershipSignature = null;
                status = "Participant management refreshed.";
            }
            catch (Exception error) { if (client == connection && connection.ConnectionEpoch == epoch) Report(error); }
            finally { loadingMembers = false; }
        }

        private async Task RemoveMembershipAsync() {
            var connection = client; string target = pendingRemovalId, name = pendingRemovalName;
            if (connection?.IsConnected != true || connection.Participant.role != "owner" || target == null || busy) return;
            long epoch = connection.ConnectionEpoch; busy = true;
            try {
                var result = await connection.RemoveParticipantAsync(target);
                if (client != connection || connection.ConnectionEpoch != epoch) return;
                foreach (var member in managedMemberships.Where(m => m.participant.id == target)) member.revoked = true;
                status = name + (result.alreadyRevoked ? " membership was already revoked." : " membership removed. Accepted content is unchanged.");
                pendingRemovalId = null; uiRemoveConfirmation.SetActive(false); membershipSignature = null;
            }
            catch (Exception error) { if (client == connection && connection.ConnectionEpoch == epoch) Report(error); }
            finally { busy = false; }
        }

        private static string FriendlyStatus(string value) => value switch {
            "parts-reserved" => "Another edit is using one or more of these parts. Wait for it to finish, then try again.",
            "lease-expired" or "lease-owner" or "lease-set-mismatch" => "This edit lost its reservation. Start the edit again to reserve the parts.",
            "stale-entity" or "stale-chain" or "stale-document" or "missing-entity" => "The room changed while you were editing. Check the latest build and try again.",
            "history-changed-by-another-participant" or "stale-history" => "Another participant changed parts or routes involved in this history entry.",
            "nothing-to-undo" => "There is no shared edit to undo.",
            "nothing-to-redo" => "There is no shared edit to redo.",
            "viewer-read-only" => "You joined as a viewer. Rejoin with editor access to make changes.",
            "reservation-part-limit" or "reservation-byte-limit" or "write-set-limit" => "This edit exceeds the room's selection or change limit. Reduce the selection and try again.",
            "edit-byte-limit" => "The encoded edit exceeds this room's network size limit. Reduce the selection and try again.",
            "document-limit" => "This edit would exceed the room's build limits. Reduce what the edit adds and try again.",
            "alpha-history-limit" => "The room's retained edit history is full. Save the accepted build to continue in a new room.",
            "asset-scene-quota" => "This build has too much instanced custom geometry. Reduce mesh detail or the number of custom-model copies.",
            "event-stream-disconnected" => "The room connection was interrupted. Reconnect to synchronize the build.",
            "server-rejected-request" => "The server refused the request. Check the room connection before trying again.",
            "geometry-limits-client-required" => "Update Protobot to join this room. Its custom-model limits exceed this player’s supported limits.",
            "saved-access-has-pending-edits" => "Saved access still has unresolved edits. Rejoin and check their outcomes before using Forget.",
            "room-replacement-client-required" => "This replaced room requires an updated collaboration client and its matching catalog before admission.",
            "room-replacement-busy" => "Another creation or replacement is being processed. Check any prepared attempt before a new confirmation.",
            "room-storage-failed-restart-required" => "Room storage stopped accepting changes. Ask the server operator to restart it, then check pending outcomes. Your accepted build and local files are kept.",
            "room-replaced" => "This room's project was replaced. Your last accepted build stays open. Choose Resynchronize to check old pending outcomes and open the new generation; local files are unchanged.",
            "server-stopping" => "The host stopped the server. Your last received accepted build stays open. Reconnect after it restarts to check pending edits; local files are unchanged.",
            "proxy-authentication-required" => "The proxy requires supported credentials. Check its Basic username/password with your network operator and reconnect. Integrated authentication is available only through tested system defaults.",
            "proxy-config-version" or "proxy-route-unsupported" or "proxy-auth-unsupported" or "proxy-auth-route-mismatch" => "Choose System, Direct, or an HTTP proxy with None or Basic authentication. Other explicit proxy mechanisms are unsupported.",
            "proxy-address-invalid" => "Enter an HTTP proxy address such as http://host:port, without credentials, paths or query text.",
            "proxy-credentials-invalid" => "Basic proxy input needs a username without a colon and a password, each 1–256 printable ASCII characters.",
            "tls-trust-or-name-failed" => "The server certificate or name could not be trusted. Ask your network operator to check platform trust and the server address.",
            "http-connection-failed" or "connection-refused" or "network-unreachable" or "dns-failed" or "request-timeout" => "The selected network route could not reach the server. Check the route with your network operator and reconnect; accepted content and saved membership are kept.",
            "wrong-password" => "The room password was not accepted. Check it with the host and try again.",
            "catalog-or-room-mismatch" => "Room ID or catalog differs. Check the room ID and use the same build as the host.",
            "server-version-mismatch" => "The server uses a different collaboration version. Use matching builds and helpers.",
            "large-edits-client-required" => "This room requires a Protobot build with large shared edit support.",
            "mirror-client-required" => "This room requires a Protobot build with Mirror Selection support.",
            "mirror-server-required" => "Mirrored parts require an updated collaboration helper.",
            "https-required-use-explicit-lan-http" => "Use an HTTPS address, or enable LAN HTTP for a trusted local-network test.",
            "room-full" => "This room has reached its participant limit.",
            "saved-room-does-not-match" => "Room identity or generation differs. Check the address and matching build. If this room was replaced, choose Resynchronize to keep your membership and check pending outcomes.",
            "invalid-session" => "The server did not accept this session. Reconnect using the saved membership first; pending outcomes are retained. If recovery still fails, check with the room owner before forgetting an identity or recreating edits.",
            "membership-revoked" => "Your membership was removed or ended. Shared editing and reconnect are disabled. Continue offline to keep the last received accepted build.",
            "owner-required" => "Only this room's owner can perform this action.",
            "owner-removal-protected" => "Owner memberships cannot be removed through participant management.",
            "participant-administration-unavailable" => "This helper needs an update before participant management is available.",
            "recovery-catalog-mismatch-use-the-matching-build" => "This recovered room needs the original matching build and catalog.",
            _ => value
        };
        private void DisposeUI() {
            if (uiBuildTitle) { uiBuildTitle.sizeDelta = uiOriginalTitleSize; uiBuildTitle.anchoredPosition = uiOriginalTitlePosition; }
            if (uiRoot != null) Destroy(uiRoot);
        }

        private static RectTransform UIRect(string name, Transform parent) {
            var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>(); rect.SetParent(parent, false); return rect;
        }
        private static void UIStretch(RectTransform rect) { rect.anchorMin = Vector2.zero; rect.anchorMax = Vector2.one; rect.offsetMin = rect.offsetMax = Vector2.zero; }
        private static void UIPlace(RectTransform rect, float x, float y, float width, float height, bool stretch = false) {
            rect.anchorMin = Vector2.up; rect.anchorMax = stretch ? Vector2.one : Vector2.up; rect.pivot = Vector2.up;
            rect.anchoredPosition = new Vector2(x, -y); rect.sizeDelta = new Vector2(width, height);
        }
        private static Image UIImage(Transform parent, Color color) { var image = parent.gameObject.AddComponent<Image>(); image.color = color; return image; }
        private static VerticalLayoutGroup UILayout(Transform parent, int spacing) {
            var layout = parent.gameObject.AddComponent<VerticalLayoutGroup>(); layout.spacing = spacing;
            layout.childControlWidth = layout.childControlHeight = true; layout.childForceExpandWidth = true; layout.childForceExpandHeight = false; return layout;
        }
        private static RectTransform UIColumn(Transform parent, string name) { var rect = UIRect(name, parent); UILayout(rect, 9); return rect; }
        private static RectTransform UIRow(Transform parent, string name) {
            var rect = UIRect(name, parent); var layout = rect.gameObject.AddComponent<HorizontalLayoutGroup>(); layout.spacing = 10;
            layout.childControlWidth = layout.childControlHeight = true; layout.childForceExpandWidth = true; layout.childForceExpandHeight = false; return rect;
        }
        private static Text UIText(Transform parent, string name, string text, int size = 14) {
            var rect = UIRect(name, parent); var label = rect.gameObject.AddComponent<Text>(); label.font = TransformFeedback.FeedbackFont;
            label.text = text; label.fontSize = size; label.color = new Color(.87f, .9f, .94f); label.raycastTarget = false; label.supportRichText = false;
            label.horizontalOverflow = HorizontalWrapMode.Wrap; label.verticalOverflow = VerticalWrapMode.Overflow; return label;
        }
        private Button UIButton(Transform parent, string name, string text, UnityEngine.Events.UnityAction action, bool accent = false) {
            var rect = UIRect(name, parent); var image = UIImage(rect, accent ? uiAccent : new Color(.15f, .19f, .24f));
            var element = rect.gameObject.AddComponent<LayoutElement>(); element.minHeight = 36; element.flexibleWidth = 1;
            var button = rect.gameObject.AddComponent<Button>(); button.targetGraphic = image; button.onClick.AddListener(action);
            var label = UIText(rect, "Label", text); UIStretch(label.rectTransform); label.rectTransform.offsetMin = new Vector2(10, 4); label.rectTransform.offsetMax = new Vector2(-10, -4); label.alignment = TextAnchor.MiddleCenter;
            return button;
        }
        private static InputField UIField(Transform parent, string label, string value, int limit, UnityEngine.Events.UnityAction<string> changed, bool secret = false) {
            var column = UIColumn(parent, label + " Field"); UIText(column, "Label", label, 13);
            var rect = UIRect(label, column); UIImage(rect, new Color(.11f, .14f, .18f)); rect.gameObject.AddComponent<LayoutElement>().minHeight = 36;
            var field = rect.gameObject.AddComponent<InputField>(); var text = UIText(rect, "Value", "", 15); UIStretch(text.rectTransform);
            text.rectTransform.offsetMin = new Vector2(10, 5); text.rectTransform.offsetMax = new Vector2(-10, -5); text.alignment = TextAnchor.MiddleLeft; text.verticalOverflow = VerticalWrapMode.Truncate;
            field.textComponent = text; field.targetGraphic = rect.GetComponent<Image>(); field.characterLimit = limit; field.contentType = secret ? InputField.ContentType.Password : InputField.ContentType.Standard;
            field.SetTextWithoutNotify(value); field.onValueChanged.AddListener(changed); field.selectionColor = new Color(.2f, .6f, 1, .6f);
            return field;
        }
        private static Toggle UIToggle(Transform parent, string name, string label, UnityEngine.Events.UnityAction<bool> changed) {
            var rect = UIRect(name, parent); rect.gameObject.AddComponent<LayoutElement>().minHeight = 30;
            var box = UIRect("Box", rect); UIPlace(box, 0, 4, 22, 22); var background = UIImage(box, new Color(.15f, .19f, .24f));
            var check = UIRect("Checked", box); UIStretch(check); check.offsetMin = new Vector2(5, 5); check.offsetMax = new Vector2(-5, -5); var mark = UIImage(check, new Color(.3f, .75f, 1));
            var text = UIText(rect, "Label", label, 14); UIStretch(text.rectTransform); text.rectTransform.offsetMin = new Vector2(32, 0); text.alignment = TextAnchor.MiddleLeft;
            var toggle = rect.gameObject.AddComponent<Toggle>(); toggle.targetGraphic = background; toggle.graphic = mark; toggle.onValueChanged.AddListener(changed); return toggle;
        }
        private static Dropdown UIDropdown(Transform parent, string label, string[] options, int selected, UnityEngine.Events.UnityAction<int> changed) {
            var column = UIColumn(parent, label + " Field"); UIText(column, "Label", label, 13);
            var rect = UIRect(label, column); var background = UIImage(rect, new Color(.15f, .19f, .24f)); rect.gameObject.AddComponent<LayoutElement>().minHeight = 36;
            var caption = UIText(rect, "Value", ""); UIStretch(caption.rectTransform); caption.rectTransform.offsetMin = new Vector2(10, 0); caption.alignment = TextAnchor.MiddleLeft;
            var template = UIRect("Template", rect); template.anchorMin = Vector2.zero; template.anchorMax = Vector2.right; template.pivot = Vector2.up; template.sizeDelta = new Vector2(0, 114);
            UIImage(template, new Color(.08f, .1f, .13f)); var scroll = template.gameObject.AddComponent<ScrollRect>(); scroll.horizontal = false;
            var viewport = UIRect("Viewport", template); UIStretch(viewport); viewport.gameObject.AddComponent<RectMask2D>();
            var content = UIRect("Content", viewport); content.anchorMin = Vector2.up; content.anchorMax = Vector2.one; content.pivot = Vector2.up; content.sizeDelta = new Vector2(0, 38);
            var item = UIRect("Item", content); UIStretch(item); var itemImage = UIImage(item, new Color(.19f, .3f, .4f));
            var itemText = UIText(item, "Option", ""); UIStretch(itemText.rectTransform); itemText.rectTransform.offsetMin = new Vector2(10, 0); itemText.alignment = TextAnchor.MiddleLeft;
            var toggle = item.gameObject.AddComponent<Toggle>(); toggle.targetGraphic = toggle.graphic = itemImage;
            scroll.viewport = viewport; scroll.content = content; template.gameObject.SetActive(false);
            var dropdown = rect.gameObject.AddComponent<Dropdown>(); dropdown.targetGraphic = background; dropdown.template = template; dropdown.captionText = caption; dropdown.itemText = itemText;
            dropdown.AddOptions(options.ToList()); dropdown.SetValueWithoutNotify(selected); dropdown.onValueChanged.AddListener(changed); return dropdown;
        }
    }
}
