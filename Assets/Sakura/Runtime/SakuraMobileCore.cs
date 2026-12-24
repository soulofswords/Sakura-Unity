using Newtonsoft.Json.Linq;
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using UnityEngine;

namespace Sakura.Unity
{
    public static class SakuraMobileCore
    {
        public static JObject PhoneFacePacket(Vector3 angles, Vector4? expression)
        {
            var matrix = Matrix4x4.Rotate(Quaternion.Euler(angles));
            // Encode the inverse of the desktop MediaPipe-to-Unity basis mapping.
            matrix.m20 = -matrix.m20;
            matrix.m02 = -matrix.m02;
            matrix.m12 = -matrix.m12;
            matrix.m21 = -matrix.m21;
            var values = new JArray();
            for (int columnMajor = 0; columnMajor < 16; columnMajor++) values.Add(matrix[columnMajor]);
            var shapes = new JArray();
            if (expression.HasValue)
            {
                string[] names = { "eyeBlinkLeft", "eyeBlinkRight", "jawOpen", "mouthSmileLeft", "mouthSmileRight" };
                for (int index = 0; index < names.Length; index++)
                    shapes.Add(new JObject { ["categoryName"] = names[index], ["score"] = Mathf.Clamp01(expression.Value[Math.Min(index, 3)]) });
            }
            return new JObject { ["face"] = new JObject { ["matrix"] = values, ["blendshapes"] = shapes },
                ["handTrackingEnabled"] = false, ["headPoseFiltered"] = false };
        }

        public static Vector4 SafeAreaInsets(Rect area, Vector2Int screen)
        {
            if (screen.x <= 0 || screen.y <= 0 || area.width <= 0 || area.height <= 0) return Vector4.zero;
            return new Vector4(Mathf.Clamp01(area.xMin / screen.x), Mathf.Clamp01(1 - area.yMax / screen.y),
                Mathf.Clamp01(1 - area.xMax / screen.x), Mathf.Clamp01(area.yMin / screen.y));
        }
        public const long MaxPackageBytes = 512L * 1024 * 1024;
        private const long MaxPackageErrorBytes = 64 * 1024;

        public const string AppGuide =
            "Sakura Mobile has three modes. Use on this phone runs Companion chat with a configured cloud provider. " +
            "Open Settings, select the provider, enter its key, tap Find models, pick a model and Save settings. " +
            "VTuber mode is for avatar expressions and face tracking. Tracking depends on the phone, camera permissions and compatible hardware. " +
            "Connect to PC pairs with Sakura Companion or VTuber on Windows or macOS. Use the address and fingerprint shown in the desktop Sakura Mobile panel. " +
            "Paired Companion has desktop chat and audio. Paired VTuber has expression controls. " +
            "In the on-phone modes, Settings → Characters offers Sakura cloud models, Import model from phone and Request model from PC. Model formats are PMX, VRM and Live2D. " +
            "Use Settings → Speak replies for voice, Dictate or Mic for voice input, and Stop speaking to stop audio. Android also has Settings → Open an installed app. " +
            "Local Companion chat can offer a confirmed tint for recognized hair materials. For interactive Texture coloring, Texture remapping and Bones use the desktop Model Settings panel, called Expressions & hotkeys in standalone VTuber.";

        public static bool ExceedsPackageDownloadLimit(ulong received, long expected, long status)
        {
            long limit = Math.Clamp(expected, 0, MaxPackageBytes);
            if (status >= 300) limit = Math.Min(limit, MaxPackageErrorBytes);
            return received > (ulong)limit;
        }

        public static string CompanionPrompt(string name, string mode, string language, string model)
        {
            var template = UnityEngine.Resources.Load<UnityEngine.TextAsset>("Sakura/Prompts/MobileCompanion.v1");
            if (template == null || string.IsNullOrWhiteSpace(template.text)) return null;
            try { return string.Format(System.Globalization.CultureInfo.InvariantCulture, template.text.Trim(), name, mode, language, model) + "\n\n" + AppGuide; }
            catch (FormatException) { return null; }
        }

