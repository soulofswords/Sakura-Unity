using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Live2D.Cubism.Core;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UIElements;

namespace Sakura.Unity
{
    public sealed partial class SakuraMobile : MonoBehaviour
    {
        private VisualElement root, settings, chat, controls, chooser;
        private Label mobileModeLabel;
        private VisualElement mobileUpdateBar;
        private IVisualElementScheduledItem safeAreaRefresh;
        private ScrollView messages;
        private Label status;
        private Label settingsStatus;
        private Button mic, settingsButton;
        private Button dictate;
        private SakuraAvatarViewport viewport;
        private GameObject lipSyncAvatar;
        private CubismParameter lipSyncMouth;
        private JObject preferences = new JObject();
        private JArray history = new JArray();
        private UnityWebRequest request;
        private bool busy, listening, speaking;
        private bool dictating;
        private int recognitionRevision;
        private int speechRevision;
        private UnityWebRequest speechRequest;
        private AudioSource desktopVoice;
        private string selected = "";
        private int modelSelectionRevision;
        private string experience = "", edition = "";
        private JArray localHistory;
        private string Fingerprint => (string)preferences["backend_fingerprint"] ?? "";
        private string DataRoot => Application.persistentDataPath;
        private string Name => (string)preferences["name"] ?? "Sakura";
        private string Language => (string)preferences["language"] ?? "English";
        private const string AutoProvider = "Auto-detect";
        private const string UnknownProviderMessage = "Choose the provider that issued this key.";
        private string Provider => (string)preferences["provider"] ?? AutoProvider;
        private string BackendHost => SakuraMobileBackend.Host(preferences);
        private string BackendToken => SakuraMobileBackend.Token(preferences);
        private bool PreferDesktop => experience == "pc";
        private static bool NativePhone => Application.platform == RuntimePlatform.Android || Application.platform == RuntimePlatform.IPhonePlayer;
        private bool BackendConfigured => SakuraMobileBackend.Configured(BackendHost,BackendToken);
        private bool DirectConfigured => !string.IsNullOrWhiteSpace((string)preferences["key"]) &&
            !string.IsNullOrWhiteSpace((string)preferences["model"]) && ProviderAddress(Provider, (string)preferences["provider_address"]) != null;
        private long responseCode;
        private string responseError, replyText;

        private void OnEnable()
        {
            gameObject.name = "Sakura Mobile";
            Application.targetFrameRate = 60;
            if (FindFirstObjectByType<AudioListener>() == null) gameObject.AddComponent<AudioListener>();
            LoadPreferences();
            var document = GetComponent<UIDocument>() ?? gameObject.AddComponent<UIDocument>();
            if (document.panelSettings == null) document.panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
            document.panelSettings.themeStyleSheet = Resources.Load<ThemeStyleSheet>("Sakura/StudioTheme");
            document.panelSettings.scaleMode = PanelScaleMode.ScaleWithScreenSize;
            document.panelSettings.referenceResolution = new Vector2Int(480,900);
            var surface = document.rootVisualElement;
            surface.Clear();
            surface.AddToClassList("studio");
            root = new VisualElement();
            root.AddToClassList("mobile-studio");
            surface.Add(root);
            surface.styleSheets.Add(Resources.Load<StyleSheet>("Sakura/Studio"));
            var skin = Resources.Load<StyleSheet>("Sakura/SakugaStudio");
            if (skin != null) surface.styleSheets.Add(skin);
            Rect lastSafeArea = default;
            Vector2Int lastScreen = default;
            void RefreshSafeArea()
            {
                var screen = new Vector2Int(Screen.width, Screen.height);
                Rect safe = Screen.safeArea;
                if (screen == lastScreen && safe == lastSafeArea) return;
                lastScreen = screen; lastSafeArea = safe;
                var insets = SakuraMobileCore.SafeAreaInsets(safe, screen);
                root.style.left = Length.Percent(insets.x * 100);
                root.style.top = Length.Percent(insets.y * 100);
                root.style.right = Length.Percent(insets.z * 100);
                root.style.bottom = Length.Percent(insets.w * 100);
                root.EnableInClassList("mobile-landscape", screen.x > screen.y);
            }
            RefreshSafeArea();
            safeAreaRefresh = root.schedule.Execute(RefreshSafeArea).Every(250);
            root.style.unityFontDefinition = FontDefinition.FromFont(Resources.Load<Font>("Sakura/Fonts/DMSans"));
            var header = new VisualElement(); header.AddToClassList("mobile-header"); root.Add(header);
            var logo = new Image { image = Resources.Load<Texture2D>("Sakura/MobileLogo"), scaleMode = ScaleMode.ScaleToFit };
            logo.style.width = logo.style.height = 34; header.Add(logo);
            mobileModeLabel = new Label("Sakura Mobile");
            mobileModeLabel.AddToClassList("mobile-mode-indicator"); header.Add(mobileModeLabel);
            header.Add(new Button(ShowChooser) { text = "Modes" });
            settingsButton = new Button(ShowSettings) { text = "Settings" };
            header.Add(settingsButton);
            // Keep a new release visible after leaving the mode chooser, without crowding the phone header.
            mobileUpdateBar = new VisualElement();
            root.Add(mobileUpdateBar);
            SakuraUpdates.For(this).Attach(mobileUpdateBar, header: true);
            var stage = new VisualElement(); stage.AddToClassList("mobile-stage"); root.Add(stage);
            viewport = GetComponent<SakuraAvatarViewport>() ?? gameObject.AddComponent<SakuraAvatarViewport>(); viewport.Attach(stage);
            viewport.StatusChanged += SetStatus;
            viewport.ModelChanged += BuildLocalExpressions;
            chat = new VisualElement(); chat.AddToClassList("mobile-chat"); root.Add(chat);
            messages = new ScrollView(); messages.style.flexGrow = 1; chat.Add(messages);
            RefreshMessages();
            status = new Label("Microphone off") { enableRichText = false };
            status.AddToClassList("mobile-status"); status.style.whiteSpace = WhiteSpace.Normal; chat.Add(status);
            var row = new VisualElement(); row.style.flexDirection = FlexDirection.Row; chat.Add(row);
            mic = new Button(ToggleMic) { text = "Mic off" };
            if (NativePhone) row.Add(mic);
            var input = new TextField { name = "mobile-chat-input" }; input.style.flexGrow = 1; row.Add(input);
            var send = new Button { text = "Send" };
            send.AddToClassList("sakuga-primary");
            SakuraUiImpact.Attach(send);
            void Send()
            {
                string text = input.value;
                if (busy || string.IsNullOrWhiteSpace(text)) return;
                input.value = "";
                SakuraUiImpact.Play(send);
                StartCoroutine(Chat(text, () =>
                {
                    if (string.IsNullOrWhiteSpace(input.value)) input.value = text;
                }));
            }
            send.clicked += Send;
            row.Add(send);
            input.RegisterCallback<KeyDownEvent>(evt => { if (evt.keyCode == KeyCode.Return) { Send(); evt.StopPropagation(); } });
            var voiceActions = new VisualElement { style = { flexDirection = FlexDirection.Row } };
            dictate = new Button(() => BeginRecognition(true)) { text = "Dictate", style = { flexGrow = 1 } };
            if (NativePhone) voiceActions.Add(dictate);
            voiceActions.Add(new Button(StopSpeaking) { text = "Stop speaking", style = { flexGrow = 1 } });
            chat.Add(voiceActions);
            var cameraActions = new VisualElement { name = "paired-camera", style = { display = DisplayStyle.None } };
            var cameraShare = new Button(() =>
            {
                if (sharingCompanionCamera) StopCompanionCamera();
                else StartCoroutine(ShareCompanionCamera(++companionCameraGeneration));
            }) { name = "paired-camera-toggle", text = "Share phone camera" };
            cameraActions.Add(cameraShare);
            var preview = new Image { name = "paired-camera-preview", scaleMode = ScaleMode.ScaleToFit };
            preview.style.height = 120;
            preview.style.display = DisplayStyle.None;
            cameraActions.Add(preview);
            var askCamera = new Button(() =>
            {
                string question = input.value?.Trim();
                if (busy) return;
                string image = LatestCompanionFrame;
                if (string.IsNullOrEmpty(image)) { SetStatus("Start sharing and wait for a camera image."); return; }
                input.value = "";
                StartCoroutine(Chat(string.IsNullOrEmpty(question) ? "What can you see in this view?" : question,
                    () => { if (string.IsNullOrWhiteSpace(input.value)) input.value = question; }, image));
            }) { name = "paired-camera-ask", text = "Ask about this view" };
            askCamera.SetEnabled(false);
            cameraActions.Add(askCamera);
            var cameraInChat = new Toggle("Include camera in chat") { name = "paired-camera-in-chat" };
            cameraInChat.SetEnabled(false);
            cameraActions.Add(cameraInChat);
            chat.Add(cameraActions);
            var refresh = new Button(() => StartCoroutine(LoadBackendHistory())) { text = "Refresh PC conversation" };
            refresh.name = "mobile-refresh-history"; chat.Add(refresh);
            controls = new ScrollView(); root.Add(controls);
            controls.style.maxHeight = new Length(34, LengthUnit.Percent);
            status.RemoveFromHierarchy(); root.Add(status);
            localHistory = history;
            selected = SakuraAvatarViewport.StartupAvatar((string)preferences["character"]);
            ShowChooser();
            _ = SelectModel(selected);
        }

