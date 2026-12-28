using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace Sakura.Unity
{
    public sealed class SakuraSettingsPanel
    {
        private readonly SakuraBackend backend;
        private readonly VisualElement host, body;
        private readonly Label status;
        private readonly VisualElement tabs;
        private string[] pages;
        private readonly Action<string> applyTheme;
        private readonly Action<VisualElement> modelsTabExtra;
        private JObject values = new JObject(), changes = new JObject();
        private readonly List<TextField> secretInputs = new List<TextField>();
        private readonly Dictionary<string, string> voiceLanguages = new Dictionary<string, string>();
        private SakuraSpeakerProfiles speakerProfiles;
        private string selected = "General";
        private bool saving, previewing, alive = true, languageRenderQueued;
        private int voicePreviewRevision;

        public SakuraSettingsPanel(SakuraBackend backend, VisualElement host, Action<string> applyTheme, string initialTab = "General", bool showTabs = true, Action<VisualElement> modelsTabExtra = null)
        {
            selected = initialTab;
            this.backend = backend; this.applyTheme = applyTheme; this.modelsTabExtra = modelsTabExtra;
            this.host = new VisualElement();
            this.host.AddToClassList("settings-content");
            host.Add(this.host);
            host = this.host;
            host.RegisterCallback<DetachFromPanelEvent>(evt => { alive = false; SakuraLocalization.LanguageChanged -= OnLanguageChanged; speakerProfiles?.Dispose(); ClearSecrets(); });
            tabs = new VisualElement();
            tabs.AddToClassList("settings-tabs");
            tabs.style.display = showTabs ? DisplayStyle.Flex : DisplayStyle.None;
            host.Add(tabs);
            pages = backend.Mode == "VTuber"
                ? new[] { "Voice", "General", "Models", "Theme", "Camera & Audio" }
                : new[] { "Voice", "General", "Models", "Theme", "AI & LLM", "Camera & Audio", "Assistant" };
            BuildTabs();
            body = new VisualElement(); host.Add(body);
            status = Text(SakuraLocalization.L("settings.loading", "Loading your saved settings…"), "description", host);
            SakuraLocalization.LanguageChanged += OnLanguageChanged;
            backend.Api("/api/settings", null, (json, error) =>
            {
                if (!alive) return;
                if (error != null) { status.text = error; return; }
                values = JObject.Parse(json); status.text = ""; Render();
            });
        }

        private void BuildTabs()
        {
            tabs.Clear();
            foreach (string title in pages)
            {
                string tab = title;
                var button = new Button(() => { selected = tab; Render(); });
                button.AddToClassList("settings-tab"); button.userData = tab;
                button.EnableInClassList("tab-selected", tab == selected);
                string icon = TabIcon(tab);
                if (icon != null) button.Add(new Image { image = Resources.Load<Texture2D>("Sakura/Icons/" + icon) });
                button.Add(new Label(TabLabel(tab)));
                tabs.Add(button);
            }
        }

        private void OnLanguageChanged(string _)
        {
            if (!alive || languageRenderQueued) return;
            languageRenderQueued = true;
            host.schedule.Execute(() =>
            {
                languageRenderQueued = false;
                if (!alive) return;
                BuildTabs();
                Render(false);
            }).ExecuteLater(0);
        }

        private void Render(bool clearSecrets = true)
        {
            speakerProfiles?.Dispose(); speakerProfiles = null;
            if (clearSecrets) ClearSecrets();
            else secretInputs.Clear();
            body.Clear();
            foreach (var button in host.Q(className: "settings-tabs").Query<Button>().ToList())
                button.EnableInClassList("tab-selected", (string)button.userData == selected);
            if (selected == "General")
            {
                var connectionCard = Card(SakuraLocalization.L("settings.connection.title", "Backend connection"));
                var connectionStatus = new Label(); connectionStatus.style.whiteSpace = WhiteSpace.Normal;
                connectionCard.Add(connectionStatus);
                void RefreshConnection()
                {
                    if (!alive) return;
                    connectionStatus.text = backend.Connected
                        ? SakuraLocalization.L("settings.connection.connected", "Connected to Sakura’s local backend.")
                        : SakuraLocalization.L("settings.connection.stopped", "The backend is stopped. Automatic recovery runs three times, then you can retry manually here.");
                }
                AddButton(SakuraLocalization.L("settings.connection.retry", "Connect again"), () => { RefreshConnection(); backend.Connect(); }, connectionCard);
                connectionCard.schedule.Execute(RefreshConnection).Every(1000);
                RefreshConnection();
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
                if (!Application.isEditor && !backend.VtuberEdition)
                {
                    var startup = Card(SakuraLocalization.L("settings.startup.title", "Windows startup"));
                    var run = new Toggle(SakuraLocalization.L("settings.startup.run", "Open Sakura when I sign in"));
                    startup.Add(run);
                    Text(SakuraLocalization.L("settings.startup.resume", "Sakura opens in Companion with your saved AI provider and model."), "description", startup);
                    var notice = new Label(); notice.AddToClassList("description"); startup.Add(notice);
                    notice.style.display = DisplayStyle.None;

                    void ShowStartupError()
                    {
                        notice.text = SakuraLocalization.L("settings.startup.error", "Windows startup settings could not be updated.");
                        notice.style.display = DisplayStyle.Flex;
                    }

                    try { run.SetValueWithoutNotify(SakuraWindow.IsWindowsStartupRegistered()); }
                    catch (Exception) { run.SetEnabled(false); ShowStartupError(); }
                    run.RegisterValueChangedCallback(change =>
                    {
                        try
                        {
                            SakuraWindow.SetWindowsStartup(change.newValue);
                            notice.style.display = DisplayStyle.None;
                        }
                        catch (Exception)
                        {
                            run.SetValueWithoutNotify(change.previousValue);
                            ShowStartupError();
                        }
                    });
                }
#endif
                var card = Card(SakuraLocalization.L("settings.updates.title", "Updates & reinstall"));
                SakuraUpdates.For(backend).Attach(card);
                Check(card, SakuraLocalization.L("settings.updates.keep", "Keep my settings when reinstalling"), "preserve_configuration_on_reinstall");
                Text(SakuraLocalization.L("settings.updates.keepDescription", "Keep your preferences through app updates and reinstalls. Your imported models, voices and artwork are kept."), "description", card);
                card = Card(SakuraLocalization.L("settings.backup.title", "Encrypted local backup"));
                Text(SakuraLocalization.L("settings.backup.description", "Export characters and saved memories with AES-256-GCM password encryption. API keys, Google/Jio sessions and browser cookies are excluded. Restore creates a new folder and never overwrites your active installation."), "description", card);
                string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                var backupPath = new TextField(SakuraLocalization.L("settings.backup.file", "Backup file")) { value = Path.Combine(documents, "Sakura-Backup.sakurabak") }; card.Add(backupPath);
                var restoreFolder = new TextField(SakuraLocalization.L("settings.backup.folder", "Restore folder")) { value = documents }; card.Add(restoreFolder);
                var backupPassword = new TextField(SakuraLocalization.L("settings.backup.password", "Backup password (at least 12 characters)")) { isPasswordField = true }; card.Add(backupPassword);
                var backupStatus = new Label(); backupStatus.style.whiteSpace = WhiteSpace.Normal; card.Add(backupStatus);
                void RunBackup(string operation)
                {
                    string path = (backupPath.value ?? "").Trim().Trim('"');
                    string secret = backupPassword.value ?? "";
                    if (secret.Length < 12) { backupStatus.text = SakuraLocalization.L("settings.backup.passwordShort", "Use a backup password of at least 12 characters."); return; }
                    if (operation == "create" && !path.EndsWith(".sakurabak", StringComparison.OrdinalIgnoreCase)) path += ".sakurabak";
                    backupPassword.value = "";
                    backupStatus.text = operation == "create" ? SakuraLocalization.L("settings.backup.encrypting", "Encrypting the model library and saved memories…") : SakuraLocalization.L("settings.backup.decrypting", "Decrypting into a new folder…");
                    JObject body = operation == "create"
                        ? new JObject { ["path"] = path, ["password"] = secret }
                        : new JObject { ["backup"] = path, ["parent"] = (restoreFolder.value ?? "").Trim().Trim('"'), ["password"] = secret };
                    backend.Api("/api/backup/" + operation, body.ToString(), (json, error) =>
                    {
                        if (!alive) return;
                        if (error != null) { backupStatus.text = error; return; }
                        try
                        {
                            var result = JObject.Parse(json);
                            backupStatus.text = (string)result["message"] ?? (SakuraLocalization.L("settings.backup.ready", "Backup ready") + " · " + ((string)result["path"] ?? path));
                        }
                        catch (Exception) { backupStatus.text = SakuraLocalization.L("settings.backup.unreadable", "The backup service returned an unreadable response."); }
                    });
                }
                AddButton(SakuraLocalization.L("settings.backup.create", "Create backup"), () => RunBackup("create"), card);
                AddButton(SakuraLocalization.L("settings.backup.restore", "Restore to folder"), () => RunBackup("restore"), card);
                Text(SakuraLocalization.L("settings.backup.keepSafe", "Keep the password safe. Sakura cannot recover it."), "description", card);
                var extras = new Foldout { text = SakuraLocalization.L("settings.extras.title", "More Sakura features"), value = false }; body.Add(extras);
                SakuraExtrasPanel.Build(extras, backend, () => alive);
                card = Card(SakuraLocalization.L("settings.identity.title", "Assistant identity"));
                Field(card, SakuraLocalization.L("settings.identity.assistantName", "Assistant name"), "assistant_name"); Field(card, SakuraLocalization.L("settings.identity.vtuberName", "VTuber name"), "vtuber_name");
                Select(card, SakuraLocalization.L("settings.identity.presentation", "Avatar presentation"), "avatar_presentation", new[] { "auto", "feminine", "masculine", "neutral" }, new[] { SakuraLocalization.L("settings.identity.automatic", "Automatic"), SakuraLocalization.L("settings.identity.feminine", "Feminine"), SakuraLocalization.L("settings.identity.masculine", "Masculine"), SakuraLocalization.L("settings.identity.neutral", "Neutral") });
                Select(card, SakuraLocalization.L("settings.identity.address", "How Sakura addresses you"), "user_address", new[] { "sir", "maam", "none" }, new[] { SakuraLocalization.L("settings.identity.sir", "Sir"), SakuraLocalization.L("settings.identity.maam", "Ma’am"), SakuraLocalization.L("settings.identity.none", "No title") });
                card = Card(SakuraLocalization.L("settings.wake.title", "Hands-free listening"));
                Field(card, SakuraLocalization.L("settings.wake.phrase", "Wake phrase"), "wake_word"); Check(card, SakuraLocalization.L("settings.wake.enabled", "Listen for my wake phrase, including in the background"), "wake_word_enabled");
                Text(SakuraLocalization.L("settings.wake.description", "Enable the microphone in Voice & speech. Install the optional English offline wake pack to reject speech without normal transcription until your wake phrase is heard. Without it, the transcript wake gate remains active."), "description", card);
                var wakeStatus = new Label(); card.Add(wakeStatus);
                void WakeAction(string action) => backend.Api("/api/unity/wake/" + action, "{}", (json, error) => {
                    if (!alive) return;
                    if (error != null) { wakeStatus.text = error; return; }
                    var result = JObject.Parse(json);
                    wakeStatus.text = result.Value<bool>("installed") ? SakuraLocalization.L("settings.wake.ready", "Offline wake pack ready.") : SakuraLocalization.L("settings.wake.missing", "Offline wake pack is not installed.");
                });
                AddButton(SakuraLocalization.L("settings.wake.install", "Install offline wake pack"), () => { wakeStatus.text = SakuraLocalization.L("settings.wake.downloading", "Downloading offline wake pack…"); WakeAction("install"); }, card);
                AddButton(SakuraLocalization.L("settings.wake.check", "Check offline wake pack"), () => WakeAction("state"), card);
#if UNITY_EDITOR
                var dev = new Foldout { text = SakuraLocalization.L("settings.dev.title", "Development backend"), value = false }; body.Add(dev);
                var source = new TextField(SakuraLocalization.L("settings.dev.source", "Preserved source folder")) { value = backend.SourceFolder }; dev.Add(source);
                source.RegisterValueChangedCallback(evt => { if (!backend.Connected) backend.SourceFolder = evt.newValue; });
                AddButton(SakuraLocalization.L("settings.dev.connect", "Connect backend"), backend.Connect, dev);
#endif
            }
            else if (selected == "Theme")
            {
                var card = Card(SakuraLocalization.L("settings.theme.title", "Appearance"));
                string[] themeIds = { "system", "light", "dark" };
                var theme = new DropdownField(SakuraLocalization.L("settings.theme.label", "Theme"), new List<string> { SakuraLocalization.L("settings.theme.system", "System"), SakuraLocalization.L("settings.theme.light", "Light"), SakuraLocalization.L("settings.theme.dark", "Dark") }, Math.Max(0, Array.IndexOf(themeIds, (string)Value("ui_theme")))); card.Add(theme);
                theme.name = "ui_theme";
                // The web app persists the appearance choice immediately so the native startup dialog can read it.
                theme.RegisterValueChangedCallback(evt =>
                {
                    string choice = themeIds[theme.index];
                    applyTheme(choice);
                    backend.Api("/api/settings", new JObject { ["ui_theme"] = choice }.ToString(), (json, error) =>
                    {
                        if (!alive) return;
                        if (error != null) { status.text = error; return; }
                        values["ui_theme"] = choice; changes.Remove("ui_theme");
                    });
                });
                Text(SakuraLocalization.L("settings.theme.description", "System follows your device’s light or dark appearance."), "description", card);
                card = Card(SakuraLocalization.L("settings.about.title", "About Sakura"));
                var version = Text(SakuraLocalization.L("settings.about.reading", "Reading installed version…"), "description", card);
                backend.Api("/api/version", null, (json, error) =>
                {
                    if (!alive || version.panel == null) return;
                    if (error != null) { version.text = SakuraLocalization.L("settings.about.unavailable", "Version unavailable. Restart Sakura and try again."); return; }
                    try
                    {
                        var data = JObject.Parse(json);
                        version.text = (string)data["product"] + " · " + SakuraLocalization.L("settings.about.version", "Version") + " " + (string)data["version"];
                    }
                    catch (JsonException) { version.text = SakuraLocalization.L("settings.about.unavailable", "Version unavailable. Restart Sakura and try again."); }
                });
                AddButton(SakuraLocalization.L("settings.about.website", "Sakura website: guides, features and setup"), () => Application.OpenURL("https://soulofswords.github.io/Sakura-website/"), card);
                AddButton(SakuraLocalization.L("settings.about.releases", "Release history and downloads"), () => Application.OpenURL("https://github.com/soulofswords/Sakura-Downloads/releases"), card);
                card = Card(SakuraLocalization.L("settings.graphics.title", "Graphics"));
                var output = backend.GetComponent<SakuraOutput>();
                if (output != null)
                {
                    var qualityLabels = new[] { SakuraLocalization.L("settings.graphics.low", "Low · lower GPU usage"), SakuraLocalization.L("settings.graphics.balanced", "Balanced"), SakuraLocalization.L("settings.graphics.high", "High · sharper output") };
                    var quality = new DropdownField(SakuraLocalization.L("settings.graphics.quality", "Rendering quality"), qualityLabels.ToList(), (int)output.Preset); card.Add(quality);
                    quality.RegisterValueChangedCallback(evt =>
                    {
                        output.SetQuality((SakuraOutput.Quality)quality.index);
                        quality.SetValueWithoutNotify(qualityLabels[(int)output.Preset]);
                    });
                }
                Text(SakuraLocalization.L("settings.graphics.description", "Controls character and stage rendering quality. Higher quality uses more GPU memory. Changes save automatically."), "description", card);
                if (backend.Mode != "VTuber")
                {
                    card = Card(SakuraLocalization.L("settings.computer.title", "Computer access")); Check(card, SakuraLocalization.L("settings.computer.enable", "Enable computer access"), "computer_control_enabled");
                    Select(card, SakuraLocalization.L("settings.computer.level", "Access level"), "computer_access_level", new[] { "restricted", "full" }, new[] { SakuraLocalization.L("settings.computer.restricted", "Restricted"), SakuraLocalization.L("settings.computer.full", "Full access") });
                    Text(SakuraLocalization.L("settings.computer.description", "Actions continue through Sakura’s existing approval checks."), "description", card);
                }
            }
            else if (selected == "AI & LLM")
            {
                var card = Card(SakuraLocalization.L("settings.ai.title", "AI provider"));
                Select(card, SakuraLocalization.L("settings.ai.provider", "Provider"), "llm_provider", new[] { "ollama", "auto", "gemini", "openai", "anthropic", "groq", "openrouter", "xai", "deepseek", "compatible" }, new[] { SakuraLocalization.L("settings.ai.local", "Local AI"), SakuraLocalization.L("settings.ai.auto", "Auto-detect API key"), SakuraLocalization.L("settings.ai.gemini", "Google Gemini"), SakuraLocalization.L("settings.ai.openai", "OpenAI"), SakuraLocalization.L("settings.ai.anthropic", "Anthropic"), SakuraLocalization.L("settings.ai.groq", "Groq"), SakuraLocalization.L("settings.ai.openrouter", "OpenRouter"), SakuraLocalization.L("settings.ai.xai", "xAI"), SakuraLocalization.L("settings.ai.deepseek", "DeepSeek"), SakuraLocalization.L("settings.ai.compatible", "Custom OpenAI-compatible API") });
                Field(card, SakuraLocalization.L("settings.ai.cloudKey", "Cloud API key"), "api_key", true); Text(SakuraLocalization.L("settings.ai.keyDescription", "Blank keeps your saved key. Keys are stored by the existing encrypted backend."), "description", card);
                Field(card, SakuraLocalization.L("settings.ai.geminiModel", "Gemini model"), "gemini_model"); Field(card, SakuraLocalization.L("settings.ai.cloudModel", "Cloud model"), "cloud_model"); Field(card, SakuraLocalization.L("settings.ai.cloudEndpoint", "Cloud endpoint"), "cloud_endpoint");
                AddCloudModelDiscovery(card);
                Check(card, SakuraLocalization.L("settings.ai.enableCloudVision", "My cloud model supports images"), "cloud_vision");
                AddAiConnectionTest(card);
                card = Card(SakuraLocalization.L("settings.localAi.title", "Local AI"));
                Field(card, SakuraLocalization.L("settings.localAi.universalModel", "Universal local model"), "ollama_model"); Field(card, SakuraLocalization.L("settings.localAi.gameModel", "Game local model"), "game_ollama_model"); Field(card, SakuraLocalization.L("settings.localAi.folder", "Local model folder"), "ollama_models_folder");
                AddLocalModelDiscovery(card);
                AddLocalModelManager(card);
                Number(card, SakuraLocalization.L("settings.localAi.context", "Context tokens"), "ollama_context", 1024, 8192); Number(card, SakuraLocalization.L("settings.localAi.wait", "Wait for local reply (seconds)"), "local_timeout", 5, 120);
                Check(card, SakuraLocalization.L("settings.localAi.allowFallback", "Allow cloud fallback"), "gemini_fallback_enabled"); Check(card, SakuraLocalization.L("settings.localAi.autoGameCloud", "Automatically use cloud under game VRAM pressure"), "game_cloud_auto_enabled");
                card = Card(SakuraLocalization.L("settings.web.title", "Web search")); Check(card, SakuraLocalization.L("settings.web.allow", "Allow web search"), "web_search_enabled"); Field(card, SakuraLocalization.L("settings.web.braveKey", "Brave Search API key"), "brave_key", true);
                card = Card(SakuraLocalization.L("settings.comfy.title", "ComfyUI image generation"));
                var comfyStatus = new Label(SakuraLocalization.L("settings.comfy.checking", "Checking the optional ComfyUI installer…")); comfyStatus.style.whiteSpace = WhiteSpace.Normal; card.Add(comfyStatus);
                IVisualElementScheduledItem comfyPoll = null;
                bool checkingComfy = false;
                void LoadComfy()
                {
                    if (!alive || checkingComfy) return;
                    comfyPoll?.Pause();
                    checkingComfy = true;
                    backend.Api("/api/comfy/install", null, (json, error) =>
                    {
                        checkingComfy = false;
                        if (!alive) return;
                        if (error != null) { comfyStatus.text = error; return; }
                        try
                        {
                            var data = JObject.Parse(json); var plan = data["plan"] as JObject ?? new JObject(); var state = data["state"] as JObject ?? new JObject();
                            string phase = (string)state["phase"] ?? "idle", message = (string)state["error"] ?? "";
                            if (phase == "downloading" || phase == "checkpoint") message = state["percent"] + "%";
                            if (phase == "downloading" || phase == "unpacking" || phase == "checkpoint")
                                comfyPoll = comfyStatus.schedule.Execute(LoadComfy).StartingIn(1500);
                            if (plan.Value<bool?>("already") == true) comfyStatus.text = SakuraLocalization.L("settings.comfy.already", "ComfyUI is already installed at") + " " + string.Join(", ", (plan["roots"] as JArray ?? new JArray()).Values<string>()) + ".";
                            else comfyStatus.text = (plan.Value<bool?>("partial") == true ? "" : SakuraLocalization.L("settings.comfy.notInstalled", "ComfyUI is not installed.") + " ") + ((string)plan["note"] ?? "About 2 GB download and 7 GB unpacked.") + (plan["problems"] is JArray problems && problems.Count > 0 ? " " + string.Join(" ", problems.Values<string>()) : "") + (phase == "idle" ? "" : " · " + phase + (message.Length > 0 ? ": " + message : ""));
                        }
                        catch (Exception) { comfyStatus.text = SakuraLocalization.L("settings.comfy.unreadable", "The ComfyUI installer returned an unreadable response."); }
                    });
                }
                AddButton(SakuraLocalization.L("settings.comfy.check", "Check ComfyUI installer"), LoadComfy, card);
                AddButton(SakuraLocalization.L("settings.comfy.install", "Install ComfyUI (up to 4.2 GB)"), () => backend.Api("/api/comfy/install", new JObject { ["consent"] = true }.ToString(), (json, error) =>
                {
                    if (!alive) return;
                    if (error != null) comfyStatus.text = error; else LoadComfy();
                }), card);
                AddButton(SakuraLocalization.L("settings.comfy.cancel", "Cancel ComfyUI download"), () => backend.Api("/api/comfy/install/cancel", "{}", (json, error) => { if (!alive) return; if (error != null) comfyStatus.text = error; else LoadComfy(); }), card);
                LoadComfy();
            }
            else if (selected == "Voice")
            {
                var card = Card(SakuraLocalization.L("settings.voice.title", "Voice & speech"));
                if (backend.Mode != "VTuber")
                {
                Text(SakuraLocalization.L("settings.voice.conversationMode", "Conversation mode"), "section-title",card);
                var modes = new VisualElement(); modes.AddToClassList("row"); card.Add(modes);
                foreach (string choice in new[] { "friend","teacher" })
                {
                    string mode = choice;
                    bool active = ((string)Value("conversation_mode") ?? "friend") == mode;
                    var toggle = AddButton("",() =>
                    {
                        backend.Api("/api/settings",new JObject { ["conversation_mode"] = mode }.ToString(),(_,error) =>
                        {
                            if (!alive) return;
                            if (error != null) { status.text = error; return; }
                            values["conversation_mode"] = mode; changes.Remove("conversation_mode");
                            if (selected == "Voice") Render();
                        });
                    },modes);
                    toggle.AddToClassList("conversation-switch");
                    toggle.name = "conversation-" + mode;
                    toggle.tooltip = ModeLabel(mode) + (active ? " " + SakuraLocalization.L("common.on", "On") : " " + SakuraLocalization.L("common.off", "Off"));
                    toggle.Add(new Label(ModeLabel(mode)));
                    var track = new VisualElement(); track.AddToClassList("switch-track"); toggle.Add(track);
                    var thumb = new VisualElement(); thumb.AddToClassList("switch-thumb"); track.Add(thumb);
                    toggle.Add(new Label(active ? SakuraLocalization.L("common.on", "On") : SakuraLocalization.L("common.off", "Off")));
                    toggle.EnableInClassList("mode-active",active);
                }
                Text(((string)Value("conversation_mode") ?? "friend") == "friend" ? SakuraLocalization.L("settings.voice.friendDescription", "Friend · warm, casual conversation.") : SakuraLocalization.L("settings.voice.teacherDescription", "Teacher · patient explanations and step-by-step guidance."),"description",card);
                Select(card,SakuraLocalization.L("settings.voice.replyEmotions", "Reply emotions"),"avatar_emotion",new[] { "auto","off","happy","concerned","amused","surprised","focused" },new[] { SakuraLocalization.L("settings.voice.emotionAuto", "Automatic · match the reply"), SakuraLocalization.L("settings.voice.emotionOff", "Off · neutral"), SakuraLocalization.L("settings.voice.happy", "Happy"), SakuraLocalization.L("settings.voice.concerned", "Concerned"), SakuraLocalization.L("settings.voice.amused", "Amused"), SakuraLocalization.L("settings.voice.surprised", "Surprised"), SakuraLocalization.L("settings.voice.focused", "Focused") });
                }
                var voices = new DropdownField(SakuraLocalization.L("settings.voice.voice", "Voice"),new List<string> { (string)Value("selected_voice") ?? SakuraLocalization.L("settings.voice.loadingVoices", "Loading voices…") },0); card.Add(voices);
                voices.name = "voice-preset";
                string automaticVoice = SakuraLocalization.L("settings.voice.matchAvatar", "Automatic · match avatar");
                string selectedVoice = SakuraLocalization.L("settings.voice.useSelectedVoice", "Use selected voice");
                DropdownField voiceMode = null;
                if (backend.Mode != "VTuber")
                {
                    voiceMode = new DropdownField(SakuraLocalization.L("settings.voice.selection", "Voice selection"),
                        new List<string> { automaticVoice, selectedVoice }, (string)Value("avatar_voice_mode") == "preset" ? 1 : 0);
                    voiceMode.name = "avatar-voice-mode";
                    card.Add(voiceMode);
                    voiceMode.RegisterValueChangedCallback(evt => changes["avatar_voice_mode"] = evt.newValue == selectedVoice ? "preset" : "automatic");
                }
                void UseSelectedVoice()
                {
                    changes["avatar_voice_mode"] = "preset";
                    voiceMode?.SetValueWithoutNotify(selectedVoice);
                }

                var language = new DropdownField(SakuraLocalization.L("settings.voice.language", "Voice & reply language"), new List<string> { "English", "Hindi", "Hinglish", "Japanese" }, 0); language.name = "voice-language"; language.SetEnabled(false); card.Add(language);
                Text(SakuraLocalization.L("settings.voice.languageDescription", "Language follows the selected voice. Hindi and Hinglish also use Hindi speech recognition. Save settings to apply your voice and language together."), "description", card);
                var library = new Foldout { text = SakuraLocalization.L("settings.voice.library", "Voice library"), value = false }; card.Add(library);
                var libraryContents = new VisualElement(); library.Add(libraryContents);
                backend.Api("/api/voices",null,(json,error) =>
                {
                    if (!alive || selected != "Voice" || voices.panel == null) return;
                    if (error != null) { status.text = error; return; }
                    var result = JObject.Parse(json);
                    var options = (result["presets"] as JArray ?? new JArray()).Concat(result["rvc_models"] as JArray ?? new JArray()).ToArray();
                    var ids = options.Select(row => (string)row["id"]).ToList();
                    if (ids.Count == 0) return;
                    voiceLanguages.Clear();
                    foreach (var row in options) voiceLanguages[(string)row["id"]] = (string)row["language"] ?? "English";
                    language.choices = new[] { "English", "Hindi", "Hinglish", "Japanese" }.Concat(voiceLanguages.Values).Distinct().ToList();
                    string currentId = (string)Value("selected_voice");
                    language.SetValueWithoutNotify(currentId != null && voiceLanguages.TryGetValue(currentId, out string currentLanguage) ? currentLanguage : "English");
                    language.SetEnabled(true);
                    var rememberedVoices = new Dictionary<string, string>();
                    if (currentId != null) rememberedVoices[language.value] = currentId;
                    voices.choices = options.Select(row =>
                    {
                        string title = (string)row["name"] ?? (string)row["id"];
                        return row["backend"] == null ? title : string.Join(" · ",new[] { (string)row["backend"],(string)row["gender"],(string)row["language"],title }.Where(value => !string.IsNullOrEmpty(value)));
                    }).ToList();
                    voices.index = Math.Max(0,ids.IndexOf((string)Value("selected_voice")));
                    bool changingLanguage = false;
                    voices.RegisterValueChangedCallback(_ =>
                    {
                        if (voices.index < 0 || voices.index >= ids.Count) return;
                        changes["selected_voice"] = ids[voices.index];
                        if (changingLanguage) changes["avatar_voice_mode"] = (string)Value("avatar_voice_mode") ?? "automatic";
                        else UseSelectedVoice();
                        var chosen = options[voices.index];
                        string chosenLanguage = (string)chosen["language"] ?? "English";
                        language.SetValueWithoutNotify(chosenLanguage); rememberedVoices[chosenLanguage] = ids[voices.index];
                        SyncUiLanguage(chosenLanguage);
                        if (chosen["pth"] != null)
                        {
                            changes["rvc_model"] = (string)chosen["pth"];
                            changes["rvc_index"] = (string)chosen["index"] ?? "";
                        }
                    });
                    language.RegisterValueChangedCallback(evt =>
                    {
                        string currentVoice = (string)Value("selected_voice");
                        var playingVoice = backend.GetComponent<SakuraVoice>();
                        if (backend.Busy || playingVoice?.Speaking == true)
                        {
                            language.SetValueWithoutNotify(currentVoice != null && voiceLanguages.TryGetValue(currentVoice, out string previousLanguage) ? previousLanguage : "English");
                            status.text = SakuraLocalization.L("settings.voice.waitReply", "Wait for the current reply to finish before changing voice or language."); return;
                        }
                        if (currentVoice != null && voiceLanguages.TryGetValue(currentVoice, out string selectedLanguage) && selectedLanguage == evt.newValue) return;
                        string preferred = rememberedVoices.TryGetValue(evt.newValue, out string remembered) ? remembered : null;
                        int choice = preferred == null ? -1 : ids.IndexOf(preferred);
                        if (choice < 0)
                        {
                            string gender = (string)options.FirstOrDefault(row => (string)row["id"] == currentVoice)?["gender"];
                            var candidates = options.Where(row => ((string)row["language"] ?? "English") == evt.newValue).ToList();
                            var target = candidates.FirstOrDefault(row => (string)row["gender"] == gender && (string)row["backend"] == "kokoro") ?? candidates.FirstOrDefault();
                            choice = target == null ? -1 : ids.IndexOf((string)target["id"]);
                        }
                        if (choice >= 0)
                        {
                            changingLanguage = true;
                            try { voices.index = choice; }
                            finally { changingLanguage = false; }
                            status.text = evt.newValue + " " + SakuraLocalization.L("settings.voice.voiceSelected", "voice selected. Save settings to apply.");
                        }
                        else
                        {
                            language.SetValueWithoutNotify(currentVoice != null && voiceLanguages.TryGetValue(currentVoice, out string previousLanguage) ? previousLanguage : "English");
                            status.text = SakuraLocalization.L("settings.voice.noVoiceFor", "No available voice was found for") + " " + evt.newValue + ".";
                        }
                    });
                    RenderVoiceLibrary(libraryContents, options, voices, ids, UseSelectedVoice);
                });
                AddButton(SakuraLocalization.L("settings.voice.preview", "Preview voice"), PreviewVoice, card);
                AddButton(SakuraLocalization.L("settings.voice.save", "Save voice settings"), SaveVoice, card);
                AddButton(SakuraLocalization.L("settings.voice.stop", "Stop speaking"), StopVoicePreview, card);
                if (backend.Mode == "Companion" && backend.GetComponent<SakuraVoice>() is SakuraVoice interruptVoice)
                {
                    var output = new DropdownField(SakuraLocalization.L("settings.voice.listenMode", "How you listen"), new List<string> { SakuraLocalization.L("settings.voice.speakers", "Speakers · echo-resistant barge-in"), SakuraLocalization.L("settings.voice.headphones", "Headphones · immediate barge-in") }, interruptVoice.Output == SakuraVoice.AudioOutput.Speakers ? 0 : 1);
                    output.name = "audio-output"; card.Add(output);
                    output.RegisterValueChangedCallback(evt => interruptVoice.Output = evt.newValue != null && evt.newValue.StartsWith(SakuraLocalization.L("settings.voice.speakers", "Speakers"), StringComparison.Ordinal) ? SakuraVoice.AudioOutput.Speakers : SakuraVoice.AudioOutput.Headphones);
                    var barge = new Toggle(SakuraLocalization.L("settings.voice.barge", "Hands-free barge-in · talk over Sakura")) { value = interruptVoice.BargeInEnabled }; barge.name = "hands-free-barge-in"; card.Add(barge);
                    barge.RegisterValueChangedCallback(evt => interruptVoice.BargeInEnabled = evt.newValue);
                    Text(SakuraLocalization.L("settings.voice.bargeDescription", "Enable the microphone first. Speaker mode ducks Sakura’s voice, checks for your saved voice when one is enrolled, and ignores her own echo; it does not add native echo cancellation. Headphones are still the cleanest option. Turn barge-in off to pause the microphone during playback."), "description", card);
                }
                var advanced = new Foldout { text = SakuraLocalization.L("settings.voice.adjust", "Voice adjustment"), value = false }; card.Add(advanced);
                Field(advanced, SakuraLocalization.L("settings.voice.pitch", "Pitch"), "tts_pitch"); Field(advanced, SakuraLocalization.L("settings.voice.rate", "Rate"), "tts_rate");
                card = Card(SakuraLocalization.L("settings.voice.rvcTitle", "RVC voice changer")); Field(card, SakuraLocalization.L("settings.voice.rvcModel", "RVC model"), "rvc_model"); Field(card, SakuraLocalization.L("settings.voice.rvcIndex", "RVC index"), "rvc_index"); Number(card, SakuraLocalization.L("settings.voice.rvcPitch", "RVC pitch"), "rvc_pitch", -24, 24);
                string strengthLabel = SakuraLocalization.L("settings.voice.rvcStrength", "RVC index strength");
                var indexRate = new SakuraSlider(strengthLabel, 0, 1) { value = (float?)Value("rvc_index_rate") ?? .75f };
                void ShowStrength(float rate) => indexRate.label = $"{strengthLabel}  {Mathf.RoundToInt(rate * 100)}%";
                ShowStrength(indexRate.value);
                card.Add(indexRate);
                indexRate.RegisterValueChangedCallback(evt =>
                {
                    changes["rvc_index_rate"] = evt.newValue;
                    ShowStrength(evt.newValue);
                });
                Text(SakuraLocalization.L("settings.voice.rvcDescription", "Choose an installed RVC voice in the Voice library or enter model and index paths from the Sakura voices folder."), "description", card);
                if (backend.Mode == "VTuber")
                {
                    var changer = backend.GetComponent<SakuraVoiceChanger>() ?? backend.gameObject.AddComponent<SakuraVoiceChanger>();
                    changer.BuildPanel(card);
                }
                var import = new Foldout { text = SakuraLocalization.L("settings.voice.importTitle", "Import custom RVC voice"), value = false }; card.Add(import);
                var voiceName = new TextField(SakuraLocalization.L("settings.voice.name", "Voice name")) { maxLength = 48 }; import.Add(voiceName);
                var modelPath = new TextField(SakuraLocalization.L("settings.voice.pthFile", ".pth file on this PC")); import.Add(modelPath);
                var indexPath = new TextField(SakuraLocalization.L("settings.voice.indexFile", ".index file (optional)")); import.Add(indexPath);
                Text(SakuraLocalization.L("settings.voice.importDescription", "Import copies these files into Sakura’s voice library and activates the voice."), "description", import);
                Button importButton = null;
                importButton = AddButton(SakuraLocalization.L("settings.voice.importButton", "Import and activate voice"), () =>
                {
                    var nativeVoice = backend.GetComponent<SakuraVoice>();
                    if (backend.Busy || (nativeVoice != null && nativeVoice.Speaking)) { status.text = SakuraLocalization.L("settings.voice.waitReply", "Wait for the current reply to finish before changing voice or language."); return; }
                    string importedName = voiceName.value;
                    backend.GetComponent<SakuraVoiceChanger>()?.StopConversion();
                    importButton.SetEnabled(false); status.text = SakuraLocalization.L("settings.voice.importing", "Importing RVC voice…");
                    backend.UploadRvcVoice(importedName, modelPath.value, indexPath.value, (json, error) =>
                    {
                        if (!alive) return;
                        importButton.SetEnabled(true);
                        if (error != null) { status.text = error; return; }
                        try
                        {
                            var result = JObject.Parse(json);
                            values["selected_voice"] = "rvc_" + importedName.Trim().ToLowerInvariant().Replace(' ', '_');
                            values["avatar_voice_mode"] = "preset";
                            changes.Remove("avatar_voice_mode");
                            values["rvc_model"] = result["pth"]; values["rvc_index"] = result["index"] ?? "";
                            changes.Remove("selected_voice"); changes.Remove("rvc_model"); changes.Remove("rvc_index");
                            status.text = SakuraLocalization.L("settings.voice.imported", "Voice imported and activated.");
                            if (selected == "Voice") Render();
                        }
                        catch (JsonException) { status.text = SakuraLocalization.L("settings.voice.importInvalid", "The voice import returned an invalid response. Refresh the Voice page to check the library."); }
                    });
                }, import);
                if (backend.Mode == "Companion") speakerProfiles = new SakuraSpeakerProfiles(backend, body);
            }
            else if (selected == "Models")
            {
                var card = Card(SakuraLocalization.L("settings.models.title", "Model preferences"));
                Check(card, SakuraLocalization.L("settings.models.physics", "Enable physics"), "physics_enabled");
                Text(SakuraLocalization.L("settings.models.description", "Use Models in the left toolbar for the separate PMX, VRM and Live2D libraries and cloud imports."), "description", card);
                modelsTabExtra?.Invoke(body);
            }
            else if (selected == "Camera & Audio")
            {
                var card = Card(SakuraLocalization.L("settings.camera.title", "NVIDIA tracking setup"));
                Field(card, SakuraLocalization.L("settings.camera.sdkFolder", "NVIDIA AR SDK folder"), "nvidia_ar_sdk_folder");
                Text(SakuraLocalization.L("settings.camera.description", "Save the SDK folder before starting the native RTX tracker. Webcam CPU tracking and connected phone tracking are available below."), "description", card);
                var tracking = backend.GetComponent<SakuraTracking>();
                if (tracking != null) new SakuraTrackingPanel(tracking, body);
                else Text(SakuraLocalization.L("settings.camera.unavailable", "Camera tracking is unavailable in this session."), "description", card);
                card = Card(SakuraLocalization.L("settings.speech.title", "Speech input"));
                var voice = backend.GetComponent<SakuraVoice>();
                if (voice != null)
                {
                    var devices = new List<string> { SakuraLocalization.L("common.systemDefault", "System default") }; devices.AddRange(Microphone.devices);
                    var microphone = new DropdownField(SakuraLocalization.L("settings.speech.microphone", "Microphone"), devices, Math.Max(0, devices.IndexOf(voice.MicrophoneDevice))); card.Add(microphone);
                    microphone.RegisterValueChangedCallback(_ =>
                    {
                        bool listening = voice.Listening;
                        voice.StopListening(); voice.MicrophoneDevice = microphone.index == 0 ? "" : microphone.value;
                        if (listening) voice.StartListening();
                    });
                    AddButton(SakuraLocalization.L("settings.speech.stop", "Stop microphone"), voice.StopListening, card);
                    Text(SakuraLocalization.L("settings.speech.description", "Microphone starts off. Use the chat microphone to enable listening. Spoken stop/wait checks run only after you enable listening."), "description", card);
                }
                card = Card(SakuraLocalization.L("settings.screenAudio.title", "Screen audio listening"));
                var screenAudio = new Toggle(SakuraLocalization.L("settings.screenAudio.listen", "Listen to PC audio while screen sharing")) { value = false }; card.Add(screenAudio);
                var screenAudioStatus = new Label(SakuraLocalization.L("settings.screenAudio.description", "Screen audio is optional and only runs while screen sharing is active. Pick one to four sources.")); screenAudioStatus.style.whiteSpace = WhiteSpace.Normal; card.Add(screenAudioStatus);
                var screenAudioSources = new VisualElement(); card.Add(screenAudioSources);
                var screenAudioIds = new List<string>();
                var screenAudioChoices = new List<Toggle>();
                string FirstOutput()
                {
                    for (int i = 0; i < screenAudioIds.Count; i++)
                        if (screenAudioChoices[i].label.StartsWith(SakuraLocalization.L("settings.screenAudio.default", "Computer audio"), StringComparison.Ordinal)) return screenAudioIds[i];
                    return screenAudioIds.Count > 0 ? screenAudioIds[0] : null;
                }
                void SendScreenAudio(bool enabled)
                {
                    var selected = screenAudioChoices.Where(toggle => toggle.value).Select(toggle => screenAudioIds[screenAudioChoices.IndexOf(toggle)]).Where(id => !string.IsNullOrEmpty(id)).Distinct().ToList();
                    if (enabled && selected.Count == 0) { var fallback = FirstOutput(); if (fallback != null) selected.Add(fallback); }
                    if (enabled && selected.Count == 0) { screenAudio.SetValueWithoutNotify(false); screenAudioStatus.text = SakuraLocalization.L("settings.screenAudio.noSources", "No audio sources were reported."); return; }
                    if (selected.Count > 4) { screenAudioStatus.text = SakuraLocalization.L("settings.screenAudio.maxSources", "Choose at most four audio sources."); return; }
                    backend.Api("/api/screen-audio", new JObject { ["enabled"] = enabled, ["sources"] = new JArray(selected), ["computer_only"] = backend.Mode == "VTuber", ["paused"] = false }.ToString(), (json, error) =>
                    {
                        if (!alive) return;
                        if (error != null) { screenAudio.SetValueWithoutNotify(!enabled); screenAudioStatus.text = error; return; }
                        try { var data = JObject.Parse(json); screenAudioStatus.text = (string)data["message"] ?? (enabled ? SakuraLocalization.L("settings.screenAudio.on", "Screen audio listening on.") : SakuraLocalization.L("settings.screenAudio.off", "Screen audio listening off.")); }
                        catch (Exception) { screenAudioStatus.text = enabled ? SakuraLocalization.L("settings.screenAudio.on", "Screen audio listening on.") : SakuraLocalization.L("settings.screenAudio.off", "Screen audio listening off."); }
                    });
                }
                backend.Api("/api/screen-audio/sources", null, (json, error) =>
                {
                    if (!alive) return;
                    if (error != null) { screenAudioStatus.text = SakuraLocalization.L("settings.screenAudio.unavailable", "Audio sources unavailable.") + " " + error; screenAudio.SetEnabled(false); return; }
                    try
                    {
                        var data = JObject.Parse(json); var sources = (data["sources"] as JArray ?? new JArray()).OfType<JObject>().ToList();
                        screenAudioSources.Clear(); screenAudioIds.Clear(); screenAudioChoices.Clear();
                        foreach (var source in sources)
                        {
                            string id = (string)source["id"], name = (string)source["name"], kind = (string)source["kind"];
                            if (string.IsNullOrEmpty(id)) continue;
                            var choice = new Toggle(string.IsNullOrEmpty(name) ? id : name) { value = kind == "output" && screenAudioChoices.Count == 0 };
                            screenAudioIds.Add(id); screenAudioChoices.Add(choice); screenAudioSources.Add(choice);
                            choice.RegisterValueChangedCallback(evt =>
                            {
                                if (evt.newValue && screenAudioChoices.Count(item => item.value) > 4) { choice.SetValueWithoutNotify(false); screenAudioStatus.text = SakuraLocalization.L("settings.screenAudio.maxSources", "Choose at most four audio sources."); }
                            });
                        }
                        screenAudioStatus.text = sources.Count == 0 ? SakuraLocalization.L("settings.screenAudio.noSources", "No audio sources were reported.") : SakuraLocalization.L("settings.screenAudio.select", "Select up to four sources. Default is computer playback.");
                    }
                    catch (Exception) { screenAudioStatus.text = SakuraLocalization.L("settings.screenAudio.unreadable", "The audio service returned an unreadable response."); }
                });
                screenAudio.RegisterValueChangedCallback(evt => SendScreenAudio(evt.newValue));
            }
            else if (selected == "Assistant")
            {
                var card = Card(SakuraLocalization.L("settings.assistant.title", "Conversation mode"));
                Select(card, SakuraLocalization.L("settings.assistant.mode", "Mode"), "conversation_mode", new[] { "friend", "teacher" }, new[] { SakuraLocalization.L("settings.assistant.friend", "Friend"), SakuraLocalization.L("settings.assistant.teacher", "Teacher") });
                Select(card, SakuraLocalization.L("settings.voice.replyEmotions", "Reply emotions"), "avatar_emotion", new[] { "auto", "off", "happy", "concerned", "amused", "surprised", "focused" }, new[] { SakuraLocalization.L("settings.identity.automatic", "Automatic"), SakuraLocalization.L("settings.voice.off", "Off"), SakuraLocalization.L("settings.voice.happy", "Happy"), SakuraLocalization.L("settings.voice.concerned", "Concerned"), SakuraLocalization.L("settings.voice.amused", "Amused"), SakuraLocalization.L("settings.voice.surprised", "Surprised"), SakuraLocalization.L("settings.voice.focused", "Focused") });
                card = Card(SakuraLocalization.L("settings.assistant.memoryTitle", "Memory & learning")); Check(card, SakuraLocalization.L("settings.assistant.longTerm", "Long-term memory"), "long_term_memory"); Check(card, SakuraLocalization.L("settings.assistant.relationship", "Relationship adaptation"), "relationship_adaptation");
                Field(card, SakuraLocalization.L("settings.assistant.newsArea", "News area"), "news_area");
            }
            AddButton(SakuraLocalization.L("settings.save", "Save settings"), Save, body);
        }

        private JToken Value(string key) => changes[key] ?? values[key];

        private void SetModel(string key, string value)
        {
            changes[key] = value;
            body.Q<TextField>(key)?.SetValueWithoutNotify(value);
            status.text = SakuraLocalization.L("settings.model.selected", "Selected") + " " + value + ". " + SakuraLocalization.L("settings.model.saveToActivate", "Save settings to activate it.");
        }

        private void AddLocalModelDiscovery(VisualElement parent)
        {
            var choices = new VisualElement(); parent.Add(choices);
            Button scan = null;
            Action refresh = () =>
            {
                scan.SetEnabled(false); status.text = SakuraLocalization.L("settings.model.reading", "Reading local models…");
                backend.Api("/api/ollama/models", new JObject { ["folder"] = (string)Value("ollama_models_folder") ?? "" }.ToString(Formatting.None), (json, error) =>
                {
                    if (!alive || choices.panel == null) return;
                    scan.SetEnabled(true);
                    if (error != null) { status.text = error; return; }
                    try
                    {
                        var data = JObject.Parse(json);
                        choices.Clear();
                        var ollama = (data["models"] as JArray ?? new JArray()).OfType<JObject>().ToList();
                        var native = (data["native_models"] as JArray ?? new JArray()).OfType<JObject>().ToList();
                        var localIds = ollama.Select(row => (string)row["name"]).Where(id => !string.IsNullOrEmpty(id)).Distinct().ToList();
                        var universalIds = localIds.Concat(native.Select(row => (string)row["name"])).Where(id => !string.IsNullOrEmpty(id)).Distinct().ToList();
                        var nativeLabels = native.Where(row => row["name"] != null).GroupBy(row => (string)row["name"]).ToDictionary(group => group.Key, group => (string)group.First()["label"] + " · " + (string)group.First()["engine"]);
                        ModelChoices(choices, SakuraLocalization.L("settings.model.availableUniversal", "Available universal models"), "ollama_model", universalIds, nativeLabels);
                        ModelChoices(choices, SakuraLocalization.L("settings.model.availableGame", "Available game models"), "game_ollama_model", localIds, null);
                        var qwen = native.FirstOrDefault(row => (string)row["engine"] == "colibri" && System.Text.RegularExpressions.Regex.IsMatch((string)row["label"] ?? "", @"qwen.*3[.]6", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
                        if (qwen != null) AddButton(SakuraLocalization.L("settings.model.use", "Use") + " " + ((string)qwen["label"] ?? "Qwen3.6"), () => SetModel("ollama_model", (string)qwen["name"]), choices);
                        Text(SakuraLocalization.L("settings.model.universalDescription", "Universal models include installed native and GGUF engines. Game models require vision support for screen understanding."), "description", choices);
                        status.text = (string)data["warning"] ?? (universalIds.Count + " " + SakuraLocalization.L("settings.model.localAvailable", "local models available."));
                    }
                    catch (JsonException) { status.text = SakuraLocalization.L("settings.model.localDiscoveryInvalid", "Local model discovery returned an invalid response."); }
                });
            };
            scan = AddButton(SakuraLocalization.L("settings.model.findLocal", "Find installed local models"), refresh, parent);
            // Only reads the existing catalog. Selecting and saving remain explicit actions.
            parent.schedule.Execute(refresh).ExecuteLater(1);
        }

        private void AddLocalModelManager(VisualElement parent)
        {
            var catalog = new DropdownField(SakuraLocalization.L("settings.model.downloadModel", "Download model"), new List<string> { SakuraLocalization.L("settings.model.loading", "Loading…") }, 0); parent.Add(catalog);
            var modelName = new TextField(SakuraLocalization.L("settings.model.modelName", "Model name (or exact Ollama tag)")); parent.Add(modelName);
            var installed = new DropdownField(SakuraLocalization.L("settings.model.installedModel", "Installed model"), new List<string> { SakuraLocalization.L("settings.model.loading", "Loading…") }, 0); parent.Add(installed);
            var managerImportPaths = new TextField(SakuraLocalization.L("settings.model.ggufPaths", "GGUF paths (one per line)")) { multiline = true }; parent.Add(managerImportPaths);
            var managerStatus = new Label(SakuraLocalization.L("settings.model.downloadsExplicit", "Downloads are explicit and can be resumed.")); managerStatus.style.whiteSpace = WhiteSpace.Normal; parent.Add(managerStatus);
            var catalogItems = new List<JObject>(); var installedIds = new List<string>();
            bool deleteArmed = false; Button delete = null;
            void RefreshInstalled()
            {
                backend.Api("/api/ollama/models", new JObject { ["folder"] = (string)Value("ollama_models_folder") ?? "" }.ToString(Formatting.None), (json, error) =>
                {
                    if (!alive) return;
                    if (error != null) { managerStatus.text = SakuraLocalization.L("settings.model.unavailable", "Installed models unavailable.") + " " + error; return; }
                    try
                    {
                        var data = JObject.Parse(json); var rows = (data["models"] as JArray ?? new JArray()).OfType<JObject>().ToList();
                        installedIds.Clear(); var labels = new List<string>();
                        foreach (var row in rows)
                        {
                            string name = (string)row["name"]; if (string.IsNullOrEmpty(name)) continue;
                            installedIds.Add(name); labels.Add(name + " · " + (((double?)row["size"] ?? 0) / 1e9).ToString("0.0") + " GB");
                        }
                        installed.choices = labels.Count == 0 ? new List<string> { SakuraLocalization.L("settings.model.noInstalled", "No installed Ollama models") } : labels;
                        installed.SetValueWithoutNotify(installed.choices[0]);
                    }
                    catch (Exception) { managerStatus.text = SakuraLocalization.L("settings.model.invalidResponse", "The service returned an invalid response."); }
                });
            }
            void Download()
            {
                string model = (modelName.value ?? "").Trim();
                if (string.IsNullOrEmpty(model) && catalog.index >= 0 && catalog.index < catalogItems.Count) model = (string)catalogItems[catalog.index]["model"];
                if (string.IsNullOrEmpty(model)) { managerStatus.text = SakuraLocalization.L("settings.model.chooseModel", "Choose a catalog model or enter an exact Ollama tag."); return; }
                backend.Api("/api/ollama/manager/download", new JObject { ["model"] = model, ["folder"] = (string)Value("ollama_models_folder") ?? "" }.ToString(Formatting.None), (json, error) =>
                {
                    if (!alive) return;
                    managerStatus.text = error ?? SakuraLocalization.L("settings.model.downloadStarted", "Download started. Progress appears below; existing models are kept.");
                });
            }
            void Import()
            {
                string name = (modelName.value ?? "").Trim();
                var paths = (managerImportPaths.value ?? "").Split(new[] { (char)10, (char)13 }, StringSplitOptions.RemoveEmptyEntries).Select(path => path.Trim()).Where(path => path.Length > 0).ToList();
                if (string.IsNullOrEmpty(name) || paths.Count == 0) { managerStatus.text = SakuraLocalization.L("settings.model.enterGguf", "Enter a new model name and at least one GGUF file path."); return; }
                backend.Api("/api/ollama/manager/import", new JObject { ["model"] = name, ["paths"] = new JArray(paths), ["folder"] = (string)Value("ollama_models_folder") ?? "" }.ToString(Formatting.None), (json, error) =>
                {
                    if (!alive) return;
                    managerStatus.text = error ?? SakuraLocalization.L("settings.model.ggufImportStarted", "GGUF import started. Vision support is checked when it finishes.");
                });
            }
            catalog.RegisterValueChangedCallback(_ => { if (catalog.index >= 0 && catalog.index < catalogItems.Count) modelName.SetValueWithoutNotify((string)catalogItems[catalog.index]["model"] ?? ""); });
            AddButton(SakuraLocalization.L("settings.model.refreshInstalled", "Refresh installed models"), RefreshInstalled, parent);
            AddButton(SakuraLocalization.L("settings.model.downloadSelected", "Download selected model"), Download, parent);
            AddButton(SakuraLocalization.L("settings.model.checkSelected", "Check selected installed model"), () => backend.Api("/api/ollama/manager/details", new JObject { ["model"] = installedIds.Count == 0 ? "" : installedIds[Math.Max(0, installed.index)], ["folder"] = (string)Value("ollama_models_folder") ?? "" }.ToString(Formatting.None), (json, error) =>
            {
                if (!alive) return;
                if (error != null) { managerStatus.text = error; return; }
                try { var data = JObject.Parse(json); managerStatus.text = SakuraLocalization.L("settings.model.selected", "Selected") + " " + ((string)data["model"] ?? "model") + " · " + (data.Value<bool?>("vision") == true ? SakuraLocalization.L("settings.model.visionVerified", "vision verified.") : SakuraLocalization.L("settings.model.textOnly", "text only; keep an installed vision model for images.")); }
                catch (Exception) { managerStatus.text = SakuraLocalization.L("settings.model.unreadableDetails", "Model details returned an unreadable response."); }
            }), parent);
            delete = AddButton(SakuraLocalization.L("settings.model.uninstallSelected", "Uninstall selected model"), () =>
            {
                if (installedIds.Count == 0) { managerStatus.text = SakuraLocalization.L("settings.model.chooseInstalled", "Choose an installed model first."); return; }
                string model = installedIds[Math.Max(0, installed.index)];
                if (!deleteArmed) { deleteArmed = true; delete.text = SakuraLocalization.L("settings.model.uninstallConfirm", "Click again to uninstall") + " " + model; managerStatus.text = SakuraLocalization.L("settings.model.removesOnly", "This removes only") + " " + model + ". " + SakuraLocalization.L("settings.model.clickAgain", "Click again to confirm."); return; }
                deleteArmed = false; delete.text = SakuraLocalization.L("settings.model.uninstallSelected", "Uninstall selected model");
                backend.Api("/api/ollama/manager/delete", new JObject { ["model"] = model, ["folder"] = (string)Value("ollama_models_folder") ?? "", ["confirm"] = model }.ToString(Formatting.None), (json, error) =>
                {
                    if (!alive) return;
                    managerStatus.text = error ?? SakuraLocalization.L("settings.model.uninstalled", "Model uninstalled. Other models were kept."); RefreshInstalled();
                });
            }, parent);
            installed.RegisterValueChangedCallback(_ => { deleteArmed = false; if (delete != null) delete.text = SakuraLocalization.L("settings.model.uninstallSelected", "Uninstall selected model"); });
            AddButton(SakuraLocalization.L("settings.model.importGguf", "Import GGUF weights"), Import, parent);
            IVisualElementScheduledItem poll = null;
            poll = parent.schedule.Execute(() => backend.Api("/api/ollama/manager", null, (json, error) =>
            {
                if (!alive || error != null) return;
                try
                {
                    var data = JObject.Parse(json);
                    if (catalogItems.Count == 0 && data["catalog"] is JArray rows)
                    {
                        catalogItems.Clear(); var labels = new List<string>();
                        foreach (var row in rows.OfType<JObject>()) { catalogItems.Add(row); labels.Add(((string)row["name"] ?? (string)row["model"]) + " · " + ((string)row["download"] ?? "download")); }
                        catalog.choices = labels.Count == 0 ? new List<string> { SakuraLocalization.L("settings.model.noCatalog", "No catalog models") } : labels;
                    }
                    var job = data["job"] as JObject;
                    if (job != null) managerStatus.text = (string)job["message"] + (job.Value<double?>("percent") is double percent ? " (" + percent.ToString("0") + "%)" : "");
                }
                catch (Exception) { }
            })).Every(2000);
            parent.RegisterCallback<DetachFromPanelEvent>(_ => poll.Pause());
            RefreshInstalled();
        }

        private void ModelChoices(VisualElement parent, string label, string key, List<string> ids, Dictionary<string, string> labels)
        {
            string saved = (string)Value(key) ?? "";
            ids = new List<string>(ids);
            if (!ids.Contains(saved)) ids.Insert(0, saved);
            var titles = ids.Select(id => id == "" ? SakuraLocalization.L("settings.model.useDefault", "Use default") : labels != null && labels.TryGetValue(id, out string title) ? title : id).ToList();
            var field = new DropdownField(label, titles, Math.Max(0, ids.IndexOf(saved))); parent.Add(field);
            field.RegisterValueChangedCallback(_ => { if (field.index >= 0 && field.index < ids.Count) SetModel(key, ids[field.index]); });
        }

        private void AddCloudModelDiscovery(VisualElement parent)
        {
            var choices = new VisualElement(); parent.Add(choices);
            parent.Q<DropdownField>("llm_provider")?.RegisterValueChangedCallback(_ => choices.Clear());
            Button discover = null;
            discover = AddButton(SakuraLocalization.L("settings.model.findProvider", "Find provider models"), () =>
            {
                string provider = (string)Value("llm_provider") ?? "ollama";
                if (provider == "ollama") { status.text = SakuraLocalization.L("settings.model.chooseCloud", "Choose a cloud provider to find cloud models."); return; }
                discover.SetEnabled(false); status.text = SakuraLocalization.L("settings.model.finding", "Finding provider models…");
                var payload = new JObject
                {
                    ["provider"] = provider, ["api_key"] = (string)changes["api_key"] ?? "",
                    ["model"] = (string)Value(provider == "gemini" ? "gemini_model" : "cloud_model") ?? "",
                    ["endpoint"] = (string)Value("cloud_endpoint") ?? ""
                };
                backend.Api("/api/llm/models", payload.ToString(Formatting.None), (json, error) =>
                {
                    if (!alive || choices.panel == null) return;
                    discover.SetEnabled(true);
                    if (error != null) { status.text = error; return; }
                    if (provider != (string)Value("llm_provider")) { status.text = SakuraLocalization.L("settings.model.providerChanged", "Provider changed. Find models for the selected provider."); return; }
                    try
                    {
                        var data = JObject.Parse(json);
                        choices.Clear();
                        string discoveredProvider = (string)data["provider"] ?? provider;
                        var ids = (data["models"] as JArray ?? new JArray()).Values<string>().Where(id => !string.IsNullOrEmpty(id)).Distinct().ToList();
                        ModelChoices(choices, SakuraLocalization.L("settings.model.availableProvider", "Available provider models"), discoveredProvider == "gemini" ? "gemini_model" : "cloud_model", ids, null);
                        status.text = ids.Count + " " + SakuraLocalization.L("settings.model.modelsFound", "models found. Save settings to use your selection.");
                    }
                    catch (JsonException) { status.text = SakuraLocalization.L("settings.model.providerDiscoveryInvalid", "Provider model discovery returned an invalid response."); }
                });
            }, parent);
        }

        private void AddAiConnectionTest(VisualElement parent)
        {
            Text(SakuraLocalization.L("settings.model.testDescription", "Connection testing uses your saved AI settings. Save changes before testing a new provider, model or key."), "description", parent);
            Button test = null;
            test = AddButton(SakuraLocalization.L("settings.model.test", "Test saved AI connection"), () =>
            {
                if (backend.Busy || saving) { status.text = SakuraLocalization.L("settings.model.waitBusy", "Wait for the current reply or settings save to finish before testing."); return; }
                string mode = backend.Mode;
                test.SetEnabled(false); status.text = SakuraLocalization.L("settings.model.startingServices", "Starting services to test your saved AI connection…");
                backend.Api("/api/unity/start-services", "{}", (_, startupError) =>
                {
                    if (!alive || backend.Mode != mode || test.panel == null) return;
                    if (startupError != null) { test.SetEnabled(true); status.text = startupError; return; }
                    status.text = SakuraLocalization.L("settings.model.testing", "Testing your saved AI connection…");
                    backend.Api("/api/llm/test", "{}", (json, error) =>
                    {
                        if (!alive || backend.Mode != mode || test.panel == null) return;
                        test.SetEnabled(true);
                        if (error != null) { status.text = error; return; }
                        try
                        {
                            var result = JObject.Parse(json);
                            status.text = (string)result["message"] ?? (result.Value<bool?>("ok") == true ? SakuraLocalization.L("settings.model.ready", "AI connection is ready.") : SakuraLocalization.L("settings.model.unverified", "AI connection could not be verified."));
                        }
                        catch (JsonException) { status.text = SakuraLocalization.L("settings.model.invalidResponse", "The service returned an invalid response."); }
                    });
                });
            }, parent);
        }

        private void RenderVoiceLibrary(VisualElement parent, JToken[] options, DropdownField voices, List<string> ids, Action useSelectedVoice)
        {
            parent.Clear();
            foreach (var group in options.GroupBy(row => row["backend"] == null ? SakuraLocalization.L("settings.model.customRvc", "Custom RVC") :
                string.Join(" · ", new[] { (string)row["backend"], (string)row["gender"], (string)row["language"] }.Where(part => !string.IsNullOrEmpty(part)))))
            {
                Text(group.Key, "section-title", parent);
                foreach (var row in group)
                {
                    string id = (string)row["id"];
                    var entry = new VisualElement(); entry.AddToClassList("card"); parent.Add(entry);
                    Text((string)row["name"] ?? id, "card-title", entry);
                    string description = (string)row["desc"] ?? (string)row["character"];
                    if (!string.IsNullOrEmpty(description)) Text(description, "description", entry);
                    AddButton(SakuraLocalization.L("settings.model.useVoice", "Use voice"), () =>
                    {
                        changes["selected_voice"] = id;
                        useSelectedVoice();
                        voices.index = ids.IndexOf(id);
                        if (row["pth"] != null)
                        {
                            changes["rvc_model"] = (string)row["pth"];
                            changes["rvc_index"] = (string)row["index"] ?? "";
                        }
                        status.text = ((string)row["name"] ?? id) + " " + SakuraLocalization.L("settings.model.selectedSuffix", "selected. Save settings to apply.");
                    }, entry);
                }
            }
        }

        private void StopVoicePreview()
        {
            voicePreviewRevision++;
            if (previewing)
            {
                previewing = false;
                status.text = SakuraLocalization.L("settings.voice.previewStopped", "Voice preview stopped.");
            }
            backend.GetComponent<SakuraVoice>()?.StopSpeaking();
        }

        private void PreviewVoice()
        {
            var voice = backend.GetComponent<SakuraVoice>();
            if (voice == null) { status.text = SakuraLocalization.L("settings.voice.nativeUnavailable", "Native voice playback is unavailable."); return; }
            if (previewing || backend.Busy || voice.Speaking) { status.text = SakuraLocalization.L("settings.voice.waitReplyOrPreview", "Wait for the current reply or preview to finish before previewing a voice."); return; }
            previewing = true;
            int request = ++voicePreviewRevision;
            status.text = SakuraLocalization.L("settings.voice.preparingPreview", "Preparing voice preview…");
            string mode = backend.Mode;
            backend.Api("/api/unity/start-services", "{}", (_, serviceError) =>
            {
                if (request != voicePreviewRevision) return;
                if (!alive || backend.Mode != mode) { previewing = false; return; }
                if (serviceError != null) { previewing = false; status.text = serviceError; return; }
                bool customVoice = ((string)Value("selected_voice") ?? "").StartsWith("rvc_", StringComparison.Ordinal);
                string previewVoiceId = (string)Value("selected_voice") ?? "kokoro_af_heart";
                string previewLanguage = voiceLanguages.TryGetValue(previewVoiceId, out string knownLanguage) ? knownLanguage : "English";
                var payload = new JObject
                {
                    ["text"] = previewLanguage == "Hindi" ? "नमस्ते! मेरी आवाज़ ऐसी है। क्या आपको पसंद आई?" : previewLanguage == "Hinglish" ? "Hello! Meri voice aisi hai. Aapko kaisi lagi?" : previewLanguage == "Japanese" ? "こんにちは！これが私の声です。気に入りましたか？" : "Hello! This is how I sound. Do you like this voice?",
                    ["voice"] = (string)Value("selected_voice") ?? "kokoro_af_heart",
                    ["pitch"] = (string)Value("tts_pitch") ?? "+0Hz",
                    ["rate"] = (string)Value("tts_rate") ?? "+0%",
                    ["rvc_model"] = customVoice ? (string)Value("rvc_model") ?? "" : "",
                    ["rvc_index"] = customVoice ? (string)Value("rvc_index") ?? "" : "",
                    ["rvc_pitch"] = (int?)Value("rvc_pitch") ?? 0,
                    ["rvc_index_rate"] = (float?)Value("rvc_index_rate") ?? .75f
                };
                backend.Api("/api/tts/test", payload.ToString(Formatting.None), (json, error) =>
                {
                    if (request != voicePreviewRevision) return;
                    previewing = false;
                    if (!alive || backend.Mode != mode) return;
                    if (error != null) { status.text = error; return; }
                    try
                    {
                        var reply = JObject.Parse(json);
                        string audio = (string)reply["audio"];
                        if (!SakuraBackend.ValidAudioPath(audio)) { status.text = SakuraLocalization.L("settings.voice.invalidPreview", "The preview returned an invalid audio path."); return; }
                        if (mode == "VTuber") voice.PlayReadout(audio);
                        else
                        {
                            voice.SetSpeechCaption((string)payload["text"]);
                            voice.PlayCohost(audio);
                        }
                        status.text = (string)reply["voice_notice"] ?? SakuraLocalization.L("settings.voice.playingPreview", "Playing voice preview.");
                    }
                    catch (JsonException) { status.text = SakuraLocalization.L("settings.voice.invalidPreviewResponse", "The preview returned an invalid response."); }
                });
            });
        }
        private void Field(VisualElement card, string label, string key, bool secret = false)
        {
            var field = new TextField(label) { value = secret ? "" : (string)Value(key) ?? "", isPasswordField = secret };
            field.name = key; card.Add(field); if (secret) secretInputs.Add(field);
            field.RegisterValueChangedCallback(evt => { if (!secret || !string.IsNullOrWhiteSpace(evt.newValue)) changes[key] = evt.newValue; else changes.Remove(key); });
        }
        private void Number(VisualElement card, string label, string key, int min, int max)
        {
            var field = new IntegerField(label) { value = (int?)Value(key) ?? min }; field.name = key; card.Add(field);
            field.RegisterValueChangedCallback(evt => changes[key] = Math.Max(min, Math.Min(max, evt.newValue)));
        }
        private void Check(VisualElement card, string label, string key)
        {
            var field = new Toggle(label) { value = (bool?)Value(key) ?? false }; field.name = key; card.Add(field);
            field.RegisterValueChangedCallback(evt => changes[key] = evt.newValue);
        }
        private void Select(VisualElement card, string label, string key, string[] ids, string[] labels)
        {
            int index = Array.IndexOf(ids, (string)Value(key));
            var field = new DropdownField(label, labels.ToList(), Math.Max(0, index)); field.name = key; card.Add(field);
            field.RegisterValueChangedCallback(evt => changes[key] = ids[Array.IndexOf(labels, evt.newValue)]);
        }
        private void Save() => SaveChanges(changes);

        private void SaveVoice()
        {
            var voiceChanges = new JObject();
            foreach (string key in new[] { "selected_voice", "avatar_voice_mode", "ui_language", "tts_pitch", "tts_rate", "rvc_model", "rvc_index", "rvc_pitch", "rvc_index_rate" })
                if (changes[key] != null) voiceChanges[key] = changes[key].DeepClone();
            SaveChanges(voiceChanges);
        }

        private void SaveChanges(JObject pending)
        {
            if (saving || pending.Count == 0) { status.text = saving ? SakuraLocalization.L("settings.savingShort", "Saving…") : SakuraLocalization.L("settings.noChanges", "No changes to save."); return; }
            if (pending["selected_voice"] != null || pending["rvc_model"] != null || pending["rvc_index"] != null || pending["rvc_pitch"] != null || pending["rvc_index_rate"] != null)
                backend.GetComponent<SakuraVoiceChanger>()?.StopConversion();
            saving = true; status.text = SakuraLocalization.L("settings.saving", "Saving settings…");
            var sent = (JObject)pending.DeepClone();
            backend.Api("/api/settings", sent.ToString(Formatting.None), (json, error) =>
            {
                saving = false;
                if (ReferenceEquals(pending, changes)) ClearSecrets();
                if (error == null && (sent["wake_word"] != null || sent["wake_word_enabled"] != null)) backend.GetComponent<SakuraVoice>()?.RefreshSettings();
                if (error == null && sent["physics_enabled"] != null) backend.GetComponent<SakuraStudio>()?.RefreshModelPhysics();
                if (!alive) return;
                if (error != null) { status.text = error; return; }
                var reply = JObject.Parse(json); if (reply["settings"] is JObject settings) values = settings;
                foreach (var property in sent.Properties()) if (JToken.DeepEquals(changes[property.Name], property.Value)) changes.Remove(property.Name);
                if (sent["ui_theme"] != null) applyTheme((string)sent["ui_theme"]);
                status.text = SakuraLocalization.L("settings.saved", "Settings saved.");
            });
        }

        private static string TabLabel(string tab) => tab switch
        {
            "Voice" => SakuraLocalization.L("settings.tab.voice", "Voice"),
            "General" => SakuraLocalization.L("settings.tab.general", "General"),
            "Models" => SakuraLocalization.L("settings.tab.models", "Models"),
            "Theme" => SakuraLocalization.L("settings.tab.theme", "Theme"),
            "AI & LLM" => SakuraLocalization.L("settings.tab.ai", "AI & LLM"),
            "Camera & Audio" => SakuraLocalization.L("settings.tab.camera", "Camera & Audio"),
            "Assistant" => SakuraLocalization.L("settings.tab.assistant", "Assistant"),
            _ => tab
        };

        private static string ModeLabel(string mode) => mode == "teacher"
            ? SakuraLocalization.L("settings.voice.teacher", "Teacher")
            : SakuraLocalization.L("settings.voice.friend", "Friend");

        private void SyncUiLanguage(string voiceLanguage)
        {
            string code = SakuraLocalization.LanguageForVoiceLanguage(voiceLanguage);
            changes["ui_language"] = code;
            PlayerPrefs.SetString("sakura.ui.language", code);
            PlayerPrefs.Save();
            SakuraLocalization.SetLanguage(code);
        }
        private void ClearSecrets() { foreach (var input in secretInputs) input.SetValueWithoutNotify(""); secretInputs.Clear(); changes.Remove("api_key"); changes.Remove("brave_key"); }
        private VisualElement Card(string title) { var card = new VisualElement(); card.AddToClassList("card"); body.Add(card); Text(title, "card-title", card); return card; }
        private static Label Text(string text, string css, VisualElement parent) { var label = new Label(text); label.AddToClassList(css); parent.Add(label); return label; }
        private static Button AddButton(string text, Action action, VisualElement parent) { var button = new Button(action) { text = text }; parent.Add(button); return button; }
        private static string TabIcon(string tab) => tab switch { "Voice" => "tab-voice", "Models" => "tab-models", "Theme" => "tab-theme", "AI & LLM" => "tab-ai", "Camera & Audio" => "tab-camera", "Assistant" => "tab-assistant", _ => null };
    }
}