        public static string AppHelp(string text, bool paired)
        {
            text = text.Trim();
            if (!Regex.IsMatch(text, @"\A(?:how|where|what|can (?:you|sakura))\b", RegexOptions.IgnoreCase)) return null;
            if (Regex.IsMatch(text, @"\Awhat (?:can (?:you|sakura|this app) do|features)", RegexOptions.IgnoreCase))
                return "Use on this phone offers Companion chat and voice. VTuber has model expressions and face tracking. Connect to PC offers Companion chat and audio, or VTuber expressions. Ask how to use a feature for its controls.";
            if (Regex.IsMatch(text, @"\b(bones?|rig repair|texture remapping|lip sync|hair colou?r)\b", RegexOptions.IgnoreCase))
                return "Open Model Settings on desktop, or Expressions & hotkeys in standalone VTuber. Use Bones for PMX/VRM rigs, Parameters for Live2D, Texture remapping for replacement images, Texture coloring for tints, and Mouth for lip sync.";
            if (Regex.IsMatch(text, @"\b(pair|pairing|connect to (?:(?:my|the) )?(?:pc|desktop)|fingerprint)\b", RegexOptions.IgnoreCase))
                return "On desktop open Sakura Mobile and copy the pairing details. On your phone choose Modes → Connect to PC, enter the address, fingerprint and code, then tap Connect.";
            if (Regex.IsMatch(text, @"\b(cloud models?|import|upload|pmx|vrm|live2d)\b", RegexOptions.IgnoreCase))
                return "In Use on this phone or VTuber, open Settings → Characters. Choose Import model from phone, Sakura cloud models, or Request model from PC. Pair your desktop first for PC imports.";
            if (!paired && Regex.IsMatch(text, @"\b(api key|gemini|provider|find models)\b", RegexOptions.IgnoreCase))
                return "In Use on this phone, open Settings and select your AI provider. Enter the API key, tap Find models, select a result and tap Save settings.";
            if (Regex.IsMatch(text, @"\b(camera|face tracking|expressions?|true.?depth|arkit)\b", RegexOptions.IgnoreCase))
                return "Choose Modes → VTuber for local face tracking and expressions. Import or select a character in Settings and grant camera access when asked. For desktop expressions, pair with the VTuber edition using Connect to PC.";
            if (Regex.IsMatch(text, @"\b(mic|microphone|dictate|speak replies|voice input)\b", RegexOptions.IgnoreCase))
                return "Tap Mic or Dictate for voice input. In Use on this phone you can turn Speak replies on in Settings. Tap Stop speaking to end playback.";
            if (Regex.IsMatch(text, @"\b(screen sharing|share (?:my|the) screen|see (?:my|the) screen)\b", RegexOptions.IgnoreCase))
                return "Desktop screen sharing is managed in Sakura Companion on the computer. Open Screen settings above desktop chat and turn on Share my desktop with Sakura. The phone does not send its display through that control.";
            return null;
        }