        private void ShowChooser()
        {
            if (busy) { SetStatus("Wait for the current request to finish."); return; }
            allowDesktopTracking = false;
            desktopTrackingGeneration++;
            StopTracking();
            StopCompanionCamera();
            CloseDesktopControl();
            StopSpeaking();
            CancelRecognition();
            experience = edition = "";
            settingsButton.SetEnabled(false);
            mobileUpdateBar.style.display = DisplayStyle.None;
            mobileModeLabel.text = "Sakura Mobile";
            settings?.RemoveFromHierarchy(); settings = null;
            chooser?.RemoveFromHierarchy();
            chat.style.display = DisplayStyle.None; controls.style.display = DisplayStyle.None;
            chooser = new ScrollView(); chooser.AddToClassList("mobile-settings"); chooser.AddToClassList("mobile-mode-chooser"); root.Add(chooser);
            var title = new Label("Choose how to use Sakura Mobile") { name = "mobile-mode-title" };
            title.AddToClassList("mobile-mode-title"); chooser.Add(title);
            AddMode("phone", "Use on this phone", "Chat with Sakura using your AI provider.");
            AddMode("vtuber", "VTuber", "Animate your character with face tracking.");
            AddMode("pc", "Connect to Windows or Mac", "Use your desktop chat or VTuber controls from this phone.");

            SakuraUpdates.For(this).Attach(chooser);
            void AddMode(string mode, string title, string description)
            {
                var card = new Button(() => OpenMode(mode));
                card.AddToClassList("mobile-mode-card");
                card.AddToClassList("mobile-mode-" + mode);
                card.AddToClassList(SakuraUiImpact.PressClass);
                chooser.Add(card);
                var name = new Label(title) { pickingMode = PickingMode.Ignore };
                name.AddToClassList("mobile-mode-name"); card.Add(name);
                var detail = new Label(description) { pickingMode = PickingMode.Ignore };
                detail.AddToClassList("mobile-mode-detail"); card.Add(detail);
            }
        }

        private void OpenMode(string mode)
        {
            experience = mode; edition = "";
            settingsButton.SetEnabled(true);
            mobileUpdateBar.style.display = DisplayStyle.Flex;
            mobileModeLabel.text = mode == "phone" ? "Companion" : mode == "vtuber" ? "VTuber" : "Desktop link";
            chooser?.RemoveFromHierarchy(); chooser = null;
            history = PreferDesktop ? new JArray() : localHistory;
            chat.Q<TextField>("mobile-chat-input").SetValueWithoutNotify("");
            RefreshMessages();
            chat.style.display = mode == "phone" ? DisplayStyle.Flex : DisplayStyle.None;
            chat.Q("mobile-refresh-history").style.display = PreferDesktop ? DisplayStyle.Flex : DisplayStyle.None;
            controls.Clear();
            controls.style.display = mode == "vtuber" ? DisplayStyle.Flex : DisplayStyle.None;
            if (mode == "vtuber") BuildLocalExpressions();
            else if (PreferDesktop && BackendConfigured && SakuraMobileBackend.NormalizeFingerprint(Fingerprint) != null)
                StartCoroutine(ConnectDesktop(BackendHost, Fingerprint, BackendToken, ""));
            else if (PreferDesktop || !DirectConfigured) ShowSettings();
        }

        private void RefreshMessages()
        {
            messages.Clear();
            foreach (JObject turn in history.OfType<JObject>())
                Message((string)turn["content"], (string)turn["role"] == "user", scroll: false);
            ScrollToLatestMessage();
        }

        private void BuildLocalExpressions()
        {
            if (experience != "vtuber") return;
            controls.Clear();
            if (Application.platform == RuntimePlatform.Android || Application.platform == RuntimePlatform.IPhonePlayer)
                AddTrackingControls();
            if (viewport.Expressions == null) { controls.Add(new Label("Import or select a character to use expressions.")); return; }
            var expressions = viewport.Expressions;
            foreach (var expression in expressions.Entries)
            {
                var toggle = new Toggle(expression.Name) { value = expression.Active };
                toggle.RegisterValueChangedCallback(evt => { if (expressions != null) expressions.SetActive(expression.Id, evt.newValue); });
                controls.Add(toggle);
            }
            foreach (var action in expressions.Actions)
                controls.Add(new Button(() => { if (expressions != null) expressions.RunAction(action.Id); }) { text = action.Name });
        }

        private void LoadPreferences()
        {
            try
            {
                string json = "";
                if (Application.platform == RuntimePlatform.Android) json = Platform<string>("load");
#if UNITY_IOS && !UNITY_EDITOR
                else if (Application.platform == RuntimePlatform.IPhonePlayer) json = LoadIosPreferences();
#endif
                if (!string.IsNullOrEmpty(json)) preferences = JObject.Parse(json);
                history = preferences["history"] as JArray ?? new JArray();
            }
            catch { preferences = new JObject(); SetStatus("Saved settings could not be decrypted. Re-enter the API key in Settings."); }
        }

        private void SavePreferences()
        {
            preferences["history"] = localHistory ?? history;
            string json = preferences.ToString(Newtonsoft.Json.Formatting.None);
            if (Application.platform == RuntimePlatform.Android) Platform("save", json);
#if UNITY_IOS && !UNITY_EDITOR
            else if (Application.platform == RuntimePlatform.IPhonePlayer && SakuraIosSavePreferences(json) != 0)
                throw new IOException("Sakura settings could not be saved in the iPhone Keychain.");
#endif
        }

        private static T Platform<T>(string method, params object[] arguments)
        {
            using var unity = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity = unity.GetStatic<AndroidJavaObject>("currentActivity");
            using var bridge = new AndroidJavaClass("app.sakura.unity.SakuraMobilePlatform");
            return bridge.CallStatic<T>(method,new object[] { activity }.Concat(arguments).ToArray());
        }

        private static void Platform(string method, params object[] arguments)
        {
            using var unity = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity = unity.GetStatic<AndroidJavaObject>("currentActivity");
            using var bridge = new AndroidJavaClass("app.sakura.unity.SakuraMobilePlatform");
            bridge.CallStatic(method,new object[] { activity }.Concat(arguments).ToArray());
        }

