using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;

namespace Sakura.Unity
{
    public sealed class SakuraChatAction
    {
        public string Name { get; }
        public string Value { get; }
        private SakuraChatAction(string name, string value = "") { Name = name; Value = value; }

        private static readonly Dictionary<string, string> Panels = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["models"] = "Character", ["model library"] = "Character", ["character library"] = "Character",
            ["camera"] = "Camera", ["camera and tracking"] = "Camera", ["hand tracking"] = "Camera", ["face tracking"] = "Camera",
            ["voice"] = "Voice & speech", ["voice settings"] = "Voice & speech", ["voice and speech"] = "Voice & speech",
            ["model settings"] = "Model Settings", ["texture coloring"] = "Texture coloring", ["texture colouring"] = "Texture coloring",
            ["hair color"] = "Texture coloring", ["hair colour"] = "Texture coloring", ["texture remapping"] = "Texture remapping",
            ["expressions"] = "Expressions & hotkeys", ["expressions and hotkeys"] = "Expressions & hotkeys", ["lip sync"] = "Mouth", ["mouth"] = "Mouth", ["effects"] = "Effects",
            ["background"] = "Background", ["background and stage items"] = "Background", ["stage items"] = "Background",
            ["streaming"] = "Streaming & output", ["streaming and output"] = "Streaming & output", ["streaming and voice"] = "Streaming & output", ["obs"] = "Streaming & output",
            ["sakura mobile"] = "Sakura Mobile", ["phone pairing"] = "Sakura Mobile", ["mobile pairing"] = "Sakura Mobile",
            ["screen settings"] = "Screen & games", ["screen sharing"] = "Screen & games", ["screen and games"] = "Screen & games",
            ["memory and privacy"] = "Memory & privacy", ["privacy"] = "Memory & privacy", ["memory"] = "Memory & privacy",
            ["settings"] = "Settings", ["ai and llm"] = "AI & LLM", ["ai settings"] = "AI & LLM", ["theme"] = "Theme", ["appearance settings"] = "Theme",
            ["camera and audio"] = "Camera & Audio", ["assistant settings"] = "Assistant", ["model converter"] = "converter", ["vrm to pmx converter"] = "converter", ["pmx to vrm converter"] = "converter",
            ["plugins"] = "Plugins", ["collab"] = "Collab", ["agent mode"] = "agent-help", ["agent"] = "agent-help"
        };