        public static bool MatchesCloudModel(string name, string format, string query)
        {
            if (string.IsNullOrWhiteSpace(query)) return true;
            string searchable = name + " " + format;
            return Regex.Split(query.Trim(), @"\s+")
                .All(term => searchable.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        public static string CloudPackageHttpError(long status)
        {
            if (status == 401 || status == 403) return "The cloud library refused the download. Refresh the library and try again.";
            if (status == 404) return "This package could not be found. Reopen the library to refresh the catalogue.";
            if (status == 429) return "The cloud library is busy. Wait a moment and try again.";
            if (status >= 500) return "The Sakura cloud library is temporarily unavailable. Try again shortly.";
            return status >= 300 ? "The cloud download was refused (HTTP " + status + ")." : null;
        }

        public static string PackageHash(string path)
        {
            using var stream = File.OpenRead(path);
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        public static string SpeechText(string text)
        {
            text = Regex.Replace(text ?? "", @"\[([^\]]+)\]\(https?://[^\s)]+\)", "$1");
            text = Regex.Replace(text, @"https?://\S+|\[(?:QUIET|HAPPY|SAD|ANGRY|EXCITED)\]", "", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"[\p{Cs}\p{So}\p{Sk}→←↑↓*#`_]", "");
            return Regex.Replace(text, @"\s+", " ").Trim();
        }

        public static string FriendlyError(long status, string body)
        {
            if (status == 429) return "Your provider quota or rate limit has been reached. Please check your API account.";
            if (status == 401 || status == 403) return "Your API key was rejected. Check the key and its permissions in Settings.";
            if (status >= 500) return "The AI provider is temporarily unavailable. Please retry shortly.";
            return status == 0 ? "Could not reach the AI provider. Check your internet connection." : "The AI request failed (HTTP " + status + "). Check the selected model in Settings.";
        }

        public static CharacterEntry[] FindModels(string root)
        {
            string models = Path.Combine(root,"models","mobile-imports");
            if (!Directory.Exists(models)) return Array.Empty<CharacterEntry>();
            return Directory.EnumerateFiles(models, "*", SearchOption.AllDirectories).Select(path =>
            {
                string format = ModelFormat(path, out string extension);
                return format == null ? null : new CharacterEntry
                {
                    name = Path.GetFileName(path).Substring(0, Path.GetFileName(path).Length - extension.Length),
                    path = path.Substring(Path.Combine(root, "models").Length + 1).Replace('\\', '/'),
                    format = format
                };
            }).Where(item => item != null).ToArray();
        }

        private static string ModelFormat(string path, out string extension)
        {
            extension = ".model3.json";
            if (path.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) return "Live2D";
            extension = Path.GetExtension(path);
            if (extension.Equals(".vrm", StringComparison.OrdinalIgnoreCase)) return "VRM";
            if (extension.Equals(".pmx", StringComparison.OrdinalIgnoreCase)) return "PMX";
            return null;
        }

        public static string ImportModel(string source, string root)
        {
            if (new FileInfo(source).Length > MaxPackageBytes) throw new InvalidDataException("Model package exceeds 512 MB.");
            string extension = Path.GetExtension(source).ToLowerInvariant();
            if (extension != ".vrm" && extension != ".pmx" && extension != ".zip")
                throw new InvalidDataException("Choose a VRM or PMX file, or a ZIP with the model and its textures.");
            string digest = PackageHash(source).Substring(0, 16);
            string models = Path.Combine(root,"models","mobile-imports"); Directory.CreateDirectory(models);
            string existing = Directory.EnumerateDirectories(models).FirstOrDefault(path => path.EndsWith("-" + digest,StringComparison.Ordinal));
            if (existing != null)
            {
                var saved = FindModels(root).FirstOrDefault(item => item.path.StartsWith("mobile-imports/" + Path.GetFileName(existing) + "/",StringComparison.Ordinal));
                if (saved != null) return saved.path;
                throw new InvalidDataException("An incomplete import already exists. Remove that import before retrying.");
            }
            string name = Regex.Replace(Path.GetFileNameWithoutExtension(source),@"[^\p{L}\p{N} ._-]","_").Trim();
            if (name.Length == 0) name = "Character";
            if (name.Length > 64) name = name.Substring(0,64);
            string destination = Path.Combine(models,name + "-" + digest);
            string staging = Path.Combine(root,"import-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(staging);
            try
            {
                if (extension != ".zip") File.Copy(source,Path.Combine(staging,name + extension));
                else
                {
                    using var zip = ZipFile.OpenRead(source);
                    if (zip.Entries.Count > 20000) throw new InvalidDataException("Model package contains too many files.");
                    long total = 0;
                    foreach (var entry in zip.Entries)
                    {
                        string relative = entry.FullName.Replace('\\','/');
                        if (relative.StartsWith("/") || relative.Contains(":") || relative.Split('/').Contains("..") || ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                            throw new InvalidDataException("Model package contains an unsafe file path.");
                        if ((total += entry.Length) > 1024L * 1024 * 1024 || entry.Length > 128L * 1024 * 1024)
                            throw new InvalidDataException("Expanded model package exceeds its import limit.");
                        string target = SakuraModelImport.ResolveFile(staging,relative);
                        if (relative.EndsWith("/")) { Directory.CreateDirectory(target); continue; }
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        using var input = entry.Open();
                        using var output = new FileStream(target,FileMode.CreateNew,FileAccess.Write);
                        byte[] buffer = new byte[65536]; long written = 0; int count;
                        while ((count = input.Read(buffer,0,buffer.Length)) > 0)
                        {
                            written += count;
                            if (written > entry.Length) throw new InvalidDataException("Model package length is invalid.");
                            output.Write(buffer,0,count);
                        }
                    }
                }
                if (!Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories).Any(path => ModelFormat(path, out _) != null))
                    throw new InvalidDataException("The package does not contain a Live2D, PMX or VRM model.");
                Directory.Move(staging,destination);
                return FindModels(root).First(item => item.path.StartsWith("mobile-imports/" + Path.GetFileName(destination) + "/",StringComparison.Ordinal)).path;
            }
            finally { if (Directory.Exists(staging)) Directory.Delete(staging,true); }
        }

        public static void DeleteModel(string relative, string root)
        {
            string[] segments = relative.Replace('\\','/').Split('/');
            if (segments.Length < 3 || segments[0] != "mobile-imports" || !Regex.IsMatch(segments[1],@"^.{1,64}-[0-9a-f]{16}$"))
                throw new InvalidDataException("Select a model imported on this phone.");
            string models = Path.Combine(root,"models");
            string path = SakuraModelImport.ResolveFile(models,segments[0] + "/" + segments[1]);
            if (Directory.Exists(path)) Directory.Delete(path,true);
        }
    }
}