        private void ShowSettings()
        {
            if (experience == "") return;
            if (settings != null) { settings.RemoveFromHierarchy(); settings = null; }
            settings = new ScrollView(); settings.AddToClassList("mobile-settings"); root.Add(settings);
            var toolbar = new VisualElement(); toolbar.AddToClassList("mobile-settings-toolbar"); settings.Add(toolbar);
            var title = new Label(PreferDesktop ? "Connect to desktop" : "Settings & characters");
            title.AddToClassList("mobile-section-title"); toolbar.Add(title);
            toolbar.Add(new Button(() => { settings.RemoveFromHierarchy(); settings = null; }) { text = "Done" });
            var feedback = new Label { enableRichText = false }; feedback.style.whiteSpace = WhiteSpace.Normal; settings.Add(feedback); settingsStatus = feedback;
            if (PreferDesktop)
            {
                foreach (var savedPc in SakuraMobileBackend.SavedDesktops(preferences))
                {
                    string kind = (string)savedPc["edition"];
                    string savedHost = (string)savedPc["host"], savedPin = (string)savedPc["fingerprint"], savedToken = (string)savedPc["token"];
                    if (!SakuraMobileBackend.Configured(savedHost, savedToken) || SakuraMobileBackend.NormalizeFingerprint(savedPin) == null) continue;
                    settings.Add(new Button(() =>
                    {
                        if (busy) return;
                        settings.RemoveFromHierarchy(); settings = null;
                        StartCoroutine(ConnectDesktop(savedHost, savedPin, savedToken, ""));
                    }) { text = (kind == "companion" ? "Companion" : "VTuber") + " · " + savedHost });
                }
                var backendHost = new TextField("Windows or Mac address") { value = BackendHost, tooltip = "The HTTPS address shown in Sakura desktop, for example https://192.168.1.10:8771" }; settings.Add(backendHost);
                var code = new TextField("New pairing code (optional)") { isPasswordField = true }; settings.Add(code);
                var fingerprint = new TextField("Certificate fingerprint shown in Sakura desktop") { value = Fingerprint }; settings.Add(fingerprint);
                var backendToken = new TextField("Pairing or desktop token") { isPasswordField = true, value = BackendToken }; settings.Add(backendToken);
                backendHost.RegisterValueChangedCallback(_ => { backendToken.value = ""; fingerprint.value = ""; });
                fingerprint.RegisterValueChangedCallback(_ => backendToken.value = "");
                settings.Add(new Button(() =>
                {
                    if (busy) return;
                    var host = SakuraMobileBackend.NormalizeHost(backendHost.value);
                    string pin = SakuraMobileBackend.NormalizeFingerprint(fingerprint.value);
                    if (host == null || !host.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || pin == null)
                    { feedback.text = "Enter the desktop address and its SHA-256 fingerprint as displayed in Sakura."; return; }
                    string token = backendToken.value.Trim();
                    if (string.IsNullOrWhiteSpace(code.value) && !SakuraMobileBackend.Configured(host, token))
                    { feedback.text = "Enter a new pairing code or an existing pairing token."; return; }
                    string pairingCode = code.value.Trim();
                    settings.RemoveFromHierarchy(); settings = null;
                    StartCoroutine(ConnectDesktop(host, pin, token, pairingCode));
                }) { text = "Connect" });
                SakuraUpdates.For(this).Attach(settings);
                return;
            }
            if (experience == "phone")
            {
                var name = new TextField("Companion name") { value = Name }; settings.Add(name);
                var language = new DropdownField("Conversation language",new List<string> { "English","Hindi","Japanese" },Language); settings.Add(language);
                var provider = new DropdownField("AI provider",new List<string> { AutoProvider,"Gemini","OpenAI","Groq","OpenRouter","DeepSeek","OpenAI-compatible" },Provider); settings.Add(provider);
                var address = new TextField("Provider API base URL") { value = (string)preferences["provider_address"] ?? "", tooltip = "HTTPS endpoint including the API prefix, for example https://example.com/v1" };
                address.style.display = provider.value == "OpenAI-compatible" ? DisplayStyle.Flex : DisplayStyle.None; settings.Add(address);
                var model = new TextField("Model") { value = (string)preferences["model"] ?? "" }; settings.Add(model);
                var key = new TextField("API key") { isPasswordField = true, value = (string)preferences["key"] ?? "" }; settings.Add(key);
                var found = new DropdownField("Available models", new List<string>(), -1); found.style.display = DisplayStyle.None; settings.Add(found);
                found.RegisterValueChangedCallback(evt => model.value = evt.newValue);
                void ShowProviderHint()
                {
                    if (provider.value != AutoProvider || string.IsNullOrWhiteSpace(key.value)) { feedback.text = ""; return; }
                    string detected = ResolvePhoneProvider(provider.value, key.value, out string error);
                    feedback.text = error ?? "Detected provider: " + detected + ".";
                }
                key.RegisterValueChangedCallback(evt =>
                {
                    if (provider.value == AutoProvider && SakuraCloudKey.DetectProvider(evt.previousValue) != SakuraCloudKey.DetectProvider(evt.newValue))
                        model.SetValueWithoutNotify("");
                    found.style.display = DisplayStyle.None;
                    ShowProviderHint();
                });
                provider.RegisterValueChangedCallback(evt =>
                {
                    address.style.display = evt.newValue == "OpenAI-compatible" ? DisplayStyle.Flex : DisplayStyle.None;
                    model.value = evt.newValue == Provider ? (string)preferences["model"] ?? "" : "";
                    if (evt.previousValue != AutoProvider || string.IsNullOrWhiteSpace(key.value))
                        key.SetValueWithoutNotify(evt.newValue == Provider ? (string)preferences["key"] ?? "" : "");
                    found.style.display = DisplayStyle.None;
                    ShowProviderHint();
                });
                ShowProviderHint();
                address.RegisterValueChangedCallback(_ => { key.value = ""; model.value = ""; found.style.display = DisplayStyle.None; });
                var discover = new Button(() => StartCoroutine(FindProviderModels(provider, address, key, model, found, feedback))) { text = "Find models" };
                settings.Add(discover);
                var mode = new DropdownField("Conversation mode",new List<string> { "Friend","Teacher" },(string)preferences["mode"] ?? "Friend"); settings.Add(mode);
                var voice = new Toggle("Speak replies") { value = preferences.Value<bool?>("voice") ?? true }; settings.Add(voice);
                if (Application.platform == RuntimePlatform.Android)
                    settings.Add(new Label("Android speech recognition uses your phone’s speech service. Keys and conversation history are encrypted with Android Keystore. Microphone starts off."));
                else if (Application.platform == RuntimePlatform.IPhonePlayer)
                    settings.Add(new Label("Voice input uses Apple speech recognition, which may send audio to Apple for processing. Keys and conversation history are stored in the iPhone Keychain. Microphone starts off."));
                settings.Add(new Button(() =>
                {
                    if (busy) return;
                    string credential = key.value.Trim();
                    if (key.value.Any(char.IsControl)) { feedback.text = "Enter a valid API key."; return; }
                    string error = null;
                    string selectedProvider = credential.Length == 0 && provider.value == AutoProvider
                        ? AutoProvider : ResolvePhoneProvider(provider.value, credential, out error);
                    if (selectedProvider == null) { feedback.text = error; return; }
                    if (selectedProvider != AutoProvider && ProviderAddress(selectedProvider, address.value) == null)
                    { feedback.text = "Enter a valid HTTPS provider address."; return; }
                    preferences["name"] = name.value.Trim().Substring(0,Math.Min(80,name.value.Trim().Length));
                    preferences["language"] = language.value; preferences["provider"] = selectedProvider;
                    if (selectedProvider == "OpenAI-compatible") preferences["provider_address"] = address.value.Trim();
                    preferences["model"] = model.value.Trim(); preferences["key"] = credential; preferences["mode"] = mode.value;
                    preferences["voice"] = voice.value;
                    try
                    {
                        SavePreferences(); feedback.text = "Settings saved";
                    }
                    catch { feedback.text = "Could not save encrypted settings. Please retry."; }
                }) { text = "Save settings" });
                if (Application.platform == RuntimePlatform.Android)
                    settings.Add(new Button(ShowPhoneApps) { text = "Open an installed app" });
            }
            SakuraUpdates.For(this).Attach(settings);
            settings.Add(new Label("Characters"));
            settings.Add(new Button(ShowCloudLibrary) { text = "Sakura cloud models" });
            settings.Add(new Button(() =>
            {
                if (busy) return;
                if (!BackendConfigured || SakuraMobileBackend.NormalizeFingerprint(Fingerprint) == null)
                { feedback.text = "Pair your desktop in Connect to PC first, then return here."; return; }
                StartCoroutine(ImportFromDesktop());
            }) { text = "Request model from PC" });
            if (NativePhone) settings.Add(new Button(() =>
            {
                if (Application.platform == RuntimePlatform.Android) Platform("chooseModel",gameObject.name);
#if UNITY_IOS && !UNITY_EDITOR
                else if (Application.platform == RuntimePlatform.IPhonePlayer) SakuraIosChooseModel(gameObject.name, SakuraMobileCore.MaxPackageBytes);
#endif
            }) { text = "Import model from phone" });
            settings.Add(new Button(() => _ = SelectModel(SakuraAvatarViewport.SampleAvatar))
                { text = "Sakura · Live2D" });
            foreach (var entry in SakuraMobileCore.FindModels(DataRoot))
            {
                var row = new VisualElement(); row.style.flexDirection = FlexDirection.Row; settings.Add(row);
                var choose = new Button(() => _ = SelectModel(entry.path)) { text = entry.name + " · " + entry.format };
                choose.style.flexGrow = 1; row.Add(choose);
                var remove = new Button { text = "Delete" }; row.Add(remove);
                bool confirmed = false;
                remove.clicked += () =>
                {
                    if (!confirmed) { confirmed = true; remove.text = "Confirm delete"; return; }
                    try
                    {
                        if (selected == entry.path)
                        {
                            viewport.UnloadModel(); selected = ""; preferences.Remove("character"); SavePreferences();
                        }
                        SakuraMobileCore.DeleteModel(entry.path,DataRoot); ShowSettings();
                    }
                    catch (Exception error) { SetStatus(error.Message); }
                };
            }
            if (experience == "phone") settings.Add(new Button(() => { history.Clear(); messages.Clear(); SavePreferences(); feedback.text = "Conversation history cleared"; }) { text = "Clear conversation history" });
        }

