using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UIElements;

namespace Sakura.Unity
{
    public sealed partial class SakuraMobile
    {
        // Public client configuration shared with the desktop account flow.
        private const string AccountUrl = "https://gclwwyznseuuixnbwpyz.supabase.co";
        private const string PublishableKey = "sb_publishable_S4wqaSxO-gfy44bKHNeLXw_v-A1ET-i";
        private const string LibraryUrl = AccountUrl + "/functions/v1/sakura-library";
        private string libraryToken;

        private void ShowCloudLibrary()
        {
            if (busy) return;
            settings.Clear();
            settings.Add(new Button(ShowSettings) { text = "Back to settings" });
            settingsStatus = new Label("Sign in with your Sakura account.") { enableRichText = false, style = { whiteSpace = WhiteSpace.Normal } };
            settings.Add(settingsStatus);
            var email = new TextField("Email");
            var password = new TextField("Password") { isPasswordField = true };
            settings.Add(email);
            settings.Add(password);
            var panel = settings;
            settings.Add(new Button(() =>
            {
                if (busy) return;
                if (string.IsNullOrWhiteSpace(email.value) || string.IsNullOrEmpty(password.value))
                { SetStatus("Enter your Sakura account email and password."); return; }
                StartCoroutine(LoadCloudLibrary(panel, email.value.Trim(), password.value));
                password.value = "";
            }) { text = "Sign in" });
            if (!string.IsNullOrEmpty(libraryToken))
                settings.Add(new Button(() => StartCoroutine(LoadCloudLibrary(panel, null, null))) { text = "Browse models" });
        }