        private static readonly Dictionary<string, string> Colors = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["pink"] = "#ffc0cb", ["red"] = "#ff0000", ["orange"] = "#ffa500", ["yellow"] = "#ffff00",
            ["green"] = "#008000", ["blue"] = "#0000ff", ["purple"] = "#800080", ["magenta"] = "#ff00ff",
            ["white"] = "#ffffff", ["black"] = "#000000", ["brown"] = "#a52a2a", ["blonde"] = "#ead28a",
            ["gray"] = "#808080", ["grey"] = "#808080", ["silver"] = "#c0c0c0", ["cyan"] = "#00ffff", ["teal"] = "#008080",
            ["light pink"] = "#ffb6c1", ["hot pink"] = "#ff69b4", ["lavender"] = "#e6e6fa", ["light blue"] = "#add8e6", ["dark blue"] = "#00008b"
        };

        public static bool TryColor(string value, out Color color)
        {
            color = default;
            if (value == null) return false;
            if (Colors.TryGetValue(value, out var hex)) value = hex;
            return Regex.IsMatch(value, @"\A#(?:[0-9a-f]{3}|[0-9a-f]{6})\z") && ColorUtility.TryParseHtmlString(value, out color);
        }

        public static SakuraChatAction Parse(string input)
        {
            if (string.IsNullOrWhiteSpace(input) || input.Length > 180 || input.IndexOfAny(new[] { '\r', '\n' }) >= 0) return null;
            string text = Regex.Replace(input.Trim().TrimEnd('.', '?', '!').ToLowerInvariant().Replace('’', '\''),
                @"\A(?:(?:hey sakura|sakura|please|can you|could you|would you)[\s,]+)+", "");
            if (Regex.IsMatch(text, @"\A(?:(?:hi|hello|hey)[\s,.!]+)?(?:what (?:can (?:you|sakura|this app) do|features (?:do you have|are available))|list your features)\z"))
                return new SakuraChatAction("app-overview");
            var match = Regex.Match(text, @"\A(?:open|show me|take me to|go to|where (?:is|are|can i find)) (?:the )?(.+?)(?: panel| tab)?\z");
            if (match.Success && Panels.TryGetValue(match.Groups[1].Value.Replace(" & ", " and "), out string panel)) return new SakuraChatAction(panel);
            if (Regex.IsMatch(text, @"\A(?:restore|reset) (?:the )?(?:original )?(?:my |the model's )?hair colou?r\z")) return new SakuraChatAction("restore-hair");
            match = Regex.Match(text, @"\A(?:change|make|set|dye|tint|colou?r) (?:the )?(?:(?:my|your|sakura's|avatar's|model's) )?hair(?: colou?r)? (?:to )?(#[a-f0-9]{3,6}|[a-z]+(?: [a-z]+){0,2})\z");
            if (match.Success && TryColor(match.Groups[1].Value, out _)) return new SakuraChatAction("hair", match.Groups[1].Value);
            if (Regex.IsMatch(text, @"\A(?:change|edit|adjust) (?:the )?(?:my |your )?(?:hair|eyes?|outfit|clothes|clothing|material|texture) colou?r(?: to (?:#[a-f0-9]{3,6}|[a-z]+(?: [a-z]+){0,2}))?\z")) return new SakuraChatAction("Texture coloring");
            match = Regex.Match(text, @"\A(?:set )?(?:(?:my|the|model|avatar) )*(?:zoom|size) (?:to )?(\d{1,4})\s*%\z");
            if (match.Success) return new SakuraChatAction("zoom", match.Groups[1].Value);
            if (Regex.IsMatch(text, @"\Areset (?:my |the )?(?:model |avatar )?framing\z")) return new SakuraChatAction("reset-framing");
            if (Regex.IsMatch(text, @"\A(?:zoom in|make (?:my|the) (?:avatar|model) (?:bigger|larger))\z")) return new SakuraChatAction("zoom-by", "10");
            if (Regex.IsMatch(text, @"\A(?:zoom out|make (?:my|the) (?:avatar|model) smaller)\z")) return new SakuraChatAction("zoom-by", "-10");
            if (Regex.IsMatch(text, @"\Awave(?: at me| hello)?\z")) return new SakuraChatAction("wave");
            match = Regex.Match(text, @"\A(?:apply|preview|show|play) (?:the )?expression [""']?([\p{L}\p{N}_-]+(?: [\p{L}\p{N}_-]+){0,3})[""']?\z");
            return match.Success ? new SakuraChatAction("expression", match.Groups[1].Value) : null;
        }

        public static bool IsHairMaterial(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            var material = Regex.Replace(name.Trim().ToLowerInvariant(), @"[\s_.-]+", "");
            return Regex.IsMatch(material, @"\A(?:(?:front|back|side|base|main|inner|outer)?hair(?:front|back|side|base|main|inner|outer|left|right|l|r)?|bangs?|fringe|ponytail|twintail|braid|前髪|後ろ髪|後髪|横髪|髪の毛|頭髪|髪|頭发|头发|前发|后发)(?:\d+)?\z");
        }

        public bool TryPrepareHairTint(SakuraAvatarViewport viewport, out string prompt, out Action apply)
        {
            prompt = null; apply = null;
            var pmx = viewport.Pmx;
            var tools = pmx == null ? SakuraModelTools.GetOrCreate(viewport.AvatarRoot, viewport.LoadedModelPath) : null;
            var names = pmx != null ? pmx.Definition.materials.Select(material => material.name).ToArray() : tools.Parts.Select(part => part.Name).ToArray();
            var hair = Enumerable.Range(0, names.Length).Where(index =>
            {
                string label = names[index];
                int separator = label?.LastIndexOf(" · ", StringComparison.Ordinal) ?? -1;
                return IsHairMaterial(separator < 0 ? label : label.Substring(separator + 3));
            }).ToArray();
            bool restore = Name == "restore-hair";
            if (hair.Length == 0 || (!TryColor(Value, out var color) && !restore)) return false;
            string parts = hair.Length == 1 ? "the material “" + names[hair[0]] + "”" : $"{hair.Length} hair materials";
            prompt = restore ? "Restore the original tint on " + parts + "?" : "Tint " + parts + " " + Value + "?";
            apply = () =>
            {
                if (pmx != null) pmx.SetColors(hair, restore ? (Color?)null : color, restore ? 0 : 1);
                else tools.SetColors(hair, restore ? Color.white : color, restore ? 0 : 1);
            };
            return true;
        }
    }
}
