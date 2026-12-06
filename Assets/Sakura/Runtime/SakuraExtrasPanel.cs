using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace Sakura.Unity
{
    public static class SakuraExtrasPanel
    {
        public static void Build(VisualElement parent, SakuraBackend backend, Func<bool> alive)
        {
            VisualElement Card(string title)
            {
                var box = new VisualElement(); box.AddToClassList("card"); parent.Add(box);
                var label = new Label(title); label.AddToClassList("card-title"); box.Add(label); return box;
            }
            Button Add(VisualElement card, string text, Action action) { var button = new Button(action) { text = text }; card.Add(button); return button; }
            Label Status(VisualElement card) { var label = new Label(); label.style.whiteSpace = WhiteSpace.Normal; card.Add(label); return label; }

            BuildDeck(Card("OBS producer and phone hotkey deck"), backend, alive);

            var budgetCard = Card("Token budget & profile");
            var budgetStatus = Status(budgetCard);
            var budgetLimit = new IntegerField("Daily token limit") { value = 100000 }; budgetCard.Add(budgetLimit);
            void LoadBudget()
            {
                backend.Api("/api/companion/status", null, (json, error) =>
                {
                    if (!alive()) return;
                    if (error != null) { budgetStatus.text = error; return; }
                    try
                    {
                        var data = JObject.Parse(json);
                        var budget = data["budget"] as JObject ?? new JObject();
                        int limit = budget.Value<int?>("daily_limit") ?? budget.Value<int?>("limit") ?? 100000;
                        int used = budget.Value<int?>("used_today") ?? budget.Value<int?>("used") ?? 0;
                        budgetLimit.SetValueWithoutNotify(limit);
                        string persona = data["persona"] is JObject profile
                            ? (profile.Value<bool?>("active") == true ? "custom profile" : "default")
                            : "default";
                        budgetStatus.text = "Token budget: " + used + "/" + limit + " used today (" +
                            Math.Max(0, limit - used) + " remaining). Persona: " + persona +
                            " · " + (data.Value<int?>("procedures") ?? 0) + " saved procedures." +
                            ((string)data["skills_export_dir"] is string folder && folder.Length > 0 ? " Skills export: " + folder : "");
                    }
                    catch (Exception) { budgetStatus.text = "The companion status returned an unreadable response."; }
                });
            }
            Add(budgetCard, "Refresh budget and profile", LoadBudget);
            Add(budgetCard, "Save daily limit", () => backend.Api("/api/companion/budget", new JObject { ["daily_limit"] = budgetLimit.value }.ToString(), (json, error) =>
            {
                if (!alive()) return;
                if (error != null) { budgetStatus.text = error; return; }
                budgetStatus.text = "Daily token limit saved."; LoadBudget();
            }));
            Add(budgetCard, "Reset today's usage", () => backend.Api("/api/companion/budget", new JObject { ["reset"] = true }.ToString(), (json, error) =>
            {
                if (!alive()) return;
                if (error != null) { budgetStatus.text = error; return; }
                budgetStatus.text = "Today's token usage was reset."; LoadBudget();
            }));
            LoadBudget();

            var bookingCard = Card("Travel & shopping");
            var bookingStatus = Status(bookingCard);
            var bookingText = new TextField("What should I prepare?") { value = "" }; bookingCard.Add(bookingText);
            void LoadBooking()
            {
                backend.Api("/api/companion/booking-workflow?channel=desktop", null, (json, error) =>
                {
                    if (!alive()) return;
                    if (error != null) { bookingStatus.text = error; return; }
                    try
                    {
                        var data = JObject.Parse(json);
                        if (data.Value<bool?>("active") != true)
                        {
                            bookingStatus.text = "No active request. In Teacher mode say, for example, " +
                                "\"book a train from Mumbai to Delhi tomorrow\" or \"order milk from Zepto\".";
                            return;
                        }
                        var missing = (data["missing"] as JArray ?? new JArray()).Values<string>().ToList();
                        bookingStatus.text = "Active " + (string)data["kind"] + ": " + ((string)data["summary"] ?? "") +
                            (missing.Count > 0
                                ? "\nStill needed: " + string.Join(", ", missing) + ". Send them in chat."
                                : "\nReply yes in chat to get the provider link. Nothing is paid here.");
                    }
                    catch (Exception) { bookingStatus.text = "The travel/shopping request returned an unreadable response."; }
                });
            }
            Add(bookingCard, "Refresh active request", LoadBooking);
            Add(bookingCard, "Prepare request", () =>
            {
                string request = (bookingText.value ?? "").Trim();
                if (request.Length < 3) { bookingStatus.text = "Describe what you want to book or buy first."; return; }
                backend.Api("/api/companion/booking-workflow", new JObject
                {
                    ["action"] = "start", ["text"] = request, ["channel"] = "desktop"
                }.ToString(), (json, error) =>
                {
                    if (!alive()) return;
                    if (error != null) { bookingStatus.text = error; return; }
                    try
                    {
                        var data = JObject.Parse(json);
                        bookingText.SetValueWithoutNotify("");
                        bookingStatus.text = (string)data["reply"] ?? "Request saved. Continue in chat.";
                    }
                    catch (Exception) { bookingStatus.text = "The travel/shopping request returned an unreadable response."; }
                });
            });
            Add(bookingCard, "Cancel active request", () => backend.Api("/api/companion/booking-workflow",
                new JObject { ["action"] = "cancel", ["channel"] = "desktop" }.ToString(), (json, error) =>
            {
                if (!alive()) return;
                if (error != null) { bookingStatus.text = error; return; }
                try
                {
                    var data = JObject.Parse(json);
                    bookingStatus.text = data.Value<bool?>("cancelled") == true
                        ? "Cancelled the active request. Nothing was booked, ordered or paid."
                        : "There is no active travel/shopping request.";
                }
                catch (Exception) { bookingStatus.text = "The travel/shopping cancel returned an unreadable response."; }
            }));
            LoadBooking();

            var personaCard = Card("Character cards");
            var personaSelect = new DropdownField("Character role", new List<string> { "Loading…" }, 0); personaCard.Add(personaSelect);
            var personaStatus = Status(personaCard);
            var personaIds = new List<string>();
            void LoadPersonas()
            {
                backend.Api("/api/personas", null, (json, error) =>
                {
                    if (!alive() || error != null) { if (alive() && error != null) personaStatus.text = error; return; }
                    try
                    {
                        var data = JObject.Parse(json); var labels = new List<string>(); personaIds.Clear();
                        foreach (var item in (data["items"] as JArray ?? new JArray()).OfType<JObject>())
                        { personaIds.Add((string)item["id"] ?? ""); labels.Add(((string)item["name"] ?? "Persona") + ((string)item["kind"] == "card" ? " · imported card" : " · shipped")); }
                        personaSelect.choices = labels.Count == 0 ? new List<string> { "No personas available" } : labels;
                        int index = personaIds.IndexOf((string)data["active"] ?? "");
                        if (index >= 0) personaSelect.SetValueWithoutNotify(personaSelect.choices[index]);
                        personaStatus.text = (string)data["note"] ?? (index >= 0 ? "Current role: " + personaSelect.choices[index] : "Choose a character role.");
                    }
                    catch (Exception) { personaStatus.text = "The persona service returned an unreadable response."; }
                });
            }
            personaSelect.RegisterValueChangedCallback(evt =>
            {
                int index = personaSelect.choices.IndexOf(evt.newValue);
                if (index < 0 || index >= personaIds.Count || string.IsNullOrEmpty(personaIds[index])) return;
                backend.Api("/api/personas/activate", new JObject { ["persona_id"] = personaIds[index] }.ToString(), (_, error) => { if (!alive()) return; personaStatus.text = error ?? "Character role updated."; });
            });
            LoadPersonas();
            var personaFile = new TextField("Card file (.json or .png)") { value = "" }; personaCard.Add(personaFile);
            Add(personaCard, "Import character card", () =>
            {
                string path = (personaFile.value ?? "").Trim().Trim('"');
                if (!File.Exists(path)) { personaStatus.text = "Choose an existing character card file."; return; }
                try
                {
                    var info = new FileInfo(path);
                    if (info.Length <= 0 || info.Length > 32 * 1024 * 1024) { personaStatus.text = "Character cards must be between 1 byte and 32 MB."; return; }
                    var payload = new JObject { ["file_name"] = Path.GetFileName(path), ["data"] = Convert.ToBase64String(File.ReadAllBytes(path)) };
                    personaStatus.text = "Importing card…";
                    backend.Api("/api/personas/import", payload.ToString(), (json, error) =>
                    {
                        if (!alive()) return;
                        if (error != null) { personaStatus.text = error; return; }
                        try
                        {
                            var data = JObject.Parse(json);
                            if (data.Value<bool?>("ok") == false) { personaStatus.text = (string)data["error"] ?? "The card was refused."; return; }
                            personaStatus.text = "Imported " + ((string)data["name"] ?? "character card") + ". It is available in the role list but not active yet.";
                            LoadPersonas();
                        }
                        catch (Exception) { personaStatus.text = "The card service returned an unreadable response."; }
                    });
                }
                catch (Exception error) { personaStatus.text = "The card could not be read: " + error.Message; }
            });
            Add(personaCard, "Export selected character card", () =>
            {
                int index = personaSelect.choices.IndexOf(personaSelect.value);
                if (index < 0 || index >= personaIds.Count || string.IsNullOrEmpty(personaIds[index])) { personaStatus.text = "Choose a character role first."; return; }
                backend.Api("/api/personas/export", new JObject { ["persona_id"] = personaIds[index] }.ToString(), (json, error) =>
                {
                    if (!alive()) return;
                    if (error != null) { personaStatus.text = error; return; }
                    try
                    {
                        var data = JObject.Parse(json);
                        if (data.Value<bool?>("ok") == false) { personaStatus.text = (string)data["error"] ?? "The card could not be exported."; return; }
                        personaStatus.text = "Exported to " + ((string)data["path"] ?? "the character-cards folder") + ".";
                    }
                    catch (Exception) { personaStatus.text = "The card service returned an unreadable response."; }
                });
            });
            bool deleteArmed = false;
            Button deletePersona = null;
            deletePersona = Add(personaCard, "Delete selected imported card", () =>
            {
                int index = personaSelect.choices.IndexOf(personaSelect.value);
                if (index < 0 || index >= personaIds.Count || string.IsNullOrEmpty(personaIds[index])) { personaStatus.text = "Choose an imported character card first."; return; }
                if (!deleteArmed) { deleteArmed = true; deletePersona.text = "Click again to delete this card"; personaStatus.text = "This removes the imported card from this PC. Click again to confirm."; return; }
                deleteArmed = false; deletePersona.text = "Delete selected imported card";
                backend.Api("/api/personas/delete", new JObject { ["persona_id"] = personaIds[index] }.ToString(), (json, error) =>
                {
                    if (!alive()) return;
                    if (error != null) { personaStatus.text = error; return; }
                    personaStatus.text = "Imported card deleted."; LoadPersonas();
                });
            });
            deletePersona.AddToClassList("agent-reject");

            var toolsCard = Card("PC tools");
            var toolsStatus = Status(toolsCard);
            Add(toolsCard, "System capabilities", () => backend.Api("/api/assistant-tools/capabilities", null, (json, error) =>
            {
                if (!alive()) return;
                if (error != null) { toolsStatus.text = error; return; }
                try
                {
                    var data = JObject.Parse(json);
                    toolsStatus.text = string.Join("\n", (data["capabilities"] as JArray ?? new JArray()).OfType<JObject>().Select(item => (string)item["name"] + ": " + string.Join("; ", (item["examples"] as JArray ?? new JArray()).Values<string>())));
                }
                catch (Exception) { toolsStatus.text = "The tool service returned an unreadable response."; }
            }));
            Add(toolsCard, "Recent tool runs", () => backend.Api("/api/assistant-tools/runs", null, (json, error) =>
            {
                if (!alive()) return;
                if (error != null) { toolsStatus.text = error; return; }
                try
                {
                    var data = JObject.Parse(json); var runs = (data["runs"] as JArray ?? new JArray()).OfType<JObject>().ToList();
                    toolsStatus.text = string.Join("\n", runs.Skip(Math.Max(0, runs.Count - 5)).Select(run => (string)run["status"] + ": " + string.Join(" | ", (run["steps"] as JArray ?? new JArray()).OfType<JObject>().Select(step => (step.Value<bool?>("ok") == true ? "✓ " : "✗ ") + (string)step["request"]))));
                    if (string.IsNullOrWhiteSpace(toolsStatus.text)) toolsStatus.text = "No action sequences in this app session.";
                }
                catch (Exception) { toolsStatus.text = "The tool service returned an unreadable response."; }
            }));
            Add(toolsCard, "System status", () => backend.Api("/api/assistant-tools/status", null, (json, error) =>
            {
                if (!alive()) return;
                if (error != null) { toolsStatus.text = error; return; }
                try
                {
                    var data = JObject.Parse(json); var lines = new List<string>();
                    if ((string)data["cpu_name"] is string cpu) lines.Add("CPU: " + cpu);
                    if ((string)data["os"] is string os) lines.Add("OS: " + os);
                    if (data["logical_cpus"] is JToken cpus) lines.Add("Logical CPUs: " + cpus);
                    if (data["ram"]?["percent"] is JToken ram) lines.Add("RAM used: " + ram + "%");
                    if (data["disk"]?["free_bytes"] is JToken free) lines.Add("Free disk: " + ((double)free / (1024 * 1024 * 1024)).ToString("0.0") + " GB");
                    if (data["battery"]?["percent"] is JToken battery) lines.Add("Battery: " + battery + "%");
                    if (data["uptime_seconds"] is JToken uptime) lines.Add("Uptime: " + TimeSpan.FromSeconds((double)uptime).ToString(@"d\.hh\:mm"));
                    toolsStatus.text = lines.Count == 0 ? "System status returned no readable fields." : string.Join("\n", lines);
                }
                catch (Exception) { toolsStatus.text = "System status returned an unreadable response."; }
            }));
            var toolRunId = new TextField("Action sequence id"); toolsCard.Add(toolRunId);
            Add(toolsCard, "Check action sequence", () => backend.Api("/api/assistant-tools/workflow/" + Uri.EscapeDataString((toolRunId.value ?? "").Trim()), null, (json, error) =>
            {
                if (!alive()) return;
                if (error != null) { toolsStatus.text = error; return; }
                try
                {
                    var data = JObject.Parse(json); var steps = (data["steps"] as JArray ?? new JArray()).OfType<JObject>().ToList();
                    toolsStatus.text = "Sequence " + ((string)data["status"] ?? "unknown") + (data.Value<bool?>("cancel_requested") == true ? " · cancel requested" : "") + "\n" +
                        string.Join("\n", steps.Select((step, index) => (index + 1) + ". " + (step.Value<bool?>("ok") == true ? "✓ " : "✗ ") + (string)step["request"] + ((string)step["reply"] is string reply && reply.Length > 0 ? " — " + reply : "")));
                }
                catch (Exception) { toolsStatus.text = "The action sequence returned an unreadable response."; }
            }));
            Add(toolsCard, "Cancel action sequence", () => backend.Api("/api/assistant-tools/cancel", new JObject { ["id"] = (toolRunId.value ?? "").Trim() }.ToString(), (json, error) =>
            {
                if (!alive()) return;
                if (error != null) { toolsStatus.text = error; return; }
                try { toolsStatus.text = JObject.Parse(json).Value<bool?>("cancelled") == true ? "Cancel requested." : "That action sequence is not running."; }
                catch (Exception) { toolsStatus.text = "The cancel service returned an unreadable response."; }
            }));
            var deviceRow = new VisualElement(); deviceRow.style.flexDirection = FlexDirection.Row; toolsCard.Add(deviceRow);
            foreach (var action in new[] { ("Get volume", "get"), ("Volume up", "up"), ("Volume down", "down"), ("Mute", "mute"), ("Unmute", "unmute") })
            { string operation = action.Item2; deviceRow.Add(new Button(() => backend.Api("/api/assistant-tools/device", new JObject { ["action"] = "audio.volume", ["operation"] = operation }.ToString(), (json, error) =>
            {
                if (!alive()) return;
                if (error != null) { toolsStatus.text = error; return; }
                try { toolsStatus.text = "Volume: " + (JObject.Parse(json)["message"] ?? json); }
                catch (Exception) { toolsStatus.text = "The device service returned an unreadable response."; }
            })) { text = action.Item1 }); }

            var archaeologyCard = Card("Saved context");
            var archaeologyQuery = new TextField("What were you looking for?"); archaeologyCard.Add(archaeologyQuery);
            var archaeologyStatus = Status(archaeologyCard);
            Add(archaeologyCard, "Show pending saves", () => backend.Api("/api/memory-archaeology/pending", null, (json, error) =>
            {
                if (!alive()) return;
                if (error != null) { archaeologyStatus.text = error; return; }
                try
                {
                    var data = JObject.Parse(json); var saves = (data["saves"] as JArray ?? new JArray()).OfType<JObject>().ToList();
                    archaeologyStatus.text = saves.Count == 0 ? "Nothing is waiting for context." : string.Join("\n", saves.Select(row => (string)row["topic"] ?? (string)row["url_or_path"] ?? "Saved item"));
                }
                catch (Exception) { archaeologyStatus.text = "Saved context returned an unreadable response."; }
            }));
            Add(archaeologyCard, "Recall saved context", () => backend.Api("/api/memory-archaeology/recall?query=" + Uri.EscapeDataString(archaeologyQuery.value ?? ""), null, (json, error) =>
            {
                if (!alive()) return;
                if (error != null) { archaeologyStatus.text = error; return; }
                try
                {
                    var data = JObject.Parse(json); var lines = new List<string>();
                    foreach (var group in (data["timeline"] as JArray ?? new JArray()).OfType<JObject>())
                        foreach (var row in (group["saves"] as JArray ?? new JArray()).OfType<JObject>())
                            lines.Add(((string)row["topic"] ?? (string)row["url_or_path"] ?? "Saved item") + " — " + ((string)row["context_answer"] ?? "No reason recorded."));
                    archaeologyStatus.text = lines.Count == 0 ? "No matching saved context." : string.Join("\n", lines.Take(12));
                }
                catch (Exception) { archaeologyStatus.text = "Saved context returned an unreadable response."; }
            }));

            var memoryCard = Card("Long-term memory");
            var memoryQuery = new TextField("Search what Sakura remembers"); memoryCard.Add(memoryQuery);
            var memoryStatus = Status(memoryCard);
            Add(memoryCard, "Search memories", () => backend.Api("/api/long-term-memory/search", new JObject { ["query"] = (memoryQuery.value ?? "").Trim(), ["limit"] = 10 }.ToString(), (json, error) =>
            {
                if (!alive()) return;
                if (error != null) { memoryStatus.text = error; return; }
                try
                {
                    var data = JObject.Parse(json);
                    if (data.Value<bool?>("enabled") == false) { memoryStatus.text = (string)data["note"] ?? "Long-term memory is off."; return; }
                    var rows = (data["results"] as JArray ?? new JArray()).OfType<JObject>().ToList();
                    memoryStatus.text = rows.Count == 0 ? "No matching memories." : string.Join("\n", rows.Select(row => "• " + ((string)row["text"] ?? "Memory") + " · " + ((string)row["classification"] ?? "note") + (row.Value<double?>("age_days") is double age ? " · " + age.ToString("0.0") + " days old" : "")));
                }
                catch (Exception) { memoryStatus.text = "The memory service returned an unreadable response."; }
            }));

            Add(memoryCard, "Show memory report", () => backend.Api("/api/long-term-memory", null, (json, error) =>
            {
                if (!alive()) return;
                if (error != null) { memoryStatus.text = error; return; }
                try
                {
                    var data = JObject.Parse(json);
                    if (data.Value<bool?>("enabled") == false) { memoryStatus.text = (string)data["note"] ?? "Long-term memory is off."; return; }
                    double megabytes = data.Value<double?>("database_bytes") is double bytes ? bytes / (1024 * 1024) : 0;
                    memoryStatus.text = "On: " + (data["live_count"] ?? data["memories"] ?? 0) + " active facts, " + (data["memories"] ?? 0) + " ledger records of " + (data["limit"] ?? 0) +
                        ", " + megabytes.ToString("0.0") + " MB on this PC. Lookups use " + ((string)data["embedder"] ?? "word overlap") +
                        (data.Value<bool?>("semantic_retrieval") == true ? " with local meaning search." : " (word overlap only).");
                }
                catch (Exception) { memoryStatus.text = "The memory report returned an unreadable response."; }
            }));

            var relationshipCard = Card("Relationship pacing");
            var relationshipStatus = Status(relationshipCard);
            Add(relationshipCard, "Show relationship report", () => backend.Api("/api/relationship", null, (json, error) =>
            {
                if (!alive()) return;
                if (error != null) { relationshipStatus.text = error; return; }
                try
                {
                    var data = JObject.Parse(json);
                    if (data.Value<bool?>("enabled") == false) { relationshipStatus.text = (string)data["note"] ?? "Conversation pacing is off."; return; }
                    double warmth = data.Value<double?>("warmth") ?? 0, boundary = data.Value<double?>("boundary") ?? 0;
                    relationshipStatus.text = ((string)data["stage_label"] ?? "New here") + ": " + (data["turns"] ?? 0) + " messages over " + (data["days_known"] ?? 0) + " days in " + (data["sessions"] ?? 0) + " sittings. " +
                        "Tone signal " + (warmth > .15 ? "friendly" : warmth < -.15 ? "curt" : "neutral") +
                        ", boundary signal " + (boundary >= .45 ? "active" : "none") + ".";
                }
                catch (Exception) { relationshipStatus.text = "The relationship report returned an unreadable response."; }
            }));

            var featureCard = Card("Optional features");
            var phoneShare = new Toggle("Share conversation logs with paired phones"); featureCard.Add(phoneShare);
            var cameraStyle = new Toggle("Camera-aware reply delivery"); featureCard.Add(cameraStyle);
            var featureStatus = Status(featureCard);
            backend.Api("/api/features/status", null, (json, error) =>
            {
                if (!alive() || error != null) return;
                try { var data = JObject.Parse(json); phoneShare.SetValueWithoutNotify(data.Value<bool?>("phone_history") == true); cameraStyle.SetValueWithoutNotify(data.Value<bool?>("camera_style") == true); }
                catch (Exception) { }
            });
            phoneShare.RegisterValueChangedCallback(evt => backend.Api("/api/features/phone-sharing", new JObject { ["enabled"] = evt.newValue }.ToString(), (_, error) =>
            {
                if (!alive()) return;
                if (error != null) { phoneShare.SetValueWithoutNotify(!evt.newValue); featureStatus.text = error; }
                else featureStatus.text = evt.newValue ? "Conversation sharing enabled." : "Conversation sharing disabled.";
            }));
            cameraStyle.RegisterValueChangedCallback(evt => backend.Api("/api/features/camera-style", new JObject { ["enabled"] = evt.newValue }.ToString(), (_, error) =>
            {
                if (!alive()) return;
                if (error != null) { cameraStyle.SetValueWithoutNotify(!evt.newValue); featureStatus.text = error; }
                else featureStatus.text = evt.newValue ? "Camera delivery hints enabled." : "Camera delivery hints disabled.";
            }));

            var guestCard = Card("Guest session and local SDK");
            var guest = new Toggle("Guest session (owner memory and tools paused)"); guestCard.Add(guest);
            var guestStatus = Status(guestCard);
            var sdkToken = new TextField("Local SDK token") { isPasswordField = true, isReadOnly = true }; guestCard.Add(sdkToken);
            var sdkStatus = Status(guestCard);
            backend.Api("/api/features/status", null, (json, error) =>
            {
                if (!alive() || error != null) return;
                try { guest.SetValueWithoutNotify(JObject.Parse(json).Value<bool?>("guest") == true); }
                catch (Exception) { }
            });
            guest.RegisterValueChangedCallback(evt =>
            {
                backend.Api("/api/features/guest", new JObject { ["enabled"] = evt.newValue }.ToString(), (json, error) =>
                {
                    if (!alive()) return;
                    if (error != null) { guest.SetValueWithoutNotify(!evt.newValue); guestStatus.text = error; return; }
                    try { guestStatus.text = JObject.Parse(json).Value<bool?>("guest") == true ? "Guest session active. Owner memory and tools are paused." : "Owner session restored."; }
                    catch (Exception) { guestStatus.text = evt.newValue ? "Guest session active." : "Owner session restored."; }
                });
            });
            Add(guestCard, "Create local SDK token", () => backend.Api("/api/features/sdk-token", "{}", (json, error) =>
            {
                if (!alive()) return;
                if (error != null) { sdkStatus.text = error; return; }
                try { sdkToken.value = (string)JObject.Parse(json)["token"] ?? ""; sdkStatus.text = "Token created. Keep it private; it is stateless chat only."; }
                catch (Exception) { sdkStatus.text = "The SDK service returned an unreadable response."; }
            }));
            Add(guestCard, "Revoke SDK token", () => backend.ApiDelete("/api/features/sdk-token", (_, error) =>
            {
                if (!alive()) return;
                sdkToken.value = ""; sdkStatus.text = error ?? "SDK access revoked.";
            }));

            var homeCard = Card("Smart home");
            var homeEnabled = new Toggle("Enable Zigbee2MQTT"); homeCard.Add(homeEnabled);
            var homeHost = new TextField("Broker IP"); homeCard.Add(homeHost);
            var homePort = new TextField("Port (1883 or 8883)"); homeCard.Add(homePort);
            var homeTls = new Toggle("TLS"); homeCard.Add(homeTls);
            var homeUser = new TextField("Username"); homeCard.Add(homeUser);
            var homePassword = new TextField("Password") { isPasswordField = true }; homeCard.Add(homePassword);
            var homeTopic = new TextField("Base topic"); homeCard.Add(homeTopic);
            var homeAllowed = new TextField("Allowed device IDs (comma separated)"); homeCard.Add(homeAllowed);
            var homeStatus = Status(homeCard);
            void LoadHome()
            {
                backend.Api("/api/companion/studio/home", null, (json, error) =>
                {
                    if (!alive() || error != null) { if (alive()) homeStatus.text = error ?? ""; return; }
                    try
                    {
                        var data = JObject.Parse(json); var config = data["config"] as JObject ?? new JObject();
                        homeEnabled.SetValueWithoutNotify(config.Value<bool?>("enabled") == true);
                        homeHost.SetValueWithoutNotify((string)config["host"] ?? "127.0.0.1");
                        homePort.SetValueWithoutNotify(((int?)config["port"] ?? 1883).ToString());
                        homeTls.SetValueWithoutNotify(config.Value<bool?>("tls") == true);
                        homeUser.SetValueWithoutNotify((string)config["username"] ?? "");
                        homeTopic.SetValueWithoutNotify((string)config["base_topic"] ?? "zigbee2mqtt");
                        homeAllowed.SetValueWithoutNotify(string.Join(", ", (config["allowed"] as JArray ?? new JArray()).Values<string>()));
                        homeStatus.text = data.Value<bool?>("connected") == true ? "Connected to " + ((string)config["host"] ?? "broker") + "." : (string)data["error"] ?? "Not connected.";
                    }
                    catch (Exception) { homeStatus.text = "Smart-home settings returned an unreadable response."; }
                });
            }
            Add(homeCard, "Reload smart home", LoadHome);
            Add(homeCard, "Save smart home", () =>
            {
                if (!int.TryParse(homePort.value, out int port) || port != 1883 && port != 8883) { homeStatus.text = "Use MQTT port 1883 or TLS port 8883."; return; }
                var config = new JObject
                {
                    ["enabled"] = homeEnabled.value, ["host"] = homeHost.value.Trim(), ["port"] = port,
                    ["tls"] = homeTls.value, ["username"] = homeUser.value.Trim(), ["base_topic"] = homeTopic.value.Trim(),
                    ["allowed"] = new JArray(homeAllowed.value.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(value => value.Trim()).Where(value => value.Length > 0))
                };
                var body = new JObject { ["config"] = config };
                if (!string.IsNullOrEmpty(homePassword.value)) body["password"] = homePassword.value;
                homePassword.value = "";
                backend.Api("/api/companion/studio/home", body.ToString(), (json, error) =>
                {
                    if (!alive()) return;
                    if (error != null) { homeStatus.text = error; return; }
                    try { var data = JObject.Parse(json); homeStatus.text = data.Value<bool?>("connected") == true ? "Smart home connected." : (string)data["error"] ?? "Saved. Broker is not connected."; }
                    catch (Exception) { homeStatus.text = "Smart-home settings saved."; }
                });
            });
            LoadHome();
        }

        private static void BuildDeck(VisualElement deckCard, SakuraBackend backend, Func<bool> alive)
        {
            var deckPort = new IntegerField("OBS WebSocket port") { value = 4455 };
            var deckPassword = new TextField("OBS password") { isPasswordField = true };
            deckCard.Add(deckPort);
            deckCard.Add(deckPassword);
            var deckRows = new VisualElement();
            var deckStatus = new Label { enableRichText = false };
            deckStatus.style.whiteSpace = WhiteSpace.Normal;
            var deckSlots = new List<(string Id, TextField Label, DropdownField Kind, TextField Target)>();
            bool deckReady = false;
            void AddDeckRow(JObject slot = null)
            {
                if (deckSlots.Count >= 24) { deckStatus.text = "A hotkey deck supports up to 24 buttons."; return; }
                string id = (string)slot?["id"] ?? Guid.NewGuid().ToString("N");
                var row = new VisualElement(); row.AddToClassList("card"); deckRows.Add(row);
                var label = new TextField("Button label") { value = (string)slot?["label"] ?? "New button" }; row.Add(label);
                var kind = new DropdownField("Action", new List<string> { "Avatar pose", "OBS scene" }, (string)slot?["kind"] == "scene" ? 1 : 0); row.Add(kind);
                var target = new TextField("Target") { value = (string)slot?["target"] ?? "greeting_wave" }; row.Add(target);
                var entry = (Id: id, Label: label, Kind: kind, Target: target);
                deckSlots.Add(entry);
                row.Add(new Button(() => { deckSlots.Remove(entry); row.RemoveFromHierarchy(); }) { text = "Remove" });
            }
            void LoadDeck()
            {
                backend.Api("/api/hotkey-deck", null, (json, error) =>
                {
                    if (!alive() || deckCard.panel == null) return;
                    if (error != null) { deckStatus.text = error; return; }
                    try
                    {
                        var data = JObject.Parse(json); deckRows.Clear(); deckSlots.Clear();
                        deckPort.SetValueWithoutNotify((int?)data["port"] ?? 4455);
                        foreach (var slot in (data["slots"] as JArray ?? new JArray()).OfType<JObject>()) AddDeckRow(slot);
                        deckStatus.text = deckSlots.Count == 0 ? "No phone buttons yet." : deckSlots.Count + " phone button(s) saved.";
                        deckReady = true;
                    }
                    catch (Exception) { deckStatus.text = "The hotkey deck returned an unreadable response."; }
                });
            }
            var saveDeck = new Button { text = "Save OBS settings and phone deck" };
            deckCard.Add(saveDeck);
            Action resetObs = BuildObsControls(deckCard, backend, alive, sceneName =>
            {
                if (!deckReady) { deckStatus.text = "The phone deck is still loading."; return; }
                if (sceneName.Length > 200)
                {
                    deckStatus.text = "Scene names on the phone deck can be up to 200 characters.";
                    return;
                }
                AddDeckRow(new JObject { ["label"] = sceneName.Length <= 60 ? sceneName : sceneName.Substring(0, 60),
                    ["kind"] = "scene", ["target"] = sceneName });
            });
            deckCard.Add(new Label("Phone hotkey deck"));
            deckCard.Add(deckRows);
            deckCard.Add(deckStatus);
            deckCard.Add(new Button(() => { if (deckReady) AddDeckRow(); }) { text = "Add phone button" });
            saveDeck.clicked += () =>
            {
                if (!deckReady) { deckStatus.text = "The saved phone deck must load before you can edit it."; return; }
                var slots = new JArray();
                foreach (var entry in deckSlots)
                {
                    bool scene = entry.Kind.index == 1;
                    string label = (entry.Label.value ?? "").Trim();
                    string target = entry.Target.value ?? "";
                    if (!scene) target = target.Trim();
                    if (label.Length == 0 || string.IsNullOrWhiteSpace(target)) { deckStatus.text = "Every phone button needs a label and a target."; return; }
                    slots.Add(new JObject { ["id"] = entry.Id, ["label"] = label, ["kind"] = scene ? "scene" : "pose", ["target"] = target });
                }
                var payload = new JObject { ["port"] = deckPort.value, ["password"] = deckPassword.value ?? "", ["slots"] = slots };
                deckPassword.SetValueWithoutNotify("");
                saveDeck.SetEnabled(false);
                backend.Api("/api/hotkey-deck", payload.ToString(), (_, error) =>
                {
                    if (!alive() || deckCard.panel == null) return;
                    saveDeck.SetEnabled(true);
                    if (error != null) { deckStatus.text = error; return; }
                    resetObs();
                    deckStatus.text = "OBS settings and phone deck saved.";
                });
            };
            deckCard.RegisterCallback<DetachFromPanelEvent>(_ => deckPassword.SetValueWithoutNotify(""));
            LoadDeck();
        }

        private static Action BuildObsControls(VisualElement card, SakuraBackend backend, Func<bool> alive, Action<string> addToDeck)
        {
            const string route = "/api/unity/obs";
            var status = new Label { enableRichText = false };
            status.style.whiteSpace = WhiteSpace.Normal;
            var output = new Label { enableRichText = false };
            output.style.whiteSpace = WhiteSpace.Normal;
            var inputStatus = new Label { enableRichText = false };
            inputStatus.style.whiteSpace = WhiteSpace.Normal;
            var scene = new DropdownField("Program scene", new List<string>(), -1);
            var input = new DropdownField("OBS input", new List<string>(), -1);
            var refresh = new Button { text = "Refresh OBS" };
            var switchScene = new Button { text = "Switch program scene" };
            var addScene = new Button { text = "Add selected scene to phone deck" };
            var saveReplay = new Button { text = "Save replay clip" };
            var mute = new Button { text = "Mute input" };
            var unmute = new Button { text = "Unmute input" };

            card.Add(refresh);
            card.Add(status);
            card.Add(output);
            card.Add(scene);
            card.Add(switchScene);
            card.Add(addScene);
            card.Add(saveReplay);
            card.Add(input);
            card.Add(inputStatus);
            card.Add(mute);
            card.Add(unmute);

            string programScene = null;
            bool? inputMuted = null;
            bool busy = false, replayActive = false;
            int version = 0;

            void UpdateControls()
            {
                bool hasScene = scene.choices.Contains(scene.value);
                bool hasInput = input.choices.Contains(input.value);
                refresh.SetEnabled(!busy);
                scene.SetEnabled(!busy && scene.choices.Count > 0);
                switchScene.SetEnabled(!busy && hasScene && scene.value != programScene);
                addScene.SetEnabled(!busy && hasScene);
                saveReplay.SetEnabled(!busy && replayActive);
                input.SetEnabled(!busy && input.choices.Count > 0);
                mute.SetEnabled(!busy && hasInput && inputMuted == false);
                unmute.SetEnabled(!busy && hasInput && inputMuted == true);
            }

            void Reset()
            {
                version++;
                busy = replayActive = false;
                programScene = null;
                inputMuted = null;
                scene.choices = new List<string>();
                scene.SetValueWithoutNotify(null);
                input.choices = new List<string>();
                input.SetValueWithoutNotify(null);
                status.text = "Refresh OBS to use the saved connection.";
                output.text = inputStatus.text = "";
                UpdateControls();
            }

            void Call(JObject payload, Label message, string pending, Action<JObject> completed)
            {
                if (busy) return;
                int requestVersion = ++version;
                busy = true;
                message.text = pending;
                UpdateControls();
                backend.Api(route, payload?.ToString(), (json, error) =>
                {
                    if (!alive() || card.panel == null || version != requestVersion) return;
                    busy = false;
                    if (error != null) message.text = error;
                    else
                    {
                        try { completed(JObject.Parse(json)); }
                        catch (Exception) { message.text = "OBS returned an unreadable response."; }
                    }
                    UpdateControls();
                });
            }

            void ShowProgram()
            {
                status.text = scene.choices.Count == 0 ? "OBS has no scenes."
                    : "Current program scene: " + (programScene ?? "Unknown");
            }

            void ShowMute(JObject data)
            {
                inputMuted = data.Value<bool?>("input_muted");
                inputStatus.text = inputMuted.HasValue ? (inputMuted.Value ? "Muted in OBS" : "Unmuted in OBS")
                    : "OBS did not report mute state for this input.";
            }

            void ReadMute()
            {
                inputMuted = null;
                if (input.choices.Contains(input.value))
                    Call(new JObject { ["action"] = "read_mute", ["name"] = input.value }, inputStatus, "Checking input…", ShowMute);
            }

            void SetMute(bool muted)
            {
                inputMuted = null;
                Call(new JObject { ["action"] = "set_mute", ["name"] = input.value, ["muted"] = muted },
                    inputStatus, "Updating input…", ShowMute);
            }

            refresh.clicked += () =>
            {
                string previousInput = input.value;
                Reset();
                Call(null, status, "Checking OBS…", data =>
                {
                    programScene = data.Value<string>("program_scene");
                    scene.choices = data["scenes"].Values<string>().Distinct().ToList();
                    scene.SetValueWithoutNotify(scene.choices.Contains(programScene) ? programScene : scene.choices.FirstOrDefault());
                    ShowProgram();

                    bool? replay = data.Value<bool?>("replay_active");
                    replayActive = replay == true;
                    output.text = replayActive ? "Replay buffer active" : replay.HasValue
                        ? "Start the replay buffer in OBS to save clips." : "Replay buffer unavailable. Check OBS output settings.";

                    if (data["inputs"] is JArray inputs)
                    {
                        input.choices = inputs.Values<string>().Distinct().OrderBy(name => name).ToList();
                        if (input.choices.Contains(previousInput))
                        {
                            input.SetValueWithoutNotify(previousInput);
                            ReadMute();
                        }
                        else inputStatus.text = input.choices.Count == 0 ? "OBS has no inputs." : "Choose an input to check mute state.";
                    }
                    else inputStatus.text = "OBS inputs are unavailable.";
                });
            };
            scene.RegisterValueChangedCallback(_ => UpdateControls());
            input.RegisterValueChangedCallback(_ => ReadMute());
            switchScene.clicked += () => Call(new JObject { ["action"] = "switch_scene", ["name"] = scene.value },
                status, "Switching scenes…", data => { programScene = data.Value<string>("program_scene"); ShowProgram(); });
            addScene.clicked += () => addToDeck(scene.value);
            saveReplay.clicked += () => Call(new JObject { ["action"] = "save_replay" }, output,
                "Requesting replay save…", _ => output.text = "Replay save requested in OBS.");
            mute.clicked += () => SetMute(true);
            unmute.clicked += () => SetMute(false);
            Reset();
            return Reset;
        }
    }
}