        private IEnumerator ConnectDesktop(string host, string fingerprint, string token, string pairingCode)
        {
            if (busy) yield break;
            busy = true;
            SetStatus("Connecting to Sakura desktop…");
            try
            {
                if (pairingCode.Length > 0)
                {
                    string deviceId = (string)preferences["device_id"] ?? Guid.NewGuid().ToString("N");
                    var pairing = new JObject { ["code"] = pairingCode, ["device_id"] = deviceId, ["device_name"] = SystemInfo.deviceModel };
                    using var exchange = SakuraMobileBackend.PairedRequest(host + "/pair", fingerprint, null, pairing);
                    request = exchange;
                    yield return exchange.SendWebRequest();
                    if (exchange.result != UnityWebRequest.Result.Success)
                    {
                        SetStatus(exchange.responseCode == 401 ? "The pairing code is wrong or expired. Get a new code on the PC." : SakuraMobileBackend.BackendError(exchange.responseCode));
                        yield break;
                    }
                    token = (string)ReadObject(exchange)["token"];
                    if (!SakuraMobileBackend.Configured(host, token))
                    { SetStatus("The PC did not return a pairing token."); yield break; }
                    preferences["device_id"] = deviceId;
                }
                using var stateRequest = SakuraMobileBackend.PairedRequest(host + "/state", fingerprint, token);
                request = stateRequest;
                yield return stateRequest.SendWebRequest();
                if (stateRequest.result != UnityWebRequest.Result.Success)
                { SetStatus(SakuraMobileBackend.BackendError(stateRequest.responseCode)); yield break; }
                JObject state = ReadObject(stateRequest);
                edition = (string)state["edition"] ?? "";
                if (edition != "companion" && edition != "vtuber")
                { SetStatus("The PC did not identify its Sakura edition."); yield break; }
                preferences["backend_host"] = host;
                preferences["backend_token"] = token;
                preferences["backend_fingerprint"] = fingerprint;
                SakuraMobileBackend.RememberDesktop(preferences, edition, host, fingerprint, token);
                bool saved = true;
                try { SavePreferences(); } catch { saved = false; }
                SetStatus((edition == "vtuber" ? "Connected to Sakura VTuber." : "Connected to Sakura Companion.") +
                    (saved ? "" : " The phone could not save the pairing."));
                controls.Clear();
                chat.style.display = edition == "companion" ? DisplayStyle.Flex : DisplayStyle.None;
                chat.Q("phone-desktop-manual")?.RemoveFromHierarchy();
                chat.Q("phone-agent-task")?.RemoveFromHierarchy();
                if (edition == "companion")
                    chat.Add(new Button(() =>
                    {
                        var input = chat.Q<TextField>("mobile-chat-input");
                        if (string.IsNullOrWhiteSpace(input.value)) input.value = "agent: ";
                        input.Focus();
                    }) { text = "Queue a PC Agent task", name = "phone-agent-task" });
                var manual = new Button(() => StartCoroutine(OpenDesktopControl())) { text = "Control PC desktop", name = "phone-desktop-manual" };
                if (state.Value<bool>("desktop_control_available"))
                {
                    if (edition == "companion") chat.Add(manual);
                    else controls.Add(manual);
                }
                chat.Q("paired-camera").style.display = edition == "companion" && NativePhone ? DisplayStyle.Flex : DisplayStyle.None;
                controls.style.display = edition == "vtuber" ? DisplayStyle.Flex : DisplayStyle.None;
                if (edition == "vtuber")
                {
                    BuildDesktopExpressions(state);
                    BuildDesktopShowDeck(state["hotkey_deck"] as JArray);
                }
            }
            finally { request = null; busy = false; }
            if (edition == "companion") yield return LoadBackendHistory();
        }

        private VisualElement desktopOverlay;
        private Texture2D desktopTexture;
        private string desktopSession;
        private int desktopRevision;
        private bool desktopInputPending;