        private static UnityWebRequest LibraryRequest(string endpoint, JObject body = null, string token = null)
        {
            var web = new UnityWebRequest(endpoint, body == null ? "GET" : "POST");
            web.downloadHandler = new DownloadHandlerBuffer();
            web.redirectLimit = 0;
            web.timeout = 30;
            web.SetRequestHeader("apikey", PublishableKey);
            if (token != null) web.SetRequestHeader("Authorization", "Bearer " + token);
            if (body != null)
            {
                web.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body.ToString(Newtonsoft.Json.Formatting.None)));
                web.SetRequestHeader("Content-Type", "application/json");
            }
            return web;
        }

        private IEnumerator LoadCloudLibrary(VisualElement panel, string email, string password)
        {
            if (busy) yield break;
            busy = true;
            SetStatus("Opening the Sakura library…");
            try
            {
                if (email != null)
                {
                    var body = new JObject { ["email"] = email, ["password"] = password };
                    using var login = LibraryRequest(AccountUrl + "/auth/v1/token?grant_type=password", body);
                    request = login;
                    yield return login.SendWebRequest();
                    libraryToken = login.result == UnityWebRequest.Result.Success ? (string)ReadObject(login)["access_token"] : null;
                    if (string.IsNullOrEmpty(libraryToken))
                    { SetStatus("Could not sign in. Check your network, email confirmation and account details."); yield break; }
                }
                using var catalogue = LibraryRequest(LibraryUrl + "/v1/models", token: libraryToken);
                request = catalogue;
                yield return catalogue.SendWebRequest();
                if (catalogue.result != UnityWebRequest.Result.Success)
                { SetStatus("Could not load the Sakura library. Check your connection or sign in again."); yield break; }
                var models = ReadObject(catalogue)["models"] as JArray;
                if (models == null || models.Count > 2000) { SetStatus("The library returned an invalid catalogue."); yield break; }
                if (settings != panel) yield break;
                panel.Clear();
                panel.Add(new Button(ShowSettings) { text = "Back to settings" });
                panel.Add(new Button(() => { if (busy) return; libraryToken = null; ShowCloudLibrary(); }) { text = "Sign out" });
                settingsStatus = new Label { enableRichText = false, style = { whiteSpace = WhiteSpace.Normal } }; panel.Add(settingsStatus);
                var search = new TextField("Search models");
                panel.Add(search);
                var noMatches = new Label("No models match your search.");
                noMatches.style.display = DisplayStyle.None;
                panel.Add(noMatches);
                var rows = new List<(Button button, string name, string format)>();
                foreach (JObject model in models.OfType<JObject>())
                {
                    if (!ReadPackage(model, out string id, out long bytes, out string digest)) continue;
                    string format = ((string)model["format"] ?? "").ToLowerInvariant();
                    string name = (string)model["name"] ?? id;
                    if (format != "live2d" && format != "vrm" && format != "pmx") continue;
                    var install = new Button(() =>
                    {
                        if (busy) return;
                        StartCoroutine(InstallCloudModel(id, bytes, digest, name));
                        if (panel is ScrollView scroll) scroll.ScrollTo(settingsStatus);
                    }) { text = name + " · " + format.ToUpperInvariant(), enableRichText = false };
                    panel.Add(install);
                    rows.Add((install, name, format));
                }
                search.SetEnabled(rows.Count > 0);
                search.RegisterValueChangedCallback(change =>
                {
                    bool anyVisible = false;
                    foreach (var row in rows)
                    {
                        bool match = SakuraMobileCore.MatchesCloudModel(row.name, row.format, change.newValue);
                        row.button.style.display = match ? DisplayStyle.Flex : DisplayStyle.None;
                        anyVisible |= match;
                    }
                    noMatches.style.display = anyVisible ? DisplayStyle.None : DisplayStyle.Flex;
                });
                SetStatus(rows.Count == 0 ? "There are no character models in this library." : "Choose a character to download and open.");
            }
            finally { request = null; busy = false; }
        }

        private IEnumerator InstallCloudModel(string id, long bytes, string digest, string name)
        {
            if (busy) yield break;
            busy = true;
            try
            {
                using var download = LibraryRequest(LibraryUrl + "/v1/models/" + id + "/package", token: libraryToken);
                yield return DownloadCharacter(download, bytes, digest, name, new ImportResult(), fromCloud: true);
            }
            finally { request = null; busy = false; }
        }

        private static bool ReadPackage(JObject model, out string id, out long bytes, out string digest)
        {
            id = model["id"]?.Type == JTokenType.String ? (string)model["id"] : "";
            digest = model["sha256"]?.Type == JTokenType.String ? (string)model["sha256"] : "";
            return long.TryParse(model["bytes"]?.ToString(), out bytes) && bytes > 0 && bytes <= SakuraMobileCore.MaxPackageBytes &&
                Regex.IsMatch(id, @"\A[a-zA-Z0-9_-]{1,100}\z") && Regex.IsMatch(digest, @"\A[0-9a-f]{64}\z");
        }

        private sealed class ImportResult { public bool Loaded; }

        private IEnumerator ImportFromDesktop()
        {
            busy = true;
            try
            {
                SetStatus("Choose the character to send on your PC…");
                using var start = SakuraMobileBackend.PairedRequest(BackendHost + "/command", Fingerprint, BackendToken,
                    new JObject { ["type"] = "request-model" });
                request = start;
                yield return start.SendWebRequest();
                string id = start.result == UnityWebRequest.Result.Success ? (string)ReadObject(start)["request_id"] : null;
                if (string.IsNullOrEmpty(id)) { SetStatus("The PC could not start a model transfer. Check its phone-link settings."); yield break; }
                float deadline = Time.realtimeSinceStartup + 120;
                while (Time.realtimeSinceStartup < deadline && settings != null)
                {
                    yield return new WaitForSecondsRealtime(1);
                    using var poll = SakuraMobileBackend.PairedRequest(BackendHost + "/state", Fingerprint, BackendToken);
                    request = poll;
                    yield return poll.SendWebRequest();
                    if (poll.result != UnityWebRequest.Result.Success) { SetStatus(SakuraMobileBackend.BackendError(poll.responseCode)); yield break; }
                    var transfer = ReadObject(poll)["transfer_request"] as JObject;
                    if ((string)transfer?["id"] != id) continue;
                    string state = (string)transfer["status"];
                    if (state == "failed" || state == "cancelled") { SetStatus("The PC cancelled the model transfer or could not prepare the package."); yield break; }
                    if (state != "ready") continue;
                    if (!(transfer["model"] is JObject model) || !ReadPackage(model, out string modelId, out long bytes, out string digest))
                    { SetStatus("The PC sent invalid model metadata."); yield break; }
                    var result = new ImportResult();
                    using (var download = SakuraMobileBackend.PairedRequest(BackendHost + "/model/package/" + modelId, Fingerprint, BackendToken))
                        yield return DownloadCharacter(download, bytes, digest, (string)model["name"] ?? "Desktop character", result);
                    using var done = SakuraMobileBackend.PairedRequest(BackendHost + "/command", Fingerprint, BackendToken,
                        new JObject { ["type"] = "model-result", ["request_id"] = id, ["model_id"] = modelId, ["status"] = result.Loaded ? "received" : "failed" });
                    request = done;
                    yield return done.SendWebRequest();
                    yield break;
                }
                using var cancel = SakuraMobileBackend.PairedRequest(BackendHost + "/command", Fingerprint, BackendToken,
                    new JObject { ["type"] = "cancel-model", ["request_id"] = id });
                request = cancel;
                yield return cancel.SendWebRequest();
                SetStatus("Model transfer cancelled. Request the character again to retry.");
            }
            finally { request = null; busy = false; }
        }

        private IEnumerator DownloadCharacter(UnityWebRequest download, long bytes, string digest, string name, ImportResult result, bool fromCloud = false)
        {
            string dataRoot = DataRoot;
            string folder = Path.Combine(dataRoot, "download-" + Guid.NewGuid().ToString("N"));
            string filename = Regex.Replace(name, @"[^\p{L}\p{N} _-]", "_").Trim();
            if (filename.Length > 60) filename = filename.Substring(0, 60);
            string path = Path.Combine(folder, (filename.Length == 0 ? "Character" : filename) + ".zip");
            try
            {
                try
                {
                    Directory.CreateDirectory(folder);
                    var previousHandler = download.downloadHandler;
                    download.downloadHandler = new DownloadHandlerFile(path) { removeFileOnAbort = true };
                    previousHandler?.Dispose();
                }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
                {
                    SetStatus("Could not create space for the character download. Check available storage and try again.");
                    yield break;
                }
                download.timeout = 180;
                request = download;
                SetStatus("Downloading " + name + "…");
                var operation = download.SendWebRequest();
                while (true)
                {
                    if (SakuraMobileCore.ExceedsPackageDownloadLimit(download.downloadedBytes, bytes, download.responseCode))
                    {
                        long statusCode = download.responseCode;
                        download.Abort();
                        string error = fromCloud ? SakuraMobileCore.CloudPackageHttpError(statusCode)
                            : SakuraMobileBackend.ModelTransferError(statusCode);
                        SetStatus(error ?? "The model download exceeded the package size in the catalogue.");
                        yield break;
                    }
                    if (operation.isDone) break;
                    yield return null;
                }
                if (download.result != UnityWebRequest.Result.Success)
                {
                    string error = fromCloud ? SakuraMobileCore.CloudPackageHttpError(download.responseCode) :
                        SakuraMobileBackend.ModelTransferError(download.responseCode);
                    SetStatus(error ?? "The model download was interrupted. Check your connection and try again.");
                    yield break;
                }
                if (!File.Exists(path) || new FileInfo(path).Length != bytes)
                { SetStatus("The downloaded package size differed from the catalogue. Refresh the library and try again."); yield break; }
                SetStatus("Checking and importing the character…");
                var check = Task.Run(() =>
                {
                    if (SakuraMobileCore.PackageHash(path) != digest) throw new InvalidDataException("The package failed its integrity check.");
                    return SakuraMobileCore.ImportModel(path, dataRoot);
                });
                while (!check.IsCompleted) yield return null;
                if (check.IsFaulted) { SetStatus(check.Exception.GetBaseException().Message); yield break; }
                Task load = SelectModel(check.Result);
                while (!load.IsCompleted) yield return null;
                result.Loaded = load.Status == TaskStatus.RanToCompletion && viewport.LastImportError == null && viewport.LoadedModelPath == check.Result;
                string importError = load.Exception?.GetBaseException().Message ?? viewport.LastImportError;
                SetStatus(result.Loaded ? "Character loaded." :
                    (importError == null ? "The package downloaded, but the model could not be loaded." : "Could not load model. " + importError));
            }
            finally
            {
                request = null;
                try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { }
            }
        }
    }
}
