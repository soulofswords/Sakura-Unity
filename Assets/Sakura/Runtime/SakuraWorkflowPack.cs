using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Sakura.Unity
{
    public static class SakuraWorkflowPack
    {
        public const int TextLimit = 1024 * 1024;
        private const int WorkflowLimit = 50;
        private const string NamePattern = @"\A[a-z0-9][a-z0-9-]{0,59}\z";

        public static string Export(IEnumerable<JObject> workflows)
        {
            var pack = new JObject
            {
                ["version"] = 1,
                ["workflows"] = Validate(workflows)
            };
            string text = pack.ToString(Formatting.Indented);
            if (text.Length > TextLimit) throw new ArgumentException("Choose fewer workflows for this pack.");
            return text;
        }

        public static JArray Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length > TextLimit)
                throw new ArgumentException("Paste a Sakura workflow pack of up to 1 million characters.");
            using var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None, MaxDepth = 12 };
            var pack = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (reader.Read() || pack["version"]?.Type != JTokenType.Integer || pack["version"].ToString() != "1" || pack["workflows"] is not JArray workflows)
                throw new ArgumentException("This is not a supported Sakura workflow pack.");
            return Validate(workflows.Select(item => item as JObject));
        }

        private static JArray Validate(IEnumerable<JObject> workflows)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            var result = new JArray();
            foreach (var item in workflows)
            {
                string name = item?["name"]?.Type == JTokenType.String ? (string)item["name"] : "";
                if (names.Count >= WorkflowLimit || !Regex.IsMatch(name, NamePattern) || !names.Add(name))
                    throw new ArgumentException("Use up to 50 workflows with unique names of lowercase letters, numbers and hyphens.");
                string procedure = item["instructions"]?.Type == JTokenType.String ? ((string)item["instructions"]).Trim() : "";
                int length = procedure.Length - procedure.Count(char.IsLowSurrogate);
                if (length < 10 || length > 4000)
                    throw new ArgumentException(name + " needs a procedure of 10 to 4,000 characters.");
                var clean = new JObject { ["name"] = name, ["instructions"] = procedure };
                if (item["description"] is JToken description)
                {
                    if (description.Type != JTokenType.String || ((string)description).Length - ((string)description).Count(char.IsLowSurrogate) > 600)
                        throw new ArgumentException(name + " needs a description of up to 600 characters.");
                    clean["description"] = description;
                }
                foreach (string field in new[] { "required_tools", "dependencies" })
                {
                    if (item[field] == null) continue;
                    if (item[field] is not JArray values || values.Count > 30 || values.Any(value => value.Type != JTokenType.String ||
                            !Regex.IsMatch((string)value, field == "dependencies" ? NamePattern : @"\A[A-Za-z0-9_.:-]{1,120}\z")))
                        throw new ArgumentException(name + " has an invalid " + field.Replace('_', ' ') + " list.");
                    clean[field] = values;
                }
                result.Add(clean);
            }
            if (result.Count == 0) throw new ArgumentException("Choose at least one workflow for the pack.");
            return result;
        }

        public static string Markdown(JObject workflow)
        {
            string header = "---\nname: " + (string)workflow["name"] + "\n";
            if (workflow["description"] is JToken description)
                header += "description: " + Regex.Replace((string)description, @"[\s\u001c-\u001e]+", " ").Trim() + "\n";
            foreach (string field in new[] { "required_tools", "dependencies" })
                if (workflow[field] is JArray values) header += field + ": " + values.ToString(Formatting.None) + "\n";
            return header + "---\n" + (string)workflow["instructions"];
        }
    }
}