        private IEnumerator OpenDesktopControl()
        {
            if (desktopOverlay != null || !PreferDesktop || !BackendConfigured) yield break;
            int revision = ++desktopRevision;
            var host = BackendHost; var pin = Fingerprint; var token = BackendToken;
            var overlay = new VisualElement { style = { position = Position.Absolute, left = 0, right = 0,
                top = 0, bottom = 0, paddingLeft = 14, paddingRight = 14, paddingTop = 28, paddingBottom = 14,
                backgroundColor = new Color(.05f, .06f, .08f) } };
            desktopOverlay = overlay;
            root.Add(overlay);
            overlay.Add(new Button(CloseDesktopControl) { text = "Close desktop control" });
            var feedback = new Label("Approve desktop control on the PC.");
            overlay.Add(feedback);
            using (var start = SakuraMobileBackend.PairedRequest(host + "/desktop/session", pin, token, new JObject()))
            {
                start.timeout = 95;
                yield return start.SendWebRequest();
                string approved = (string)ReadObject(start)["session"];
                if (revision != desktopRevision)
                {
                    if (!string.IsNullOrEmpty(approved)) yield return ReleaseDesktopSession(host, pin, token, approved);
                    yield break;
                }
                if (start.result != UnityWebRequest.Result.Success || string.IsNullOrEmpty(approved))
                { feedback.text = (string)ReadObject(start)["detail"] ?? "The PC did not approve desktop control."; yield break; }
                desktopSession = approved;
            }
            feedback.text = "Desktop connected";
            var screen = new Image { scaleMode = ScaleMode.ScaleToFit };
            screen.style.flexGrow = 1; screen.style.minHeight = 40;
            overlay.Add(screen);
            var toolbar = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap } };
            overlay.Add(toolbar);
            var clickMode = new DropdownField(new List<string> { "Left click", "Right click", "Double click" }, 0);
            toolbar.Add(clickMode);
            var keys = new TextField { label = "Keys or text", style = { flexGrow = 1 } };
            overlay.Add(keys);
            void Input(JObject body)
            {
                if (!desktopInputPending && revision == desktopRevision && desktopSession != null)
                    StartCoroutine(SendDesktopInput(host, pin, token, desktopSession, body, feedback, revision));
            }
            toolbar.Add(new Button(() => Input(new JObject { ["action"] = "key", ["combo"] = keys.value })) { text = "Press keys" });
            toolbar.Add(new Button(() => Input(new JObject { ["action"] = "text", ["text"] = keys.value })) { text = "Type text" });
            Vector2 previous = new Vector2(.5f, .5f);
            Vector2? anchor = null;
            bool Point(Vector2 position, out Vector2 point)
            {
                point = default;
                if (desktopTexture == null || screen.contentRect.width <= 0 || screen.contentRect.height <= 0) return false;
                var rect = screen.contentRect;
                float scale = Mathf.Min(rect.width / desktopTexture.width, rect.height / desktopTexture.height);
                var size = new Vector2(desktopTexture.width * scale, desktopTexture.height * scale);
                var offset = position - (rect.center - size * .5f);
                point = new Vector2(offset.x / size.x, offset.y / size.y);
                return point.x >= 0 && point.x <= 1 && point.y >= 0 && point.y <= 1;
            }
            screen.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.isPrimary && Point(evt.localPosition, out Vector2 point))
                { anchor = point; screen.CapturePointer(evt.pointerId); }
            });
            screen.RegisterCallback<PointerCancelEvent>(_ => anchor = null);
            screen.RegisterCallback<PointerUpEvent>(evt =>
            {
                if (!anchor.HasValue || !evt.isPrimary) return;
                Vector2 from = anchor.Value; anchor = null;
                if (screen.HasPointerCapture(evt.pointerId)) screen.ReleasePointer(evt.pointerId);
                if (!Point(evt.localPosition, out Vector2 to)) return;
                previous = to;
                if (Vector2.Distance(from, to) > .025f)
                    Input(new JObject { ["action"] = "drag", ["x"] = from.x, ["y"] = from.y, ["to_x"] = to.x, ["to_y"] = to.y });
                else
                    Input(new JObject { ["action"] = "click", ["x"] = to.x, ["y"] = to.y,
                        ["button"] = clickMode.index == 1 ? "right" : "left", ["count"] = clickMode.index == 2 ? 2 : 1 });
            });
            foreach (string direction in new[] { "up", "down" })
            {
                string selectedDirection = direction;
                toolbar.Add(new Button(() => Input(new JObject { ["action"] = "scroll", ["x"] = previous.x,
                    ["y"] = previous.y, ["direction"] = selectedDirection })) { text = "Scroll " + direction });
            }
            while (revision == desktopRevision && Application.isFocused)
            {
                using var frame = SakuraMobileBackend.PairedRequest(host + "/desktop/frame?session=" + Uri.EscapeDataString(desktopSession), pin, token);
                frame.timeout = 4;
                yield return frame.SendWebRequest();
                if (revision != desktopRevision) yield break;
                if (frame.result == UnityWebRequest.Result.Success)
                {
                    desktopTexture ??= new Texture2D(2, 2, TextureFormat.RGB24, false);
                    if (desktopTexture.LoadImage(frame.downloadHandler.data)) screen.image = desktopTexture;
                }
                else if (frame.responseCode != 429)
                {
                    string error = (string)ReadObject(frame)["detail"];
                    CloseDesktopControl();
                    SetStatus(error ?? "Desktop control disconnected.");
                    yield break;
                }
                yield return new WaitForSecondsRealtime(.21f);
            }
            if (revision == desktopRevision) CloseDesktopControl();
        }

        private IEnumerator SendDesktopInput(string host, string pin, string token, string session, JObject body, Label feedback, int revision)
        {
            desktopInputPending = true;
            body["session"] = session;
            try
            {
                using var input = SakuraMobileBackend.PairedRequest(host + "/desktop/input", pin, token, body);
                input.timeout = 4;
                yield return input.SendWebRequest();
                if (revision == desktopRevision)
                    feedback.text = input.result == UnityWebRequest.Result.Success ? "Desktop connected" :
                        (string)ReadObject(input)["detail"] ?? "The PC did not accept the input.";
            }
            finally { desktopInputPending = false; }
        }

        private IEnumerator ReleaseDesktopSession(string host, string pin, string token, string session)
        {
            using var close = SakuraMobileBackend.PairedRequest(host + "/desktop/close", pin, token, new JObject { ["session"] = session });
            close.timeout = 3;
            yield return close.SendWebRequest();
        }

        private void CloseDesktopControl()
        {
            if (desktopOverlay == null) return;
            desktopRevision++;
            desktopOverlay.RemoveFromHierarchy(); desktopOverlay = null;
            if (desktopTexture != null) { Destroy(desktopTexture); desktopTexture = null; }
            if (desktopSession != null && isActiveAndEnabled)
                StartCoroutine(ReleaseDesktopSession(BackendHost, Fingerprint, BackendToken, desktopSession));
            desktopSession = null;
        }

        private void BuildDesktopExpressions(JObject state)
        {
            controls.Add(new Button(() => StartCoroutine(ConnectDesktop(BackendHost, Fingerprint, BackendToken, ""))) { text = "Refresh PC expressions" });
            var active = new HashSet<string>((state["active_expressions"] as JArray ?? new JArray()).Values<string>());
            var expressions = (state["expressions"] as JArray ?? new JArray()).Values<string>().Where(name => !string.IsNullOrWhiteSpace(name)).Distinct().ToList();
            if (expressions.Count == 0) controls.Add(new Label("The PC avatar has no expressions available."));
            foreach (string name in expressions)
            {
                var toggle = new Toggle(name) { value = active.Contains(name) };
                toggle.RegisterValueChangedCallback(evt =>
                {
                    if (busy) { toggle.SetValueWithoutNotify(evt.previousValue); return; }
                    StartCoroutine(SetDesktopExpression(name, toggle, evt.previousValue));
                });
                controls.Add(toggle);
            }
        }

        private IEnumerator SetDesktopExpression(string name, Toggle toggle, bool previous)
        {
            busy = true;
            try
            {
                var body = new JObject { ["type"] = "expression", ["name"] = name, ["enabled"] = toggle.value };
                using var command = SakuraMobileBackend.PairedRequest(BackendHost + "/command", Fingerprint, BackendToken, body);
                request = command;
                yield return command.SendWebRequest();
                if (command.result == UnityWebRequest.Result.Success) SetStatus("Expression sent to your PC.");
                else { toggle.SetValueWithoutNotify(previous); SetStatus(SakuraMobileBackend.BackendError(command.responseCode)); }
            }
            finally { request = null; busy = false; }
        }

        private void BuildDesktopShowDeck(JArray slots)
        {
            if (slots == null) return;
            var scenes = slots.OfType<JObject>().Where(slot => (string)slot["kind"] == "scene" &&
                slot["id"]?.Type == JTokenType.String && slot["label"]?.Type == JTokenType.String).Take(12).ToArray();
            if (scenes.Length == 0) return;
            controls.Add(new Label("PC show deck"));
            foreach (var scene in scenes)
            {
                string id = (string)scene["id"];
                controls.Add(new Button(() => { if (!busy) StartCoroutine(RunDesktopScene(id)); }) { text = (string)scene["label"] });
            }
        }

        private IEnumerator RunDesktopScene(string id)
        {
            busy = true;
            try
            {
                using var command = SakuraMobileBackend.PairedRequest(BackendHost + "/command", Fingerprint, BackendToken,
                    new JObject { ["type"] = "deck", ["id"] = id });
                request = command;
                yield return command.SendWebRequest();
                string error = (string)ReadObject(command)["error"];
                SetStatus(command.result == UnityWebRequest.Result.Success && error == null ? "OBS scene switched on your PC."
                    : error ?? SakuraMobileBackend.BackendError(command.responseCode));
            }
            finally { request = null; busy = false; }
        }

        private static JObject ReadObject(UnityWebRequest web)
        {
            try { return JObject.Parse(web.downloadHandler.text); }
            catch (Newtonsoft.Json.JsonException) { return new JObject(); }
        }

        private void ShowPhoneApps()
        {
            var panel = settings;
            panel.Clear();
            panel.Add(new Button(ShowSettings) { text = "Back to settings" });
            panel.Add(new Label("Installed apps"));
            JArray apps;
            try { apps = JArray.Parse(Platform<string>("launcherApps")); }
            catch (Exception) { panel.Add(new Label("Android could not list launchable apps.")); return; }
            foreach (JObject app in apps.OfType<JObject>())
            {
                string package = (string)app["package"];
                var row = new VisualElement { style = { flexDirection = FlexDirection.Row } };
                var open = new Button(() => Platform("openApp", package, false)) { text = (string)app["label"], style = { flexGrow = 1 } };
                row.Add(open);
                row.Add(new Button(() => Platform("openApp", package, true)) { text = "App info" });
                panel.Add(row);
            }
            if (apps.Count == 0) panel.Add(new Label("No launchable apps are available."));
        }

        private async Task SelectModel(string path)
        {
            int revision = ++modelSelectionRevision;
            await viewport.LoadModel(DataRoot, path);
            if (this == null || revision != modelSelectionRevision || viewport.LastImportError != null || viewport.LoadedModelPath != path) return;
            preferences["character"] = selected = path;
            try { SavePreferences(); } catch { SetStatus("Character loaded, but the selection could not be saved."); }
        }

        [UnityEngine.Scripting.Preserve]
        public async void OnModelSelected(string path)
        {
            string rootFolder = DataRoot;
            SetStatus("Importing complete model package…");
            try
            {
                if (!isActiveAndEnabled) return;
                string imported = await Task.Run(() => SakuraMobileCore.ImportModel(path,rootFolder));
                if (this == null || !isActiveAndEnabled) return;
                await SelectModel(imported);
                string error = viewport.LastImportError;
                if (settings != null) ShowSettings();
                if (error != null) SetStatus("Could not load model. " + error);
            }
            catch (Exception error) { SetStatus("Could not import model. " + error.Message); }
            finally
            {
                if (Application.platform == RuntimePlatform.Android)
                    try { Platform("finishImport",path); } catch { SetStatus("Model processed. Temporary import cleanup needs a retry."); }
#if UNITY_IOS && !UNITY_EDITOR
                else if (Application.platform == RuntimePlatform.IPhonePlayer) SakuraIosFinishImport(path);
#endif
            }
        }

        [UnityEngine.Scripting.Preserve]
        public void OnImportError(string error) => SetStatus(error);
        [UnityEngine.Scripting.Preserve]
        public void OnTranscript(string result)
        {
            if (!CompleteRecognition(result, out string text)) return;
            if (string.IsNullOrWhiteSpace(text)) return;
            var input = chat?.Q<TextField>("mobile-chat-input");
            void KeepDraft()
            {
                if (input != null) input.value = SakuraVoice.AppendDraft(input.value, text);
            }
            if (dictating) { KeepDraft(); SetStatus("Dictation added to your draft."); return; }
            if (SakuraVoice.IsStopVoiceCommand(text)) { StopSpeaking(); SetStatus("Microphone off"); return; }
            StartCoroutine(Chat(text, KeepDraft));
        }
        [UnityEngine.Scripting.Preserve]
        public void OnRecognitionError(string result) { if (CompleteRecognition(result, out string error)) SetStatus(error); }
        public void OnSpeechState(string state) { speaking = state == "speaking"; if (!speaking) SetStatus(state == "error" ? "The phone’s speech voice is unavailable. Check Android text-to-speech settings." : "Ready"); }

        private bool CompleteRecognition(string result, out string text)
        {
            text = "";
            int separator = result.IndexOf(':');
            if (!listening || separator < 0 || !int.TryParse(result.Substring(0, separator), out int revision) || revision != recognitionRevision) return false;
            text = result.Substring(separator + 1);
            listening = false; UpdateMic();
            return true;
        }

        private void CancelRecognition()
        {
            recognitionRevision++;
            if (listening && Application.platform == RuntimePlatform.Android) Platform("stopListening");
#if UNITY_IOS && !UNITY_EDITOR
            else if (listening && Application.platform == RuntimePlatform.IPhonePlayer) SakuraIosCancelListening();
#endif
            listening = false; UpdateMic();
        }

        private void ToggleMic() => BeginRecognition(false);

        private void BeginRecognition(bool draftOnly)
        {
            if (listening)
            {
#if UNITY_IOS && !UNITY_EDITOR
                if (Application.platform == RuntimePlatform.IPhonePlayer)
                {
                    SakuraIosFinishListening(gameObject.name, recognitionRevision);
                    SetStatus("Finishing transcription…");
                    return;
                }
#endif
                CancelRecognition(); SetStatus("Microphone off"); return;
            }
            if (busy) { SetStatus("Preparing reply. Stop speaking or wait before recording another question."); return; }
            if (!NativePhone) return;
#if UNITY_ANDROID
            if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.Microphone))
            { UnityEngine.Android.Permission.RequestUserPermission(UnityEngine.Android.Permission.Microphone); SetStatus("Allow microphone access, then tap Mic."); return; }
