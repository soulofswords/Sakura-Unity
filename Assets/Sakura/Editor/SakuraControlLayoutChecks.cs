using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Sakura.Unity.Editor
{
    public sealed class SakuraControlLayoutChecks : EditorWindow
    {
        static SakuraControlLayoutChecks window;
        static double readyAt;
        static int widthIndex;
        static readonly List<string> failures = new List<string>();
        static readonly int[] widths = { 410, 300 };
        static string Receipt => Environment.GetEnvironmentVariable("SAKURA_LAYOUT_RECEIPT") ?? @"G:\AI assistant sakura\Unity-Verification\ui-parity-2026-11-16\control-layout.txt";

        public static void RunBatch()
        {
            failures.Clear(); widthIndex = 0;
            window = CreateInstance<SakuraControlLayoutChecks>();
            window.position = new Rect(0, 0, 500, 900);
            window.Show();
            Build();
            EditorApplication.update += Tick;
        }

        static void Build()
        {
            var root = window.rootVisualElement; root.Clear();
            root.styleSheets.Add(Resources.Load<StyleSheet>("Sakura/Studio"));
            root.AddToClassList("studio");
            var panel = new VisualElement(); panel.AddToClassList("panel"); root.Add(panel);
            panel.style.position = Position.Relative; panel.style.left = 0; panel.style.right = StyleKeyword.Auto;
            panel.style.top = 0; panel.style.bottom = StyleKeyword.Auto;
            panel.style.width = widths[widthIndex]; panel.style.height = 800; panel.style.paddingLeft = 16; panel.style.paddingRight = 16;
            panel.Add(new Toggle { name = "text-toggle", text = "Keep my settings when reinstalling", value = true });
            panel.Add(new Toggle("Spoken stop / wait during playback · use headphones") { name = "label-toggle" });
            panel.Add(new SakuraSlider("Color strength", 0, 100) { name = "number-slider", value = 50, showInputField = true });
            panel.Add(new SakuraSliderInt("Send rate", 1, 60) { name = "rate-slider", value = 30, showInputField = true });
            panel.Add(new SakuraSlider("RVC index strength  75%", 0, 1) { name = "voice-slider", value = .75f });
            var size = new VisualElement(); size.AddToClassList("size-row"); panel.Add(size);
            var label = new Label("Size"); label.AddToClassList("size-label"); size.Add(label);
            size.Add(new SakuraSlider(40, 180) { name = "size-slider", value = 169 });
            var percent = new Label("169%"); percent.AddToClassList("size-value"); size.Add(percent);
            var fold = new Foldout { text = "Voice adjustment", value = true }; panel.Add(fold);
            fold.Add(new Label("Expanded content"));
            var modelTabs = new VisualElement(); modelTabs.AddToClassList("model-tabs"); panel.Add(modelTabs);
            foreach (var title in new[] { "Texture remapping", "Texture coloring", "Expressions & hotkeys", "Bones", "Mouth", "Parameters", "Effects", "Motion" })
            {
                var button = new Button { text = title }; button.AddToClassList("model-tab"); modelTabs.Add(button);
            }
            var settingsTabs = new VisualElement(); settingsTabs.AddToClassList("settings-tabs"); panel.Add(settingsTabs);
            foreach (var title in new[] { "Voice", "General", "Models", "Theme", "AI & LLM", "Camera & Audio", "Assistant" })
            {
                var button = new Button(); button.AddToClassList("settings-tab"); button.Add(new Label(title)); settingsTabs.Add(button);
            }
            var catalog = new ScrollView(ScrollViewMode.Horizontal) { name = "catalog-scroll" };
            catalog.AddToClassList("catalog-strip");
            var tiles = new VisualElement(); tiles.AddToClassList("picker-grid"); catalog.Add(tiles);
            for (int i = 0; i < 8; i++)
            {
                var tile = new Button { text = "Character " + (i + 1) }; tile.AddToClassList("picker-item"); tiles.Add(tile);
            }
            panel.Add(catalog);
            var voiceBar = new VisualElement(); voiceBar.AddToClassList("voice-bar"); panel.Add(voiceBar);
            var voiceFill = new VisualElement(); voiceFill.AddToClassList("voice-bar-fill"); voiceBar.Add(voiceFill);
            readyAt = EditorApplication.timeSinceStartup + 2;
        }

        static void Tick()
        {
            window.Repaint();
            if (EditorApplication.timeSinceStartup < readyAt) return;
            try
            {
                var root = window.rootVisualElement;
                var toggle = root.Q<Toggle>("text-toggle");
                var text = toggle.Q(className: "unity-toggle__text");
                Require(text != null && text.worldBound.width > 180 && toggle.worldBound.height < 65,
                    "Text-bearing checkbox collapsed: " + text?.worldBound + "; toggle=" + toggle.worldBound);
                var labelled = root.Q<Toggle>("label-toggle");
                Require(labelled.labelElement.worldBound.width > 180 && labelled.worldBound.height < 80,
                    "Constructor-label checkbox collapsed: " + labelled.labelElement.worldBound);
                foreach (var name in new[] { "number-slider", "size-slider", "rate-slider", "voice-slider" })
                {
                    var slider = root.Q(name);
                    var tracker = slider.Q(className: "unity-base-slider__tracker");
                    var thumb = slider.Q(className: "sakura-slider-thumb");
                    Require(tracker != null && tracker.worldBound.width >= 120,
                        name + " track is too short: " + tracker?.worldBound);
                    Require(thumb != null && Mathf.Abs(thumb.worldBound.center.y - tracker.worldBound.center.y) <= 1,
                        name + " thumb is off track: " + thumb?.worldBound + "; track=" + tracker?.worldBound);
                    Require(tracker.worldBound.height >= 4 && tracker.worldBound.height <= 8,
                        name + " track is distorted: " + tracker.worldBound);
                    RequireFlatTrack(tracker, name + " track");
                    RequireFlatTrack(slider.Q(className: "sakura-slider-fill"), name + " fill");
                    Require(Mathf.Abs(thumb.worldBound.center.x - slider.Q(className: "sakura-slider-fill").worldBound.xMax) <= 1,
                        name + " thumb does not meet the fill.");
                    if (name == "size-slider")
                    {
                        var fill = slider.Q(className: "sakura-slider-fill");
                        Require(Mathf.Abs(root.Q(className: "size-label").worldBound.center.y - tracker.worldBound.center.y) <= 2,
                            "Size label and track are misaligned " + root.Q(className: "size-label").worldBound + " vs " + tracker.worldBound);
                        ((SakuraSlider)slider).SetValueWithoutNotify(110);
                        Require(Mathf.Abs(fill.style.width.value.value - 50f) < .01f, "Size fill does not follow programmatic zoom.");
                    }
                }
                var rate = root.Q<SakuraSliderInt>("rate-slider");
                var entry = rate.Q(className: "unity-base-slider__text-field");
                Require(entry != null && entry.worldBound.height <= 32 && entry.worldBound.width >= 48,
                    "VMC number field has incorrect dimensions: " + entry?.worldBound);
                rate.SetValueWithoutNotify(60);
                Require(Mathf.Abs(rate.Q(className: "sakura-slider-fill").style.width.value.value - 100) < .01f,
                    "VMC send rate did not fill at maximum.");
                var catalog = root.Q<ScrollView>("catalog-scroll");
                var scrollbar = catalog.horizontalScroller;
                Require(scrollbar.highValue > 0, "Character strip should scroll horizontally.");
                var catalogTrack = scrollbar.Q(className: "unity-base-slider__tracker");
                var catalogThumb = scrollbar.Q(className: "unity-base-slider__dragger");
                RequireFlatTrack(catalogTrack, "Character strip scrollbar track");
                RequireFlatTrack(catalogThumb, "Character strip scrollbar thumb");
                Require(Mathf.Abs(catalogTrack.worldBound.center.y - catalogThumb.worldBound.center.y) <= 1,
                    "Character strip scrollbar thumb is off the track: " + catalogThumb.worldBound + "; track=" + catalogTrack.worldBound);
                Require(catalogThumb.worldBound.yMin >= scrollbar.worldBound.yMin - 1 &&
                    catalogThumb.worldBound.yMax <= scrollbar.worldBound.yMax + 1,
                    "Character strip scrollbar thumb extends outside the scroll area.");
                scrollbar.value = scrollbar.highValue;
                Require(Mathf.Abs(catalog.scrollOffset.x - scrollbar.highValue) <= 1, "Character strip scroll did not move to the last tile.");
                RequireFlatTrack(root.Q(className: "voice-bar"), "Voice setup progress track");
                RequireFlatTrack(root.Q(className: "voice-bar-fill"), "Voice setup progress fill");
                var numeric = root.Q<SakuraSlider>("number-slider").Q<TextField>();
                Require(numeric != null && numeric.worldBound.width >= 48 && numeric.worldBound.xMax <= widths[widthIndex],
                    "Slider numeric entry is clipped: " + numeric?.worldBound);
                var fold = root.Q<Foldout>();
                Require(fold.Q(className: "unity-foldout__text").worldBound.width > 120,
                    "Foldout label collapsed");
                foreach (var name in new[] { "model-tabs", "settings-tabs" })
                {
                    var strip = root.Q(className: name);
                    var buttons = strip.Children().ToArray();
                    Require(buttons.Last().worldBound.yMin > buttons.First().worldBound.yMin, name + " did not wrap.");
                    Require(buttons.All(button => button.worldBound.xMax <= strip.worldBound.xMax + 1 && button.worldBound.width >= 78),
                        name + " contains a clipped or cramped tab.");
                }
            }
            catch (Exception error) { failures.Add("width=" + widths[widthIndex] + ": " + error); }
            if (++widthIndex < widths.Length) { Build(); return; }
            EditorApplication.update -= Tick;
            Directory.CreateDirectory(Path.GetDirectoryName(Receipt));
            File.WriteAllText(Receipt, failures.Count == 0 ? "PASS: checkbox, foldout, slider, tab and scrollbar layout at 410px and 300px" : string.Join("\n", failures));
            Debug.Log(File.ReadAllText(Receipt));
            window.Close();
            EditorApplication.Exit(failures.Count == 0 ? 0 : 1);
        }

        static void RequireFlatTrack(VisualElement element, string name)
        {
            Require(element != null && element.worldBound.height > 0 &&
                element.resolvedStyle.borderTopLeftRadius <= element.worldBound.height / 2 + .01f,
                name + " has oversized rounded ends.");
        }

        static void Require(bool condition, string message) { if (!condition) failures.Add("width=" + widths[widthIndex] + ": " + message); }
    }
}
