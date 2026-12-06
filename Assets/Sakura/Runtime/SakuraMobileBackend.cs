using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using UnityEngine.Networking;

namespace Sakura.Unity
{
    public enum SakuraMobileTransport { DesktopBackend, DirectCloud }

    /// <summary>Pure routing rules for the phone's paired-PC and direct-provider modes.</summary>
    public static class SakuraMobileBackend
    {
        public const string ChatRoute = "/api/chat";
        public const string HistoryRoute = "/api/unity/chat-history";
        public const string RelayChatRoute = "/chat";
        public const string DesktopHeader = "X-Sakura-Desktop";
        public const string AuthorizationHeader = "Authorization";

        public static bool PreferDesktop(JObject preferences) =>
            !string.Equals((string)preferences?["connection"], "Direct", StringComparison.OrdinalIgnoreCase);

        public static string Host(JObject preferences) =>
            (string)preferences?["backend_host"] ?? (string)preferences?["host"] ?? "";

        public static string Token(JObject preferences) =>
            (string)preferences?["backend_token"] ?? (string)preferences?["pairing_token"] ?? "";

        public static bool Configured(string host, string token) =>
            NormalizeHost(host) != null && (token ?? "").Trim().Length >= 16;

        public static IEnumerable<JObject> SavedDesktops(JObject preferences)
        {
            if (preferences["paired_desktops"] is JArray saved)
                return saved.OfType<JObject>();
            return new[] { "companion", "vtuber" }
                .Where(kind => preferences["paired_" + kind] is JObject)
                .Select(kind => { var entry = (JObject)preferences["paired_" + kind].DeepClone(); entry["edition"] = kind; return entry; });
        }

        public static void RememberDesktop(JObject preferences, string edition, string host, string fingerprint, string token)
        {
            var entries = SavedDesktops(preferences).Where(entry => (string)entry["host"] != host).Take(7).ToArray();
            preferences["paired_desktops"] = new JArray(new JObject
            { ["edition"] = edition, ["host"] = host, ["fingerprint"] = fingerprint, ["token"] = token });
            foreach (var entry in entries) ((JArray)preferences["paired_desktops"]).Add(entry.DeepClone());
            preferences.Remove("paired_companion");
            preferences.Remove("paired_vtuber");
        }

        public static SakuraMobileTransport Select(bool preferDesktop, bool configured) =>
            preferDesktop && configured ? SakuraMobileTransport.DesktopBackend : SakuraMobileTransport.DirectCloud;

        public static string NormalizeHost(string value)
        {
            value = (value ?? "").Trim();
            if (value.Length == 0) return null;
            if (value.IndexOf("://", StringComparison.Ordinal) < 0) value = "https://" + value;
            if (!Uri.TryCreate(value, UriKind.Absolute, out Uri uri)) return null;
            if (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)) return null;
            if (uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0) return null;
            if (uri.AbsolutePath != "/" && uri.AbsolutePath.Length > 0) return null;
            return uri.GetLeftPart(UriPartial.Authority);
        }

        public static string Endpoint(string host, string route)
        {
            string normalized = NormalizeHost(host);
            return normalized == null || string.IsNullOrEmpty(route) ? null : normalized + route;
        }

        public static string NormalizeFingerprint(string value)
        {
            value = (value ?? "").Replace(":", "").Trim().ToLowerInvariant();
            return value.Length == 64 && System.Text.RegularExpressions.Regex.IsMatch(value, @"\A[0-9a-f]{64}\z") ? value : null;
        }

        public static UnityWebRequest PairedRequest(string endpoint, string fingerprint, string token, JObject body = null)
        {
            var request = new UnityWebRequest(endpoint, body == null ? "GET" : "POST");
            request.redirectLimit = 0;
            request.timeout = 30;
            request.downloadHandler = new DownloadHandlerBuffer();
            request.certificateHandler = new PinnedCertificate(fingerprint);
            if (body != null)
            {
                request.uploadHandler = new UploadHandlerRaw(System.Text.Encoding.UTF8.GetBytes(body.ToString(Newtonsoft.Json.Formatting.None)));
                request.SetRequestHeader("Content-Type", "application/json");
            }
            if (!string.IsNullOrWhiteSpace(token)) request.SetRequestHeader(AuthorizationHeader, "Bearer " + token);
            return request;
        }

        private sealed class PinnedCertificate : CertificateHandler
        {
            private readonly string expected;
            public PinnedCertificate(string fingerprint) { expected = NormalizeFingerprint(fingerprint); }
            protected override bool ValidateCertificate(byte[] certificateData)
            {
                using var hash = SHA256.Create();
                return expected != null && certificateData != null &&
                    string.Equals(BitConverter.ToString(hash.ComputeHash(certificateData)).Replace("-", ""), expected, StringComparison.OrdinalIgnoreCase);
            }
        }

        public static string HistoryEndpoint(string host, int limit) =>
            Endpoint(host, HistoryRoute + "?limit=" + Math.Max(1, Math.Min(limit, 40)));

        public static JObject ChatRequest(string text) => new JObject
        {
            ["text"] = (text ?? "").Trim(),
            ["defer_audio"] = true,
            ["phone"] = true
        };

        public static JArray ParseHistory(string json, int limit = 20)
        {
            var result = new JArray();
            JToken root;
            try { root = JToken.Parse(json ?? ""); }
            catch (Newtonsoft.Json.JsonException) { return result; }
            var messages = root as JArray ?? (root as JObject)?["messages"] as JArray;
            if (messages == null) return result;
            foreach (var item in messages)
            {
                if (!(item is JObject turn)) continue;
                string role = (string)turn["role"];
                if (role != "user" && role != "assistant") continue;
                string content = (string)turn["text"] ?? (string)turn["content"];
                if (string.IsNullOrWhiteSpace(content)) continue;
                result.Add(new JObject { ["role"] = role, ["content"] = content.Trim() });
            }
            int maximum = Math.Max(1, Math.Min(limit, 40));
            while (result.Count > maximum) result.RemoveAt(0);
            return result;
        }

        /// <summary>A user/token problem is not a reason to quietly spend a cloud key; an unreachable or expired PC is.</summary>
        public static bool CanFallback(bool preferDesktop, bool configured, long status) =>
            preferDesktop && configured && (status == 0 || status == 401 || status == 403 || status == 404 || status >= 500);

        public static string BackendError(long status)
        {
            if (status == 401 || status == 403) return "The paired PC rejected this token. Pair the phone again in Settings.";
            if (status == 404) return "The paired PC does not expose chat. Update Sakura on the PC and retry.";
            if (status == 429) return "The paired PC is busy. Wait a moment and retry.";
            if (status >= 500) return "The paired PC could not answer. Check that Sakura is running and retry.";
            return status == 0 ? "Could not reach the paired PC. Check the address, Wi-Fi and TLS certificate." : "The paired PC request failed (HTTP " + status + ").";
        }

        public static string ModelTransferError(long status)
        {
            if (status == 404) return "The PC model package is no longer available. Request the character again.";
            if (status >= 500) return "The paired PC could not send the model. Keep Sakura open and try again.";
            if (status == 0) return null;
            return BackendError(status);
        }
    }
}
