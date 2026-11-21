using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Sakura.Unity
{
    /// <summary>
    /// Small JSON-backed string table for the native UI. English is always the
    /// fallback, so a missing translation can never leave an empty control.
    /// </summary>
    public static class SakuraLocalization
    {
        public const string English = "en";
        public static readonly string[] SupportedLanguages = { "en", "ja", "hi" };

        public static event Action<string> LanguageChanged;
        public static string Language { get; private set; } = English;

        private static readonly Dictionary<string, Dictionary<string, string>> Tables =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

        public static string L(string key, string fallback = null)
        {
            if (string.IsNullOrEmpty(key)) return fallback ?? string.Empty;
            if (TryValue(Language, key, out string value)) return value;
            if (TryValue(English, key, out value)) return value;
            return fallback ?? key;
        }

        public static void SetLanguage(string language)
        {
            string next = Normalize(language);
            if (next == Language && Tables.ContainsKey(next)) return;
            Language = next;
            Load(next);
            Load(English);
            LanguageChanged?.Invoke(next);
        }

        public static void SetLanguageFromVoiceLanguage(string voiceLanguage) =>
            SetLanguage(LanguageForVoiceLanguage(voiceLanguage));

        public static string LanguageForVoiceLanguage(string voiceLanguage)
        {
            string value = (voiceLanguage ?? string.Empty).Trim().ToLowerInvariant();
            if (value == "ja" || value.StartsWith("ja-", StringComparison.Ordinal) ||
                value == "japanese" || value == "日本語") return "ja";
            if (value == "hi" || value.StartsWith("hi-", StringComparison.Ordinal) ||
                value == "hindi" || value == "hinglish" || value == "हिन्दी") return "hi";
            return English;
        }

        public static string LanguageLabel(string language)
        {
            switch (Normalize(language))
            {
                case "ja": return L("language.japanese", "日本語");
                case "hi": return L("language.hindi", "हिन्दी");
                default: return L("language.english", "English");
            }
        }

        public static IReadOnlyDictionary<string, string> Table(string language) => Load(Normalize(language));

        private static string Normalize(string language)
        {
            string value = (language ?? string.Empty).Trim().ToLowerInvariant();
            if (value == "ja" || value.StartsWith("ja-", StringComparison.Ordinal) || value == "japanese") return "ja";
            if (value == "hi" || value.StartsWith("hi-", StringComparison.Ordinal) ||
                value == "hindi" || value == "hinglish") return "hi";
            return English;
        }

        private static bool TryValue(string language, string key, out string value)
        {
            value = null;
            return Load(language).TryGetValue(key, out value) && !string.IsNullOrEmpty(value);
        }

        private static Dictionary<string, string> Load(string language)
        {
            string code = Normalize(language);
            if (Tables.TryGetValue(code, out var cached)) return cached;
            var table = new Dictionary<string, string>(StringComparer.Ordinal);
            var asset = Resources.Load<TextAsset>("Localization/" + code);
            if (asset == null)
            {
                Debug.LogWarning("Sakura localization table is missing: Resources/Localization/" + code + ".json");
            }
            else
            {
                try
                {
                    var json = JObject.Parse(asset.text);
                    foreach (var property in json.Properties())
                    {
                        if (property.Value.Type == JTokenType.String && !string.IsNullOrWhiteSpace((string)property.Value))
                            table[property.Name] = (string)property.Value;
                    }
                }
                catch (Exception error)
                {
                    Debug.LogWarning("Sakura localization table could not be parsed: " + code + " · " + error.Message);
                    table.Clear();
                }
            }
            Tables[code] = table;
            return table;
        }
    }
}
