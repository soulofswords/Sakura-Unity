using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;
using FontAsset = UnityEngine.TextCore.Text.FontAsset;

namespace Sakura.Unity
{
    public sealed class SakuraStudio : MonoBehaviour
    {
        public string CurrentMode { get; private set; } = "Companion";
        public string CurrentPanel { get; private set; } = "Character";
        public int CharacterCount => catalog.Length;
        public bool IsVtuberEdition => vtuberEdition;
        public bool ControlsHidden { get; private set; }
        private bool characterOnly;
        private bool widgetTransparency;
        public event Action PanelsHidden;
        private VisualElement root, panel, panelBody, dock;
        private PanelSettings panelSettings;
        private Label badge, heading, status, stageMessage;
        private Label panelEdition;
        private Label captureStatus;
        private VisualElement captureIndicator;
        private SakuraScreenFeatures screenFeatures;
        private static FontAsset pmxCommentFont;
        private VisualElement footer, chatPanel;
        private TextField chatInput;
        private Action clearQueuedChatMessage;
        private Button meetingIndicator;
        private SakuraDiscretion discretion;
        private VisualElement commandPalette;
        private InputAction commandShortcut;
        private const string LastWorkingMode = "sakura.last-working-mode";
        private bool setupCompleted;
        private ScrollView messages;
        private VisualElement typingIndicator;
        private VisualElement[] typingDots;
        private IVisualElementScheduledItem typingAnimation, chatScroll;
        private SakuraBackend backend;
        private SakuraAvatarViewport viewport;
        private SakuraVoice voice;
        private SakuraTracking tracking;
        private SakuraOutput output;
        private SakuraPluginBridge pluginBridge;
        private SakuraVmc vmc;
        private Label companionCaption;
        private bool companionCaptions;
        private SakuraAvatarActions avatarActions;
        private SakuraGroupChatPanel groupChat;
        private const string OutsideSizePreference = "sakura.outside-size";
        private const string OutsideRoamPreference = "sakura.outside-roam";
        private const string OutsideEdgesPreference = "sakura.outside-edges";
        private const string OutsideSitPreference = "sakura.outside-sit";
        private const string OutsideIdlePreference = "sakura.outside-idle";
        private float outsideSize = 1.25f;
        private bool outsideRoam, outsideWindows, outsideSit, outsideIdle;
        private bool outsidePriorTransparency, outsidePriorLock, outsidePriorChrome;
        private int outsideStartActivity;
        private static readonly (string Label, SakuraDesktopActivity Activity)[] OutsideStartActivities =
        {
            ("Default behavior", SakuraDesktopActivity.None),
            ("Wave", SakuraDesktopActivity.None),
            ("Read a book", SakuraDesktopActivity.Read),
            ("Take a nap", SakuraDesktopActivity.Nap),
            ("Sip a drink", SakuraDesktopActivity.Sip),
            ("Check phone", SakuraDesktopActivity.Phone),
            ("Stretch", SakuraDesktopActivity.Stretch),
            ("Look around", SakuraDesktopActivity.Look),
            ("Sway", SakuraDesktopActivity.Sway),
            ("Rest", SakuraDesktopActivity.Rest)
        };
        private float outsideMotion;
        private GameObject outsideAvatar;
        private JObject outsideFraming;
        private readonly SakuraCompanionCheckIns checkIns = new();
        private SakuraWindow nativeWindow;
        private SakuraLiveChat liveChat;
        private SakuraAgentPanel agentPanel;
        private Image appLogo;
        private Button panelClose;
        private Image closeIcon;
        private Image settingsGear;
        private VisualElement splash, splashFill, voiceModal;
        private Image splashLogo;
        private Label voiceMessage;
        private bool splashDismissed, voicePrepStarted;
        private IVisualElementScheduledItem splashAnimation, voicePoll;
        private Button microphoneButton;
        private Button compactMicrophone, transparencyButton;
        private Button positionLockButton, handsButton, hideControlsButton;
        private Label dockHoverLabel;
        private event Action PickerCatalogChanged;
        private CharacterEntry[] catalog = Array.Empty<CharacterEntry>();
        private SakuraLocalPreviews thumbnailWorker;
        private string format = "PMX", search = "";
        private bool lightTheme;
        private bool vtuberEdition;
        private bool initialCatalog = true;
        private bool propsLibrary;
        private float chatExpandedHeight = 520;
        private Vector2 preferredChatSize;
        private VisualElement chatGrip;
        private const string ChatWidth = "sakura.chat.width", ChatHeight = "sakura.chat.height";
        private bool historyLoaded, historyLoading, catalogFailed, copyingHistory;
        private long historyBefore;
        private int historyGeneration;
        private Button olderMessages;
        private float nextHistoryLoad, splashDeadline;
        private VisualElement serviceRecovery;
        private Label serviceRecoveryText;
        private Button serviceRetry;
        private string recoveryKey;
        private IVisualElementScheduledItem panelMotion, chromeMotion;
        private bool panelClosing;
        private float chromeVisibility = 1f;
        private bool MotionAllowed => output?.LowPower != true && output?.CaptureActive != true;
        private InputAction hideShortcut, transparencyShortcut;
        private readonly Dictionary<string, Button> navigation = new Dictionary<string, Button>();
        private readonly Dictionary<Button, Texture2D[]> pictureIconVariants = new Dictionary<Button, Texture2D[]>();
        private readonly Dictionary<string, Label> catalogSelectionLabels = new Dictionary<string, Label>();
        private readonly List<Action> localized = new List<Action>();
        public VisualElement StageElement { get; private set; }

        private void OnEnable()
        {
            if (Application.platform == RuntimePlatform.Android || Application.platform == RuntimePlatform.IPhonePlayer)
            {
                enabled = false;
                gameObject.AddComponent<SakuraMobile>();
                return;
            }
            Application.targetFrameRate = 60;
            SakuraLocalization.SetLanguage(PlayerPrefs.GetString("sakura.ui.language", SakuraLocalization.Language));
            nativeWindow = GetComponent<SakuraWindow>() ?? gameObject.AddComponent<SakuraWindow>();
            nativeWindow.Changed += UpdateWindowTransparency;
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            nativeWindow.VisibilityShortcut += HandleVisibilityShortcut;
            nativeWindow.CommandShortcut += HandleCommandShortcut;
#else
            hideShortcut = VisibilityShortcut("h", ToggleChrome);
            transparencyShortcut = VisibilityShortcut("t", () => HandleVisibilityShortcut(true));
#endif
            discretion ??= new SakuraDiscretion();
            Application.runInBackground = true;
            QualitySettings.vSyncCount = 0;
            var document = GetComponent<UIDocument>();
            if (document == null) document = gameObject.AddComponent<UIDocument>();
            if (document.panelSettings == null) document.panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
            panelSettings = document.panelSettings;
            panelSettings.themeStyleSheet = Resources.Load<ThemeStyleSheet>("Sakura/StudioTheme");
            panelSettings.scaleMode = PanelScaleMode.ScaleWithScreenSize;
            panelSettings.referenceResolution = new Vector2Int(1280, 800);
            panelSettings.screenMatchMode = PanelScreenMatchMode.MatchWidthOrHeight;
            panelSettings.match = .5f;
            panelSettings.scale = 1;
            // A transparent window needs the panel to wipe the framebuffer to a see-through colour;
            // otherwise stale opaque pixels survive wherever nothing is drawn.
            panelSettings.clearColor = true;
            panelSettings.colorClearValue = Color.clear;
            root = document.rootVisualElement;
            root.RegisterCallback<PointerDownEvent>(_ => checkIns.NoteActivity(), TrickleDown.TrickleDown);
            root.RegisterCallback<KeyDownEvent>(_ => checkIns.NoteActivity(), TrickleDown.TrickleDown);
            root.Clear(); root.AddToClassList("studio");
            root.style.unityFontDefinition = FontDefinition.FromFont(Resources.Load<Font>("Sakura/Fonts/DMSans") ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"));
            var sheet = Resources.Load<StyleSheet>("Sakura/Studio");
            if (sheet != null) root.styleSheets.Add(sheet);
            var skin = Resources.Load<StyleSheet>("Sakura/SakugaStudio");
            if (skin != null) root.styleSheets.Add(skin);
            backend = GetComponent<SakuraBackend>() ?? gameObject.AddComponent<SakuraBackend>();
            vtuberEdition = SakuraInstances.IsVtuber;
            backend.VtuberEdition = vtuberEdition;
            backend.CatalogReceived += ReceiveCatalog;
            backend.CachedCatalogReceived += DisplayCatalog;
            backend.CatalogFailed += HandleCatalogFailure;
            backend.StatusChanged += SetStatus;
            backend.ReplyReceived += ReceiveReply;
            backend.InterruptedDraft += RestoreInterruptedDraft;
            backend.StartupGreetingReceived += ReceiveStartupGreeting;
            backend.AwaitingReplyChanged += SetTyping;
            backend.ModelImported += ReceiveImportedModel;
            voice = GetComponent<SakuraVoice>() ?? gameObject.AddComponent<SakuraVoice>();
            voice.TranscriptReceived += ReceiveUserMessage;
            voice.DictationReceived += ReceiveDictation;
            voice.StatusChanged += SetStatus;
            voice.ListeningChanged += UpdateMicrophone;
            liveChat = GetComponent<SakuraLiveChat>() ?? gameObject.AddComponent<SakuraLiveChat>();
            Build();
            SakuraLocalization.LanguageChanged += ApplyLanguage;
            (GetComponent<SakuraReminders>() ?? gameObject.AddComponent<SakuraReminders>()).Initialize(backend, root);
            tracking = GetComponent<SakuraTracking>() ?? gameObject.AddComponent<SakuraTracking>();
            tracking.Initialize(backend, viewport);
            tracking.PhoneModelRequested += OpenPhoneModelPicker;
            tracking.PhoneLink();
            _ = GetComponent<SakuraLipSync>() ?? gameObject.AddComponent<SakuraLipSync>();
            (GetComponent<SakuraMotionRecorder>() ?? gameObject.AddComponent<SakuraMotionRecorder>()).Initialize(backend, viewport);
            (GetComponent<SakuraExportWatch>() ?? gameObject.AddComponent<SakuraExportWatch>()).Initialize(backend, viewport);
            pluginBridge = GetComponent<SakuraPluginBridge>() ?? gameObject.AddComponent<SakuraPluginBridge>();
            pluginBridge.Initialize(backend, viewport);
            (GetComponent<SakuraParameterMappings>() ?? gameObject.AddComponent<SakuraParameterMappings>()).Initialize(backend, viewport);
            vmc = GetComponent<SakuraVmc>() ?? gameObject.AddComponent<SakuraVmc>();
            vmc.Initialize(viewport);
            output = GetComponent<SakuraOutput>() ?? gameObject.AddComponent<SakuraOutput>();
            output.Initialize(backend, viewport);
            var stage = GetComponent<SakuraStage>() ?? gameObject.AddComponent<SakuraStage>();
            stage.Initialize(backend.SourceFolder, !SakuraInstances.IsSecondary);
            avatarActions = GetComponent<SakuraAvatarActions>() ?? gameObject.AddComponent<SakuraAvatarActions>();
            avatarActions.Viewport = viewport;
            avatarActions.Stage = stage;
            viewport.TouchReactionsEnabled = !vtuberEdition;
            viewport.AvatarTapped += head =>
            {
                if (CurrentMode != "Companion" || avatarActions.Sleeping) return;
                viewport.Expressions?.ReactToTouch(head);
                avatarActions.TrackingOwnsMotion = tracking.Source != SakuraTracking.InputSource.Off;
                avatarActions.ReactToTouch(head);
            };
            backend.ReplyDataReceived += ApplyAvatarReply;
            if (vtuberEdition) SwitchMode("VTuber");
            string startupModel = PlayerPrefs.GetString("sakura-selected-model", "");
            if (!SakuraInstances.IsSecondary)
            {
                if (!string.IsNullOrWhiteSpace(startupModel))
                    _ = LoadStartupModelAsync(SakuraAvatarViewport.StartupAvatar(startupModel));
                else
                    _ = LoadDefaultMascotAsync();
            }
            backend.RefreshCatalog();
            // The Companion player starts with the same three-way chooser as the
            // desktop launcher. The standalone VTuber edition is already a single
            // mode, so it opens straight into the VTuber studio. Verification
            // builds skip both so automated checks still enter the Studio directly.
            string[] arguments = Environment.GetCommandLineArgs();
            bool verification = arguments.Any(argument => argument == "--sakura-verify" || argument == "--sakura-verify-hold" || argument == "--sakura-verify-launch-focus");
            bool windowsStartup = arguments.Contains(SakuraWindow.WindowsStartupArgument);
            string resumeMode = SakuraBackend.RecoveringRenderer ? "Companion" :
                ResumeMode(PlayerPrefs.GetString(LastWorkingMode, ""), windowsStartup);
            setupCompleted = resumeMode != null;
            if (!Application.isEditor && !verification && !vtuberEdition)
            {
                if (setupCompleted)
                {
                    SwitchMode(resumeMode, remember: !windowsStartup && !SakuraBackend.RecoveringRenderer);
                    if (SakuraBackend.RecoveringRenderer)
                    {
                        ShowPanel("Character");
                        SetStatus("Recovered after a crash. Choose an avatar in Models.");
                    }
                }
                else SakuraStartupChooser.Attach(this, backend, CompleteStartupSetup);
            }
            else if (!vtuberEdition)
            {
                SakuraSetupGuide.Attach(this, root);
            }
        }

        private void Build()
        {
            var header = Element("header", root);
            header.name = "top-bar";
            header.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button == 0 && evt.target is not UnityEngine.UIElements.Button && (evt.target as VisualElement)?.GetFirstAncestorOfType<UnityEngine.UIElements.Button>() == null) nativeWindow.Drag();
            });
            appLogo = new Image { image = Resources.Load<Texture2D>(vtuberEdition ? "Sakura/VTuberLogo" : "Sakura/CompanionLogo") };
            appLogo.AddToClassList("logo"); header.Add(appLogo);
            Label("Sakura", "brand", header);
            badge = Label(CurrentMode.ToUpperInvariant(), "badge", header);
            var spacer = Element("spacer", header);
            SakuraUpdates.For(this).Attach(header, header: true);
            var help = LocalizedButton("guide.help", "Help", OpenSetupGuide, header);
            help.name = "setup-help";
            LocalizeTooltip(help, "guide.title", "Setup guide");
            var commands = LocalizedButton("studio.commands.title", "Commands", ToggleCommandPalette, header);
            LocalizeTooltip(commands, "studio.commands.shortcut", "Find a Sakura command · Ctrl+K");
#if !UNITY_STANDALONE_WIN || UNITY_EDITOR
            // UI Toolkit key events require a focused element, but the avatar is not focusable.
            commandShortcut = new InputAction(type: InputActionType.Button);
            commandShortcut.AddCompositeBinding("ButtonWithOneModifier")
                .With("Modifier", "<Keyboard>/ctrl").With("Button", "<Keyboard>/k");
            commandShortcut.performed += _ => HandleCommandShortcut();
            commandShortcut.Enable();
#endif
            var remoteStop = Button("Stop phone control", () => tracking.PhoneLink("{\"stop_desktop\":true}"), header);
            remoteStop.style.display = DisplayStyle.None;
            remoteStop.schedule.Execute(() => remoteStop.style.display = tracking.PhoneDesktopActive ? DisplayStyle.Flex : DisplayStyle.None).Every(300);
            meetingIndicator = Button("● Meeting", () => ShowPanel("Voice & speech"), header);
            meetingIndicator.style.display = DisplayStyle.None;
            var windows = Element("window-controls", header);
            var minimize = Button("—", () =>
            {
                bool compact = CurrentMode == "Companion";
                if (compact)
                {
                    ClosePanel();
                    root.AddToClassList("compact-chat-collapsed");
                    // The docked companion widget floats over other windows as just the character.
                    widgetTransparency = !nativeWindow.TransparencyRequested;
                    if (widgetTransparency)
                    {
                        nativeWindow.SetTransparent(true);
                        if (nativeWindow.Transparent) SetCharacterOnly(true);
                    }
                }
                nativeWindow.Minimize(compact);
            }, windows);
            minimize.AddToClassList("window-button");
            LocalizeTooltip(minimize, "studio.minimize", "Minimize");
            var resize = Button("□", () =>
            {
                nativeWindow.Maximize();
                LeaveCompanionWidget();
            }, windows);
            resize.AddToClassList("window-button");
            void UpdateResizeTooltip() => resize.tooltip = nativeWindow.IsMaximized
                ? SakuraLocalization.L("studio.restoreWindow", "Restore")
                : SakuraLocalization.L("studio.maximizeWindow", "Maximize");
            BindLocalization(resize, UpdateResizeTooltip);
            resize.RegisterCallback<PointerEnterEvent>(_ => UpdateResizeTooltip());
            resize.clicked += UpdateResizeTooltip;
            var close = Button("×", () => { if (Application.isEditor) SetStatus("Use Unity’s Play button to leave the preview."); else nativeWindow.RequestQuit(); }, windows);
            close.AddToClassList("window-button");
            close.AddToClassList("window-close");
            LocalizeTooltip(close, "studio.closeWindow", "Close");

            var workspace = Element("workspace", root);
            companionCaptions = PlayerPrefs.GetInt("sakura.companion.captions", 0) == 1;
            dock = Element("dock", workspace);
            dock.name = "companion-dock";
            BuildDock();
            StageElement = Element("stage", workspace);
            var stage = StageElement;
            stage.name = "avatar-stage";
            stage.SendToBack();
            stage.RegisterCallback<ClickEvent>(evt =>
            {
                if (evt.clickCount == 2 && CurrentMode != "Agent") { ToggleChrome(); evt.StopPropagation(); }
            });
            viewport = GetComponent<SakuraAvatarViewport>() ?? gameObject.AddComponent<SakuraAvatarViewport>();
            viewport.Attach(stage);
            var stageItems = GetComponent<SakuraStageItems>() ?? gameObject.AddComponent<SakuraStageItems>();
            stageItems.Initialize(backend, viewport); stageItems.AttachStage(stage);
            var collab = GetComponent<SakuraNativeCollab>() ?? gameObject.AddComponent<SakuraNativeCollab>();
            collab.Initialize(backend, viewport);
            (GetComponent<SakuraBackdrop>() ?? gameObject.AddComponent<SakuraBackdrop>()).Attach(stage);
            viewport.ModelChanged += ReceiveModelChanged;
            viewport.ZoomChanged += SyncCharacterZoom;
            viewport.StatusChanged += text =>
            {
                SetStatus(text);
                if (CurrentPanel == "Character" && viewport.LastImportError != null && panelBody.Q<Foldout>("model-import-report") is Foldout report)
                {
                    report.value = true;
                    report.Q<Label>("model-import-details").text = "Last import failed: " + viewport.LastImportError;
                }
                if (viewport.HasAvatar)
                {
                    stageMessage.style.display = DisplayStyle.None;
                    stage.Q(className: "stage-caption").style.display = DisplayStyle.None;
                    stage.Q(className: "stage-note").style.display = DisplayStyle.None;
                }
            };
            stageMessage = LocalizedLabel("studio.stage.heading", "Your character’s new stage", "stage-heading", stage);
            LocalizedLabel("studio.stage.caption", "Native Unity renderer migration", "stage-caption", stage);
            companionCaption = Label("", "companion-caption", workspace);
            companionCaption.pickingMode = PickingMode.Ignore;
            companionCaption.style.display = DisplayStyle.None;
            LocalizedLabel("studio.stage.note", "Choose a PMX, VRM or Live2D character from your library.", "stage-note", stage);

