using System;
using System.Collections;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UIElements;

namespace Sakura.Unity
{
    // Only release metadata is fetched by Sakura. The OS handles the user-initiated download.
    [DisallowMultipleComponent]
    public sealed class SakuraUpdates : MonoBehaviour
    {
        private const string Repository = "soulofswords/Sakura-Downloads";
        private const string Latest = "https://api.github.com/repos/" + Repository + "/releases/latest";
        private const string AutoKey = "sakura.updates.automatic";
        private bool checking, failed, checkedOnce;
        private new string tag;
        private string download;
        private event Action Changed;
        private static string L(string key) => SakuraLocalization.L("settings.updates." + key);

        public static SakuraUpdates For(Component owner) =>
            owner.GetComponent<SakuraUpdates>() ?? owner.gameObject.AddComponent<SakuraUpdates>();

        private IEnumerator Start()
        {
            // Keep network access out of initial UI/model creation and secondary windows.
            if (Application.isEditor || SakuraInstances.IsSecondary) yield break;
            yield return new WaitForSecondsRealtime(6);
            while (true)
            {
                if (PlayerPrefs.GetInt(AutoKey, 1) != 0 && !checkedOnce) Check();
                yield return new WaitForSecondsRealtime(12 * 3600);
                checkedOnce = false;
            }
        }

        private static bool Parse(string text, out Version value)
        {
            value = null;
            if (string.IsNullOrEmpty(text) || text.Length > 48 ||
                !Regex.IsMatch(text, @"\A[vV]?[0-9]+(?:\.[0-9]+){1,3}\z")) return false;
            if (!Version.TryParse(text.TrimStart('v', 'V'), out var v)) return false;
            value = new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
            return true;
        }

        // A newer tag without a matching installer is different from an up-to-date installation.
        public static (string tag, string url) Resolve(JObject release, string installed, RuntimePlatform platform, bool vtuber)
        {
            string latest = release.Value<string>("tag_name");
            if (release.Value<bool?>("draft") != false || release.Value<bool?>("prerelease") != false ||
                !Parse(installed, out var current) || !Parse(latest, out var available) ||
                !(release["assets"] is JArray assets)) throw new FormatException("Invalid stable release.");
            if (available <= current) return (null, null);

            string edition = vtuber ? "VTuber" : "Companion";
            string suffix = platform switch
            {
                RuntimePlatform.WindowsPlayer => edition + "-Setup-Windows-x64.exe",
                RuntimePlatform.OSXPlayer => edition + "-macOS-arm64.dmg",
                RuntimePlatform.LinuxPlayer => edition + "-Linux-x64.tar.gz",
                RuntimePlatform.Android => "Mobile-Android-arm64.apk",
                RuntimePlatform.IPhonePlayer => "Mobile-iOS-unsigned.ipa",
                _ => null
            };
            if (suffix == null) return (latest, null);
            string file = "Sakura-" + latest + "-" + suffix;
            string url = "https://github.com/" + Repository + "/releases/download/" + latest + "/" + file;
            foreach (var token in assets)
                if (token is JObject asset && asset.Value<string>("name") == file &&
                    asset.Value<string>("state") == "uploaded" && asset.Value<long?>("size") > 0 &&
                    asset.Value<string>("browser_download_url") == url)
                    return (latest, url);
            return (latest, null);
        }

        private void Check()
        {
            if (!checking && isActiveAndEnabled) StartCoroutine(Fetch());
        }

        private IEnumerator Fetch()
        {
            checking = checkedOnce = true;
            Changed?.Invoke();
            using var request = UnityWebRequest.Get(Latest);
            request.timeout = 12;
            request.redirectLimit = 0;
            request.SetRequestHeader("Accept", "application/vnd.github+json");
            request.SetRequestHeader("User-Agent", "Sakura-Update-Check");
            yield return request.SendWebRequest();
            try
            {
                failed = request.result != UnityWebRequest.Result.Success;
                if (!failed)
                {
                    var platform = Application.platform;
#if UNITY_EDITOR_WIN
                    platform = RuntimePlatform.WindowsPlayer;
#endif
                    (tag, download) = Resolve(JObject.Parse(request.downloadHandler.text), Application.version,
                        platform, SakuraInstances.IsVtuber);
                }
            }
            catch (Exception) { failed = true; }
            finally { checking = false; Changed?.Invoke(); }
        }

        public void Attach(VisualElement parent, bool header = false)
        {
            var status = new Label { enableRichText = false };
            status.style.whiteSpace = WhiteSpace.Normal;
            var check = new Button(Check) { name = "check-for-updates" };
            var auto = new Toggle { value = PlayerPrefs.GetInt(AutoKey, 1) != 0 };
            auto.RegisterValueChangedCallback(evt =>
            {
                PlayerPrefs.SetInt(AutoKey, evt.newValue ? 1 : 0);
                PlayerPrefs.Save();
                if (evt.newValue) Check();
            });
            var update = new Button(() =>
            {
                if (download != null) Application.OpenURL(download);
            }) { name = "download-update" };
            if (!header)
            {
                parent.Add(status);
                parent.Add(auto);
                parent.Add(check);
            }
            parent.Add(update);
            void Refresh()
            {
                bool ios = Application.platform == RuntimePlatform.IPhonePlayer;
                string instructions = ios ? "sign" : Application.platform == RuntimePlatform.LinuxPlayer ? "linux" : "download";
                update.style.display = download == null ? DisplayStyle.None : DisplayStyle.Flex;
                update.text = L(ios ? "ipa" : "update") + (header && !ios ? "" : " " + tag);
                update.tooltip = tag + " · " + L(instructions);
                if (header) return;
                auto.label = L("automatic");
                check.text = L(checking ? "checking" : "check");
                check.SetEnabled(!checking);
                string info = checking ? "checking" : failed ? "failed" : !checkedOnce ? "source" :
                    tag == null ? "current" : download == null ? "missing" : instructions;
                status.text = "Sakura " + Application.version + (tag == null ? "" : " → " + tag) + "\n" + L(info);
            }
            void Language(string _) => Refresh();
            Changed += Refresh;
            SakuraLocalization.LanguageChanged += Language;
            update.RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                Changed -= Refresh;
                SakuraLocalization.LanguageChanged -= Language;
            });
            Refresh();
        }
    }
}
