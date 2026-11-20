using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace Sakura.Unity
{
    public sealed class SakuraScenePresets : MonoBehaviour
    {
        private bool applying;
        private const string SceneFile = "scene.json";
        private string Folder => Path.Combine(SakuraInstances.IsSecondary ? SakuraInstances.SessionProfile : Application.persistentDataPath, "scene-presets");

        public void BuildPanel(SakuraBackend backend, SakuraAvatarViewport viewport, SakuraBackdrop backdrop, SakuraStageItems items, VisualElement parent)
        {
            var panel = new VisualElement(); panel.AddToClassList("card"); parent.Add(panel);
            var title = new Label("Scene presets"); title.AddToClassList("card-title"); panel.Add(title);
            var name = new TextField("Scene name") { maxLength = 64 }; panel.Add(name);
            var list = new VisualElement(); panel.Add(list);
            var status = new Label(); status.style.whiteSpace = WhiteSpace.Normal;
            var save = new Button { text = "Save current scene" }; panel.Add(save);
            save.clicked += Save;
            panel.Add(status);
            Refresh();

            IEnumerable<(string folder, JObject scene)> Scenes()
            {
                if (!Directory.Exists(Folder)) yield break;
                foreach (string directory in Directory.EnumerateDirectories(Folder))
                {
                    if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out _) ||
                        (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) continue;
                    var file = new FileInfo(Path.Combine(directory, SceneFile));
                    if (!file.Exists || file.Length > 16 * 1024) continue;
                    JObject scene;
                    try { scene = JObject.Parse(File.ReadAllText(file.FullName)); }
                    catch (Exception error) when (error is IOException || error is Newtonsoft.Json.JsonException) { continue; }
                    if (scene["name"]?.Type == JTokenType.String && scene["model"]?.Type == JTokenType.String)
                        yield return (directory, scene);
                }
            }

            void Refresh()
            {
                list.Clear(); save.SetEnabled(!applying);
                try
                {
                    foreach (var entry in Scenes().OrderBy(entry => (string)entry.scene["name"], StringComparer.OrdinalIgnoreCase))
                    {
                        var button = new Button(() => Apply(entry.folder, entry.scene)) { text = "Load " + (string)entry.scene["name"] };
                        button.SetEnabled(!applying); list.Add(button);
                    }
                }
                catch (Exception error) { status.text = "Scenes unavailable. " + error.Message; }
            }

            void Save()
            {
                if (applying) return;
                try
                {
                    string label = name.value.Trim();
                    if (label.Length == 0) throw new ArgumentException("Enter a scene name.");
                    if (!viewport.HasAvatar || viewport.Loading) throw new InvalidOperationException("Load a character before saving a scene.");
                    var existing = Scenes().ToArray();
                    if (existing.Any(entry => string.Equals((string)entry.scene["name"], label, StringComparison.OrdinalIgnoreCase)))
                        throw new ArgumentException("That scene name is already in use.");
                    if (existing.Length >= 24) throw new InvalidOperationException("This profile already has 24 saved scenes.");
                    string folder = Path.Combine(Folder, Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(folder);
                    items.SaveScene(folder);
                    string movie = backdrop.SaveScene(folder);
                    var scene = new JObject
                    {
                        ["name"] = label, ["model"] = viewport.LoadedModelPath, ["framing"] = viewport.PluginPosition(),
                        ["colour"] = "#" + ColorUtility.ToHtmlStringRGB(backdrop.Colour), ["solid"] = backdrop.SolidOutput,
                        ["video"] = movie, ["itemsHidden"] = items.Hidden
                    };
                    SakuraStageItems.AtomicWrite(Path.Combine(folder, SceneFile), System.Text.Encoding.UTF8.GetBytes(scene.ToString()));
                    name.value = ""; status.text = "Scene saved."; Refresh();
                }
                catch (Exception error) { status.text = "Scene could not be saved. " + error.Message; }
            }

            async void Apply(string folder, JObject scene)
            {
                if (applying || viewport.Loading) return;
                applying = true; Refresh(); status.text = "Loading scene…";
                try
                {
                    string model = (string)scene["model"];
                    if (!File.Exists(SakuraAvatarViewport.ResolveCharacterPath(backend.SourceFolder, model)))
                        throw new FileNotFoundException("The scene character is no longer in the model library.");
                    if (scene["framing"] is not JObject framing || !ColorUtility.TryParseHtmlString((string)scene["colour"], out var colour))
                        throw new InvalidDataException("Scene framing or colour is invalid.");
                    string movie = (string)scene["video"];
                    if (!string.IsNullOrEmpty(movie) && !File.Exists(movie)) throw new FileNotFoundException("The scene video has moved.");
                    if (viewport.LoadedModelPath != model) await viewport.LoadModel(backend.SourceFolder, model);
                    if (this == null) return;
                    if (viewport.LoadedModelPath != model) throw new InvalidOperationException(viewport.LastImportError ?? "The scene character could not load.");
                    viewport.PluginMove(framing);
                    await items.ApplyScene(folder);
                    if (this == null) return;
                    items.SetHidden(scene.Value<bool>("itemsHidden"));
                    backdrop.ApplyScene(folder, colour, scene.Value<bool>("solid"), movie);
                    status.text = "Scene loaded.";
                }
                catch (Exception error) { status.text = "Scene could not be fully loaded. " + error.Message; }
                finally { applying = false; if (this != null) Refresh(); }
            }
        }
    }
}