#endif
            StopSpeaking(); dictating = draftOnly; listening = true; UpdateMic();
            SetStatus(draftOnly ? "Dictating into your draft…" : "Listening…");
            recognitionRevision++;
            if (Application.platform == RuntimePlatform.Android) Platform("listen", Language, gameObject.name, recognitionRevision);
#if UNITY_IOS && !UNITY_EDITOR
            else if (Application.platform == RuntimePlatform.IPhonePlayer)
                SakuraIosListen(Language, gameObject.name, recognitionRevision);
#endif
        }

        private void UpdateMic()
        {
            bool iphone = Application.platform == RuntimePlatform.IPhonePlayer;
            if (mic != null)
            {
                bool micActive = listening && (!iphone || !dictating);
                mic.text = micActive ? (iphone ? "Finish recording" : "● Mic on") : "Mic off";
                mic.style.backgroundColor = micActive ? new Color(.65f,.1f,.25f) : StyleKeyword.Null;
                mic.SetEnabled(!iphone || !listening || !dictating);
            }
            if (dictate != null)
            {
                dictate.text = iphone && listening && dictating ? "Finish dictation" : "Dictate";
                dictate.SetEnabled(!iphone || !listening || dictating);
            }
        }
        private void StopSpeaking()
        {
            speechRevision++;
            speechRequest?.Abort();
            speaking = false;
            if (desktopVoice != null) desktopVoice.Stop();
            if (Application.platform == RuntimePlatform.Android) Platform("stop");
#if UNITY_IOS && !UNITY_EDITOR
            else if (Application.platform == RuntimePlatform.IPhonePlayer) SakuraIosStopSpeaking();
#endif
        }

        private IEnumerator Chat(string text, Action restoreDraft, string cameraImage = null)
        {
            if (busy || string.IsNullOrWhiteSpace(text) || (experience != "phone" && !(PreferDesktop && edition == "companion")))
            { restoreDraft(); yield break; }
            bool useBackend = PreferDesktop;
            bool agentTask = useBackend && System.Text.RegularExpressions.Regex.IsMatch(text,
                @"^\s*(?:agent|computer)\s*[:-]", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (cameraImage == null && !agentTask && useBackend && chat.Q<Toggle>("paired-camera-in-chat").value)
            {
                cameraImage = LatestCompanionFrame;
                if (cameraImage == null)
                {
                    restoreDraft();
                    SetStatus("Waiting for a fresh camera image. Switch off Include camera in chat to send text only.");
                    yield break;
                }
            }
            int cameraSession = companionCameraGeneration;
            if (cameraImage == null && !agentTask && TryMobileAppRequest(text, useBackend)) yield break;
            if (!useBackend && !DirectConfigured)
            { restoreDraft(); SetStatus("Choose an AI provider, model and API key in Settings first."); yield break; }
            if (listening && Application.platform == RuntimePlatform.IPhonePlayer) CancelRecognition();
            busy = true; StopSpeaking();
            var pending = Message(text, true);
            bool answered = false;
            SetStatus(useBackend ? "Asking your paired PC…" : "Preparing reply…");
            try
            {
                if (useBackend) yield return AskBackend(text, cameraImage);
                else yield return AskDirect(text);
                if (string.IsNullOrWhiteSpace(replyText)) { SetStatus(responseError ?? "No reply was returned. Please retry."); yield break; }
                string reply = replyText;
                if (cameraImage != null && sharingCompanionCamera && cameraSession == companionCameraGeneration)
                {
                    cameraConversation.Add(new JObject
                    {
                        ["question"] = text.Substring(0, Math.Min(text.Length, 500)),
                        ["answer"] = reply.Substring(0, Math.Min(reply.Length, 500))
                    });
                    while (cameraConversation.Count > 3) cameraConversation.RemoveAt(0);
                }
                answered = true;
                Message(reply,false);
                history.Add(new JObject { ["role"] = "user", ["content"] = text }); history.Add(new JObject { ["role"] = "assistant", ["content"] = reply });
                while (history.Count > 40) { history.RemoveAt(0); history.RemoveAt(0); }
                SetStatus("Ready");
                try { SavePreferences(); } catch { SetStatus("Reply received, but encrypted history could not be saved."); }
                if ((preferences.Value<bool?>("voice") ?? true) && NativePhone)
                {
                    string spoken = SakuraMobileCore.SpeechText(reply);
                    if (useBackend && spoken.Length > 0) StartCoroutine(SpeakDesktopReply(spoken, speechRevision));
                    else if (spoken.Length > 0 && Application.platform == RuntimePlatform.Android)
                        Platform("speak", spoken, Language, gameObject.name);
#if UNITY_IOS && !UNITY_EDITOR
                    else if (spoken.Length > 0 && Application.platform == RuntimePlatform.IPhonePlayer)
                        SakuraIosSpeak(spoken, Language, gameObject.name, speechRevision);
#endif
                }
            }
            finally
            {
                request?.Dispose(); request = null; busy = false;
                if (!answered)
                {
                    pending.RemoveFromHierarchy();
                    restoreDraft();
                }
            }
        }

        private bool TryMobileAppRequest(string text, bool paired)
        {
            var action = SakuraChatAction.Parse(text);
            string help = SakuraMobileCore.AppHelp(text, paired);
            if (action != null && (action.Name == "hair" || action.Name == "restore-hair"))
            {
                if (paired) help = "To tint the paired PC’s character, ask in Companion on the PC. To tint a phone character, use that character in Use on this phone.";
                else if (!viewport.HasAvatar || viewport.Loading) help = "Load your character in Settings → Characters first.";
                else if (!action.TryPrepareHairTint(viewport, out var prompt, out var apply))
                    help = "I couldn’t identify separate hair materials on this model. Use Model Settings → Texture coloring on desktop to select them manually.";
                else
                {
                    Message(text, true); Message(prompt, false);
                    var avatar = viewport.AvatarRoot;
                    var confirmation = new VisualElement { name = "mobile-action-confirmation" };
                    confirmation.style.flexDirection = FlexDirection.Row;
                    messages.Q("mobile-action-confirmation")?.RemoveFromHierarchy();
                    messages.Add(confirmation);
                    confirmation.Add(new Button(() => { confirmation.RemoveFromHierarchy(); Message("Cancelled.", false); }) { text = "Cancel" });
                    confirmation.Add(new Button(() =>
                    {
                        confirmation.RemoveFromHierarchy();
                        if (experience != "phone" || viewport.Loading || viewport.AvatarRoot != avatar)
                        { Message("The active character or mode changed. Ask again.", false); return; }
                        try { apply(); Message(action.Name == "restore-hair" ? "Restored the original hair tint." : "Saved the hair tint. Say ‘Restore original hair color’ to undo it.", false); }
                        catch (Exception error) { Debug.LogWarning("Companion hair tint failed: " + error.Message); Message("Sakura couldn’t save the hair tint for this model.", false); }
                    }) { text = "Confirm" });
                    ScrollToLatestMessage();
                    return true;
                }
            }
            else if (action != null)
            {
                switch (action.Name)
                {
                    case "app-overview": help = SakuraMobileCore.AppHelp("What can you do?", paired); break;
                    case "Settings": ShowSettings(); help = paired ? "I opened Connect to desktop." : "I opened Settings & characters."; break;
                    case "Character" when !paired: ShowSettings(); help = "I opened Settings. Scroll to Characters to import or choose a model."; break;
                    case "Sakura Mobile" when paired: ShowSettings(); help = "I opened Connect to desktop. Enter the pairing details shown on the PC."; break;
                    case "Sakura Mobile": help = "Tap Modes → Connect to PC, then enter the desktop’s pairing details."; break;
                    case "AI & LLM" when !paired: ShowSettings(); help = "I opened Settings. Choose your provider, enter your key, tap Find models and Save settings."; break;
                    case "Camera": help = "Tap Modes → VTuber for camera tracking on this phone. Grant camera access when asked."; break;
                    case "Texture coloring": case "Texture remapping": case "Mouth":
                        help = "Open desktop Model Settings → " + action.Name + ", or Expressions & hotkeys → " + action.Name + " in standalone VTuber."; break;
                }
            }
            if (help == null && SakuraBackend.BoneChatAction(text) != null)
                help = "Bone controls are on desktop. Open Model Settings → Bones for PMX or VRM, or Parameters for Live2D. In standalone VTuber, start from Expressions & hotkeys.";
            if (help == null) return false;
            Message(text, true); Message(help, false);
            return true;
        }

        private IEnumerator SpeakDesktopReply(string text, int revision)
        {
            string path = null;
            AudioClip clip = null;
            try
            {
                using (var synthesis = SakuraMobileBackend.PairedRequest(BackendHost + "/speech", Fingerprint, BackendToken,
                    new JObject { ["text"] = text.Substring(0, Math.Min(text.Length, 4000)) }))
                {
                    synthesis.timeout = 150;
                    speechRequest = synthesis;
                    var operation = synthesis.SendWebRequest();
                    while (!operation.isDone)
                    {
                        if (synthesis.downloadedBytes > 27_000_000) { synthesis.Abort(); break; }
                        yield return null;
                    }
                    speechRequest = null;
                    if (revision != speechRevision) yield break;
                    if (synthesis.result == UnityWebRequest.Result.Success)
                    {
                        JObject audio = ReadObject(synthesis);
                        string extension = (string)audio["extension"];
                        if (extension == "wav" || extension == "mp3" || extension == "ogg")
                        {
                            path = Path.Combine(Application.temporaryCachePath, "sakura-voice-" + Guid.NewGuid().ToString("N") + "." + extension);
                            try { File.WriteAllBytes(path, Convert.FromBase64String((string)audio["audio_base64"] ?? "")); }
                            catch (Exception error) when (error is FormatException || error is IOException) { }
                        }
                    }
                }
                if (path != null && File.Exists(path))
                {
                    AudioType type = path.EndsWith(".wav") ? AudioType.WAV : path.EndsWith(".mp3") ? AudioType.MPEG : AudioType.OGGVORBIS;
                    using var load = UnityWebRequestMultimedia.GetAudioClip(new Uri(path).AbsoluteUri, type);
                    speechRequest = load;
                    yield return load.SendWebRequest();
                    speechRequest = null;
                    if (revision != speechRevision) yield break;
                    if (load.result == UnityWebRequest.Result.Success) clip = DownloadHandlerAudioClip.GetContent(load);
                }
                if (clip == null)
                {
                    if (Application.platform == RuntimePlatform.Android) Platform("speak", text, Language, gameObject.name);
#if UNITY_IOS && !UNITY_EDITOR
                    else if (Application.platform == RuntimePlatform.IPhonePlayer)
                        SakuraIosSpeak(text, Language, gameObject.name, revision);
#endif
                    else SetStatus("Sakura desktop did not send playable speech audio.");
                    yield break;
                }
                desktopVoice ??= gameObject.AddComponent<AudioSource>();
                desktopVoice.playOnAwake = false;
                desktopVoice.clip = clip;
                speaking = true;
                desktopVoice.Play();
                while (revision == speechRevision && desktopVoice.isPlaying) yield return null;
                if (revision == speechRevision) speaking = false;
            }
            finally
            {
                if (clip != null) Destroy(clip);
                if (path != null) try { File.Delete(path); } catch (IOException) { }
            }
        }

        private IEnumerator AskBackend(string text, string cameraImage = null)
        {
            replyText = null; responseCode = 0; responseError = null;
            JObject payload = SakuraMobileBackend.ChatRequest(text);
            if (cameraImage != null)
            {
                payload["camera_image"] = cameraImage;
                payload["camera_context"] = cameraConversation.DeepClone();
            }
            yield return PostBackend(SakuraMobileBackend.Endpoint(BackendHost,SakuraMobileBackend.ChatRoute),payload);
            if (request != null && request.result != UnityWebRequest.Result.Success && responseCode == 404)
            {
                request.Dispose(); request = null;
                yield return PostBackend(SakuraMobileBackend.Endpoint(BackendHost,SakuraMobileBackend.RelayChatRoute),payload);
            }
            if (request == null) { responseError = "The paired PC address is invalid."; yield break; }
            if (request.result != UnityWebRequest.Result.Success)
            { responseCode = request.responseCode; responseError = (string)ReadObject(request)["error"] ?? SakuraMobileBackend.BackendError(responseCode); yield break; }
            try
            {
                var result = JObject.Parse(request.downloadHandler.text);
                replyText = (string)result["reply"];
                if (string.IsNullOrWhiteSpace(replyText)) responseError = (string)result["error"] ?? "The paired PC returned no reply.";
            }
            catch (Newtonsoft.Json.JsonException) { responseError = "The paired PC returned an unreadable reply."; }
        }

        private IEnumerator PostBackend(string endpoint, JObject payload)
        {
            request = SakuraMobileBackend.PairedRequest(endpoint, Fingerprint, BackendToken, payload);
            request.timeout = 120;
            yield return request.SendWebRequest();
            responseCode = request.responseCode;
        }

        public static string ResolvePhoneProvider(string choice, string key, out string error)
        {
            error = null;
            if (choice != AutoProvider)
            {
                if (choice == "OpenAI-compatible" || ProviderAddress(choice) != null) return choice;
                error = "Choose a supported AI provider.";
                return null;
            }
            string detected = SakuraCloudKey.DetectProvider(key);
            switch (detected)
            {
                case "gemini": return "Gemini";
                case "openai": return "OpenAI";
                case "groq": return "Groq";
                case "openrouter": return "OpenRouter";
                case "anthropic": error = "Anthropic is available in Sakura Companion on PC."; return null;
                case "xai": error = "For xAI on this phone, choose OpenAI-compatible and enter its API base URL."; return null;
                default: error = UnknownProviderMessage; return null;
            }
        }

        private static string ProviderAddress(string provider, string custom = null) => provider switch
        {
            "Gemini" => "https://generativelanguage.googleapis.com/v1beta",
            "Groq" => "https://api.groq.com/openai/v1",
            "OpenRouter" => "https://openrouter.ai/api/v1",
            "DeepSeek" => "https://api.deepseek.com",
            "OpenAI-compatible" => NormalizeProviderAddress(custom),
            "OpenAI" => "https://api.openai.com/v1",
            _ => null
        };

        private static string NormalizeProviderAddress(string value)
        {
            if (!Uri.TryCreate((value ?? "").Trim(), UriKind.Absolute, out Uri address) ||
                address.Scheme != Uri.UriSchemeHttps || address.Host.Length == 0 || address.UserInfo.Length > 0 ||
                address.Query.Length > 0 || address.Fragment.Length > 0) return null;
            return address.AbsoluteUri.TrimEnd('/');
        }

        private static void SetApiKey(UnityWebRequest web, string provider, string key)
        {
            if (provider == "Gemini") web.SetRequestHeader("x-goog-api-key", key);
            else web.SetRequestHeader("Authorization", "Bearer " + key);
        }

        public static IEnumerable<string> ProviderModels(JObject document, string provider)
        {
            if (provider == "Gemini")
                return (document["models"] as JArray ?? new JArray()).OfType<JObject>()
                    .Where(item => (item["supportedGenerationMethods"] as JArray)?.Values<string>().Contains("generateContent") == true)
                    .Select(item => (string)item["name"]).Where(id => id != null && id.StartsWith("models/", StringComparison.Ordinal))
                    .Select(id => id.Substring("models/".Length)).Where(TextChatModel);
            return (document["data"] as JArray ?? new JArray()).OfType<JObject>()
                .Select(item => (string)item["id"]).Where(TextChatModel);
        }

        private static bool TextChatModel(string id) => !string.IsNullOrWhiteSpace(id) &&
            !System.Text.RegularExpressions.Regex.IsMatch(id, @"embedding|whisper|moderation|realtime|(^|[-/])(tts|audio|transcribe|dall-e|image|sora)([-/]|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        private IEnumerator FindProviderModels(DropdownField provider, TextField address, TextField key, TextField model, DropdownField available, Label feedback)
        {
            string credential = key.value.Trim(), providerChoice = provider.value;
            if (busy) yield break;
            if (credential.Length == 0 || key.value.Any(char.IsControl)) { feedback.text = "Enter a valid API key first."; yield break; }
            string selectedProvider = ResolvePhoneProvider(providerChoice, credential, out string providerError);
            if (selectedProvider == null) { feedback.text = providerError; yield break; }
            string endpoint = ProviderAddress(selectedProvider, address.value);
            if (endpoint == null) { feedback.text = "Enter a valid HTTPS provider API base URL first."; yield break; }
            busy = true;
            feedback.text = "Finding available models…";
            available.style.display = DisplayStyle.None;
            var models = new HashSet<string>();
            var seen = new HashSet<string>();
            string next = "";
            try
            {
                do
                {
                    using var lookup = UnityWebRequest.Get(endpoint + "/models" +
                        (next.Length == 0 ? "" : "?pageToken=" + Uri.EscapeDataString(next)));
                    lookup.redirectLimit = 0; lookup.timeout = 25;
                    SetApiKey(lookup, selectedProvider, credential);
                    request = lookup;
                    yield return lookup.SendWebRequest();
                    if (lookup.result != UnityWebRequest.Result.Success)
                    { feedback.text = SakuraMobileCore.FriendlyError(lookup.responseCode, lookup.downloadHandler.text); yield break; }
                    JObject data = ReadObject(lookup);
                    models.UnionWith(ProviderModels(data, selectedProvider));
                    next = selectedProvider == "Gemini" ? (string)data["nextPageToken"] ?? "" : "";
                } while (next.Length > 0 && seen.Count < 10 && seen.Add(next));
                if (provider.value != providerChoice || key.value.Trim() != credential || ProviderAddress(selectedProvider, address.value) != endpoint)
                { feedback.text = "Provider or key changed. Run Find models again."; yield break; }
                if (models.Count == 0) { feedback.text = "The provider returned no compatible chat models."; yield break; }
                available.choices = models.OrderBy(id => id, StringComparer.Ordinal).ToList();
                available.value = models.Contains(model.value) ? model.value :
                    available.choices.FirstOrDefault(id => id.Contains("flash") || id.Contains("mini")) ?? available.choices[0];
                model.value = available.value;
                available.style.display = DisplayStyle.Flex;
                feedback.text = "Choose a model and save settings.";
            }
            finally { request = null; busy = false; }
        }

        private IEnumerator AskDirect(string text)
        {
            replyText = null; responseCode = 0; responseError = null;
            string model = (string)preferences["model"];
            if (Provider == "Gemini" && model.StartsWith("models/", StringComparison.Ordinal)) model = model.Substring(7);
            if (model.Length > 256 || !System.Text.RegularExpressions.Regex.IsMatch(model,@"\A[A-Za-z0-9_.:/@-]+\z"))
            { responseError = "Enter a valid provider model ID in Settings."; yield break; }
            string prompt = SakuraMobileCore.CompanionPrompt(Name, (string)preferences["mode"] ?? "Friend",
                Language, selected.Length == 0 ? "none" : Path.GetFileName(selected));
            if (prompt == null) { responseError = "The mobile Companion prompt is unavailable. Repair or reinstall Sakura Mobile."; yield break; }
            string endpoint; JObject payload;
            if (Provider == "Gemini")
            {
                endpoint = ProviderAddress(Provider) + "/models/" + Uri.EscapeDataString(model) + ":generateContent";
                var contents = new JArray(history.OfType<JObject>().Select(turn => new JObject { ["role"] = (string)turn["role"] == "assistant" ? "model" : "user", ["parts"] = new JArray(new JObject { ["text"] = turn["content"] }) }));
                contents.Add(new JObject { ["role"] = "user", ["parts"] = new JArray(new JObject { ["text"] = text }) });
                payload = new JObject { ["systemInstruction"] = new JObject { ["parts"] = new JArray(new JObject { ["text"] = prompt }) }, ["contents"] = contents };
            }
            else
            {
                endpoint = ProviderAddress(Provider, (string)preferences["provider_address"]) + "/chat/completions";
                var turns = new JArray(new JObject { ["role"] = "system", ["content"] = prompt });
                foreach (JObject turn in history.OfType<JObject>()) turns.Add(turn.DeepClone());
                turns.Add(new JObject { ["role"] = "user", ["content"] = text });
                payload = new JObject { ["model"] = model, ["messages"] = turns };
            }
            request = new UnityWebRequest(endpoint,"POST");
            request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(payload.ToString(Newtonsoft.Json.Formatting.None)));
            request.downloadHandler = new DownloadHandlerBuffer(); request.timeout = 90; request.redirectLimit = 0;
            request.SetRequestHeader("Content-Type","application/json");
            SetApiKey(request, Provider, (string)preferences["key"]);
            yield return request.SendWebRequest();
            if (request.result != UnityWebRequest.Result.Success)
            { responseCode = request.responseCode; responseError = SakuraMobileCore.FriendlyError(responseCode,request.downloadHandler.text); yield break; }
            try
            {
                var result = JObject.Parse(request.downloadHandler.text);
                if (Provider == "Gemini")
                {
                    var candidate = (result["candidates"] as JArray)?.OfType<JObject>().FirstOrDefault();
                    var parts = (candidate?["content"] as JObject)?["parts"] as JArray;
                    if (parts != null)
                        replyText = string.Concat(parts.OfType<JObject>().Where(part => part["thought"]?.Type != JTokenType.Boolean || !part.Value<bool>("thought"))
                            .Select(part => part["text"]?.Type == JTokenType.String ? (string)part["text"] : ""));
                }
                else
                {
                    var choice = (result["choices"] as JArray)?.OfType<JObject>().FirstOrDefault();
                    var content = (choice?["message"] as JObject)?["content"];
                    if (content?.Type == JTokenType.String) replyText = (string)content;
                }
            }
            catch (Newtonsoft.Json.JsonException) { responseError = "The AI provider returned an unreadable reply. Please retry."; }
        }

        private IEnumerator LoadBackendHistory()
        {
            if (busy || !PreferDesktop || !BackendConfigured) yield break;
            string endpoint = SakuraMobileBackend.HistoryEndpoint(BackendHost,20);
            if (endpoint == null) yield break;
            busy = true;
            try
            {
                request = SakuraMobileBackend.PairedRequest(endpoint, Fingerprint, BackendToken);
                yield return request.SendWebRequest();
                if (request.responseCode == 404)
                {
                    const string legacyHistory = "/memory/conversations";
                    request.Dispose();
                    request = SakuraMobileBackend.PairedRequest(BackendHost + legacyHistory, Fingerprint, BackendToken);
                    yield return request.SendWebRequest();
                    string snapshot = request.result == UnityWebRequest.Result.Success ? (string)ReadObject(request)["snapshot_id"] : null;
                    if (snapshot == null)
                    { SetStatus("Enable conversation export to paired phones on the PC, then refresh the conversation."); yield break; }
                    request.Dispose();
                    request = SakuraMobileBackend.PairedRequest(BackendHost + legacyHistory, Fingerprint, BackendToken, new JObject { ["snapshot_id"] = snapshot });
                    yield return request.SendWebRequest();
                }
                if (request.result != UnityWebRequest.Result.Success)
                { SetStatus(SakuraMobileBackend.BackendError(request.responseCode)); yield break; }
                JArray loaded = SakuraMobileBackend.ParseHistory(request.downloadHandler.text,20);
                if (loaded.Count == 0) { SetStatus("The paired PC has no saved conversation yet."); yield break; }
                history = loaded;
                RefreshMessages();
                SetStatus("Conversation loaded from your paired PC.");
            }
            finally { request?.Dispose(); request = null; busy = false; }
        }

        private void LateUpdate()
        {
            UpdateFaceTracking();
#if UNITY_IOS && !UNITY_EDITOR
            if (iosFaceActive) return;
#endif
            GameObject avatar = viewport != null && viewport.LoadedFormat == "Live2D" ? viewport.AvatarRoot : null;
            if (avatar != lipSyncAvatar)
            {
                lipSyncAvatar = avatar;
                var model = avatar != null ? avatar.GetComponent<CubismModel>() : null;
                lipSyncMouth = model != null ? model.Parameters.FirstOrDefault(parameter => parameter.Id == "ParamMouthOpenY") : null;
            }
            if (lipSyncMouth != null) lipSyncMouth.Value = speaking ? .12f + .24f * Mathf.Abs(Mathf.Sin(Time.unscaledTime * 12)) : 0;
        }

        private Label Message(string text, bool user, bool scroll = true)
        {
            var label = new Label(text ?? "") { enableRichText = false }; label.AddToClassList(user ? "user-message" : "message"); label.style.whiteSpace = WhiteSpace.Normal;
            messages.Add(label);
            if (scroll) ScrollToLatestMessage();
            return label;
        }

        private void ScrollToLatestMessage()
        {
            var view = messages;
            view.schedule.Execute(() => view.scrollOffset = new Vector2(0, float.MaxValue));
        }
        private void SetStatus(string text)
        {
            if (status != null) status.text = text;
            if (settingsStatus?.panel != null) settingsStatus.text = text;
        }
        private void OnDisable() { CloseDesktopControl(); StopCompanionCamera(); allowDesktopTracking = false; desktopTrackingGeneration++; safeAreaRefresh?.Pause(); request?.Abort(); StopSpeaking(); StopTracking(); CancelRecognition(); if (viewport != null) { viewport.StatusChanged -= SetStatus; viewport.ModelChanged -= BuildLocalExpressions; } }
    }
}