            BuildChat(workspace);
            BuildQuickControls(workspace);
            outsideSize = Mathf.Clamp(PlayerPrefs.GetFloat(OutsideSizePreference, 1.25f), .8f, 1.75f);
            outsideRoam = PlayerPrefs.GetInt(OutsideRoamPreference, 1) != 0;
            outsideWindows = PlayerPrefs.GetInt(OutsideEdgesPreference, 1) != 0;
            outsideSit = PlayerPrefs.GetInt(OutsideSitPreference, 1) != 0;
            outsideIdle = PlayerPrefs.GetInt(OutsideIdlePreference, 1) != 0;
            stage.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (nativeWindow.Outside && evt.button == 0 && evt.shiftKey && nativeWindow.IsPointerOverOutsideAvatar())
                {
                    nativeWindow.DragOutside();
                    evt.StopImmediatePropagation();
                }
            }, TrickleDown.TrickleDown);
            stage.RegisterCallback<PointerUpEvent>(evt =>
            {
                if (nativeWindow.Outside && evt.button == 1 && nativeWindow.IsPointerOverOutsideAvatar())
                {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
                    if (evt.shiftKey && nativeWindow.OutsideOnWindow)
                    {
                        nativeWindow.NudgeOutsidePhysics();
                        evt.StopImmediatePropagation();
                        return;
                    }
#endif
                    ReturnInside();
                    evt.StopImmediatePropagation();
                }
            }, TrickleDown.TrickleDown);

            panel = Element("panel", workspace);
            panel.name = "companion-panel";
            var panelHeader = Element("panel-header", panel);
            settingsGear = new Image { image = Resources.Load<Texture2D>("Sakura/Icons/settings"), pickingMode = PickingMode.Ignore };
            settingsGear.AddToClassList("panel-gear"); settingsGear.style.display = DisplayStyle.None; panelHeader.Add(settingsGear);
            var panelTitles = Element("panel-titles", panelHeader);
            panelEdition = Label("SAKURA COMPANION", "panel-edition", panelTitles);
            heading = Label("Models", "panel-title", panelTitles);
            panelClose = Button("", ClosePanel, panelHeader); panelClose.AddToClassList("close");
            closeIcon = new Image { image = Resources.Load<Texture2D>("Sakura/Icons/close-x"), pickingMode = PickingMode.Ignore }; closeIcon.AddToClassList("close-icon"); panelClose.Add(closeIcon);
            var scroll = new ScrollView(); scroll.AddToClassList("panel-scroll"); panel.Add(scroll);
            panelBody = scroll.contentContainer;
            panelBody.name = "companion-panel-body";
            SakuraPanelResize.Attach(panel);
            panel.RegisterCallback<GeometryChangedEvent>(_ => ResizeChat());

            footer = Element("footer", root); footer.name = "companion-statusbar";
            footer.RegisterCallback<GeometryChangedEvent>(_ => FitCompactPanel());
            BuildFooter();
            ShowPanel("Character");
            ClosePanel();
            root.RegisterCallback<GeometryChangedEvent>(args =>
            {
                // Compare against the physical window, not the panel rect: ScaleWithScreenSize can
                // resolve to a panel wider than the window, which would keep the compact layout off
                // exactly when it is needed and clip the right edge of the UI.
                bool compact = Screen.width < 900;
                // A phone-sized window scales the whole panel to about half size, which leaves the
                // dock and footer buttons too small to hit; below that width one pixel is one pixel.
                if (panelSettings != null)
                {
                    var mode = compact ? PanelScaleMode.ConstantPixelSize : PanelScaleMode.ScaleWithScreenSize;
                    if (panelSettings.scaleMode != mode) panelSettings.scaleMode = mode;
                    // Constant pixel size at scale 1 keeps the layout inside the window; anything
                    // above one enlarges the panel past the window and clips the right half.
                    if (compact && !Mathf.Approximately(panelSettings.scale, 1f)) panelSettings.scale = 1f;
                }
                if (compact != root.ClassListContains("compact"))
                    root.EnableInClassList("compact-chat-collapsed", compact);
                root.EnableInClassList("compact", compact);
                root.EnableInClassList("narrow-header", args.newRect.width < 500);
                if (args.newRect.size != args.oldRect.size)
                {
                    // Inline dimensions from dragging a panel belong to the previous window.
                    panel.style.top = panel.style.right = panel.style.width = panel.style.bottom = StyleKeyword.Null;
                    FitCompactPanel();
                }
                root.EnableInClassList("labeled-navigation", args.newRect.width >= 1060);
                if (dockHoverLabel != null && args.newRect.width >= 1060)
                    dockHoverLabel.style.display = DisplayStyle.None;
                root.EnableInClassList("short", args.newRect.height < 760);
                float available = Math.Max(100, args.newRect.height - 145);
                chatExpandedHeight = Math.Min(520, Math.Min(args.newRect.height * .5f, available));
                ResizeChat();
            });
            BuildVoiceModal();
            BuildServiceRecovery();
            BuildSplash();
            BuildWindowTooltips(minimize, resize, close);
        }

        private void BuildWindowTooltips(params Button[] buttons)
        {
            var label = Label("", "window-hover-label", root);
            label.pickingMode = PickingMode.Ignore;
            foreach (var button in buttons)
            {
                var show = label.schedule.Execute(() =>
                {
                    label.text = button.tooltip;
                    label.style.right = Mathf.Max(6, root.worldBound.xMax - button.worldBound.xMax);
                    label.style.display = DisplayStyle.Flex;
                }).StartingIn(500);
                show.Pause();
                void Hide()
                {
                    show.Pause();
                    label.style.display = DisplayStyle.None;
                }
                button.RegisterCallback<PointerEnterEvent>(_ => show.ExecuteLater(500));
                button.RegisterCallback<PointerLeaveEvent>(_ => Hide());
                button.RegisterCallback<PointerDownEvent>(_ => Hide());
            }
        }

        private static readonly Dictionary<string, string> DockInks = new Dictionary<string, string>
        {
            ["pink"] = "#b7688d", ["blue"] = "#3888b3", ["green"] = "#76a85c", ["indigo"] = "#6480b5",
            ["orange"] = "#b9894a", ["purple"] = "#8d6abb", ["slate"] = "#5a76a8", ["periwinkle"] = "#797cb0",
            ["lock"] = "#9c7a16", ["hide"] = "#61718c"
        };

        private void BuildDock()
        {
            positionLockButton = null; hideControlsButton = null;
            dock.Clear(); navigation.Clear(); pictureIconVariants.Clear();
            bool vtuber = CurrentMode == "VTuber";
            string[] keys = vtuber
                ? new[] { "Character", "Camera", "Expressions & hotkeys", "Background", "Streaming & output", "Plugins", "Sakura Mobile", "Settings", "Collab" }
                : new[] { "Character", "Camera", "Voice & speech", "Model Settings", "Background", "Streaming & output", "Sakura Mobile", "Memory & privacy", "Settings" };
            string[] labels = { "Models", "Camera &\ntracking", "Voice &\nspeech", "Model\nSettings", "Background\n& stage\nitems", "Streaming &\noutput", "Sakura\nMobile", "Memory &\nprivacy", "Settings" };
            string[] labelKeys = { "studio.dock.models", "studio.dock.camera", "studio.dock.voice", "studio.dock.modelSettings", "studio.dock.background", "studio.dock.output", "studio.dock.mobile", "studio.dock.memory", "studio.dock.settings" };
            string[] icons = { "character", "camera", "voice", "tools", "background", "output", "phone", "memory", "settings" };
            string[] tints = { "pink", "blue", "blue", "green", "green", "indigo", "orange", "purple", "pink" };
            if (vtuber)
            {
                labels = new[] { "Models", "Camera &\ntracking", "Expressions &\nhotkeys", "Background", "Streaming &\nvoice", "Plugins", "Sakura\nMobile", "Settings", "Collab" };
                labelKeys = new[] { "studio.dock.models", "studio.dock.camera", "studio.dock.expressions", "studio.dock.background", "studio.dock.output", "studio.dock.plugins", "studio.dock.mobile", "studio.dock.settings", "studio.dock.collab" };
                icons = new[] { "character", "camera", "expressions", "background", "output", "plugins", "phone", "settings", "collab" };
                tints = new[] { "pink", "blue", "purple", "green", "indigo", "slate", "orange", "pink", "periwinkle" };
            }
            var scroll = new ScrollView(ScrollViewMode.Vertical)
            {
                horizontalScrollerVisibility = ScrollerVisibility.Hidden,
                verticalScrollerVisibility = ScrollerVisibility.Hidden
            };
            scroll.AddToClassList("dock-scroll"); dock.Add(scroll);
            for (int index = 0; index < keys.Length; index++)
            {
                string key = keys[index];
                var button = Button("", () =>
                {
                    if (CurrentPanel == key && !panelClosing && !panel.ClassListContains("panel-closed")) ClosePanel();
                    else ShowPanel(key);
                }, scroll.contentContainer);
                string labelKey = labelKeys[index];
                string fallback = labels[index].Replace("\n", " ");
                LocalizeTooltip(button, labelKey, fallback);
                button.AddToClassList("dock-button");
                SetDockIcon(button, icons[index], tints[index]);
                LocalizedLabel(labelKey, fallback, "dock-label", button).pickingMode = PickingMode.Ignore;
                SakuraUiImpact.Attach(button);
                button.clicked += () => SakuraUiImpact.Play(button);
                RegisterDockHover(button);
                navigation[key] = button;
            }
            if (vtuber)
            {
                var modelLock = Button("", () => {}, scroll.contentContainer); modelLock.name = "model-position-lock";
                modelLock.AddToClassList("dock-button"); modelLock.AddToClassList("dock-lock");
                SetDockIcon(modelLock, "lock", "lock");
                var lockCaption = LocalizedLabel("studio.dock.lock", "Lock model position", "dock-label", modelLock);
                lockCaption.pickingMode = PickingMode.Ignore;
                modelLock.tooltip = SakuraLocalization.L("studio.dock.lock", "Lock model position");
                BindLocalization(modelLock, () => modelLock.tooltip = viewport?.PositionLocked == true ? SakuraLocalization.L("studio.dock.unlock", "Unlock model position") : SakuraLocalization.L("studio.dock.lock", "Lock model position"));
                BindLocalization(lockCaption, () => lockCaption.text = modelLock.tooltip);
                RegisterDockHover(modelLock);
                positionLockButton = modelLock;
                modelLock.clicked += () =>
                {
                    viewport.PositionLocked = !viewport.PositionLocked;
                    modelLock.EnableInClassList("selected", viewport.PositionLocked);
                    modelLock.tooltip = viewport.PositionLocked ? SakuraLocalization.L("studio.dock.unlock", "Unlock model position") : SakuraLocalization.L("studio.dock.lock", "Lock model position");
                    lockCaption.text = modelLock.tooltip;
                    RefreshIconColors();
                };
                var hide = Button("", ToggleChrome, dock); hide.AddToClassList("dock-button"); hide.AddToClassList("dock-hide"); hide.name = "hide-controls";
                SetDockIcon(hide, "hide", "hide");
                LocalizedLabel("studio.dock.hide", "Hide controls", "dock-label", hide).pickingMode = PickingMode.Ignore;
                LocalizeTooltip(hide, "studio.dock.hide", "Hide controls");
                RegisterDockHover(hide);
                hideControlsButton = hide;
            }
            dockHoverLabel = new Label { pickingMode = PickingMode.Ignore };
            dockHoverLabel.AddToClassList("dock-hover-label"); dock.Add(dockHoverLabel);
            RefreshIconColors();
        }

        private void SetDockIcon(Button button, string name, string tint)
        {
            const string path = "Sakura/Icons/";
            var picture = Resources.Load<Texture2D>(path + "dock-" + name);
            var image = new Image { pickingMode = PickingMode.Ignore, image = picture ?? Resources.Load<Texture2D>(path + name) };
            image.AddToClassList("dock-icon");
            if (picture != null)
            {
                var selected = Resources.Load<Texture2D>(path + "dock-" + name + "-selected");
                pictureIconVariants[button] = new[] { picture, selected ?? picture };
                button.AddToClassList("dock-picture");
                button.userData = "picture";
                image.AddToClassList("dock-picture-icon");
                button.Add(image);
                return;
            }
            button.AddToClassList("dock-tint-" + tint);
            button.userData = tint;
            var disc = Element("dock-glyph-disc", button);
            disc.pickingMode = PickingMode.Ignore;
            disc.Add(image);
        }

        private void RegisterDockHover(Button button)
        {
            button.RegisterCallback<PointerEnterEvent>(_ =>
            {
                if (dockHoverLabel == null || root.ClassListContains("labeled-navigation")) return;
                dockHoverLabel.text = button.tooltip;
                dockHoverLabel.style.top = button.worldBound.center.y - dock.worldBound.y;
                dockHoverLabel.style.display = DisplayStyle.Flex;
            });
            button.RegisterCallback<PointerLeaveEvent>(_ => { if (dockHoverLabel != null) dockHoverLabel.style.display = DisplayStyle.None; });
        }

        private void BuildChat(VisualElement workspace)
        {
            var chat = Element("chat", workspace);
            chatPanel = chat; chat.name = "chat-panel";
            preferredChatSize = new Vector2(PlayerPrefs.GetFloat(ChatWidth, 340), PlayerPrefs.GetFloat(ChatHeight, 0));
            workspace.RegisterCallback<GeometryChangedEvent>(_ => ResizeChat());
            var chatHeader = Element("chat-header", chat);
            chatHeader.style.paddingRight = 6;
            var titleRow = Element("chat-title-row", chatHeader);
            var bubble = new Image { image = Resources.Load<Texture2D>("Sakura/Icons/chat-bubble"), pickingMode = PickingMode.Ignore };
            bubble.AddToClassList("chat-title-icon"); titleRow.Add(bubble);
            titleRow.style.minWidth = 0;
            titleRow.style.overflow = Overflow.Hidden;
            var title = LocalizedLabel("studio.chat.title", "Chat with Sakura", "chat-title", titleRow);
            title.style.minWidth = 0;
            chat.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                if (evt.newRect.width == evt.oldRect.width) return;
                bool narrow = evt.newRect.width < 380;
                bubble.style.display = narrow ? DisplayStyle.None : DisplayStyle.Flex;
                title.style.fontSize = narrow ? 12 : 14;
            });
            title.style.whiteSpace = WhiteSpace.NoWrap;
            title.style.overflow = Overflow.Hidden;
            title.style.textOverflow = TextOverflow.Ellipsis;
            Element("spacer", chatHeader);
            var copyAll = LocalizedButton("studio.chat.copyAll", "Copy all", CopyConversation, chatHeader);
            copyAll.name = "chat-copy-all";
            copyAll.style.width = StyleKeyword.Auto;
            copyAll.style.flexShrink = 0;
            copyAll.style.fontSize = 11;
            copyAll.style.paddingLeft = copyAll.style.paddingRight = 6;
            var refresh = Button("", RefreshMemory, chatHeader); LocalizeTooltip(refresh, "studio.chat.refresh", "Refresh conversation memory");
            refresh.Add(new Image { image = Resources.Load<Texture2D>("Sakura/Icons/chat-refresh"), pickingMode = PickingMode.Ignore });
            var minimize = Button("—", () => { chat.EnableInClassList("minimized", !chat.ClassListContains("minimized")); ResizeChat(); }, chatHeader);
            minimize.name = "chat-minimize";
            var clear = Button("", ConfirmClearMemory, chatHeader); LocalizeTooltip(clear, "studio.chat.clear", "Clear conversation memory");
            clear.Add(new Image { image = Resources.Load<Texture2D>("Sakura/Icons/chat-trash"), pickingMode = PickingMode.Ignore });
            BuildChatGrip(chatHeader);
            var screenRow = Element("chat-screen-row", chat);
            captureIndicator = Element("capture-indicator", screenRow);
            captureIndicator.pickingMode = PickingMode.Ignore;
            captureStatus = Label(SakuraLocalization.L("studio.chat.captureStopped", "Screen off · Capture stopped"), "capture-status", screenRow);
            LocalizedButton("studio.chat.screenSettings", "Screen settings", () => ShowPanel("Screen & games"), screenRow);
            var translateScreen = Button("Translate", () => ShowPanel("Screen & games", "Translate"), screenRow);
            translateScreen.tooltip = "Translate Japanese, Korean, or Chinese on the captured screen into English";
            translateScreen.name = "chat-translate-screen";
            messages = new ScrollView(); messages.AddToClassList("messages"); chat.Add(messages);
            chatScroll = null;
            BuildTypingIndicator();
            var attachmentTray = Element("chat-attachment-tray", chat);
            attachmentTray.style.flexShrink = 0;
            attachmentTray.style.flexDirection = FlexDirection.Row;
            attachmentTray.style.flexWrap = Wrap.Wrap;
            void RenderAttachments()
            {
                attachmentTray.Clear();
                attachmentTray.style.display = backend.ChatAttachments.Count > 0 || backend.AttachmentBusy ? DisplayStyle.Flex : DisplayStyle.None;
                foreach (var attachment in backend.ChatAttachments)
                {
                    var item = attachment;
                    var chip = Button((string)item["name"] + " ×", () => backend.RemoveChatAttachment(item), attachmentTray);
                    chip.tooltip = SakuraLocalization.L("studio.chat.removeAttachment", "Remove attachment");
                }
                if (backend.AttachmentBusy) Label(SakuraLocalization.L("studio.chat.readingFile", "Reading file…"), "description", attachmentTray);
            }
            backend.AttachmentsChanged += RenderAttachments;
            attachmentTray.RegisterCallback<DetachFromPanelEvent>(_ => backend.AttachmentsChanged -= RenderAttachments);
            RenderAttachments();
            var composer = Element("composer", chat);
            var attach = Button("", backend.PickChatAttachment, composer);
            attach.name = "chat-attach"; LocalizeTooltip(attach, "studio.chat.attachTooltip", "Attach up to three files, 10 MB each");
            attach.Add(new Image { image = Resources.Load<Texture2D>("Sakura/Icons/chat-attach"), pickingMode = PickingMode.Ignore });
            var input = new TextField { multiline = false, isDelayed = false }; input.AddToClassList("chat-input"); composer.Add(input);
            chatInput = input;
            input.schedule.Execute(() => { if (input.panel != null) input.Focus(); }).StartingIn(700);
            microphoneButton = Button("", () => { if (voice.Listening) voice.StopListening(); else voice.StartListening(); }, composer);
            microphoneButton.name = "chat-microphone";
            LocalizeTooltip(microphoneButton, "studio.chat.micOff", "Microphone OFF · click to listen");
            microphoneButton.Add(new Image { image = Resources.Load<Texture2D>("Sakura/Icons/chat-mic"), pickingMode = PickingMode.Ignore });
            LocalizePlaceholder(input, "studio.chat.composePlaceholder", "Type a message…");
            LocalizeTooltip(input, "studio.chat.inputPlaceholder", "Type a message or use your mic…");
            string queued = null;
            clearQueuedChatMessage = () => queued = null;
            var send = Button("", null, composer);
            SakuraUiImpact.Attach(send);
            bool Waiting() => backend.Busy || backend.AwaitingReply;
            void SendMessage()
            {
                string text = (input.value ?? string.Empty).Trim();
                if (text.Length == 0 || backend.Mode != "Companion") return;
                if (backend.AttachmentBusy)
                {
                    SetStatus(SakuraLocalization.L("studio.chat.readingFile", "Reading file…"));
                    return;
                }
                if (backend.Busy && !backend.AwaitingReply)
                {
                    SetStatus(SakuraLocalization.L("studio.chat.busyDraft", "Sakura is busy · your message is still in the draft"));
                    return;
                }
                if (Waiting())
                {
                    queued = text;
                    SetStatus(SakuraLocalization.L("studio.chat.sendQueued", "Message queued · sending after the current reply"));
                    return;
                }
                queued = null;
                if (!backend.SendChat(text)) return;
                checkIns.NoteActivity();
                SakuraUiImpact.Play(send);
                ReceiveUserMessage(text);
                input.value = "";
                input.schedule.Execute(() => { if (input.panel != null) input.Focus(); });
            }
            void FlushQueued()
            {
                if (queued == null || Waiting()) return;
                string draft = queued;
                queued = null;
                if (backend.Mode == "Companion" && (input.value ?? string.Empty).Trim() == draft) SendMessage();
            }
            void ReplyStateChanged(bool awaiting) { if (!awaiting && queued != null) input.schedule.Execute(FlushQueued); }
            void AttachmentStateChanged() { if (backend.AttachmentBusy) queued = null; }
            backend.AwaitingReplyChanged += ReplyStateChanged;
            backend.AttachmentsChanged += AttachmentStateChanged;
            input.RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                backend.AwaitingReplyChanged -= ReplyStateChanged;
                backend.AttachmentsChanged -= AttachmentStateChanged;
            });
            send.clicked += SendMessage;
            send.Add(new Image { image = Resources.Load<Texture2D>("Sakura/Icons/chat-send"), pickingMode = PickingMode.Ignore });
            input.RegisterValueChangedCallback(_ => queued = null);
            input.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode != KeyCode.Return && evt.keyCode != KeyCode.KeypadEnter) return;
                input.schedule.Execute(() =>
                {
                    SendMessage();
                    if (input.panel != null) input.Focus();
                });
                evt.StopPropagation();
            }, TrickleDown.TrickleDown);

        }
        private void BuildQuickControls(VisualElement workspace)
        {
            var controls = Element("quick-controls", workspace);
            var chat = LocalizedButton("studio.chat.compact", "Chat", () =>
            {
                bool opening = root.ClassListContains("compact-chat-collapsed");
                if (opening) ClosePanel();
                root.EnableInClassList("compact-chat-collapsed", !opening);
            }, controls);
            chat.name = "compact-chat"; LocalizeTooltip(chat, "studio.chat.showHide", "Show or hide chat");
            transparencyButton = Button("◐", ToggleCharacterOnly, controls);
            transparencyButton.name = "compact-transparency"; LocalizeTooltip(transparencyButton, "studio.quick.transparency", "Show only the character. Double-click the stage or press Ctrl+Shift+T to return.");
            compactMicrophone = Button("Mic", () => { if (voice.Listening) voice.StopListening(); else voice.StartListening(); }, controls);
            compactMicrophone.name = "compact-microphone";
            var settings = Button("", () => ShowPanel("Settings"), workspace); settings.name = "compact-settings"; settings.AddToClassList("quick-settings"); LocalizeTooltip(settings, "studio.quick.settings", "Settings");
            var icon = new Image { image = Resources.Load<Texture2D>("Sakura/Icons/settings"), pickingMode = PickingMode.Ignore }; icon.style.width = icon.style.height = 20; settings.Add(icon);
            UpdateMicrophone(voice.Listening);
        }
        /// <summary>Undoes the transparency the docked widget turns on, so the full window comes back opaque.</summary>
        private void LeaveCompanionWidget()
        {
            if (!widgetTransparency) return;
            widgetTransparency = false;
            if (!nativeWindow.Transparent) return;
            SetCharacterOnly(false);
            nativeWindow.SetTransparent(false);
            SetStatus(nativeWindow.Status);
        }

        private void ToggleTransparency()
        {
            nativeWindow.SetTransparent(!nativeWindow.TransparencyRequested);
            SetStatus(nativeWindow.Status);
        }

        private void ToggleCharacterOnly()
        {
            if (nativeWindow.Outside) { ReturnInside(); return; }
            if (characterOnly)
            {
                SetCharacterOnly(false);
                nativeWindow.SetTransparent(false);
            }
            else
            {
                nativeWindow.SetTransparent(true);
                if (nativeWindow.Transparent) SetCharacterOnly(true);
            }
            SetStatus(nativeWindow.Status);
        }

        private void SetCharacterOnly(bool value)
        {
            characterOnly = value;
            root.EnableInClassList("character-only", value);
            GetComponent<SakuraStage>()?.SetCharacterOnly(value);
            GetComponent<SakuraStageItems>()?.SetCharacterOnly(value);
            SetChromeHidden(value);
        }

        private void HandleVisibilityShortcut(bool transparency)
        {
            if (root == null || !Application.isFocused) return;
            if (nativeWindow.Outside) { ReturnInside(); return; }
            if (!transparency) { ToggleChrome(); return; }
            if (CurrentMode == "Agent" || root.focusController?.focusedElement is VisualElement focused &&
                (focused is TextField || focused.GetFirstAncestorOfType<TextField>() != null)) return;
            if (CurrentMode == "Companion" && (characterOnly || root.ClassListContains("compact")))
                ToggleCharacterOnly();
            else ToggleTransparency();
        }

        private InputAction VisibilityShortcut(string key, Action toggle)
        {
            var action = new InputAction(type: InputActionType.Button);
            action.AddCompositeBinding("ButtonWithTwoModifiers")
                .With("Modifier1", "<Keyboard>/ctrl").With("Modifier2", "<Keyboard>/shift")
                .With("Button", "<Keyboard>/" + key);
            action.performed += _ =>
            {
                if (Application.isFocused && root != null && Keyboard.current?.altKey.isPressed != true) toggle();
            };
            action.Enable();
            return action;
        }

        private void HandleCommandShortcut()
        {
            if (Application.isFocused && root != null && !ControlsHidden &&
                Keyboard.current?.altKey.isPressed != true && Keyboard.current?.shiftKey.isPressed != true &&
                root.Q("startup-chooser") == null)
                ToggleCommandPalette();
        }

        private void UpdateWindowTransparency()
        {
            root?.EnableInClassList("window-transparent", nativeWindow.Transparent);
            transparencyButton?.EnableInClassList("mode-active", nativeWindow.Transparent);
            if (characterOnly && !nativeWindow.Transparent) SetCharacterOnly(false);
        }

        public static bool CanResumeMode(string mode) => mode == "Companion" || mode == "VTuber" || mode == "Agent";
        public static string ResumeMode(string savedMode, bool windowsStartup)
        {
            if (!CanResumeMode(savedMode)) return null;
            return windowsStartup ? "Companion" : savedMode;
        }

        private void CompleteStartupSetup()
        {
            setupCompleted = true;
            SaveWorkingMode();
            SakuraSetupGuide.Attach(this, root);
        }

        private void SaveWorkingMode()
        {
            if (vtuberEdition || Application.isEditor || SakuraInstances.IsSecondary || !setupCompleted) return;
            PlayerPrefs.SetString(LastWorkingMode, CurrentMode);
            PlayerPrefs.Save();
        }

        public void SwitchMode(string mode) => SwitchMode(mode, true);

        private void SwitchMode(string mode, bool remember)
        {
            if (mode != "Companion" && meetingIndicator != null) meetingIndicator.style.display = DisplayStyle.None;
            if (mode != "Companion" && mode != "VTuber" && mode != "Agent") throw new ArgumentException("Unknown mode");
            if (vtuberEdition && mode != "VTuber") return;
            string previousMode = CurrentMode;
            if (nativeWindow.Outside) ReturnInside();
            if (characterOnly) ToggleCharacterOnly();
            nativeWindow?.SetAgentMode(mode == "Agent");
            viewport?.Expressions?.StopReplyMood();
            PanelsHidden?.Invoke();
            CurrentMode = mode;
            if (remember) SaveWorkingMode();
            if (viewport != null) viewport.TouchReactionsEnabled = mode == "Companion";
            if (liveChat.Active) liveChat.Disconnect();
            backend.SetMode(mode);
            if (mode != "Companion") avatarActions?.DisableRoom();
            if (viewport != null && viewport.Idle != null) viewport.Idle.Companion = mode == "Companion";
            ControlsHidden = false;
            chromeMotion?.Pause();
            chromeMotion = null;
            chromeVisibility = 1f;
            SettlePanelMotion();
            root.RemoveFromClassList("controls-hidden");
            ResetChromeVisuals();
            badge.text = mode.ToUpperInvariant();
            root.EnableInClassList("vtuber", mode == "VTuber");
            root.EnableInClassList("agent", mode == "Agent");
            if (mode == "Companion") chatPanel.style.display = StyleKeyword.Null;
            else chatPanel.style.display = DisplayStyle.None;
            panelEdition.text = mode == "VTuber" ? "SAKURA STUDIO" : "SAKURA COMPANION";
            appLogo.image = Resources.Load<Texture2D>(mode == "VTuber" ? "Sakura/VTuberLogo" : "Sakura/CompanionLogo");
            BuildDock();
            BuildFooter();
            root.Q("agent-workspace")?.RemoveFromHierarchy();
            if (mode == "Agent")
            {
                CurrentPanel = "Agent workspace";
                agentPanel = new SakuraAgentPanel(backend, root.Q(className: "workspace"), () => SwitchMode("Companion"));
            }
            else if (previousMode == "Agent") ClosePanel();
            else ShowPanel("Character");
        }

        public void ToggleTheme() => ApplyTheme(lightTheme ? "dark" : "light");

        public void ApplyTheme(string theme)
        {
            bool systemLight = theme == "system" && SakuraWindow.SystemUsesLightTheme();
            lightTheme = theme == "light" || theme == "system" && systemLight;
            root.EnableInClassList("light", lightTheme); RefreshIconColors();
        }

        private void FitCompactPanel()
        {
            if (!root.ClassListContains("compact") || footer.layout.height <= 0 || float.IsNaN(footer.layout.y)) return;
            // The workspace and the footer share the same bottom edge.
            panel.style.bottom = Mathf.Max(12f, root.layout.height - footer.layout.y + 10f);
        }

        private void ResizeChat()
        {
            if (chatPanel?.parent == null || chatGrip == null) return;
            bool mini = chatPanel.ClassListContains("minimized");
            bool compact = root.ClassListContains("compact");
            chatGrip.style.display = mini ? DisplayStyle.None : DisplayStyle.Flex;
            var bounds = chatPanel.parent.layout;
            if (!(bounds.width > 0 && bounds.height > 0)) return;
            float left = compact ? 74 : root.ClassListContains("labeled-navigation") ? 188 : 90;
            float right = bounds.width - 12;
            if (!compact && panel != null && !panel.ClassListContains("panel-closed") && panel.layout.x > left + 330)
                right = Mathf.Min(right, panel.layout.x - 10);
            float width = Mathf.Min(Mathf.Max(320, preferredChatSize.x), right - left);
            float height = preferredChatSize.y > 0 ? preferredChatSize.y : chatExpandedHeight;
            float available = bounds.height - (compact ? 170 : 80) - 10;
            chatPanel.style.width = compact ? new StyleLength(StyleKeyword.Null) : new StyleLength(width);
            chatPanel.style.height = mini ? 54 : Mathf.Min(Mathf.Max(230, height), Mathf.Max(100, available));
        }

        private void BuildChatGrip(VisualElement header)
        {
            var grip = chatGrip = new VisualElement { name = "chat-resize", focusable = true, tabIndex = 0 };
            header.Add(grip);
            grip.style.width = grip.style.height = 24;
            grip.style.flexShrink = 0;
            grip.style.marginLeft = 3;
            LocalizeTooltip(grip, "studio.chat.resize", "Drag to resize chat. Double-click to reset.");
            bool hot = false;
            grip.generateVisualContent += ctx =>
            {
                var painter = ctx.painter2D;
                painter.strokeColor = hot || grip.HasPointerCapture(PointerId.mousePointerId)
                    ? new Color32(255, 165, 210, 255) : new Color32(180, 171, 196, 255);
                painter.lineWidth = 1.7f;
                painter.lineCap = LineCap.Round;
                painter.BeginPath();
                for (int i = 0; i < 3; i++)
                {
                    painter.MoveTo(new Vector2(5 + 4 * i, 6));
                    painter.LineTo(new Vector2(18, 19 - 4 * i));
                }
                painter.Stroke();
            };
            grip.RegisterCallback<PointerEnterEvent>(_ => { hot = true; grip.MarkDirtyRepaint(); });
            grip.RegisterCallback<PointerLeaveEvent>(_ => { hot = false; grip.MarkDirtyRepaint(); });
            Vector2 origin = default, start = default;
            void Apply(Vector2 size)
            {
                var bounds = chatPanel.parent.layout;
                if (!root.ClassListContains("compact"))
                    preferredChatSize.x = Mathf.Clamp(size.x, 320, Mathf.Max(320, bounds.width - chatPanel.layout.x - 12));
                preferredChatSize.y = Mathf.Clamp(size.y, 230, Mathf.Max(230, chatPanel.layout.yMax - 10));
                ResizeChat();
            }
            void Save()
            {
                PlayerPrefs.SetFloat(ChatWidth, preferredChatSize.x);
                PlayerPrefs.SetFloat(ChatHeight, preferredChatSize.y);
            }
            void ResetSize()
            {
                preferredChatSize = new Vector2(340, 0);
                ResizeChat();
                Save();
            }
            grip.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button != 0) return;
                evt.StopPropagation();
                if (evt.clickCount == 2) { ResetSize(); return; }
                origin = evt.position;
                start = chatPanel.layout.size;
                grip.CapturePointer(evt.pointerId);
            });
            grip.RegisterCallback<PointerMoveEvent>(evt =>
            {
                if (!grip.HasPointerCapture(evt.pointerId)) return;
                Vector2 delta = (Vector2)evt.position - origin;
                Apply(start + new Vector2(delta.x, -delta.y));
                evt.StopPropagation();
            });
            grip.RegisterCallback<PointerUpEvent>(evt =>
            {
                if (!grip.HasPointerCapture(evt.pointerId)) return;
                grip.ReleasePointer(evt.pointerId);
                evt.StopPropagation();
            });
            grip.RegisterCallback<PointerCaptureOutEvent>(_ => { Save(); grip.MarkDirtyRepaint(); });
            grip.RegisterCallback<KeyDownEvent>(evt =>
            {
                Vector2 delta;
                switch (evt.keyCode)
                {
                    case KeyCode.LeftArrow: delta = Vector2.left; break;
                    case KeyCode.RightArrow: delta = Vector2.right; break;
                    case KeyCode.UpArrow: delta = Vector2.up; break;
                    case KeyCode.DownArrow: delta = Vector2.down; break;
                    case KeyCode.Home: ResetSize(); evt.StopPropagation(); return;
                    default: return;
                }
                Apply(chatPanel.layout.size + delta * 16);
                Save();
                evt.StopPropagation();
            });
        }

        public void ToggleChrome()
        {
            if (CurrentMode == "Agent") return;
            if (characterOnly) { ToggleCharacterOnly(); return; }
            SetChromeHidden(!ControlsHidden);
        }

        private void SetChromeHidden(bool hidden)
        {
            if (ControlsHidden == hidden) return;
            ControlsHidden = hidden;
            if (ControlsHidden) PanelsHidden?.Invoke();
            AnimateChrome();
            root.EnableInClassList("panel-open", !ControlsHidden && panel != null && !panel.ClassListContains("panel-closed"));
        }

        private void ResetChromeVisuals()
        {
            foreach (var element in new[] { root.Q(className: "header"), dock, panel, footer, chatPanel })
            {
                if (element == null) continue;
                element.style.opacity = 1;
                element.style.translate = Translate.None();
            }
        }

        private void AnimateChrome()
        {
            bool show = !ControlsHidden;
            chromeMotion?.Pause();
            chromeMotion = null;
            SettlePanelMotion();
            var items = new List<(VisualElement Element, float Dx, float Dy)>();
            void Add(VisualElement element, float dx, float dy)
            {
                if (element == null) return;
                if (!show && element.ClassListContains("panel-closed")) return;
                if (!show && element.style.display == DisplayStyle.None) return;
                items.Add((element, dx, dy));
            }
            Add(root.Q(className: "header"), 0, -12);
            Add(dock, -12, 0);
            Add(panel, 24, 0);
            Add(footer, 0, 12);
            Add(chatPanel, 0, 10);
            if (items.Count == 0) { root.EnableInClassList("controls-hidden", !show); return; }

            float start = chromeVisibility;
            float end = show ? 1f : 0f;
            float began = Time.unscaledTime;
            if (show) root.RemoveFromClassList("controls-hidden");

            void Apply(float visibility)
            {
                chromeVisibility = visibility;
                foreach (var item in items)
                {
                    item.Element.style.opacity = visibility;
                    item.Element.style.translate = new Translate(item.Dx * (1 - visibility), item.Dy * (1 - visibility));
                }
            }

            void Finish()
            {
                chromeMotion?.Pause();
                chromeMotion = null;
                chromeVisibility = end;
                root.EnableInClassList("controls-hidden", !show);
                ResetChromeVisuals();
            }

            if (!MotionAllowed || !Application.isFocused) { Finish(); return; }
            Apply(start);
            chromeMotion = root.schedule.Execute(() =>
            {
                if (!MotionAllowed || !Application.isFocused) { Finish(); return; }
                float t = Mathf.Clamp01((Time.unscaledTime - began) / .18f);
                if (t >= 1f) { Finish(); return; }
                Apply(Mathf.Lerp(start, end, t * t * (3 - 2 * t)));
            }).Every(16);
        }

        private void BuildFooter()
        {
            footer.Clear();
            footer.EnableInClassList("companion-footer", CurrentMode == "Companion");
            status = Label(CurrentMode == "VTuber"
                ? SakuraLocalization.L("studio.footer.vtuberPaused", "AI paused · choose your camera and start face, shoulder and arm tracking")
                : SakuraLocalization.L("studio.footer.talk", "Talk to Sakura…"), "status", footer);
            if (!vtuberEdition)
            {
                if (CurrentMode == "Companion") Button("Lounge", () => ShowPanel("Companion lounge"), footer);
                if (CurrentMode != "Companion")
                    LocalizedButton("studio.mode.companion", "Companion mode", () => SwitchMode("Companion"), footer);
                if (CurrentMode != "VTuber")
                    LocalizedButton("studio.mode.vtuber", "VTuber mode", () => SwitchMode("VTuber"), footer);
                if (CurrentMode != "Agent")
                    LocalizedButton("studio.mode.agent", "Agent mode", () => SwitchMode("Agent"), footer);
            }
            if (CurrentMode == "VTuber")
            {
                var start = LocalizedButton("studio.footer.startTracking", "Start tracking", () => tracking.StartTracking(), footer);
                start.AddToClassList("sakuga-primary");
                SakuraUiImpact.Attach(start);
                start.clicked += () => SakuraUiImpact.Play(start);
                LocalizedButton("studio.footer.stop", "Stop", tracking.StopTracking, footer);
                LocalizedButton("studio.footer.calibrate", "Calibrate", () => tracking.Calibrate(), footer);
                handsButton = Button("", () => {
                    tracking.SetHandsTracking(!tracking.Hands);
                    handsButton.text = tracking.Hands ? SakuraLocalization.L("studio.footer.handsOn", "Hands on") : SakuraLocalization.L("studio.footer.handsOff", "Hands off");
                }, footer);
                handsButton.name = "footer-hands-toggle";
                BindLocalization(handsButton, () => handsButton.text = tracking != null && tracking.Hands ? SakuraLocalization.L("studio.footer.handsOn", "Hands on") : SakuraLocalization.L("studio.footer.handsOff", "Hands off"));
                handsButton.text = tracking != null && tracking.Hands ? SakuraLocalization.L("studio.footer.handsOn", "Hands on") : SakuraLocalization.L("studio.footer.handsOff", "Hands off");
                LocalizedButton("studio.footer.newInstance", "New instance", () => SetStatus(SakuraInstances.Open()), footer);
            }
        }

        private void RefreshIconColors()
        {
            foreach (var item in navigation) TintDockIcon(item.Value);
            if (positionLockButton != null) TintDockIcon(positionLockButton);
            if (hideControlsButton != null) TintDockIcon(hideControlsButton);
        }

        private void TintDockIcon(Button button)
        {
            var icon = button.Q<Image>();
            if (icon == null) return;
            string tint = button.userData as string ?? "blue";
            if (tint == "picture")
            {
                if (pictureIconVariants.TryGetValue(button, out var variants))
                    icon.image = button.ClassListContains("selected") ? variants[1] : variants[0];
                icon.tintColor = Color.white; return;
            }
            string hex = DockInks.TryGetValue(tint, out string ink) ? ink : "#3184bb";
            ColorUtility.TryParseHtmlString(hex, out var color);
            icon.tintColor = color;
        }

        internal Button GuideDockButton(string panelName) => navigation.TryGetValue(panelName, out var button) ? button : null;

        internal void OpenGuidePanel(string panelName, string settingsTab)
        {
            ShowPanel(panelName, settingsTab);
            var scroll = panelBody.GetFirstAncestorOfType<ScrollView>();
            if (scroll != null) scroll.scrollOffset = Vector2.zero;
        }

        public void ShowPanel(string name) => ShowPanel(name, "General");

        public void RunBoneChatAction(bool repair, Action<string> reply)
        {
            root.Q("confirm-companion-action")?.RemoveFromHierarchy();
            bool repairable = viewport.HasAvatar && !viewport.Loading && viewport.LoadedFormat != "Live2D";
            if (repair && repairable && viewport.AvatarRoot.GetComponent<SakuraRigMonitor>() != null)
            {
                ShowPanel("Model Settings", "Bones");
                ConfirmChatAction("Run the eight-second physics bone check and save any repairs for this model?", viewport.AvatarRoot,
                    () => OpenBoneChatControls(true), reply);
            }
            else reply(OpenBoneChatControls(false));
        }

        public void RunAppChatAction(SakuraChatAction action, Action<string> reply)
        {
            root.Q("confirm-companion-action")?.RemoveFromHierarchy();
            string name = action.Name;
            if (name == "app-overview")
            {
                reply("I can guide you through Models, Camera & tracking, Voice & speech, Model Settings, Background, Streaming & output, Screen & games, Sakura Mobile, Memory & privacy, and Settings. Try ‘Open texture remapping’ or ‘Change my hair color to pink’. I ask before applying changes. Companion also supports local or cloud chat, desktop sharing and Agent tasks. VTuber mode adds streaming controls, expressions and tracking.");
                return;
            }
            if (name == "hair" || name == "restore-hair") { OfferHairColor(action, reply); return; }
            if (name == "zoom" || name == "zoom-by" || name == "reset-framing" || name == "expression" || name == "wave")
            {
                var avatar = viewport.AvatarRoot;
                if (avatar == null || viewport.Loading) { reply("Load a character in Models first, then ask again."); return; }
                if (name == "expression" || name == "wave")
                {
                    string prompt = name == "wave" ? "Play the wave animation?" : "Apply the expression “" + action.Value + "”?";
                    ConfirmChatAction(prompt, avatar, () =>
                    {
                        bool applied = name == "wave" ? avatarActions.Gesture("greeting_wave") :
                            viewport.Expressions?.ApplyByLabel(new Newtonsoft.Json.Linq.JObject { ["label"] = action.Value }) == true;
                        return applied ? (name == "wave" ? "Playing the wave animation." : "Applied the expression “" + action.Value + "”.") :
                            "That action is unavailable on the current character. Open Model Settings → Expressions & hotkeys to see available expressions.";
                    }, reply);
                    return;
                }
                if (name == "reset-framing")
                {
                    ConfirmChatAction("Reset this character’s framing to the default?", avatar, () => { viewport.ResetFraming(); return "Reset the character’s framing."; }, reply);
                    return;
                }
                float requested = int.Parse(action.Value, System.Globalization.CultureInfo.InvariantCulture);
                if (name == "zoom-by") requested += viewport.ZoomPercent;
                float zoom = Mathf.Clamp(requested, viewport.MinimumZoomPercent, viewport.MaximumZoomPercent);
                ConfirmChatAction($"Set this character’s zoom to {zoom:0}%?", avatar,
                    () => { viewport.SetZoomPercent(zoom); return $"Set the character’s zoom to {viewport.ZoomPercent:0}%."; }, reply);
                return;
            }
            if (name == "Plugins" || name == "Collab") { reply("Open VTuber mode, then choose " + name + " in its sidebar."); return; }
            if (name == "agent-help") { reply("Choose Agent mode in Companion’s bottom controls, then open Tasks to select a workspace and enter a task."); return; }
            string description = name switch
            {
                "Texture coloring" => "Choose a material or Live2D ArtMesh, pick a color, and select Apply color. On PMX or VRM you can also use Pick part on model.",
                "Texture remapping" => "Select the material or atlas. Choose a matching replacement image and select Apply replacement.",
                "Character" => "Choose a character under PMX, VRM, or Live2D. Use Upload for a local model or Cloud import for the online library.",
                "Screen & games" => "Enable Share my desktop with Sakura, then wait for Screen captured before asking about your screen.",
                "Camera" => "Choose your camera, select Start tracking, then calibrate your neutral face. Hand tracking is in the same panel.",
                "Voice & speech" => "Choose a voice, set the microphone, or change Friend and Teacher settings.",
                "Streaming & output" => "Pick an available output, then add its matching source in your streaming software.",
                "Sakura Mobile" => "Use the address and pairing details shown here in Sakura Mobile → Connect to PC.",
                "Memory & privacy" => "Review the memory controls before clearing any saved conversation memory.",
                "Background" => "Use the background, stage or prop controls to select an item and set its position.",
                "AI & LLM" => "Choose a local or cloud provider, then select an available model.",
                "converter" => "Select VRM ↔ PMX Converter, choose the source model and review the conversion report.",
                _ => ""
            };
            string tab = name == "converter" ? "Models" : name;
            string panelName = name switch
            {
                "Texture coloring" or "Texture remapping" or "Expressions & hotkeys" or "Mouth" or "Effects" => "Model Settings",
                "AI & LLM" or "Theme" or "Camera & Audio" or "Assistant" or "converter" => "Settings",
                _ => name
            };
            OpenGuidePanel(panelName, panelName == tab ? "General" : tab);
            string location = PanelTitle(panelName) + (panelName == tab ? "" : " → " + tab);
            reply("I opened " + location + "." + (description.Length == 0 ? "" : " " + description));
        }

        private void OfferHairColor(SakuraChatAction action, Action<string> reply)
        {
            if (viewport.AvatarRoot == null || viewport.Loading) { reply("Load a character in Models first, then ask again."); return; }
            var avatar = viewport.AvatarRoot;
            if (!action.TryPrepareHairTint(viewport, out string prompt, out var apply))
            {
                OpenGuidePanel("Model Settings", "Texture coloring");
                reply("I couldn’t identify a separate hair material. I opened Texture coloring so you can choose it directly. Some models combine the hair with other artwork.");
                return;
            }
            bool restore = action.Name == "restore-hair";
            ConfirmChatAction(prompt, avatar, () =>
            {
                apply();
                OpenGuidePanel("Model Settings", "Texture coloring");
                return restore ? "Restored the original hair tint." : "Saved the " + action.Value + " hair tint. Say ‘Restore original hair color’ to undo it.";
            }, reply);
        }

        private void ConfirmChatAction(string prompt, GameObject avatar, Func<string> run, Action<string> reply)
        {
            root.Q("confirm-companion-action")?.RemoveFromHierarchy();
            var overlay = Element("picker-overlay", root); overlay.name = "confirm-companion-action";
            var card = Element("confirmation-card", overlay);
            Label("Confirm Sakura action", "panel-title", card);
            Label(prompt, "description", card).enableRichText = false;
            var actions = Element("row", card);
            void Cancel() { overlay.RemoveFromHierarchy(); reply("Cancelled."); }
            var cancel = Button(SakuraLocalization.L("common.cancel", "Cancel"), Cancel, actions);
            Button("Confirm", () =>
            {
                overlay.RemoveFromHierarchy();
                if (CurrentMode != "Companion" || avatar == null || viewport.Loading || viewport.AvatarRoot != avatar)
                { reply("The active character or mode changed. Ask again to review the new action."); return; }
                try { reply(run()); }
                catch (Exception error) { Debug.LogWarning("Companion action failed: " + error.Message); reply("Sakura couldn’t complete that action. Check the model and try again."); }
            }, actions);
            overlay.RegisterCallback<KeyDownEvent>(evt => { if (evt.keyCode == KeyCode.Escape) { evt.StopPropagation(); Cancel(); } });
            cancel.Focus();
        }

        private string OpenBoneChatControls(bool repair)
        {
            if (viewport.Loading) return "The model is loading. Ask again when it finishes.";
            if (!viewport.HasAvatar)
            {
                ShowPanel("Character");
                return "Choose a PMX or VRM character in Models first.";
            }
            if (viewport.LoadedFormat == "Live2D")
            {
                ShowPanel("Model Settings", "Parameters");
                return "This character is Live2D. I opened Parameters, where you can adjust its movement controls. Bone repairs apply to PMX and VRM models.";
            }
            ShowPanel("Model Settings", "Bones");
            if (!repair) return "I opened Model Settings → Bones. Choose Fix this bone for a specific bone, or Check & repair for eight seconds for unstable physics bones.";
            var monitor = viewport.AvatarRoot.GetComponent<SakuraRigMonitor>();
            if (monitor == null) return "I opened Bones. The automatic physics check is unavailable for this model.";
            monitor.Check(true);
            return monitor.Status + " The Bones panel will show the result.";
        }

        private void ShowPanel(string name, string settingsTab)
        {
            if (root.ClassListContains("compact")) root.AddToClassList("compact-chat-collapsed");
            bool wasClosed = panel.ClassListContains("panel-closed");
            bool animate = wasClosed || panelMotion != null;
            if (name != CurrentPanel || wasClosed)
            {
                var scroll = panelBody.GetFirstAncestorOfType<ScrollView>();
                if (scroll != null) scroll.scrollOffset = Vector2.zero;
            }
            CurrentPanel = name;
            panel.RemoveFromClassList("panel-closed");
            if (wasClosed)
            {
                panel.style.opacity = 0;
                panel.style.translate = new Translate(20, 0);
            }
            if (root != null) root.EnableInClassList("panel-open", true);
            bool modelSettings = name == "Model Settings" || name == "Expressions & hotkeys";
            heading.text = PanelTitle(name);
            panelEdition.style.display = modelSettings || name == "Settings" ? DisplayStyle.None : DisplayStyle.Flex;
            bool settings = name == "Settings";
            bool closeAccent = settings || modelSettings || name == "Voice & speech";
            panelClose.EnableInClassList("close-accent", closeAccent);
            ColorUtility.TryParseHtmlString(closeAccent ? "#8fc3ff" : "#b5c1d0", out var closeTint);
            closeIcon.tintColor = closeTint;
            closeIcon.style.width = closeAccent ? 16 : 9;
            closeIcon.style.height = closeAccent ? 16 : 9;
            settingsGear.style.display = settings ? DisplayStyle.Flex : DisplayStyle.None;
            panel.EnableInClassList("model-settings-open",modelSettings);
            panelBody.Clear();
            foreach (var pair in navigation)
            {
                pair.Value.EnableInClassList("selected", pair.Key == name);
                pair.Value.EnableInClassList("selected-picture", name == "Settings" && pair.Key == name);
            }
            RefreshIconColors();
            if (name == "Character") BuildCatalog();
            else if (name == "Settings") BuildSettings(settingsTab);
            else if (name == "Expressions & hotkeys") new SakuraModelPanel(viewport, backend, panelBody, "Expressions & hotkeys");
            else if (name == "Camera" || name == "Sakura Mobile")
            {
                if (name == "Camera" && CurrentMode == "Companion") new SakuraCompanionCameraPanel(tracking, backend, panelBody);
                else new SakuraTrackingPanel(tracking, panelBody, name == "Sakura Mobile");
                if (name == "Camera") GetComponent<SakuraVmc>().BuildPanel(panelBody);
                if (name == "Camera" && CurrentMode == "Companion") SakuraLiveChat.BuildPanel(liveChat, panelBody, false);
                if (name == "Sakura Mobile") tracking.PhoneLink();
            }
            else if (name == "Streaming & output")
            {
                new SakuraOutputPanel(output, panelBody);
                if (CurrentMode == "VTuber")
                {
                    SakuraLiveChat.BuildPanel(liveChat, panelBody, true);
                    (GetComponent<SakuraVoiceChanger>() ?? gameObject.AddComponent<SakuraVoiceChanger>()).BuildPanel(panelBody);
                }
            }
            else if (name == "Background")
            {
                (GetComponent<SakuraScenePresets>() ?? gameObject.AddComponent<SakuraScenePresets>()).BuildPanel(
                    backend, viewport, GetComponent<SakuraBackdrop>(), GetComponent<SakuraStageItems>(), panelBody);
                new SakuraStagePanel(backend, viewport, panelBody, propsLibrary);
            }
            else if (name == "Collab") GetComponent<SakuraNativeCollab>().BuildPanel(panelBody);
            else if (name == "Screen & games")
            {
                screenFeatures ??= GetComponent<SakuraScreenFeatures>() ?? gameObject.AddComponent<SakuraScreenFeatures>();
                if (CurrentMode == "Companion")
                {
                    var reader = new SakuraReaderPanel(backend, panelBody, () => ShowPanel("Settings", "AI & LLM"));
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
                    if (settingsTab == "Translate") reader.ChooseAndStart();
#endif
                }
                screenFeatures.BuildPanel(backend, panelBody, () => ShowPanel("Settings", "AI & LLM"));
            }
            else if (name == "Companion lounge" && CurrentMode == "Companion")
            {
                if (Application.platform == RuntimePlatform.WindowsPlayer || Application.platform == RuntimePlatform.WindowsEditor)
                    BuildComputerUseButton(panelBody);
                var tabs = Element("row", panelBody);
                Button("Group chat", () => ShowPanel(name, "Group chat"), tabs);
                Button("Activities", () => ShowPanel(name, "Activities"), tabs);
                Button("Check-ins", () => ShowPanel(name, "Check-ins"), tabs);
                if (settingsTab == "Activities")
                {
                    if (nativeWindow.SupportsOutside)
                    {
                        var desktop = Element("card", panelBody);
                        Label("Go outside", "card-title", desktop);
                        Label("Let a rigged 3D character walk along the desktop and sit on window edges.", "description", desktop);
                        BuildOutsideControls(desktop);
                        Button(nativeWindow.WorkspacePinned ? "Unpin Companion" : "Keep Companion on top", () =>
                        {
                            nativeWindow.PinWorkspace(!nativeWindow.WorkspacePinned);
                            ShowPanel(name, "Activities");
                        }, desktop);
                    }
                    new SakuraCompanionActivity(avatarActions, panelBody);
                    new SakuraLoungeFeeding(avatarActions, panelBody);
                    new SakuraLoungeGames(avatarActions, panelBody);
                }
                else if (settingsTab == "Check-ins") checkIns.BuildPanel(panelBody);
                else (groupChat ??= new SakuraGroupChatPanel(backend)).Attach(panelBody);
            }
            else if (name == "Memory & privacy") BuildMemoryPrivacy();
            else if (name == "Voice & speech")
            {
                var captionsCard = Element("card", panelBody); LocalizedLabel("studio.captions.title", "Companion captions", "card-title", captionsCard);
                var captions = new Toggle(SakuraLocalization.L("studio.captions.show", "Show captions while Sakura speaks")) { value = companionCaptions }; captionsCard.Add(captions);
                captions.RegisterValueChangedCallback(change =>
                {
                    companionCaptions = change.newValue;
                    PlayerPrefs.SetInt("sakura.companion.captions", companionCaptions ? 1 : 0);
                });
                new SakuraSettingsPanel(backend, panelBody, ApplyTheme, "Voice", false);
                var inputCard = Element("card", panelBody); LocalizedLabel("studio.voice.micTitle", "Microphone", "card-title", inputCard);
                LocalizedButton(voice.Listening ? "studio.voice.micOn" : "studio.voice.micOff", voice.Listening ? "Microphone ON · turn off" : "Microphone OFF · turn on", () => { if (voice.Listening) voice.StopListening(); else voice.StartListening(); ShowPanel(name); }, inputCard);
                LocalizedLabel("studio.voice.holdShortcuts", "Hold Ctrl+Alt+Space to talk. Add Shift to dictate into the chat draft. Esc cancels.", "description", inputCard);
                var devices = Microphone.devices.ToList();
                if (devices.Count > 0)
                {
                    devices.Insert(0, SakuraLocalization.L("studio.voice.defaultMic", "Default microphone"));
                    var device = new DropdownField(SakuraLocalization.L("studio.voice.micTitle", "Microphone"), devices, Math.Max(0, devices.IndexOf(voice.MicrophoneDevice)));
                    device.RegisterValueChangedCallback(evt => { voice.StopListening(); voice.MicrophoneDevice = device.index == 0 ? "" : device.value; }); inputCard.Add(device);
                }
                Label(SakuraLocalization.L("studio.voice.micDescription", "Speech recognition uses your saved language and recognised-voice settings. Configure the optional offline wake pack under Settings → General → Hands-free listening."), "description", inputCard);
                new SakuraPerformancePanel(backend, viewport, voice, panelBody);
                if (!vtuberEdition && CurrentMode == "Companion")
                {
                    discretion.Build(panelBody);
                    new SakuraMeetingPanel(backend, panelBody, recording => meetingIndicator.style.display =
                        recording ? DisplayStyle.Flex : DisplayStyle.None);
                }
            }
            else if (name == "Model Settings")
            {
                new SakuraModelPanel(viewport, backend, panelBody, settingsTab == "General" ? null : settingsTab);
            }
            else if (name == "Plugins")
            {
                (GetComponent<SakuraPluginBridge>() ?? gameObject.AddComponent<SakuraPluginBridge>()).BuildPanel(panelBody);
                SakuraCubismSync.BuildPanel(backend, viewport, panelBody);
                GetComponent<SakuraExportWatch>().BuildPanel(panelBody);
            }
            else
            {
                Label(name, "card-title", panelBody);
                Label(SakuraLocalization.L("studio.status.featurePending", "This feature is available in the original Sakura app. Its native Unity implementation is pending."), "description", panelBody);
                Label(SakuraLocalization.L("studio.status.migrationNote", "Migration preserves the existing source and personal assets until full verification and your approval."), "description", panelBody);
            }
            if (animate) AnimatePanel(false);
        }

        private void SettlePanelMotion()
        {
            panelMotion?.Pause();
            panelMotion = null;
            if (panel == null) return;
            if (panelClosing)
            {
                panel.AddToClassList("panel-closed");
                root.EnableInClassList("panel-open", false);
            }
            panelClosing = false;
            panel.style.opacity = 1;
            panel.style.translate = Translate.None();
        }

        private void AnimatePanel(bool closing)
        {
            panelMotion?.Pause();
            panelClosing = closing;
            if (!MotionAllowed || !Application.isFocused || ControlsHidden) { SettlePanelMotion(); return; }
            float opacity = panel.style.opacity.value;
            float offset = panel.style.translate.value.x.value;
            float began = Time.unscaledTime;
            float duration = closing ? .14f : .18f;
            panelMotion = panel.schedule.Execute(() =>
            {
                float t = Mathf.Clamp01((Time.unscaledTime - began) / duration);
                if (t >= 1f || !MotionAllowed || !Application.isFocused) { SettlePanelMotion(); return; }
                float p = t * t * (3 - 2 * t);
                panel.style.opacity = Mathf.Lerp(opacity, closing ? 0f : 1f, p);
                panel.style.translate = new Translate(Mathf.Lerp(offset, closing ? 20f : 0f, p), 0);
            }).Every(16);
        }

        private void ClosePanel()
        {
            if (panelClosing || panel.ClassListContains("panel-closed")) return;
            PanelsHidden?.Invoke();
            foreach (var button in navigation.Values) { button.RemoveFromClassList("selected"); button.RemoveFromClassList("selected-picture"); }
            RefreshIconColors();
            AnimatePanel(true);
        }

        private void ToggleCommandPalette()
        {
            void Close() { commandPalette?.RemoveFromHierarchy(); commandPalette = null; }
            if (commandPalette != null) { Close(); return; }

            var actions = new List<(string label, Action run)>();
            foreach (string key in navigation.Keys)
            {
                string panelName = key;
                actions.Add((PanelTitle(panelName), () => ShowPanel(panelName)));
            }
            if (CurrentMode == "Companion")
            {
                actions.Add(("Companion lounge", () => ShowPanel("Companion lounge")));
                if (nativeWindow.SupportsOutside)
                {
                    actions.Add(("Go outside", GoOutside));
                    actions.Add(("Go outside settings", () => ShowPanel("Companion lounge", "Activities")));
                }
            }
            if (CurrentMode != "Agent") actions.Insert(0, (SakuraLocalization.L("guide.title", "Setup guide"), OpenSetupGuide));
            if (CurrentMode != "Agent")
            {
                actions.Add(("Repair character", ShowCharacterRepair));
                actions.Add((SakuraLocalization.L("startup.trySample", "Try sample avatar"), () => _ = TrySampleAvatar()));
            }
            if (!vtuberEdition)
            {
                actions.Add((SakuraLocalization.L("startup.reopenSetup", "AI setup and mode selection"), OpenStartupSetup));
                actions.Add(("Companion mode", () => SwitchMode("Companion")));
                actions.Add(("VTuber mode", () => SwitchMode("VTuber")));
                actions.Add(("Agent mode", () => SwitchMode("Agent")));
                actions.Add(("Help me with this screen", () => DraftAgentHelp("Help me with the Sakura screen I describe below. Ask which window I want you to inspect. Explain what you see and propose the next click for my review before interacting.\n\nWhat I need help with: ")));
                actions.Add(("Diagnose Sakura", () => DraftAgentHelp("Use Sakura's app diagnostics to investigate the problem described below. Explain what you find, then propose the smallest repair for my review. Keep backups and verify the same symptom after an approved repair.\n\nProblem: ")));
                actions.Add(("Game companion settings", () =>
                {
                    if (CurrentMode != "Companion") SwitchMode("Companion");
                    OpenGuidePanel("Settings", "AI & LLM");
                }));
                actions.Add(("AI VTuber cohost", () =>
                {
                    if (CurrentMode != "Companion") SwitchMode("Companion");
                    ShowPanel("Camera");
                    var cohost = panelBody.Q("live-chat-controls");
                    cohost?.schedule.Execute(() => cohost.GetFirstAncestorOfType<ScrollView>()?.ScrollTo(cohost)).StartingIn(1);
                }));
                actions.Add(("Meeting notes", () =>
                {
                    SwitchMode("Companion");
                    ShowPanel("Voice & speech");
                    var notes = panelBody.Q(SakuraMeetingPanel.CardName);
                    notes?.schedule.Execute(() => notes.GetFirstAncestorOfType<ScrollView>()?.ScrollTo(notes)).StartingIn(1);
                }));
            }

            commandPalette = new VisualElement();
            commandPalette.style.position = Position.Absolute;
            commandPalette.style.left = commandPalette.style.top = commandPalette.style.right = commandPalette.style.bottom = 0;
            commandPalette.style.backgroundColor = new Color(0, 0, 0, .68f);
            commandPalette.style.alignItems = Align.Center;
            commandPalette.RegisterCallback<ClickEvent>(evt =>
            {
                if (evt.target == commandPalette) Close();
            });
            root.Add(commandPalette);
            var box = Element("card", commandPalette);
            box.AddToClassList("command-palette");
            box.style.width = new Length(85, LengthUnit.Percent);
            box.style.maxWidth = 480; box.style.maxHeight = new Length(85, LengthUnit.Percent); box.style.marginTop = 52;
            var header = Element("command-palette-header", box);
            LocalizedLabel("studio.commands.title", "Commands", "card-title", header);
            var close = Button("×", Close, header);
            LocalizeTooltip(close, "common.close", "Close");
            close.AddToClassList("command-palette-close");
            var search = new TextField();
            LocalizePlaceholder(search, "studio.commands.search", "Find a Sakura command…");
            LocalizeTooltip(search, "studio.commands.shortcut", "Find a Sakura command · Ctrl+K");
            box.Add(search);
            var results = new ScrollView(); results.style.flexShrink = 1; box.Add(results);
            results.AddToClassList("command-palette-results");
            results.AddToClassList("panel-scroll");
            var matches = new List<(string label, Action run)>();
            void Run(Action action) { Close(); action(); }
            void Render()
            {
                string query = (search.value ?? "").Trim();
                matches.Clear();
                matches.AddRange(actions.Where(action => action.label.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0));
                results.Clear();
                foreach (var action in matches)
                    Button(action.label, () => Run(action.run), results).AddToClassList("command-palette-result");
                if (matches.Count == 0)
                    LocalizedLabel("studio.commands.empty", "No matching commands.", "description", results);
            }
            search.RegisterValueChangedCallback(_ => Render());
            commandPalette.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode == KeyCode.Escape) { Close(); evt.StopPropagation(); }
                else if (evt.target == search || search.Contains(evt.target as VisualElement))
                {
                    if (matches.Count > 0 && (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter))
                    { Run(matches[0].run); evt.StopPropagation(); }
                }
            }, TrickleDown.TrickleDown);
            Render();
            search.schedule.Execute(() => { if (search.panel != null) search.Focus(); });
        }

        private void OpenPmxTool(string tool)
        {
            if (viewport.LoadedFormat != "PMX") { SetStatus(SakuraLocalization.L("studio.status.selectPmx", "Select a PMX model first.")); return; }
            backend.RunPmxTool(tool, viewport.LoadedModelPath, (json, error) => SetStatus(error ?? (tool == "mmd" ? "MikuMikuDance." : "PMX Editor.")));
        }

        private void RefreshMemory()
        {
            backend.Api("/api/unity/start-services", "{}", (_, error) =>
            {
                if (error != null) { SetStatus(error); return; }
                backend.Api("/api/refresh-memory", "{}", (json, failure) => SetStatus(failure ?? SakuraLocalization.L("studio.status.memoryRefreshed", "Memory refreshed.")));
            });
        }

        private void ConfirmClearMemory()
        {
            root.Q("confirm-clear-memory")?.RemoveFromHierarchy();
            var overlay = Element("picker-overlay", root); overlay.name = "confirm-clear-memory";
            var card = Element("confirmation-card", overlay);
            Label(SakuraLocalization.L("studio.confirm.clearTitle", "Clear memory?"), "panel-title", card);
            Label(SakuraLocalization.L("studio.confirm.clearDescription", "This clears saved conversation memory on this computer. Imported models, voices and artwork are kept."), "description", card);
            var actions = Element("row", card);
            Button(SakuraLocalization.L("common.cancel", "Cancel"), () => overlay.RemoveFromHierarchy(), actions);
            var confirm = Button(SakuraLocalization.L("studio.confirm.clear", "Clear memory"), () => {}, actions);
            confirm.clicked += () =>
            {
                confirm.SetEnabled(false);
                // Drop queued input first so the interrupt cannot flush it as a new chat.
                clearQueuedChatMessage?.Invoke();
                backend.InterruptChat();
                voice.StopSpeaking();
                backend.Api("/api/unity/start-services", "{}", (_, error) =>
                {
                    if (error != null) { SetStatus(error); confirm.SetEnabled(true); return; }
                    backend.Api("/api/clear", "{}", (json, failure) =>
                    {
                        if (failure != null) { SetStatus(failure); confirm.SetEnabled(true); return; }
                        historyGeneration++;
                        historyBefore = 0;
                        historyLoaded = true;
                        copyingHistory = historyLoading = false;
                        olderMessages = null;
                        messages.Clear(); BuildTypingIndicator(); overlay.RemoveFromHierarchy(); ReceiveReply(SakuraLocalization.L("studio.status.memoryCleared", "Memory cleared. What would you like to talk about next?"));
                    });
                });
            };
        }

        private void BuildMemoryPrivacy()
        {
            var card = Element("card", panelBody);
            Label(SakuraLocalization.L("studio.memory.title", "Memory & privacy"), "card-title", card);
            Button(SakuraLocalization.L("studio.memory.clear", "Clear memory"), ConfirmClearMemory, card);
            Label(SakuraLocalization.L("studio.memory.description", "Clearing memory forgets saved conversations on this computer. Imported models, voices and artwork are kept."), "description", card);
            card = Element("card", panelBody);
            Label(SakuraLocalization.L("studio.motion.title", "Movement & dance"), "card-title", card);
            var motions = new DropdownField(SakuraLocalization.L("studio.motion.motion", "Motion"), new List<string> { "groove", "step", "wave", "twist", "disco", "march" }, 0); card.Add(motions);
            var actions = Element("row", card);
            Button(SakuraLocalization.L("studio.motion.dance", "Dance"), () =>
            {
                avatarActions.TrackingOwnsMotion = tracking.Source != SakuraTracking.InputSource.Off;
                if (!avatarActions.Gesture(motions.value)) SetStatus(SakuraLocalization.L("studio.status.noRig", "Choose a rigged character and stop camera tracking first."));
            }, actions);
            Button(SakuraLocalization.L("studio.motion.stopDance", "Stop dance"), avatarActions.Stop, actions);
            card = Element("card", panelBody);
            screenFeatures ??= GetComponent<SakuraScreenFeatures>() ?? gameObject.AddComponent<SakuraScreenFeatures>();
            screenFeatures.BuildPanel(backend, card);
            card = Element("card", panelBody);
            Label(SakuraLocalization.L("studio.stageItems.title", "Stage & extras"), "card-title", card);
            var stages = Element("row", card);
            Button(SakuraLocalization.L("studio.stageItems.stages", "3D stages"), () => ShowStageLibrary(false), stages);
            Button(SakuraLocalization.L("studio.stageItems.tools", "Tools & Props"), () => ShowStageLibrary(true), stages);
            Button(SakuraLocalization.L("studio.stageItems.imageItems", "Image & Live2D items"), () => ShowPanel("Background"), stages);
            Label(SakuraLocalization.L("studio.stageItems.description", "Open the background panel to add scenery and items alongside your character."), "description", card);
        }

        private void ShowStageLibrary(bool props)
        {
            propsLibrary = props;
            ShowPanel("Background");
        }

        private void BuildOutsideControls(VisualElement parent)
        {
            var sizing = Element("size-row", parent);
            Label("Size", "size-label", sizing);
            var slider = new SakuraSlider(80, 175) { name = "outside-size-slider" };
            slider.SetValueWithoutNotify(outsideSize * 100);
            sizing.Add(slider);
            var value = Label($"{Mathf.RoundToInt(slider.value)}%", "size-value", sizing);
            slider.RegisterValueChangedCallback(change =>
            {
                outsideSize = change.newValue / 100;
                value.text = $"{Mathf.RoundToInt(change.newValue)}%";
                PlayerPrefs.SetFloat(OutsideSizePreference, outsideSize);
            });

            void Option(string title, bool enabled, string preference, Action<bool> apply)
            {
                var toggle = new Toggle(title) { value = enabled };
                toggle.RegisterValueChangedCallback(change =>
                {
                    apply(change.newValue);
                    PlayerPrefs.SetInt(preference, change.newValue ? 1 : 0);
                });
                parent.Add(toggle);
            }

            Option("Roam on the desktop", outsideRoam, OutsideRoamPreference, value => outsideRoam = value);
            Option("Walk on window edges", outsideWindows, OutsideEdgesPreference, value => outsideWindows = value);
            Option("Sit on window edges", outsideSit, OutsideSitPreference, value => outsideSit = value);
            Option("Play idle activities automatically", outsideIdle, OutsideIdlePreference, value => outsideIdle = value);
            var activities = new DropdownField("Start with", OutsideStartActivities.Select(item => item.Label).ToList(),
                outsideStartActivity) { name = "outside-start-activity" };
            activities.RegisterValueChangedCallback(_ => outsideStartActivity = activities.index);
            parent.Add(activities);
            Label("Shift + drag to move. Shift + right-click on a ledge to nudge. Right-click to come back.", "description", parent);
            Button("Go outside", GoOutside, parent);
            Label("Right-click the desktop character to return. Hold Shift and drag to move her.", "description", parent);
        }

        private void GoOutside()
        {
            if (CurrentMode != "Companion" || !nativeWindow.SupportsOutside || nativeWindow.Outside) return;
            var priorFraming = viewport.PluginPosition();
            if (viewport.Loading || viewport.AvatarRoot == null || viewport.LoadedFormat == "Live2D" ||
                tracking.Source != SakuraTracking.InputSource.Off || !avatarActions.BeginDesktopPose())
            {
                SetStatus("Go outside needs a rigged PMX or VRM character with tracking turned off.");
                return;
            }
            outsidePriorTransparency = nativeWindow.TransparencyRequested;
            outsidePriorChrome = ControlsHidden;
            outsidePriorLock = viewport.PositionLocked;
            outsideAvatar = viewport.AvatarRoot;
            outsideFraming = priorFraming;
            nativeWindow.SetTransparent(true);
            if (!nativeWindow.BeginOutside(outsideSize))
            {
                string problem = nativeWindow.Status;
                avatarActions.EndDesktopPose();
                if (outsideFraming != null) viewport.PluginMove(outsideFraming);
                outsideAvatar = null;
                outsideFraming = null;
                nativeWindow.SetTransparent(outsidePriorTransparency);
                SetStatus(problem);
                return;
            }
            PlayerPrefs.Save();
            outsideMotion = 0;
            if (outsideStartActivity == 1) avatarActions.WaveOutside();
            else if (outsideStartActivity > 1 && outsideStartActivity < OutsideStartActivities.Length)
                avatarActions.ChooseDesktopActivity(OutsideStartActivities[outsideStartActivity].Activity);
            outsideStartActivity = 0;
            viewport.ResetFraming();
            viewport.PositionLocked = true;
            ClosePanel();
            root.EnableInClassList("outside", true);
            SetCharacterOnly(true);
        }

        private void ReturnInside()
        {
            if (nativeWindow == null || !nativeWindow.Outside) return;
            nativeWindow.EndOutside();
            avatarActions.EndDesktopPose();
            if (!viewport.Loading && viewport.AvatarRoot == outsideAvatar && outsideFraming != null)
                viewport.PluginMove(outsideFraming);
            outsideAvatar = null;
            outsideFraming = null;
            viewport.PositionLocked = outsidePriorLock;
            root.EnableInClassList("outside", false);
            SetCharacterOnly(false);
            SetChromeHidden(outsidePriorChrome);
            nativeWindow.SetTransparent(outsidePriorTransparency);
        }

        private void Update()
        {
            discretion ??= new SakuraDiscretion();
            discretion.Tick(!vtuberEdition && CurrentMode == "Companion",
                meetingIndicator != null && meetingIndicator.style.display.value == DisplayStyle.Flex);
            if (backend != null && backend.Quiet != discretion.Quiet)
            {
                backend.Quiet = discretion.Quiet;
                Debug.Log("[Quiet] Text only: " + backend.Quiet);
                if (backend.Quiet) voice?.StopSpeaking();
            }
            if (nativeWindow?.Outside == true)
            {
                if (!nativeWindow.Transparent || viewport.Loading || viewport.AvatarRoot != outsideAvatar ||
                    tracking.Source != SakuraTracking.InputSource.Off ||
                    (Application.isFocused && Keyboard.current?.escapeKey.wasPressedThisFrame == true)) ReturnInside();
                else
                {
                    if (voice.Speaking) avatarActions.WakeDesktopNap();
                    float dt = Mathf.Min(Time.unscaledDeltaTime, .05f);
                    bool airborne = nativeWindow.OutsideAirborne;
                    float anchor = avatarActions.UpdateDesktopPose(outsideSit && nativeWindow.OutsideOnWindow, airborne, outsideMotion, outsideIdle && !discretion.Quiet,
                        nativeWindow.OutsideAttention, dt);
                    outsideMotion = nativeWindow.UpdateOutside(anchor, !discretion.Quiet && outsideRoam && !avatarActions.DesktopActivityHoldsPosition,
                        outsideWindows, dt, avatarActions.DesktopNapNeedsSpace && (!outsideSit || !nativeWindow.OutsideOnWindow));
                    // Nudgeling-style reactions to the window physics
                    if (nativeWindow.PhysicsState != OutsidePhysicsState.None)
                        avatarActions.ApplyOutsidePhysics(nativeWindow.PhysicsState, nativeWindow.PhysicsPhase,
                            nativeWindow.OutsidePhysicsRide, nativeWindow.OutsidePhysicsSide);
                }
            }
            checkIns.Tick(!discretion.Quiet && setupCompleted && nativeWindow?.Outside != true && CurrentMode == "Companion" && !vtuberEdition && !SakuraInstances.IsSecondary && Application.isFocused,
                backend == null || !backend.Connected || backend.Busy || backend.AwaitingReply ||
                voice == null || voice.Speaking || voice.SpeechInputBusy || voice.InputLevel > .008f || avatarActions?.Sleeping == true,
                ReceiveReply);
            if (companionCaption != null)
            {
                string caption = companionCaptions && CurrentMode == "Companion" && !characterOnly && voice != null && voice.Speaking ? voice.SpokenCaption ?? "" : "";
                if (companionCaption.text != caption)
                {
                    companionCaption.text = caption;
                    companionCaption.style.display = caption.Length == 0 ? DisplayStyle.None : DisplayStyle.Flex;
                }
            }
            if (output != null)
                output.SetDesktopState(CurrentMode == "Companion" && root.ClassListContains("compact"),
                    Application.isFocused, nativeWindow != null && nativeWindow.IsMinimized,
                    (vmc != null && vmc.Sending) || (pluginBridge != null && pluginBridge.Connected));
            if (!splashDismissed && (backend.Connected || Time.unscaledTime >= splashDeadline))
                DismissSplash();
            if (splashDismissed) UpdateServiceRecovery();
            if (!voicePrepStarted && setupCompleted && CurrentMode == "Companion" && backend != null && backend.Connected && !vtuberEdition && !SakuraInstances.IsSecondary)
            {
                voicePrepStarted = true;
                backend.BeginStartupGreeting();
                StartVoicePrep();
            }
            if (voicePrepStarted && !viewport.Loading && (viewport.HasAvatar || !initialCatalog))
                backend.NotifyRendererReady();
            if (!historyLoaded && !historyLoading && Time.unscaledTime >= nextHistoryLoad && backend.Connected &&
                setupCompleted && CurrentMode == "Companion" && !vtuberEdition)
                LoadChatHistory();
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
            SakuraBrowserPreview.UpdateAll();
#endif
            if (avatarActions != null) avatarActions.TrackingOwnsMotion = tracking != null && tracking.Source != SakuraTracking.InputSource.Off;
            if (handsButton != null && tracking != null)
            {
                string key = tracking.Hands ? "studio.footer.handsOn" : "studio.footer.handsOff";
                string text = SakuraLocalization.L(key, tracking.Hands ? "Hands on" : "Hands off");
                if (handsButton.text != text) handsButton.text = text;
            }
            if (captureStatus != null && screenFeatures != null)
            {
                if (captureStatus.text != screenFeatures.Status) captureStatus.text = screenFeatures.Status;
                captureIndicator.EnableInClassList("capture-indicator-active", screenFeatures.ScreenEnabled);
                captureIndicator.EnableInClassList("capture-indicator-starting", screenFeatures.IsStarting);
            }
            if (positionLockButton != null && viewport != null &&
                positionLockButton.ClassListContains("selected") != viewport.PositionLocked)
            {
                positionLockButton.EnableInClassList("selected", viewport.PositionLocked);
                positionLockButton.tooltip = viewport.PositionLocked ? SakuraLocalization.L("studio.dock.unlock", "Unlock model position") : SakuraLocalization.L("studio.dock.lock", "Lock model position");
            }
            bool reduced = !MotionAllowed;
            if (root.ClassListContains("reduced-motion") != reduced) root.EnableInClassList("reduced-motion", reduced);
        }

        private void OpenStartupSetup() => SakuraStartupChooser.Attach(this, backend, CompleteStartupSetup, quitOnClose: false);

        internal async Task TrySampleAvatar()
        {
            if (!setupCompleted && !vtuberEdition && CurrentMode != "VTuber") SwitchMode("VTuber", false);
            if (!splashDismissed) DismissSplash();
            await viewport.LoadModel(backend.SourceFolder, SakuraAvatarViewport.SampleAvatar);
        }

        private void BuildComputerUseButton(VisualElement parent)
        {
            var launch = Button("", () =>
            {
                SwitchMode("Agent", remember: false);
                agentPanel?.DraftDesktopTask();
            }, parent);
            launch.name = "lounge-computer-use";
            LocalizeTooltip(launch, "studio.lounge.desktopHint", "Describe what Sakura should do on this PC, then start the task.");
            launch.style.flexDirection = FlexDirection.Row;
            launch.style.alignItems = Align.Center;
            launch.style.justifyContent = Justify.Center;
            launch.style.minHeight = 42;
            launch.style.marginBottom = 8;
            var icon = new VisualElement { pickingMode = PickingMode.Ignore };
            icon.style.width = icon.style.height = 24;
            icon.style.marginRight = 7;
            icon.generateVisualContent += context =>
            {
                var p = context.painter2D;
                p.fillColor = launch.resolvedStyle.color;
                p.BeginPath();
                p.MoveTo(new Vector2(3, 4));
                p.LineTo(new Vector2(19, 12));
                p.LineTo(new Vector2(12, 14));
                p.LineTo(new Vector2(9, 21));
                p.ClosePath();
                p.Fill();
                p.BeginPath();
                p.MoveTo(new Vector2(17, 1));
                p.QuadraticCurveTo(new Vector2(17, 5), new Vector2(22, 6));
                p.QuadraticCurveTo(new Vector2(17, 6), new Vector2(17, 11));
                p.QuadraticCurveTo(new Vector2(16, 6), new Vector2(12, 6));
                p.QuadraticCurveTo(new Vector2(16, 5), new Vector2(17, 1));
                p.Fill();
            };
            launch.Add(icon);
            var caption = new Label { pickingMode = PickingMode.Ignore };
            launch.Add(caption);
            BindLocalization(caption, () => caption.text = SakuraLocalization.L("studio.lounge.desktop", "Computer use"));
        }

        private void OpenSetupGuide() => SakuraSetupGuide.Attach(this, root).Open();

        private void DraftAgentHelp(string instructions)
        {
            if (CurrentMode != "Agent") SwitchMode("Agent");
            agentPanel?.DraftHelpTask(instructions);
        }

        private void BuildSettings(string initialTab)
        {
            new SakuraSettingsPanel(backend, panelBody, ApplyTheme, initialTab, true, modelsHost =>
            {
                var converter = new Foldout { text = "VRM ↔ PMX Converter", value = false };
                modelsHost.Add(converter);
                new SakuraModelConverterPanel(backend, catalog, viewport.LoadedModelPath, converter, backend.RefreshCatalog, ReceiveImportedModel);
            });
            if (!vtuberEdition)
                LocalizedButton("startup.reopenSetup", "AI setup and mode selection", OpenStartupSetup, panelBody);
            LocalizedButton("studio.settings.replaySetup", "Replay quick setup", OpenSetupGuide, panelBody);
        }

        private void HandleCatalogFailure() => catalogFailed = true;

        private void BuildServiceRecovery()
        {
            serviceRecovery = Element("service-recovery", root);
            serviceRecovery.style.display = DisplayStyle.None;
            serviceRecoveryText = Label("", "service-recovery-text", serviceRecovery);
            serviceRetry = LocalizedButton("studio.recovery.retry", "Retry", () =>
            {
                if (!backend.Connected) backend.Connect();
                if (initialCatalog || catalogFailed) backend.RefreshCatalog();
            }, serviceRecovery);
        }

        private void UpdateServiceRecovery()
        {
            string key = !backend.Connected
                ? (backend.Connecting ? "connecting" : "offline")
                : backend.CatalogLoading && ((initialCatalog && catalog.Length == 0) || catalogFailed) ? "loadingLibrary" : catalogFailed ? "libraryFailed" : "";
            if (ControlsHidden || output?.CaptureActive == true || key == "loadingLibrary" || key == "connecting") key = "";
            if (key == recoveryKey) return;
            recoveryKey = key;
            serviceRecovery.style.display = key.Length == 0 ? DisplayStyle.None : DisplayStyle.Flex;
            if (key.Length == 0) return;
            string message = key switch
            {
                "connecting" => "Connecting to Sakura services. Local controls are available.",
                "offline" => "Sakura services are offline. Local controls are available.",
                "loadingLibrary" => "Reading your model library…",
                _ => "The model library could not be refreshed."
            };
            serviceRecoveryText.text = SakuraLocalization.L("studio.recovery." + key, message);
            serviceRetry.SetEnabled(key == "offline" || key == "libraryFailed");
        }

        private void BuildSplash()
        {
            splashDeadline = Time.unscaledTime + .75f;
            splash = Element("splash", root); splash.name = "startup-splash";
            splashLogo = new Image { image = Resources.Load<Texture2D>(vtuberEdition ? "Sakura/VTuberLogo" : "Sakura/CompanionLogo"), pickingMode = PickingMode.Ignore };
            splashLogo.AddToClassList("splash-logo"); splash.Add(splashLogo);
            Label(vtuberEdition ? "Sakura Studio" : "Sakura Companion", "splash-title", splash);
            var track = Element("splash-track", splash);
            splashFill = Element("splash-track-fill", track);
            Label(SakuraLocalization.L("studio.splash.preparing", "Preparing your workspace…"), "splash-label", splash);
            splashAnimation = splash.schedule.Execute(() =>
            {
                float t = Time.realtimeSinceStartup;
                float wave = Mathf.Sin(t * (2 * Mathf.PI / 1.8f));
                splashLogo.style.opacity = 0.8f + 0.2f * wave;
                float s = 0.98f + 0.02f * wave;
                splashLogo.style.scale = new Scale(new Vector3(s, s, 1));
                float p = (t % 1.2f) / 1.2f;
                splashFill.style.translate = new Translate(Mathf.Lerp(-126, 415, p), 0);
            }).Every(40);
        }

        private void DismissSplash()
        {
            splashDismissed = true;
            splashAnimation?.Pause();
            splash?.RemoveFromHierarchy();
            splash = null;
        }

        private void BuildVoiceModal()
        {
            voiceModal = Element("voice-modal", root); voiceModal.name = "kokoro-loading-modal";
            voiceModal.style.display = DisplayStyle.None;
            var card = Element("voice-card", voiceModal);
            var header = Element("voice-card-header", card);
            Label(SakuraLocalization.L("studio.voiceModal.title", "Preparing local voices"), "voice-card-title", header);
            var body = Element("voice-card-body", card);
            voiceMessage = Label(SakuraLocalization.L("studio.voiceModal.loading", "Loading Kokoro speech…"), "voice-message", body);
            var bar = Element("voice-bar", body); Element("voice-bar-fill", bar);
            Label(SakuraLocalization.L("studio.voiceModal.hint", "Speech runs on your PC. If files are missing, the first setup downloads about 121 MB. No API key is needed."), "voice-hint", body);
            var close = Button(SakuraLocalization.L("common.close", "Close"), EndVoicePrep, body);
            close.AddToClassList("voice-close");
        }

        private void StartVoicePrep()
        {
            backend.WarmVoiceServices();
            voicePoll = root.schedule.Execute(PollVoiceStatus).Every(750);
            backend.Api("/api/tts/kokoro?startup=true", "{}", (_, error) =>
            {
                if (this == null || !isActiveAndEnabled) return;
                bool monitoring = voicePoll != null;
                EndVoicePrep();
                if (monitoring && error != null && CurrentMode == "Companion") SetStatus(error);
            });
        }

        private void PollVoiceStatus()
        {
            if (this == null || !isActiveAndEnabled) return;
            if (CurrentMode != "Companion") { EndVoicePrep(); return; }
            backend.Api("/api/tts/kokoro", null, (json, error) =>
            {
                if (this == null || !isActiveAndEnabled || voicePoll == null || CurrentMode != "Companion" || error != null) return;
                var state = JObject.Parse(json);
                bool downloading = (string)state["phase"] == "downloading";
                voiceModal.style.display = downloading ? DisplayStyle.Flex : DisplayStyle.None;
                if (downloading) voiceMessage.text = ((string)state["message"] ?? "") + " " + (state.Value<int?>("progress") ?? 0) + "%";
            });
        }

        private void EndVoicePrep()
        {
            voicePoll?.Pause();
            voicePoll = null;
            voiceModal.style.display = DisplayStyle.None;
        }

        private void BuildCatalog()
        {
            var report = new Foldout { name = "model-import-report", text = "Model health & repair", value = viewport.LastImportError != null };
            report.AddToClassList("card");
            var details = Label(ImportHealthText(), "description", report);
            details.name = "model-import-details"; details.style.whiteSpace = WhiteSpace.Normal;
            var repairs = Element("model-repair-controls", report); repairs.name = "model-repair-controls";
            BuildCharacterRepair(repairs);
            panelBody.Add(report);
            catalogSelectionLabels.Clear();
            var card = Element("card", panelBody);
            LocalizedLabel("studio.catalog.title", "Browse characters", "card-title", card);
            LocalizedButton("startup.trySample", "Try sample avatar",
                () => _ = viewport.LoadModel(backend.SourceFolder, SakuraAvatarViewport.SampleAvatar), card);
            if (catalog.Length == 0 && !backend.CatalogLoading)
            {
                var migration = new Foldout { text = SakuraLocalization.L("studio.catalog.bringLibrary", "Bring my existing Sakura library"), value = true };
                card.Add(migration);
                SakuraLibraryMigrationPanel.Build(migration, backend);
            }
            var query = new TextField { value = search }; query.AddToClassList("search");
            query.tooltip = SakuraLocalization.L("studio.catalog.searchTooltip", "Search by model name or folder"); card.Add(query);
            query.textEdition.placeholder = SakuraLocalization.L("studio.catalog.searchPlaceholder", "Search your characters…");
            var result = new ScrollView(ScrollViewMode.Vertical); result.AddToClassList("search-results"); card.Add(result);
            Action populateSearch = () =>
            {
                result.contentContainer.Clear();
                result.scrollOffset = Vector2.zero;
                string term = (search ?? "").Trim();
                result.style.display = term.Length == 0 ? DisplayStyle.None : DisplayStyle.Flex;
                if (string.IsNullOrWhiteSpace(search)) return;
                var entries = catalog.Where(item =>
                    (item.name.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0 ||
                     item.path.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0)).OrderByDescending(item => string.Equals(item.name, term, StringComparison.OrdinalIgnoreCase)).Take(150).ToArray();
                for (int index = 0; index < entries.Length; index++)
                {
                    var entry = entries[index];
                    var row = Element("model-row", result.contentContainer);
                    var choose = Button(entry.format + " · " + entry.name, () => _ = LoadCharacterWithComments(entry.path), row);
                    Label(entry.path, "model-path", row);
                    if (thumbnailWorker != null && index < 30) thumbnailWorker.Bind(choose, entry.path);
                }
                if (entries.Length == 0) Label("No " + SakuraLocalization.L("studio.catalog.noMatch", "models match this search."), "description", result.contentContainer);
            };
            foreach (string type in new[] { "PMX", "VRM", "Live2D" })
            {
                string kind = type;
                var select = Button("", () => ShowLocalPicker(kind), card); select.AddToClassList("model-select");
                select.name = "select-" + kind.ToLowerInvariant(); select.tooltip = kind + " " + SakuraLocalization.L("studio.catalog.characters", "characters");
                var loaded = catalog.FirstOrDefault(entry => entry.path == viewport.LoadedModelPath && entry.format == kind);
                catalogSelectionLabels[kind] = Label(loaded == null ? type : type + " · " + loaded.name, "model-select-label", select); Label("▾", "model-select-arrow", select);
            }
            var refreshSearch = query.schedule.Execute(populateSearch).StartingIn(120);
            refreshSearch.Pause();
            query.RegisterValueChangedCallback(args => { search = args.newValue; refreshSearch.ExecuteLater(120); });
            Label(SakuraLocalization.L("studio.catalog.selectDescription", "Select a character above, or import a complete model package below."), "description", card);
            // Thumbnail strip of installed characters. Cached previews render
            // instantly on relaunch; hover imports the live rotating model.
            var stripCard = Element("card", panelBody);
            LocalizedLabel("studio.catalog.charactersTitle", "Character previews", "card-title", stripCard);
            var strip = new ScrollView(ScrollViewMode.Horizontal); strip.AddToClassList("catalog-strip"); stripCard.Add(strip);
            var stripGrid = Element("picker-grid", strip.contentContainer);
            const int stripLimit = 48;
            foreach (var entry in catalog.Take(stripLimit))
            {
                var captured = entry;
                Button tile = null;
                tile = Button(captured.name, () => _ = LoadCharacterWithComments(captured.path), stripGrid);
                tile.AddToClassList("picker-item");
                thumbnailWorker?.Bind(tile, captured.path);
            }
            if (catalog.Length == 0)
                Label(SakuraLocalization.L("studio.picker.empty", "No models found."), "description", stripCard);
            else if (catalog.Length > stripLimit)
                Label(string.Format(SakuraLocalization.L("studio.catalog.moreCharacters", "{0} more — open a format above to browse everything."), catalog.Length - stripLimit), "description", stripCard);
            var imports = Element("card", panelBody);
            Label(SakuraLocalization.L("studio.catalog.importTitle", "Import a character"), "card-title", imports);
            var uploadButtons = Element("row", imports);
            foreach (string type in new[] { "PMX", "VRM", "Live2D" })
            { string kind = type; Button(SakuraLocalization.L("studio.catalog.upload", "Upload") + " " + type, () => backend.ImportModel(kind), uploadButtons); }
            var refresh = Button("", backend.RefreshCatalog, imports);
            refresh.tooltip = SakuraLocalization.L("studio.catalog.refreshTooltip", "Refresh imported models"); refresh.style.width = 42; refresh.style.alignSelf = Align.FlexStart; refresh.style.marginBottom = 8;
            var refreshIcon = new Image { image = Resources.Load<Texture2D>("Sakura/Icons/refresh-blue"), pickingMode = PickingMode.Ignore };
            refreshIcon.style.width = 18; refreshIcon.style.height = 18; refresh.Add(refreshIcon);
            var cloudButtons = Element("row", imports);
            foreach (string type in new[] { "PMX", "VRM", "Live2D" })
            {
                string kind = type;
                Button(SakuraLocalization.L("studio.catalog.cloudImport", "Cloud import") + " " + type, () =>
                {
                    if (panelBody.Q("cloud-library") != null) panelBody.Q("cloud-library").RemoveFromHierarchy();
                    var host = Element("cloud-library", panelBody); host.name = "cloud-library";
                    new SakuraCloudLibrary(backend, host, kind); host.Focus();
                    panelBody.GetFirstAncestorOfType<ScrollView>()?.ScrollTo(host);
                }, cloudButtons);
            }
            Label(SakuraLocalization.L("studio.catalog.formatDescription", "PMX and Live2D need their texture folders. VRM uses a single .vrm file."), "description", imports);
            var framing = Element("card", panelBody);
            Label(SakuraLocalization.L("studio.catalog.framing", "Framing & customization"), "card-title", framing);
            var sizeRow = Element("size-row", framing); Label(SakuraLocalization.L("studio.catalog.size", "Size"), "size-label", sizeRow);
            var size = new SakuraSlider(viewport.MinimumZoomPercent, viewport.MaximumZoomPercent) { name = "character-zoom-slider" };
            size.AddToClassList("character-zoom-slider");
            size.tooltip = SakuraLocalization.L("studio.catalog.zoomTooltip", "Drag to zoom the character. Double-click for 100%. Scrolling over the character also zooms.");
            sizeRow.Add(size);
            Label("100%", "size-value", sizeRow).name = "character-zoom-value";
            SyncCharacterZoom();
            size.RegisterValueChangedCallback(args => viewport.SetZoomPercent(args.newValue));
            size.RegisterCallback<ClickEvent>(evt =>
            {
                if (evt.clickCount != 2) return;
                viewport.SetZoomPercent(100);
                evt.StopPropagation();
            });
            var actions = Element("row", framing);
            Button(SakuraLocalization.L("studio.catalog.fullModel", "Full model"), () => viewport.ResetFraming(), actions);
            var quality = Button(output == null ? "Balanced" : output.Preset.ToString(), () => {}, actions);
            quality.clicked += () =>
            {
                if (output == null) return;
                output.SetQuality((SakuraOutput.Quality)(((int)output.Preset + 1) % 3)); quality.text = output.Preset.ToString();
            };
            var eyes = Button("", () => {}, actions); eyes.AddToClassList("icon-text-button");
            var eyesIcon = new Image { image = Resources.Load<Texture2D>("Sakura/Icons/eye"), pickingMode = PickingMode.Ignore };
            eyesIcon.AddToClassList("button-icon"); eyes.Add(eyesIcon);
            var eyesText = new Label(tracking != null && tracking.Source == SakuraTracking.InputSource.Cursor ? SakuraLocalization.L("studio.catalog.eyesOn", "Eyes on") : SakuraLocalization.L("studio.catalog.eyesOff", "Eyes off")); eyes.Add(eyesText);
            eyes.clicked += () =>
            {
                if (tracking == null) return;
                tracking.SetSource(tracking.Source == SakuraTracking.InputSource.Cursor ? SakuraTracking.InputSource.Off : SakuraTracking.InputSource.Cursor);
                eyesText.text = tracking.Source == SakuraTracking.InputSource.Cursor ? SakuraLocalization.L("studio.catalog.eyesOn", "Eyes on") : SakuraLocalization.L("studio.catalog.eyesOff", "Eyes off");
            };
            Button(SakuraLocalization.L("studio.catalog.pmxEditor", "PMX Editor"), () => OpenPmxTool("editor"), actions);
            Button(SakuraLocalization.L("studio.catalog.mmd", "MikuMikuDance"), () => OpenPmxTool("mmd"), actions);
            var comments = LocalizedButton("studio.catalog.pmxComments", "Model comments", ShowPmxComments, actions);
            comments.name = "pmx-model-comments-button";
            RefreshPmxCommentsButton();
            populateSearch();
        }

        private string CurrentPmxCommentText()
        {
            var model = viewport.Pmx?.Definition;
            return PmxCommentText(model?.comment, model?.englishComment);
        }

        private void SyncCharacterZoom()
        {
            if (panelBody?.Q<SakuraSlider>("character-zoom-slider") is not SakuraSlider slider) return;
            slider.lowValue = viewport.MinimumZoomPercent;
            slider.highValue = viewport.MaximumZoomPercent;
            slider.SetValueWithoutNotify(viewport.ZoomPercent);
            panelBody.Q<Label>("character-zoom-value").text = Mathf.RoundToInt(viewport.ZoomPercent) + "%";
        }

        private static string PmxCommentText(string original, string english)
        {
            if (string.IsNullOrWhiteSpace(original)) return string.IsNullOrWhiteSpace(english) ? "" : english;
            if (string.IsNullOrWhiteSpace(english) || original.Trim() == english.Trim()) return original;
            return original + "\n\n" + SakuraLocalization.LanguageLabel("en") + "\n" + english;
        }

        private void RefreshPmxCommentsButton()
        {
            var button = panelBody.Q<Button>("pmx-model-comments-button");
            if (button != null) button.style.display = CurrentPmxCommentText().Length == 0 ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private async Task LoadCharacterWithComments(string path)
        {
            if (viewport.Loading || path != viewport.LoadedModelPath) await viewport.LoadModel(backend.SourceFolder, path);
            if (this != null && viewport.LastImportError == null && viewport.LoadedModelPath == path) ShowPmxComments();
        }

        private void ShowPmxComments()
        {
            string text = CurrentPmxCommentText();
            if (text.Length == 0) return;
            root.Q("pmx-model-comments")?.RemoveFromHierarchy();
            var overlay = Element("picker-overlay", root);
            overlay.name = "pmx-model-comments";
            var dialog = Element("confirmation-card", overlay);
            dialog.AddToClassList("pmx-comments-card");
            var font = PmxCommentFont();
            var title = LocalizedLabel("studio.catalog.pmxComments", "Model comments", "panel-title", dialog);
            var filename = Label(System.IO.Path.GetFileName(viewport.Pmx.SourcePath), "description", dialog);
            filename.enableRichText = false;
            var scroll = new ScrollView { name = "pmx-model-comments-scroll" };
            scroll.AddToClassList("picker-results");
            scroll.AddToClassList("pmx-comments-scroll");
            dialog.Add(scroll);
            var body = Label(text, "pmx-comments-text", scroll);
            body.name = "pmx-model-comment-text";
            body.enableRichText = false;
            body.selection.isSelectable = true;
            var close = LocalizedButton("common.close", "Close", overlay.RemoveFromHierarchy, dialog);
            if (font != null)
                foreach (var element in new TextElement[] { title, filename, body, close })
                    element.style.unityFontDefinition = FontDefinition.FromSDFFont(font);
            overlay.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode != KeyCode.Escape) return;
                overlay.RemoveFromHierarchy();
                evt.StopPropagation();
            });
            close.Focus();
        }

        private static FontAsset PmxCommentFont()
        {
            if (pmxCommentFont != null) return pmxCommentFont;
            var baseFont = Resources.Load<Font>("Sakura/Fonts/DMSans");
            if (baseFont == null) return null;
            pmxCommentFont = FontAsset.CreateFontAsset(baseFont);
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            if (pmxCommentFont != null)
                pmxCommentFont.fallbackFontAssetTable = new[] { "Microsoft YaHei", "Meiryo", "Malgun Gothic", "Nirmala UI" }
                    .Select(family => FontAsset.CreateFontAsset(family, "Regular")).Where(asset => asset != null).ToList();
#endif
            return pmxCommentFont;
        }

        private string ImportHealthText() => viewport.LastImportError != null ? "Last import failed: " + viewport.LastImportError
            : viewport.ImportReport ?? SakuraLocalization.L("studio.catalog.loadReport", "Load a model to see its report.");

        private void ShowCharacterRepair()
        {
            ShowPanel("Character");
            var report = panelBody.Q<Foldout>("model-import-report");
            report.value = true;
            report.schedule.Execute(() => report.GetFirstAncestorOfType<ScrollView>()?.ScrollTo(report)).StartingIn(1);
        }

        private void BuildCharacterRepair(VisualElement repairs)
        {
            repairs.Clear();
            if (!viewport.HasAvatar) return;
            if (viewport.Pmx != null)
            {
                Label("Repairs uniquely matched texture files in the loaded PMX package. Missing or ambiguous artwork needs your input.", "description", repairs);
                new SakuraPmxPanel(viewport, backend, repairs, showTabs: false, quickTextureRepair: true);
            }
            if (viewport.AvatarRoot.GetComponent<SakuraRigMonitor>() != null)
                SakuraRigMonitor.BuildPanel(viewport.AvatarRoot, repairs);
            else if (viewport.LoadedFormat == "Live2D")
                Label("Live2D uses parameters instead of bones. Keep the model JSON, textures, and associated files together when importing.", "description", repairs);
        }

        private void OpenPhoneModelPicker(string requestId) => ShowLocalPicker("PMX", requestId);

        private void ShowLocalPicker(string kind, string phoneRequestId = null)
        {
            format = kind;
            var existing = root.Q("local-picker"); existing?.RemoveFromHierarchy();
            var overlay = Element("picker-overlay", root); overlay.name = "local-picker";
            var previews = SakuraLocalPreviews.Attach(backend.SourceFolder, overlay);
            var window = Element("picker-window", overlay);
            var title = Element("row", window);
            Label(phoneRequestId == null ? kind + " " + SakuraLocalization.L("studio.catalog.characters", "characters") : SakuraLocalization.L("studio.picker.mobileTitle", "Choose a model for Sakura Mobile"), "panel-title", title);
            Button("×", () => overlay.RemoveFromHierarchy(), title);
            if (phoneRequestId != null)
            {
                var formats = Element("row", window);
                foreach (string type in new[] { "PMX", "VRM", "Live2D" })
                { string selectedType = type; var tab = Button(type, () => ShowLocalPicker(selectedType, phoneRequestId), formats); if (selectedType == kind) tab.AddToClassList("selected"); }
                var cloud = Button(SakuraLocalization.L("studio.picker.cloudLibrary", "Cloud library"), () =>
                {
                    window.Q("picker-find").style.display = DisplayStyle.None; window.Q("picker-breadcrumb").style.display = DisplayStyle.None; window.Q("picker-scroll").style.display = DisplayStyle.None;
                    var host = Element("phone-cloud", window);
                    host.Add(new Button(() => ShowLocalPicker(kind, phoneRequestId)) { text = SakuraLocalization.L("studio.picker.backToPc", "Back to PC library") });
                    new SakuraCloudLibrary(backend, host, kind.ToLowerInvariant(), path => tracking.StageModelForPhone(path, phoneRequestId, (success, _) =>
                    {
                        if (this == null || overlay == null) return;
                        if (success) overlay.RemoveFromHierarchy();
                    }));
                }, formats);
                Label(SakuraLocalization.L("studio.picker.selectDescription", "Select a model from this PC or download one from your Sakura cloud library. This does not change the model on the PC."), "description", window);
            }
            var find = new TextField { name = "picker-find" }; find.textEdition.placeholder = SakuraLocalization.L("studio.picker.searchPlaceholder", "Search all folders by character name…"); window.Add(find);
            var breadcrumb = Element("row", window); breadcrumb.name = "picker-breadcrumb";
            var scroll = new ScrollView { name = "picker-scroll" }; window.Add(scroll); scroll.AddToClassList("picker-results");
            var grid = Element("picker-grid", scroll.contentContainer);
            var pages = Element("picker-pages", window);
            (CharacterEntry entry, string path)[] Choices() => catalog.Where(entry => entry.format == kind &&
                (phoneRequestId == null || !SakuraAvatarViewport.IsLinkedCharacter(entry.path)))
                .Select(entry => (entry, path: entry.path.Substring(entry.path.IndexOf('/') + 1))).ToArray();
            var choices = Choices();
            string preference = "sakura-model-folder:" + kind;
            string folder = PlayerPrefs.GetString(preference, "");
            if (!choices.Any(choice => choice.path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase))) folder = "";
            const int pageSize = 48;
            int page = 0;
            Action render = null;
            void OpenFolder(string next) { folder = next; page = 0; render(); }
            render = () =>
            {
                grid.Clear(); breadcrumb.Clear(); pages.Clear(); scroll.scrollOffset = Vector2.zero;
                if (PlayerPrefs.GetString(preference, "") != folder) { PlayerPrefs.SetString(preference, folder); PlayerPrefs.Save(); }
                Button(kind, () => OpenFolder(""), breadcrumb);
                string prefix = string.IsNullOrEmpty(folder) ? "" : folder + "/";
                if (!string.IsNullOrEmpty(folder)) Button(folder + " / ←", () => { int slash = folder.LastIndexOf('/'); OpenFolder(slash < 0 ? "" : folder.Substring(0, slash)); }, breadcrumb);
                string term = (find.value ?? "").Trim();
                var folders = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                var tiles = new List<(CharacterEntry entry, string label, string path)>();
                foreach (var (entry, path) in choices)
                {
                    if (term.Length > 0)
                    { if (entry.name.IndexOf(term, StringComparison.OrdinalIgnoreCase) < 0 && path.IndexOf(term, StringComparison.OrdinalIgnoreCase) < 0) continue; }
                    else
                    {
                        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                        string relative = path.Substring(prefix.Length); int slash = relative.IndexOf('/');
                        if (slash >= 0) { folders.Add(relative.Substring(0, slash)); continue; }
                    }
                    tiles.Add((entry, entry.name, path));
                }
                tiles.InsertRange(0, folders.Select(child => ((CharacterEntry)null, child, prefix + child)));
                if (tiles.Count == 0)
                    Label(initialCatalog && !catalogFailed ? "Still scanning your library…" : SakuraLocalization.L("studio.picker.empty", "No models found."), "description", grid);
                page = Mathf.Clamp(page, 0, Mathf.Max(0, (tiles.Count - 1) / pageSize));
                int first = page * pageSize, last = Math.Min(first + pageSize, tiles.Count);
                for (int index = first; index < last; index++)
                {
                    var (entry, label, path) = tiles[index];
                    if (entry == null)
                    {
                        Button("▣\n" + label, () => OpenFolder(path), grid).AddToClassList("picker-item");
                        continue;
                    }
                    Button button = null;
                    button = Button(label, () =>
                    {
                        if (phoneRequestId != null)
                        {
                            button?.SetEnabled(false);
                            tracking.StageModelForPhone(entry.path, phoneRequestId, (success, _) =>
                            {
                                if (this == null || overlay == null) return;
                                if (success) overlay.RemoveFromHierarchy(); else button?.SetEnabled(true);
                            });
                            return;
                        }
                        int slash = path.LastIndexOf('/');
                        PlayerPrefs.SetString(preference, slash < 0 ? "" : path.Substring(0, slash)); PlayerPrefs.Save();
                        overlay.RemoveFromHierarchy(); ClosePanel();
                        _ = LoadCharacterWithComments(entry.path);
                    }, grid); button.AddToClassList("picker-item");
                    previews.Bind(button, entry.path);
                }
                if (tiles.Count > pageSize)
                {
                    Button(SakuraLocalization.L("studio.picker.previous", "Previous"), () => { page--; render(); }, pages).SetEnabled(first > 0);
                    Label(string.Format(SakuraLocalization.L("studio.picker.pageRange", "{0}–{1} of {2}"), first + 1, last, tiles.Count), "picker-page-range", pages);
                    Button(SakuraLocalization.L("studio.picker.next", "Next"), () => { page++; render(); }, pages).SetEnabled(last < tiles.Count);
                }
            };
            void RefreshChoices()
            {
                choices = Choices();
                if (!choices.Any(choice => choice.path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase))) folder = "";
                render();
            }
            PickerCatalogChanged += RefreshChoices;
            overlay.RegisterCallback<DetachFromPanelEvent>(_ => PickerCatalogChanged -= RefreshChoices);
            IVisualElementScheduledItem searchRefresh = null;
            find.RegisterValueChangedCallback(_ =>
            {
                searchRefresh?.Pause();
                searchRefresh = find.schedule.Execute(() => { page = 0; render(); }).StartingIn(120);
            });
            render();
        }

        private void DisplayCatalog(CharacterEntry[] entries)
        {
            bool changed = catalog.Length != entries.Length || entries.Length == 0;
            for (int i = 0; !changed && i < entries.Length; i++)
                changed = catalog[i].path != entries[i].path || catalog[i].name != entries[i].name || catalog[i].format != entries[i].format;
            catalog = entries;
            if (changed) PickerCatalogChanged?.Invoke();
            if (!SakuraInstances.IsSecondary)
            {
                if (thumbnailWorker == null)
                {
                    var owner = new GameObject("Sakura thumbnail worker") { hideFlags = HideFlags.HideAndDontSave };
                    owner.transform.SetParent(transform, false);
                    thumbnailWorker = owner.AddComponent<SakuraLocalPreviews>();
                }
                thumbnailWorker.SetSource(backend.SourceFolder);
            }
            if (changed && CurrentPanel == "Character" && !panel.ClassListContains("panel-closed")) ShowPanel("Character");
        }

        private void ReceiveCatalog(CharacterEntry[] entries)
        {
            catalogFailed = false;
            bool firstCatalog = initialCatalog;
            initialCatalog = false;
            DisplayCatalog(entries);
            if (!firstCatalog) return;
            if (!SakuraInstances.IsSecondary && !viewport.HasAvatar && !viewport.Loading)
            {
                string preferred = PlayerPrefs.GetString("sakura-selected-model", "");
                if (catalog.Any(item => item.path == preferred)) _ = viewport.LoadModel(backend.SourceFolder, preferred);
            }
            backend.Api("/api/settings",null,(json,error) =>
            {
                if (this == null || !isActiveAndEnabled || error != null) return;
                try
                {
                    var settings = Newtonsoft.Json.Linq.JObject.Parse(json);
                    ApplyTheme((string)settings["ui_theme"] ?? "system");
                    string savedLanguage = (string)settings["ui_language"];
                    if (root.Q("startup-chooser") == null && !string.IsNullOrWhiteSpace(savedLanguage))
                    {
                        PlayerPrefs.SetString("sakura.ui.language", SakuraLocalization.LanguageForVoiceLanguage(savedLanguage));
                        SakuraLocalization.SetLanguage(savedLanguage);
                    }
                    if (SakuraInstances.IsSecondary) return;
                    if (viewport.Loading || viewport.HasAvatar) return;
                    string preferred = PlayerPrefs.GetString("sakura-selected-model","");
                    string original = (string)settings["selected_model"] ?? "";
                    original = original.Replace('\\','/');
                    if (original.StartsWith("models/",StringComparison.OrdinalIgnoreCase)) original = original.Substring(7);
                    original = SakuraAvatarViewport.RestoreCharacterReference(backend.SourceFolder, original);
                    string chosen = catalog.Any(item => item.path == preferred) ? preferred : original;
                    if (catalog.Any(item => item.path == chosen)) _ = viewport.LoadModel(backend.SourceFolder,chosen);
                }
                catch (Newtonsoft.Json.JsonException) { SetStatus(SakuraLocalization.L("studio.status.chooseCharacter", "Choose your character from Models.")); }
            });
        }
        private void ReceiveModelChanged()
        {
            if (!SakuraInstances.IsSecondary) { PlayerPrefs.SetString("sakura-selected-model",viewport.LoadedModelPath); PlayerPrefs.Save(); }
            RefreshModelPhysics();
            if (!panel.ClassListContains("panel-closed"))
            {
                if (CurrentPanel == "Character")
                {
                    RefreshCatalogSelectionLabels();
                    SyncCharacterZoom();
                    RefreshPmxCommentsButton();
                    var report = panelBody.Q<Label>("model-import-details");
                    if (report != null) report.text = ImportHealthText();
                    if (panelBody.Q("model-repair-controls") is VisualElement repairs) BuildCharacterRepair(repairs);
                }
                else if (CurrentPanel == "Model Settings" || CurrentPanel == "Expressions & hotkeys") ShowPanel(CurrentPanel);
            }
        }
        private void RefreshCatalogSelectionLabels()
        {
            foreach (var pair in catalogSelectionLabels)
            {
                var loaded = catalog.FirstOrDefault(entry => entry.path == viewport.LoadedModelPath && entry.format == pair.Key);
                pair.Value.text = loaded == null ? pair.Key : pair.Key + " · " + loaded.name;
            }
        }

        public void RefreshModelPhysics()
        {
            var model = viewport.AvatarRoot;
            if (model == null) return;
            backend.Api("/api/settings", null, (json, error) => {
                if (error != null || model == null || viewport.AvatarRoot != model) return;
                try {
                    bool enabled = Newtonsoft.Json.Linq.JObject.Parse(json).Value<bool?>("physics_enabled") ?? true;
                    model.GetComponent<SakuraPmxPhysics>()?.SetSimulation(enabled);
                    model.GetComponent<SakuraModelTools>()?.SetPhysicsEnabled(enabled);
                } catch (Newtonsoft.Json.JsonException failure) { SetStatus("Could not read physics settings: " + failure.Message); }
            });
        }
        private async void ReceiveImportedModel(string path)
        {
            ClosePanel();
            await LoadCharacterWithComments(path);
            if (this == null) return;
            ShowPanel("Character");
            var report = panelBody.Q<Foldout>("model-import-report");
            if (report == null) return;
            report.value = true;
            if (!string.IsNullOrEmpty(viewport.LastImportError))
                report.Q<Label>("model-import-details").text = viewport.LastImportError;
        }
        private void SetStatus(string text) { if (status != null) status.text = text; }
        private const string StartupGreetingName = "startup-greeting";
        private static bool CanRestoreChatHistory(VisualElement content) => content != null &&
            !content.Children().Any(child => child.name != StartupGreetingName &&
                (child.ClassListContains("user-message") || child.ClassListContains("message")));

        private void ReceiveStartupGreeting(string text)
        {
            AddChatBubble(text, false).name = StartupGreetingName;
            typingIndicator?.BringToFront();
            QueueChatScroll();
        }

        private void LoadChatHistory()
        {
            if (historyLoading || (historyLoaded && historyBefore == 0)) return;
            int generation = historyGeneration;
            bool initial = !historyLoaded;
            historyLoading = true;
            olderMessages?.SetEnabled(false);
            backend.LoadChatHistory(historyBefore, (items, before, error) =>
            {
                if (this == null || generation != historyGeneration) return;
                historyLoading = false;
                olderMessages?.SetEnabled(true);
                if (error != null)
                {
                    nextHistoryLoad = Time.unscaledTime + 15f;
                    if (!initial) SetStatus(error);
                    return;
                }
                historyLoaded = true;
                historyBefore = before;
                olderMessages?.RemoveFromHierarchy();
                var content = messages.contentContainer;
                var anchor = content.Children().FirstOrDefault();
                // Pages arrive newest first. Insert before any live messages or greeting.
                for (int i = items.Count - 1; i >= 0; i--)
                {
                    var item = items[i];
                    AddChatBubble((string)item["text"], (string)item["role"] == "user").SendToBack();
                }
                if (before > 0)
                {
                    if (olderMessages == null)
                        olderMessages = LocalizedButton("studio.chat.older", "Load earlier messages", LoadChatHistory, content);
                    else content.Add(olderMessages);
                    olderMessages.SendToBack();
                }
                if (initial) QueueChatScroll();
                else if (anchor != null) messages.schedule.Execute(() =>
                {
                    if (anchor.parent == content) messages.ScrollTo(anchor);
                });
            });
        }

        private VisualElement AddChatBubble(string text, bool user)
        {
            var bubble = Element(user ? "user-message" : "message", messages.contentContainer);
            bubble.AddToClassList("desktop-chat-bubble");
            var label = Label(text, "desktop-chat-text", bubble);
            label.enableRichText = false;
            label.focusable = true;
            label.selection.isSelectable = true;
            string CopyLabel() => SakuraLocalization.L("studio.chat.copyMessage", "Copy message");
            void Copy()
            {
                GUIUtility.systemCopyBuffer = label.text;
                SetStatus(SakuraLocalization.L("studio.chat.messageCopied", "Message copied."));
            }
            var copy = LocalizedButton("studio.chat.copy", "Copy", Copy, bubble);
            copy.name = "copy-chat-message";
            copy.AddToClassList("chat-copy-message");
            LocalizeTooltip(copy, "studio.chat.copyMessage", "Copy message");
            bubble.AddManipulator(new ContextualMenuManipulator(evt => evt.menu.AppendAction(CopyLabel(), _ => Copy())));
            return bubble;
        }

        private void CopyConversation()
        {
            if (messages == null || copyingHistory) return;
            string user = SakuraLocalization.L("studio.chat.you", "You");
            var parts = new Stack<string>();
            string current = ConversationText(messages.contentContainer, user);
            if (current.Length > 0) parts.Push(current);
            int generation = historyGeneration;
            copyingHistory = true;
            string separator = Environment.NewLine + Environment.NewLine;
            void Finish()
            {
                copyingHistory = false;
                if (parts.Count == 0) { SetStatus(SakuraLocalization.L("studio.chat.empty", "No messages to copy.")); return; }
                GUIUtility.systemCopyBuffer = string.Join(separator, parts);
                SetStatus(SakuraLocalization.L("studio.chat.allCopied", "Conversation copied."));
            }
            void ReadEarlier(long cursor)
            {
                backend.LoadChatHistory(cursor, (items, before, error) =>
                {
                    if (this == null || generation != historyGeneration) return;
                    if (error != null)
                    {
                        copyingHistory = false;
                        SetStatus("Could not copy the full history. Please retry.");
                        return;
                    }
                    if (items.Count > 0) parts.Push(string.Join(separator, items.Select(item =>
                        ((string)item["role"] == "user" ? user : "Sakura") + ": " + (string)item["text"])));
                    if (before > 0) ReadEarlier(before);
                    else Finish();
                });
            }
            if (historyLoaded && historyBefore == 0) Finish();
            else
            {
                SetStatus("Copying conversation…");
                ReadEarlier(historyBefore);
            }
        }

        public static string ConversationText(VisualElement content, string userLabel)
        {
            var transcript = new System.Text.StringBuilder();
            foreach (var row in content.Children())
            {
                if (!row.ClassListContains("desktop-chat-bubble")) continue;
                string text = row.Q<Label>(className: "desktop-chat-text")?.text;
                if (string.IsNullOrWhiteSpace(text)) continue;
                if (transcript.Length > 0) transcript.AppendLine().AppendLine();
                transcript.Append(row.ClassListContains("user-message") ? userLabel : "Sakura")
                    .Append(": ").Append(text);
            }
            return transcript.ToString();
        }

        private void QueueChatScroll()
        {
            var view = messages;
            if (view == null) return;
            // Scroll only after the newly inserted bubbles have been measured.
            if (chatScroll == null)
                chatScroll = view.schedule.Execute(() => view.verticalScroller.value = view.verticalScroller.highValue).StartingIn(55);
            else
                chatScroll.ExecuteLater(55);
        }

        private void RestoreInterruptedDraft(string text)
        {
            if (chatInput == null || string.IsNullOrWhiteSpace(text)) return;
            if (string.IsNullOrEmpty(chatInput.value)) chatInput.value = text;
            else
            {
                var button = Button("Restore interrupted message", null, messages.contentContainer);
                button.clicked += () => { chatInput.value = SakuraVoice.AppendDraft(chatInput.value, text); button.RemoveFromHierarchy(); };
            }
        }

        private void ReceiveReply(string text) { AddChatBubble(text, false); SetStatus(text); QueueChatScroll(); }

        private void BuildTypingIndicator()
        {
            if (messages == null) return;
            typingAnimation?.Pause(); typingAnimation = null;
            typingIndicator = Element("typing-indicator", messages.contentContainer);
            typingIndicator.style.display = DisplayStyle.None;
            typingIndicator.tooltip = SakuraLocalization.L("studio.chat.typing", "Sakura is typing…");
            var bubble = Element("typing-bubble", typingIndicator);
            typingDots = new VisualElement[3];
            string[] colors = { "typing-dot-cyan", "typing-dot-purple", "typing-dot-pink" };
            for (int i = 0; i < typingDots.Length; i++)
            {
                typingDots[i] = Element("typing-dot", bubble);
                typingDots[i].AddToClassList(colors[i]);
            }
        }

        private void SetTyping(bool active)
        {
            if (messages == null) return;
            if (typingIndicator == null || typingIndicator.parent != messages.contentContainer) BuildTypingIndicator();
            typingIndicator.style.display = active ? DisplayStyle.Flex : DisplayStyle.None;
            if (!active)
            {
                typingAnimation?.Pause();
                return;
            }
            typingIndicator.BringToFront();
            if (typingAnimation == null)
                typingAnimation = typingIndicator.schedule.Execute(AnimateTypingDots).Every(60);
            else
                typingAnimation.Resume();
            QueueChatScroll();
        }

        private void AnimateTypingDots()
        {
            if (typingDots == null) return;
            for (int i = 0; i < typingDots.Length; i++)
            {
                float lift = Mathf.Max(0f, Mathf.Sin(Time.unscaledTime * 4.6f - i * .7f));
                typingDots[i].style.translate = new Translate(0f, -2.5f * lift);
                typingDots[i].style.opacity = .35f + .65f * lift;
            }
        }
        private void ShowEvidence(JObject reply)
        {
            if (reply == null || messages == null || reply.Value<string>("response_kind") == "conversation") return;
            var statements = reply["statements"] as JArray ?? new JArray();
            var sources = reply["sources"] as JArray ?? new JArray();
            if (statements.Count == 0 && sources.Count == 0) return;
            var labels = new List<string>();
            foreach (var statement in statements.OfType<JObject>())
            {
                string classification = statement.Value<string>("classification");
                if (!string.IsNullOrEmpty(classification) && !labels.Contains(classification)) labels.Add(classification);
            }
            var details = new Foldout { text = SakuraLocalization.L("studio.evidence.title", "Evidence") + " · " + (labels.Count == 0 ? SakuraLocalization.L("studio.evidence.unknown", "Unknown") : string.Join(" · ", labels)), value = false };
            details.AddToClassList("response-evidence");
            foreach (var statement in statements.OfType<JObject>())
            {
                string classification = statement.Value<string>("classification");
                var row = new Label((string.IsNullOrEmpty(classification) ? SakuraLocalization.L("studio.evidence.unknown", "Unknown") : classification) + ": " + (statement.Value<string>("text") ?? ""));
                row.style.whiteSpace = WhiteSpace.Normal; details.Add(row);
            }
            foreach (var source in sources.OfType<JObject>())
            {
                string kind = source.Value<string>("kind"), title = source.Value<string>("title"), url = source.Value<string>("url");
                if (kind == "tool")
                {
                    var receipt = new Label(SakuraLocalization.L("studio.evidence.source", "Source") + ": " + (title ?? SakuraLocalization.L("studio.evidence.localTool", "Local tool")) + (string.IsNullOrEmpty(url) ? "" : " (" + url + ")"));
                    receipt.style.whiteSpace = WhiteSpace.Normal; details.Add(receipt);
                }
                else if (kind == "external" && Uri.TryCreate(url ?? "", UriKind.Absolute, out var uri) && uri.Scheme == "https")
                {
                    var link = new Button(() => Application.OpenURL(uri.AbsoluteUri)) { text = string.IsNullOrEmpty(title) ? uri.Host : title };
                    details.Add(link);
                }
            }
            messages.contentContainer.Add(details);
            QueueChatScroll();
        }
        private void ReceiveUserMessage(string text)
        {
            AddChatBubble(text, true);
            typingIndicator?.BringToFront();
        }
        private void ReceiveDictation(string text)
        {
            if (chatInput?.panel == null) return;
            chatInput.value = SakuraVoice.AppendDraft(chatInput.value, text);
        }
        private void ApplyAvatarReply(Newtonsoft.Json.Linq.JObject reply)
        {
            ShowEvidence(reply);
            if (CurrentMode == "Companion" && avatarActions != null)
            {
                string taskId = (string)reply["agent_task"]?["id"];
                if (SakuraAgentPanel.ValidId(taskId))
                {
                    var taskControls = Element("row", messages.contentContainer);
                    Button(SakuraLocalization.L("studio.agent.openTask", "Open task in Agent"), () => { SwitchMode("Agent"); agentPanel?.OpenTask(taskId); }, taskControls);
                    QueueChatScroll();
                }
                var picker = reply["avatar_picker"];
                if (picker?.Type == Newtonsoft.Json.Linq.JTokenType.Boolean && picker.ToObject<bool>()
                    || picker?.Type == Newtonsoft.Json.Linq.JTokenType.String && !string.IsNullOrWhiteSpace((string)picker))
                {
                    search = reply.Value<string>("avatar_query") ?? (reply["avatar_picker"].Type == Newtonsoft.Json.Linq.JTokenType.String ? (string)reply["avatar_picker"] : "");
                    ShowPanel("Character");
                    if (reply.Value<bool?>("avatar_cloud") == true)
                    {
                        var host = Element("cloud-library", panelBody); host.name = "cloud-library";
                        new SakuraCloudLibrary(backend, host, format);
                        panelBody.GetFirstAncestorOfType<ScrollView>()?.ScrollTo(host);
                    }
                }
                if (reply["avatar_expression"] is Newtonsoft.Json.Linq.JObject expression
                    && viewport.AvatarRoot?.GetComponent<SakuraAvatarExpressions>()?.ApplyByLabel(expression) != true)
                    SetStatus(SakuraLocalization.L("studio.status.expressionUnavailable", "That expression is unavailable or has an ambiguous name. Choose one in Expressions & hotkeys."));
                avatarActions.TrackingOwnsMotion = tracking != null && tracking.Source != SakuraTracking.InputSource.Off;
                avatarActions.Dispatch(reply);
            }
        }
        private void UpdateMicrophone(bool enabled)
        {
            foreach (var button in new[] { microphoneButton, compactMicrophone })
            {
                if (button == null) continue;
                if (button == compactMicrophone) button.text = enabled ? SakuraLocalization.L("common.on", "On") : SakuraLocalization.L("studio.chat.compactMic", "Mic");
                button.tooltip = enabled ? SakuraLocalization.L("studio.chat.micOn", "Microphone ON · click to turn off") : SakuraLocalization.L("studio.chat.micOff", "Microphone OFF · click to listen");
                button.style.borderTopColor = button.style.borderBottomColor = button.style.borderLeftColor = button.style.borderRightColor = enabled ? new Color(1, .25f, .4f) : StyleKeyword.Null;
                button.EnableInClassList("microphone-active", enabled);
            }
        }
        private void ApplyLanguage(string _)
        {
            recoveryKey = null;
            foreach (var action in localized.ToArray()) action();
            if (typingIndicator != null) typingIndicator.tooltip = SakuraLocalization.L("studio.chat.typing", "Sakura is typing…");
            if (heading != null) heading.text = PanelTitle(CurrentPanel);
            if (panelEdition != null) panelEdition.text = CurrentMode == "VTuber" ? "SAKURA STUDIO" : "SAKURA COMPANION";
            if (handsButton != null) handsButton.text = tracking != null && tracking.Hands
                ? SakuraLocalization.L("studio.footer.handsOn", "Hands on")
                : SakuraLocalization.L("studio.footer.handsOff", "Hands off");
            UpdateMicrophone(voice != null && voice.Listening);
        }

        private static string PanelTitle(string name) => name switch
        {
            "Character" => SakuraLocalization.L("studio.heading.models", "Models"),
            "Camera" => SakuraLocalization.L("studio.heading.camera", "Camera & tracking"),
            "Screen & games" => SakuraLocalization.L("studio.heading.screenGames", "Screen & games"),
            "Background" => SakuraLocalization.L("studio.heading.background", "Background & stage items"),
            "Voice & speech" => SakuraLocalization.L("studio.dock.voice", "Voice & speech"),
            "Model Settings" => SakuraLocalization.L("studio.dock.modelSettings", "Model Settings"),
            "Sakura Mobile" => SakuraLocalization.L("studio.dock.mobile", "Sakura Mobile"),
            "Memory & privacy" => SakuraLocalization.L("studio.dock.memory", "Memory & privacy"),
            "Streaming & output" => SakuraLocalization.L("studio.dock.output", "Streaming & output"),
            "Expressions & hotkeys" => SakuraLocalization.L("studio.dock.expressions", "Expressions & hotkeys"),
            "Plugins" => SakuraLocalization.L("studio.dock.plugins", "Plugins"),
            "Collab" => SakuraLocalization.L("studio.dock.collab", "Collab"),
            "Settings" => SakuraLocalization.L("studio.dock.settings", "Settings"),
            _ => name
        };

        private Label LocalizedLabel(string key, string fallback, string css, VisualElement parent)
        {
            var label = new Label(); label.AddToClassList(css); parent.Add(label);
            BindLocalization(label, () => label.text = SakuraLocalization.L(key, fallback));
            return label;
        }

        private Button LocalizedButton(string key, string fallback, Action action, VisualElement parent)
        {
            var button = new Button(action);
            button.style.unityFontDefinition = FontDefinition.FromFont(Resources.Load<Font>("Sakura/Fonts/DMSans-Semibold"));
            button.style.unityFontStyleAndWeight = FontStyle.Normal;
            parent.Add(button);
            BindLocalization(button, () => button.text = SakuraLocalization.L(key, fallback));
            return button;
        }

        private void LocalizeTooltip(VisualElement element, string key, string fallback)
        {
            BindLocalization(element, () => element.tooltip = SakuraLocalization.L(key, fallback));
        }

        private void LocalizePlaceholder(TextField field, string key, string fallback)
        {
            BindLocalization(field, () => field.textEdition.placeholder = SakuraLocalization.L(key, fallback));
        }

        private void BindLocalization(VisualElement element, Action update)
        {
            if (element.panel != null) localized.Add(update);
            update();
            element.RegisterCallback<AttachToPanelEvent>(_ => { localized.Add(update); update(); });
            element.RegisterCallback<DetachFromPanelEvent>(_ => localized.Remove(update));
        }

        private static VisualElement Element(string css, VisualElement parent) { var element = new VisualElement(); element.AddToClassList(css); parent.Add(element); return element; }
        private static Label Label(string text, string css, VisualElement parent) { var label = new Label(text); label.AddToClassList(css); if (css == "panel-title" || css == "brand") label.style.unityFontDefinition = FontDefinition.FromFont(Resources.Load<Font>("Sakura/Fonts/BricolageGrotesque")); parent.Add(label); return label; }
        private static Button Button(string text, Action action, VisualElement parent) { var button = new Button(action) { text = text }; button.style.unityFontDefinition = FontDefinition.FromFont(Resources.Load<Font>("Sakura/Fonts/DMSans-Semibold")); button.style.unityFontStyleAndWeight = FontStyle.Normal; parent.Add(button); return button; }

        private void OnDisable()
        {
            ReturnInside();
            commandShortcut?.Dispose();
            hideShortcut?.Dispose();
            transparencyShortcut?.Dispose();
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            if (nativeWindow != null) nativeWindow.VisibilityShortcut -= HandleVisibilityShortcut;
            if (nativeWindow != null) nativeWindow.CommandShortcut -= HandleCommandShortcut;
#endif
            panelMotion?.Pause();
            chromeMotion?.Pause();
            splashAnimation?.Pause();
            voicePoll?.Pause();
            if (nativeWindow != null) nativeWindow.Changed -= UpdateWindowTransparency;
            SakuraLocalization.LanguageChanged -= ApplyLanguage;
            localized.Clear();
            PanelsHidden?.Invoke();
            if (backend == null) return;
            if (viewport != null) viewport.ModelChanged -= ReceiveModelChanged;
            if (viewport != null) viewport.ZoomChanged -= SyncCharacterZoom;
            backend.CatalogReceived -= ReceiveCatalog;
            backend.CachedCatalogReceived -= DisplayCatalog;
            backend.CatalogFailed -= HandleCatalogFailure;
            backend.StatusChanged -= SetStatus;
            backend.ReplyReceived -= ReceiveReply;
            backend.InterruptedDraft -= RestoreInterruptedDraft;
            backend.StartupGreetingReceived -= ReceiveStartupGreeting;
            backend.AwaitingReplyChanged -= SetTyping;
            backend.ModelImported -= ReceiveImportedModel;
            backend.ReplyDataReceived -= ApplyAvatarReply;
            if (tracking != null) tracking.PhoneModelRequested -= OpenPhoneModelPicker;
            if (voice != null) { voice.TranscriptReceived -= ReceiveUserMessage; voice.DictationReceived -= ReceiveDictation; voice.StatusChanged -= SetStatus; voice.ListeningChanged -= UpdateMicrophone; }
        }

        private async Task LoadDefaultMascotAsync()
        {
            // Let the chooser paint first and preserve a selection from pre-Unity installs.
            await Task.Yield();
            if (this == null || !isActiveAndEnabled || viewport == null) return;
            string settings = System.IO.Path.Combine(backend.SourceFolder ?? "", "settings.json");
            string saved = "";
            try
            {
                if (System.IO.File.Exists(settings))
                {
                    string json = await Task.Run(() => System.IO.File.ReadAllText(settings));
                    saved = (string)Newtonsoft.Json.Linq.JObject.Parse(json)["selected_model"] ?? "";
                }
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException || ex is Newtonsoft.Json.JsonException)
            {
                Debug.LogWarning("[Sakura] Could not read the previous character selection.");
            }
            if (this == null || !isActiveAndEnabled || viewport == null || viewport.Loading || viewport.HasAvatar) return;
            saved = saved.Replace('\\','/');
            if (saved.StartsWith("models/", StringComparison.OrdinalIgnoreCase)) saved = saved.Substring(7);
            await LoadStartupModelAsync(SakuraAvatarViewport.StartupAvatar(saved));
        }

        private async Task LoadStartupModelAsync(string startupModel)
        {
            if (SakuraBackend.RecoveringRenderer) return;
            if (viewport == null || backend == null) return;
            try
            {
                await viewport.LoadModel(backend.SourceFolder, SakuraAvatarViewport.RestoreCharacterReference(backend.SourceFolder, startupModel));
            }
            catch (Exception error) when (error is System.IO.DirectoryNotFoundException || error is System.IO.FileNotFoundException)
            {
                Debug.LogWarning($"[Sakura] Clearing unavailable startup model '{startupModel}': {error.Message}");
                PlayerPrefs.SetString("sakura-selected-model", "");
                PlayerPrefs.Save();
                SetStatus("Saved model was unavailable; choose a model from Models.");
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception error)
            {
                Debug.LogWarning($"[Sakura] Startup model load failed for '{startupModel}': {error.Message}");
            }
        }
    }
}
