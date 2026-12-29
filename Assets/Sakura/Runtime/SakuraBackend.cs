using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace Sakura.Unity
{
    [Serializable] public class CharacterEntry { public string name; public string path; public string format; }
    [Serializable] public class CharacterCatalog { public CharacterEntry[] items; public string error; }
    [Serializable] internal class BridgeIdentity { public int port; public int pid; public string token; }
    [Serializable] internal class BridgeFocus { public long handle; public long expires; }
    [Serializable] internal class ChatRequest { public string text; public bool defer_audio = true; public string surface; public string agent_task; }
    [Serializable] internal class SpeechStartRequest { public string text; public bool first_sentence = true; }
    [Serializable] internal class ChatResponse { public string reply; public string speech_reply; public string error; }
    [Serializable] internal class ModelImportReply { public string[] models; public string error; public bool cancelled; }
    [Serializable] internal class ModeRequest { public string mode; public int revision; }
    [Serializable] public class ApiReply { public bool ok; public bool configured; public bool confirmation_required; public string error; public string message; public string url; }

    /// <summary>Bounded retry schedule for an unexpectedly stopped local bridge.</summary>
    public sealed class ReconnectBackoff
    {
        public const int MaxRetries = 3;
        public const float BaseDelaySeconds = 2f;
        public int Retries { get; private set; }
        public bool Exhausted => Retries >= MaxRetries;
        public void Reset() => Retries = 0;
        public bool TryNext(out float delay)
        {
            if (Exhausted) { delay = 0f; return false; }
            Retries++;
            delay = BaseDelaySeconds * (1 << (Retries - 1));
            return true;
        }
    }

    public sealed partial class SakuraBackend : MonoBehaviour
    {
        public static string EditorSourceFolder
        {
            get
            {
                string configured = Environment.GetEnvironmentVariable("SAKURA_EDITOR_SOURCE");
                if (!string.IsNullOrWhiteSpace(configured)) return configured;
                // The backend sits beside the Unity project, so a relocated checkout still resolves.
                return Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "Sakura"));
            }
        }
        public string SourceFolder = "";
        public bool VtuberEdition { get; set; }
        public event Action<CharacterEntry[]> CatalogReceived;
        public event Action<CharacterEntry[]> CachedCatalogReceived;
        public event Action CatalogFailed;
        public event Action<string> StatusChanged;
        public void ReportStatus(string message) => StatusChanged?.Invoke(message);
        public event Action<string> ReplyReceived;
        public event Action<string> StartupGreetingReceived;
        public event Action<bool> AwaitingReplyChanged;
        public event Action<string> ModelImported;
        public event Action<string, string> AudioReplyReceived;
        public event Action<Newtonsoft.Json.Linq.JObject> ReplyDataReceived;
        public bool Connected { get; private set; }
        public bool Connecting => !Connected && (server != null || recovering);
        public bool CatalogLoading => catalogProcess != null;
        public bool Busy { get; private set; }
        public bool AwaitingReply { get; private set; }
        public string Mode { get; private set; } = "Companion";
        private int modeRevision, acknowledgedRevision = -1;
        private int chatGeneration;
        private System.Threading.CancellationTokenSource chatLifetime = new System.Threading.CancellationTokenSource();
        private UnityWebRequest activeChat;
        private Process server;
        private Process catalogProcess;
        private bool catalogSnapshotRead;
        private Task catalogSnapshotWrite = Task.CompletedTask;
        private Process importProcess;
        private Process modelToolProcess;
        private BridgeIdentity identity;
        private BridgeIdentity warmingVoice, warmedVoice;
        private BridgeIdentity rendererReadyConnection;
        private float rendererReadyRetryAfter;
        private Action<string> voiceWarmWaiter;
        private string serverStartupError;
        private readonly ReconnectBackoff reconnect = new ReconnectBackoff();
        private bool everConnected, recovering, shuttingDown;
        private bool startupGreetingRequested;
        internal bool Quiet { get; set; }
        internal event Action<string> InterruptedDraft;
        private string recoverableText;
        private void RestoreInterruptedText()
        {
            string text = recoverableText;
            recoverableText = null;
            if (!string.IsNullOrEmpty(text)) InterruptedDraft?.Invoke(text);
        }
        private (string text, bool wave) pendingReply;
        private readonly ConcurrentQueue<Action> pending = new ConcurrentQueue<Action>();

        private void Awake()
        {
            if (Application.isEditor)
            {
                if (string.IsNullOrWhiteSpace(SourceFolder)) SourceFolder = EditorSourceFolder;
                return;
            }
            if (Application.platform == RuntimePlatform.OSXPlayer || Application.platform == RuntimePlatform.LinuxPlayer)
            {
                string variable = Application.platform == RuntimePlatform.OSXPlayer ? "SAKURA_MAC_BACKEND" : "SAKURA_LINUX_BACKEND";
                string configured = Environment.GetEnvironmentVariable(variable);
                SourceFolder = string.IsNullOrWhiteSpace(configured)
                    ? Path.Combine(Application.persistentDataPath, "Sakura")
                    : Path.GetFullPath(configured);
                return;
            }
            SourceFolder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Sakura");
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            if (!RecoveringRenderer && !SakuraInstances.IsVtuber &&
                !Array.Exists(Environment.GetCommandLineArgs(), arg => arg.StartsWith("--sakura-verify", StringComparison.Ordinal)))
            {
                try
                {
                    string bridge = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Tools", "backend_bridge.py");
                    using var watcher = Process.Start(new ProcessStartInfo(PythonExecutable(SourceFolder),
                        "-I \"" + bridge + "\" --watch-renderer") { UseShellExecute = false, CreateNoWindow = true });
                }
                catch (Exception e) { UnityEngine.Debug.LogWarning("Renderer recovery unavailable: " + e.Message); }
            }
#endif
        }

        public static string PythonExecutable(string folder)
        {
            bool mac = Application.platform == RuntimePlatform.OSXPlayer || Application.platform == RuntimePlatform.OSXEditor;
            bool linux = Application.platform == RuntimePlatform.LinuxPlayer || Application.platform == RuntimePlatform.LinuxEditor;
            var interpreters = mac ? new[] { ".venv-macos/bin/python", "venv/bin/python3", "venv/bin/python" }
                : linux ? new[] { "venv/bin/python3", "venv/bin/python" }
                : new[] { "runtime/python.exe", "venv/Scripts/python.exe" };
            foreach (string relative in interpreters)
            {
                string file = Path.Combine(folder, relative.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(file)) return file;
            }
            if (mac || linux)
                throw new FileNotFoundException("Set up the Sakura backend for this platform before launching the app.");
            throw new FileNotFoundException("Sakura's Python runtime is missing. Repair or reinstall this application.");
        }

        private void Update()
        {
            while (pending.TryDequeue(out var action)) action();
        }

        internal static readonly bool RecoveringRenderer =
            Array.IndexOf(Environment.GetCommandLineArgs(), "--sakura-renderer-recovery") >= 0;

        private void OnApplicationQuit() => shuttingDown = true;

        private ProcessStartInfo Command(bool serve)
        {
            string python = PythonExecutable(SourceFolder);
            string bridge = Application.platform == RuntimePlatform.OSXPlayer
                ? Path.Combine(Application.dataPath, "Resources", "Tools", "backend_bridge.py")
                : Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Tools", "backend_bridge.py"));
            if (!File.Exists(bridge)) throw new FileNotFoundException("Development backend bridge is missing.");
            if (SourceFolder.Contains("\"") || bridge.Contains("\"")) throw new ArgumentException("Invalid source path.");
            var command = new ProcessStartInfo(python, "-u \"" + bridge + "\" --source \"" + SourceFolder + "\"" + (serve ? " --serve --edition " + (VtuberEdition ? "vtuber" : "companion") : ""))
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                RedirectStandardInput = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = SourceFolder
            };
            if (serve && !VtuberEdition)
                command.EnvironmentVariables["SAKURA_CHAT_DIRECTORY"] = Path.Combine(Application.persistentDataPath, "Chat");
            string tcl = Path.Combine(Path.GetDirectoryName(python), "tcl");
            if (Directory.Exists(tcl))
            {
                command.EnvironmentVariables["TCL_LIBRARY"] = Path.Combine(tcl, "tcl8.6");
                command.EnvironmentVariables["TK_LIBRARY"] = Path.Combine(tcl, "tk8.6");
            }
            if (serve && VtuberEdition && SakuraInstances.IsSecondary)
            {
                command.EnvironmentVariables["SAKURA_INSTANCE_INDEX"] = SakuraInstances.Index.ToString();
                command.EnvironmentVariables["SAKURA_INSTANCE_PROFILE"] = SakuraInstances.SessionProfile;
                command.EnvironmentVariables["SAKURA_VTUBER_INSTANCE"] = "1";
            }
            return command;
        }

        public void RefreshCatalog()
        {
            if (!shuttingDown && catalogProcess == null) StartCoroutine(ReadCatalog());
        }

        private static CharacterEntry[] DecodeCatalog(string json)
        {
            CharacterCatalog catalog;
            try { catalog = JsonUtility.FromJson<CharacterCatalog>(json); }
            catch (ArgumentException error) { throw new IOException("The model library returned an unreadable list.", error); }
            if (!string.IsNullOrWhiteSpace(catalog?.error)) throw new IOException(catalog.error);
            var items = catalog?.items ?? throw new IOException("The model library did not return a list.");
            if (Array.Exists(items, item => item == null || string.IsNullOrWhiteSpace(item.path) || string.IsNullOrWhiteSpace(item.name) ||
                (item.format != "PMX" && item.format != "VRM" && item.format != "Live2D")))
                throw new IOException("The model library returned an invalid entry.");
            return items;
        }

        private void ReportCatalogFailure(string message)
        {
            UnityEngine.Debug.LogWarning("Sakura catalog: " + message);
            CatalogFailed?.Invoke();
            StatusChanged?.Invoke(message);
        }

        private const int CatalogSnapshotLimit = 8 * 1024 * 1024;

        public static string ReadCatalogSnapshot(string path, string source)
        {
            try
            {
                using var stream = File.OpenRead(path);
                if (stream.Length == 0 || stream.Length > CatalogSnapshotLimit) return null;
                using var reader = new StreamReader(stream, Encoding.UTF8);
                return string.Equals(reader.ReadLine(), source, StringComparison.Ordinal) ? reader.ReadToEnd() : null;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { return null; }
        }

        public static void SaveCatalogSnapshot(string path, string source, string json)
        {
            if (Encoding.UTF8.GetByteCount(source) + Encoding.UTF8.GetByteCount(json) + 2 > CatalogSnapshotLimit) return;
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(temporary, source + "\n" + json, new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally { File.Delete(temporary); }
        }

        private IEnumerator ReadCatalog()
        {
            Task<string> stdout;
            string source = SourceFolder;
            var snapshotRoot = Application.persistentDataPath;
#if SAKURA_PREVIEW_VERIFY && UNITY_STANDALONE_WIN && !UNITY_EDITOR
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "--sakura-verify-layout") >= 0)
                snapshotRoot = Environment.GetEnvironmentVariable("SAKURA_VERIFY_OUTPUT") ?? Application.temporaryCachePath;
#endif
            string snapshotPath = Path.Combine(snapshotRoot, "catalog-snapshot-v1.json");
            Task<string> snapshot = null;
            if (!catalogSnapshotRead && !SakuraInstances.IsSecondary)
            {
                catalogSnapshotRead = true;
                snapshot = Task.Run(() => ReadCatalogSnapshot(snapshotPath, source));
            }
            var started = Stopwatch.GetTimestamp();
            var lastProgress = started;
            string preview = null;
            bool populated = false;
            try
            {
                StatusChanged?.Invoke("Reading your existing model library…");
                var command = Command(false);
                command.Arguments += snapshot != null ? " --catalog-progress --catalog-preview" : " --catalog-progress";
                catalogProcess = new Process { StartInfo = command };
                catalogProcess.ErrorDataReceived += (_, args) =>
                {
                    const string marker = "CATALOG_PREVIEW ";
                    if (args.Data != null && args.Data.StartsWith(marker, StringComparison.Ordinal))
                        Interlocked.Exchange(ref preview, args.Data.Substring(marker.Length));
                    if (args.Data == "CATALOG_PROGRESS")
                        Interlocked.Exchange(ref lastProgress, Stopwatch.GetTimestamp());
                };
                catalogProcess.Start();
                stdout = catalogProcess.StandardOutput.ReadToEndAsync();
                catalogProcess.BeginErrorReadLine();
            }
            catch (Exception error)
            {
                catalogProcess?.Dispose();
                catalogProcess = null;
                ReportCatalogFailure(error.Message);
                yield break;
            }

            var process = catalogProcess;
            const long stallSeconds = 45;
            const long maxScanSeconds = 600;
            while (!shuttingDown && (!process.HasExited || !stdout.IsCompleted))
            {
                if (snapshot?.IsCompleted == true)
                {
                    CharacterEntry[] cached = null;
                    if (snapshot.IsCompletedSuccessfully && !string.IsNullOrWhiteSpace(snapshot.Result))
                    {
                        try { cached = DecodeCatalog(snapshot.Result); }
                        catch (IOException) { }
                    }
                    snapshot = null;
                    if (cached?.Length > 0)
                    {
                        populated = true;
                        CachedCatalogReceived?.Invoke(cached);
                        UnityEngine.Debug.Log($"[Sakura] Cached library ready: {cached.Length} models in {(Stopwatch.GetTimestamp()-started)*1000/Stopwatch.Frequency} ms.");
                    }
                }
                // Never replace a complete cached list with a partial scan or write a partial snapshot.
                if (!populated && snapshot == null && Interlocked.Exchange(ref preview, null) is string page)
                {
                    CharacterEntry[] first = null;
                    try { first = DecodeCatalog(page); } catch (IOException) { }
                    if (first?.Length > 0)
                    {
                        populated = true;
                        CachedCatalogReceived?.Invoke(first);
                        UnityEngine.Debug.Log($"[Sakura] First library page ready in {(Stopwatch.GetTimestamp()-started)*1000/Stopwatch.Frequency} ms.");
                    }
                }
                long last = Interlocked.Read(ref lastProgress);
                long now = Stopwatch.GetTimestamp();
                if (now - last >= stallSeconds * Stopwatch.Frequency ||
                    now - started >= maxScanSeconds * Stopwatch.Frequency) break;
                yield return null;
            }

            CharacterEntry[] records = null;
            string failure = null;
            try
            {
                if (shuttingDown || !process.HasExited || !stdout.IsCompleted)
                {
                    if (!process.HasExited) process.Kill();
                    failure = "The model library scan timed out. Check that the model drive is available and try again.";
                }
                else if (!stdout.IsFaulted && !stdout.IsCanceled && !string.IsNullOrWhiteSpace(stdout.Result))
                {
                    records = DecodeCatalog(stdout.Result);
                    if (process.ExitCode != 0) throw new IOException("The model library scan could not finish.");
                }
                else failure = "The model library scan returned no result.";
            }
            catch (Exception error) { failure = error.Message; }
            finally { process.Dispose(); catalogProcess = null; }

            if (shuttingDown) yield break;
            if (failure != null) { ReportCatalogFailure(failure); yield break; }
            if (!SakuraInstances.IsSecondary)
            {
                var previous = catalogSnapshotWrite;
                string json = stdout.Result;
                catalogSnapshotWrite = Task.Run(async () =>
                {
                    await previous;
                    try { SaveCatalogSnapshot(snapshotPath, source, json); }
                    catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { }
                });
            }
            CatalogReceived?.Invoke(records);
            StatusChanged?.Invoke("Talk to Sakura…");
        }

        public void RunPmxTool(string tool, string model, Action<string, string> completed, float[] direction = null)
        {
            if (tool != "editor" && tool != "mmd" && tool != "reference" && tool != "texture" && tool != "backdrop-image" && tool != "backdrop-video" && tool != "appearance-import" && tool != "chat-attachment") throw new ArgumentException("Invalid model tool.");
            if (modelToolProcess != null) { completed(null, "Finish the open PMX tool first."); return; }
            try
            {
                var command = Command(false); command.Arguments += " --pmx-tool " + tool;
                var process = new Process { StartInfo = command, EnableRaisingEvents = true };
                modelToolProcess = process;
                string response = null;
                process.OutputDataReceived += (_, args) => { if (args.Data != null && args.Data.StartsWith("{", StringComparison.Ordinal)) response = args.Data; };
                process.ErrorDataReceived += (_, args) => { };
                process.Exited += (_, args) =>
                {
                    process.WaitForExit();
                    pending.Enqueue(() =>
                    {
                        modelToolProcess = null;
                        try
                        {
                            if (response == null) completed(null, "The PMX tool exited without a result.");
                            else
                            {
                                var result = JsonUtility.FromJson<ApiReply>(response);
                                completed(string.IsNullOrEmpty(result.error) ? response : null, result.error);
                            }
                        }
                        finally { process.Dispose(); }
                    });
                };
                process.Start(); process.BeginOutputReadLine(); process.BeginErrorReadLine();
                process.StandardInput.WriteLine(JsonUtility.ToJson(new PmxToolRequest { model = model, direction = direction ?? new[] { 0f, 0f, 1f } }));
                process.StandardInput.Close();
            }
            catch (Exception error) { modelToolProcess?.Dispose(); modelToolProcess = null; completed(null, error.Message); }
        }

        [Serializable] private class PmxToolRequest { public string model; public float[] direction; }

        public async System.Threading.Tasks.Task ImportScenery(string folder, string kind)
        {
            if (kind != "stage" && kind != "prop") throw new ArgumentException("Choose Stages or Tools & Props.");
            var command = Command(false);
            command.Arguments += " --import-scenery " + kind;
            using var process = System.Diagnostics.Process.Start(command);
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            var payload = Encoding.UTF8.GetBytes(Newtonsoft.Json.JsonConvert.SerializeObject(folder) + "\n");
            try { await process.StandardInput.BaseStream.WriteAsync(payload, 0, payload.Length); }
            finally { process.StandardInput.Close(); }
            await System.Threading.Tasks.Task.Run(() => process.WaitForExit());
            var response = await output;
            var detail = await errors;
            var result = string.IsNullOrWhiteSpace(response) ? null : JsonUtility.FromJson<ModelImportReply>(response);
            if (!string.IsNullOrEmpty(result?.error)) throw new IOException(result.error);
            if (process.ExitCode != 0 || result?.models == null || result.models.Length == 0)
                throw new IOException("Scenery import failed. " + detail.Trim());
        }

        public void ImportModel(string format)
        {
            format = format.ToLowerInvariant();
            if (format != "pmx" && format != "vrm" && format != "live2d") throw new ArgumentException("Unsupported model format.");
            if (importProcess != null) { StatusChanged?.Invoke("Finish the open model import first."); return; }
            try
            {
                StatusChanged?.Invoke("Choose your " + format.ToUpperInvariant() + " model package…");
                var command = Command(false);
                command.Arguments += " --import-format " + format;
                var process = new Process { StartInfo = command, EnableRaisingEvents = true };
                importProcess = process;
                process.OutputDataReceived += (_, args) =>
                {
                    if (args.Data == null || !args.Data.StartsWith("{", StringComparison.Ordinal)) return;
                    string json = args.Data;
                    pending.Enqueue(() =>
                    {
                        try
                        {
                            var result = JsonUtility.FromJson<ModelImportReply>(json);
                            if (!string.IsNullOrEmpty(result.error)) { StatusChanged?.Invoke(result.error); return; }
                            if (result.cancelled) { StatusChanged?.Invoke("Import cancelled."); return; }
                            if (result.models == null || result.models.Length == 0) { StatusChanged?.Invoke("No compatible character was found in this package."); return; }
                            RefreshCatalog();
                            ModelImported?.Invoke(result.models[0]);
                        }
                        catch (ArgumentException) { StatusChanged?.Invoke("The model importer returned an unreadable result."); }
                    });
                };
                process.ErrorDataReceived += (_, args) => { };
                process.Exited += (_, args) =>
                {
                    process.WaitForExit();
                    pending.Enqueue(() => { if (importProcess == process) importProcess = null; process.Dispose(); });
                };
                process.Start(); process.BeginOutputReadLine(); process.BeginErrorReadLine();
            }
            catch (Exception error) { importProcess?.Dispose(); importProcess = null; StatusChanged?.Invoke("Import failed. " + error.Message); }
        }

        public void Connect()
        {
            if (shuttingDown || server != null) return;
            // A manual reconnect after exhausted retries gets a fresh backoff window.
            if (!recovering) reconnect.Reset();
            try
            {
                StatusChanged?.Invoke("Starting the existing Sakura services…");
                serverStartupError = null;
                var process = new Process { StartInfo = Command(true), EnableRaisingEvents = true };
                server = process;
                process.OutputDataReceived += (_, args) =>
                {
                    if (args.Data == null) return;
                    if (args.Data.StartsWith("SAKURA_FOCUS ", StringComparison.Ordinal))
                    {
                        string focus = args.Data.Substring("SAKURA_FOCUS ".Length);
                        pending.Enqueue(() =>
                        {
                            if (!Connected || Mode != "Agent") return;
                            try
                            {
                                var request = JsonUtility.FromJson<BridgeFocus>(focus);
                                if (request != null && request.handle > 0 && request.expires >= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
                                    GetComponent<SakuraWindow>()?.FocusAgentWindow(new IntPtr(request.handle));
                            }
                            catch (ArgumentException) { }
                        });
                        return;
                    }
                    if (!args.Data.StartsWith("SAKURA_BRIDGE ", StringComparison.Ordinal))
                    {
                        try
                        {
                            var failure = JsonUtility.FromJson<ApiReply>(args.Data);
                            if (!string.IsNullOrWhiteSpace(failure.error))
                                serverStartupError = failure.error.Replace('\r', ' ').Replace('\n', ' ').Trim();
                        }
                        catch (ArgumentException) { }
                        return;
                    }
                    string json = args.Data.Substring(14);
                    pending.Enqueue(() =>
                    {
                        if (!ReferenceEquals(server, process) || identity != null || shuttingDown) return;
                        try
                        {
                            var candidate = JsonUtility.FromJson<BridgeIdentity>(json);
                            if (candidate == null || candidate.port < 1 || candidate.port > 65535 || string.IsNullOrWhiteSpace(candidate.token))
                                throw new ArgumentException("Invalid bridge identity.");
                            identity = candidate;
                            StartCoroutine(CheckConnection(process));
                        }
                        catch (ArgumentException) { StopFailedBridge(process, "The local backend returned invalid connection details."); }
                    });
                };
                process.ErrorDataReceived += (_, args) =>
                {
                    if (string.IsNullOrWhiteSpace(args.Data)) return;
                    // Keep diagnostics useful without copying arbitrary backend logs into the chat/status UI.
                    if (serverStartupError == null) serverStartupError = "The backend exited before it became ready (" + args.Data.Length + " characters of diagnostic output).";
                };
                process.Exited += (_, args) => pending.Enqueue(() =>
                {
                    if (!ReferenceEquals(server, process)) return;
                    int exitCode = -1;
                    try { exitCode = process.ExitCode; } catch (InvalidOperationException) { }
                    string failure = serverStartupError;
                    Connected = false;
                    if (everConnected && !shuttingDown && AwaitingReply)
                    {
                        RestoreInterruptedText();
                        InterruptChat();
                    }
                    Busy = false; SetAwaitingReply(false); identity = null; agentToken = null;
                    process.Dispose(); server = null;
                    bool unexpected = everConnected && !shuttingDown;
                    if (unexpected && !recovering) StartCoroutine(RecoverBackend());
                    else if (!unexpected) StatusChanged?.Invoke(!string.IsNullOrWhiteSpace(failure)
                        ? "Backend failed to start: " + failure
                        : "Backend stopped (exit " + exitCode + "). Connect again to retry.");
                });
                process.Start(); process.BeginOutputReadLine(); process.BeginErrorReadLine();
                StartCoroutine(WaitForBridge(process));
            }
            catch (Exception error) { server?.Dispose(); server = null; StatusChanged?.Invoke(error.Message); }
        }

        private IEnumerator RecoverBackend()
        {
            if (recovering) yield break;
            recovering = true;
            try
            {
                while (!shuttingDown && !Connected && reconnect.TryNext(out float delay))
                {
                    int attempt = reconnect.Retries;
                    StatusChanged?.Invoke("Backend stopped. Reconnecting in " + delay.ToString("0") +
                        " seconds (attempt " + attempt + "/" + ReconnectBackoff.MaxRetries + ")…");
                    yield return new WaitForSecondsRealtime(delay);
                    if (shuttingDown || Connected) yield break;
                    StatusChanged?.Invoke("Reconnecting to Sakura (attempt " + attempt + "/" + ReconnectBackoff.MaxRetries + ")…");
                    Connect();
                    float deadline = Time.realtimeSinceStartup + 120;
                    while (!shuttingDown && !Connected && server != null && Time.realtimeSinceStartup < deadline) yield return null;
                    if (Connected) { reconnect.Reset(); yield break; }
                    if (server != null) { try { server.Kill(); } catch (Exception) { } }
                    for (int frame = 0; frame < 10 && server != null && !shuttingDown; frame++) yield return null;
                }
                if (!shuttingDown && !Connected)
                    StatusChanged?.Invoke("Automatic reconnect stopped after " + ReconnectBackoff.MaxRetries + " attempts. Choose Connect again to retry.");
            }
            finally { recovering = false; }
        }

        private IEnumerator WaitForBridge(Process process)
        {
            float deadline = Time.realtimeSinceStartup + 120;
            while (ReferenceEquals(server, process) && identity == null && !process.HasExited && Time.realtimeSinceStartup < deadline)
                yield return null;
            if (identity == null) StopFailedBridge(process, "The backend did not become ready within 120 seconds.");
        }

        private UnityWebRequest Request(string route)
        {
            if (identity == null || identity.port < 1 || identity.port > 65535 || string.IsNullOrEmpty(identity.token))
                throw new InvalidOperationException("Connect the backend first.");
            var request = UnityWebRequest.Get("http://127.0.0.1:" + identity.port + route);
            request.redirectLimit = 0;
            request.timeout = 120;
            request.SetRequestHeader("X-Sakura-Desktop", identity.token);
            request.SetRequestHeader("Origin", "http://127.0.0.1:" + identity.port);
            return request;
        }

        private void StopFailedBridge(Process process, string message)
        {
            if (!ReferenceEquals(server, process) || shuttingDown) return;
            serverStartupError = message;
            try { if (!process.HasExited) process.Kill(); }
            catch (Exception error) { StatusChanged?.Invoke(message + " " + error.Message); }
        }

        private IEnumerator CheckConnection(Process process)
        {
            using (var request = Request("/api/identity"))
            {
                request.timeout = 12;
                yield return request.SendWebRequest();
                if (!ReferenceEquals(server, process) || shuttingDown) yield break;
                if (request.result != UnityWebRequest.Result.Success)
                {
                    StopFailedBridge(process, "The local backend did not respond. " + request.error);
                    yield break;
                }
                Connected = true;
                everConnected = true;
                reconnect.Reset();
                StatusChanged?.Invoke("Connected to Sakura’s authenticated local backend.");
                SetMode(Mode);
            }
        }

        public void BeginStartupGreeting()
        {
            if (startupGreetingRequested || !Connected || Mode != "Companion") return;
            startupGreetingRequested = true;

            int generation = chatGeneration;
            var connection = identity;
            bool IsCompanionSession() => !shuttingDown && Connected && identity == connection && Mode == "Companion";
            bool CanSpeak() => !Quiet && IsCompanionSession() && generation == chatGeneration && !Busy && !AwaitingReply;

            // The local backend uses the machine's time and the saved form of address.
            Api("/api/assistant/greeting", "{}", (json, error) =>
            {
                if (error != null || !IsCompanionSession()) return;
                try
                {
                    string reply = Newtonsoft.Json.Linq.JObject.Parse(json).Value<string>("reply");
                    if (string.IsNullOrWhiteSpace(reply)) return;
                    StartupGreetingReceived?.Invoke(reply);
                    if (CanSpeak()) SpeakStartupGreeting(reply, CanSpeak);
                }
                catch (Newtonsoft.Json.JsonException) { }
            });
        }

        private void SpeakStartupGreeting(string reply, Func<bool> canSpeak)
        {
            PrepareVoiceServices(serviceError =>
            {
                if (serviceError != null || !canSpeak()) return;
                Api("/api/tts/speak", JsonUtility.ToJson(new ChatRequest { text = reply }), (json, speechError) =>
                {
                    if (speechError != null || !canSpeak()) return;
                    try
                    {
                        string audio = Newtonsoft.Json.Linq.JObject.Parse(json).Value<string>("audio");
                        if (ValidAudioPath(audio)) GetComponent<SakuraVoice>()?.PlayStartupGreeting(audio, reply);
                    }
                    catch (Newtonsoft.Json.JsonException) { }
                });
            });
        }

        /// <summary>Release a camera description or a chat greeting gesture at voice onset.</summary>
        public void ReleasePendingReply()
        {
            var (text, wave) = pendingReply;
            pendingReply = default;
            if (string.IsNullOrWhiteSpace(text) && !wave) return;
            if (wave && Mode == "Companion") GetComponent<SakuraAvatarActions>()?.Gesture("greeting_wave");
            if (!string.IsNullOrWhiteSpace(text)) DeliverReply(text);
            StatusChanged?.Invoke("Ready");
        }

        public void SetMode(string mode)
        {
            if (mode != "Companion" && mode != "VTuber" && mode != "Agent") throw new ArgumentException("Invalid mode.");
            if (VtuberEdition && mode != "VTuber") throw new InvalidOperationException("This is the standalone VTuber edition.");
            if (Mode != mode) { InterruptChat(); warmedVoice = null; }
            Mode = mode; int sentRevision = ++modeRevision;
            activeChat?.Abort();
            if (!Connected) return;
            Api("/api/unity/mode", JsonUtility.ToJson(new ModeRequest { mode = mode, revision = sentRevision }), (json, error) =>
            {
                if (sentRevision != modeRevision) return;
                if (error == null) acknowledgedRevision = sentRevision;
                else StatusChanged?.Invoke(error);
            });
        }

        public void Api(string route, string body, Action<string, string> completed)
        {
            if (!isActiveAndEnabled) { completed(null, "Sakura is closing or inactive."); return; }
            if (!route.StartsWith("/api/", StringComparison.Ordinal) || route.Contains("..") || route.Contains("\\"))
            { completed(null, "Invalid API route."); return; }
            if (route == "/api/tts/speak" && body != null && GetComponent<SakuraAvatarViewport>()?.ImportedVoiceGender is string gender)
            {
                var speech = Newtonsoft.Json.Linq.JObject.Parse(body);
                speech["avatar_gender"] = gender;
                body = speech.ToString(Newtonsoft.Json.Formatting.None);
            }
            StartCoroutine(CallApi(route, body, completed));
        }
        public void ApiDelete(string route, Action<string, string> completed)
        {
            if (!isActiveAndEnabled) { completed(null, "Sakura is closing or inactive."); return; }
            if (!route.StartsWith("/api/", StringComparison.Ordinal) || route.Contains("..") || route.Contains("\\"))
            { completed(null, "Invalid API route."); return; }
            StartCoroutine(CallApi(route, "", completed, "DELETE"));
        }

        private IEnumerator CallApi(string route, string body, Action<string, string> completed, string method = null)
        {
            if (!Connected)
            {
                Connect();
                float deadline = Time.realtimeSinceStartup + 120;
                while (!Connected && server != null && Time.realtimeSinceStartup < deadline) yield return null;
            }
            if (!Connected) { completed(null, "The existing Sakura backend could not start. Check its environment in Settings."); yield break; }
            using (var request = Request(route))
            {
                if (route.EndsWith("/install", StringComparison.Ordinal)) request.timeout = 1800;
                else if (route == "/api/unity/wake/check") request.timeout = 45;
                else if (route == "/api/unity/screen/translation" && body == null) request.timeout = 180;
                else if (route == "/api/unity/camera-driver" && body != null) request.timeout = 45;
                // The first reply can arrive while Kokoro is still loading its engine.
                else if (route == "/api/tts/speak") request.timeout = 600;
                if (method != null) request.method = method;
                else if (body != null)
                {
                    request.method = "POST";
                    request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body));
                    request.SetRequestHeader("Content-Type", "application/json");
                }
                yield return request.SendWebRequest();
                string json = request.downloadHandler.text;
                if (request.result == UnityWebRequest.Result.Success) { completed(json, null); yield break; }
                string error = "Sakura could not complete this request. " + request.error;
                completed(null, ResponseError(json, error));
            }
        }

        public static bool IsDirectGreeting(string text) => text != null && Regex.IsMatch(text.Trim(),
            @"\A(?:hello|hi|hey|hii+|hiya|namaste|नमस्ते)(?:[\s,]+sakura)?[!?.！】【。,]*\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static bool IsDesktopVisionRequest(string text) => Regex.IsMatch(text ?? "",
            @"\b(?:see|view|look at|check|read|look over|watch|analy[sz]e|describe|show you|share)\s+(?:what(?:'s| is) on\s+)?(?:my|the|this)\s+(?:screen|desktop)\b|\bwhat(?:'s| is| do you see)\s+on\s+(?:my|the|this)\s+(?:screen|desktop)\b|\b(?:enable|turn on|start)\s+(?:desktop capture|screen sharing)\b|画面(?:を見|が見|共有)|(?:मेरी|मेरा) स्क्रीन",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
            && !Regex.IsMatch(text ?? "", @"\b(?:don['’]t|do not|never|stop|disable|turn off)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static string BoneChatAction(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || Regex.IsMatch(text, @"\b(?:don['’]t|do not|never|without|couldn['’]t|undo)\b", RegexOptions.IgnoreCase)) return null;
            const string request = @"\A\s*(?:(?:hey sakura|sakura|please|can you|could you|would you)\b[\s,]+)*";
            if (Regex.IsMatch(text, request + @"(?:run (?:the )?check (?:and|&) repair\b|auto[- ]?(?:fix|repair) (?:the )?(?:(?:unstable|simulated) )?physics bones\b)", RegexOptions.IgnoreCase)) return "repair";
            return Regex.IsMatch(text, request + @"(?:open|show(?: me)?|find|fix|repair|diagnose)\b[^.?!\r\n]{0,60}\b(?:bones?|bone settings)\b", RegexOptions.IgnoreCase) ? "open" : null;
        }

        private string DesktopVisionHelp()
        {
            var screen = GetComponent<SakuraScreenFeatures>();
            if (screen != null && (screen.ScreenEnabled || screen.IsStarting))
                return SakuraLocalization.L("studio.chat.visionWaiting", "The desktop frame is still getting ready. Wait for ‘Screen captured’, then ask again.");
            return SakuraLocalization.L("studio.chat.visionOff", "Screen sharing is off. Click Screen settings above this chat, turn on Share my desktop with Sakura, then ask again after capture is ready.");
        }

        private void DeliverLocalExchange(string question, string answer)
        {
            DeliverReply(answer);
            var data = new Newtonsoft.Json.Linq.JObject { ["question"] = question, ["answer"] = answer };
            Api("/api/unity/desktop-transcript", data.ToString(Newtonsoft.Json.Formatting.None), (_, error) =>
            {
                if (error != null) StatusChanged?.Invoke("This exchange was not saved.");
            });
        }

        private IEnumerator ShowDesktopVisionHelp(int generation, string text)
        {
            yield return null;
            if (generation != chatGeneration || Mode != "Companion") yield break;
            Busy = false;
            DeliverLocalExchange(text, DesktopVisionHelp());
        }

        private IEnumerator RunAppChatAction(int generation, string text, string boneAction, SakuraChatAction action)
        {
            yield return null;
            if (generation != chatGeneration || Mode != "Companion") yield break;
            Busy = false;
            var studio = GetComponent<SakuraStudio>();
            if (studio == null) yield break;
            void Reply(string message)
            {
                if (generation == chatGeneration && Mode == "Companion") DeliverLocalExchange(text, message);
            }
            if (boneAction != null) studio.RunBoneChatAction(boneAction == "repair", Reply);
            else studio.RunAppChatAction(action, Reply);
        }

        public bool SendChat(string text, string task = null)
        {
            if (Busy || string.IsNullOrWhiteSpace(text)) return false;
            if (Mode == "VTuber") { StatusChanged?.Invoke("AI conversation stays off in VTuber mode."); return false; }
            var room = GetComponent<SakuraAvatarActions>();
            if (Mode == "Companion" && room != null && room.Sleeping)
            {
                if (!SakuraVoice.WakeFromSleep(text, GetComponent<SakuraVoice>()?.WakePhrase ?? "hey sakura", out string command))
                { StatusChanged?.Invoke("Sleeping · say wake up Sakura or your wake phrase."); return false; }
                if (!room.Act("home")) { StatusChanged?.Invoke("Use Stop & return home in Background to wake the character."); return false; }
                text = command;
                if (string.IsNullOrWhiteSpace(text)) { StatusChanged?.Invoke("Awake · ready to listen."); return true; }
            }
            if (AttachmentBusy) { StatusChanged?.Invoke("Wait for the attachment upload to finish."); return false; }
            var attachmentIds = ChatAttachments.ConvertAll(item => (string)item["id"]).ToArray();
            string boneAction = Mode == "Companion" && attachmentIds.Length == 0 ? BoneChatAction(text) : null;
            var appAction = Mode == "Companion" && attachmentIds.Length == 0 ? SakuraChatAction.Parse(text) : null;
            if (boneAction != null || appAction != null)
            {
                Busy = true;
                StartCoroutine(RunAppChatAction(++chatGeneration, text, boneAction, appAction));
                return true;
            }
            if (Mode == "Companion" && attachmentIds.Length == 0 && IsDesktopVisionRequest(text) &&
                GetComponent<SakuraScreenFeatures>()?.HasFreshFrame != true)
            {
                Busy = true;
                StartCoroutine(ShowDesktopVisionHelp(++chatGeneration, text));
                return true;
            }
            UnityEngine.Debug.Log($"[Sakura] chat submitted dsp={UnityEngine.AudioSettings.dspTime:F3}");
            recoverableText = Mode == "Companion" && attachmentIds.Length == 0 ? text : null;
            bool waveWithReply = Mode == "Companion" && attachmentIds.Length == 0 && IsDirectGreeting(text);
            pendingReply = default;
            SetAwaitingReply(true);
            Busy = true;
            StatusChanged?.Invoke("Starting AI for your reply…");
            string mode = Mode;
            int generation = ++chatGeneration;
            chatLifetime.Cancel(); chatLifetime.Dispose(); chatLifetime = new System.Threading.CancellationTokenSource();
            GetComponent<SakuraVoice>()?.StopSpeaking();
            void OnModeReady(string modeJson, string modeError)
            {
                if (mode != Mode || generation != chatGeneration) return;
                if (modeError != null) { Busy = false; ChatError(modeError); return; }
                void StartReply(string error)
                {
                    if (mode != Mode || generation != chatGeneration) return;
                    if (error != null) { Busy = false; ChatError(error); return; }
                    StartCoroutine(Chat(text, mode, generation, task, attachmentIds, waveWithReply));
                }
                if (mode == "Companion") PrepareVoiceServices(StartReply);
                else Api("/api/unity/start-services", "{}", (_, error) => StartReply(error));
            }
            if (Connected && acknowledgedRevision == modeRevision) OnModeReady(null, null);
            else
            {
                int revision = ++modeRevision;
                Api("/api/unity/mode", JsonUtility.ToJson(new ModeRequest { mode = mode, revision = revision }), (data, error) =>
                {
                    if (error == null && revision == modeRevision) acknowledgedRevision = revision;
                    OnModeReady(data, error);
                });
            }
            return true;
        }

        public void SendCameraReaction(byte[] jpeg, Action<string, string> completed = null, string question = null)
        {
            if (VtuberEdition || Mode != "Companion") { completed?.Invoke(null, "Camera observations are available in Companion mode."); return; }
            if (jpeg == null || jpeg.Length < 4 || jpeg.Length > 900_000) { completed?.Invoke(null, "Camera image is empty or too large."); return; }
            if (Busy) { completed?.Invoke(null, "Wait for the current reply to finish."); return; }
            string mode = Mode; int generation = ++chatGeneration;
            Busy = true; StatusChanged?.Invoke("Looking through the camera…");
            chatLifetime.Cancel(); chatLifetime.Dispose(); chatLifetime = new System.Threading.CancellationTokenSource();
            Api("/api/unity/start-services", "{}", (_, error) =>
            {
                if (mode != Mode || generation != chatGeneration) return;
                if (error != null) { Busy = false; completed?.Invoke(null, error); return; }
                StartCoroutine(CameraReaction(Convert.ToBase64String(jpeg), mode, generation, completed, question));
            });
        }

        private IEnumerator CameraReaction(string cameraImage, string mode, int generation, Action<string, string> completed, string question)
        {
            using (var request = Request("/api/chat"))
            {
                activeChat = request;
                request.method = "POST"; request.timeout = 600;
                var payload = new Newtonsoft.Json.Linq.JObject
                {
                    ["text"] = question ?? "Optional camera comment",
                    ["camera_image"] = cameraImage,
                    [question == null ? "camera_reaction" : "camera_question"] = true,
                    ["defer_audio"] = true
                };
                request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(payload.ToString(Newtonsoft.Json.Formatting.None)));
                request.SetRequestHeader("Content-Type", "application/json");
                yield return request.SendWebRequest();
                if (activeChat == request) activeChat = null;
                if (Mode != mode || generation != chatGeneration) yield break;
                Busy = false;
                if (request.result != UnityWebRequest.Result.Success) { string failure = ResponseError(request.downloadHandler?.text, request.error); completed?.Invoke(null, failure); yield break; }
                Newtonsoft.Json.Linq.JObject reply;
                try { reply = Newtonsoft.Json.Linq.JObject.Parse(request.downloadHandler.text); }
                catch (Newtonsoft.Json.JsonException) { completed?.Invoke(null, "The backend returned an invalid camera response."); yield break; }
                string text = reply.Value<string>("reply");
                if (string.IsNullOrWhiteSpace(text)) { completed?.Invoke(null, reply.Value<string>("error") ?? "The selected model returned no camera observation."); yield break; }
                pendingReply = (text, false);
                ReplyDataReceived?.Invoke(reply);
                string spoken = reply.Value<string>("speech_reply") ?? text;
                Api("/api/tts/speak", JsonUtility.ToJson(new ChatRequest { text = spoken }), (json, error) =>
                {
                    if (mode != Mode || generation != chatGeneration) return;
                    if (error != null) { StatusChanged?.Invoke("Camera observation ready; speech unavailable: " + error); ReleasePendingReply(); return; }
                    try
                    {
                        var speech = Newtonsoft.Json.Linq.JObject.Parse(json);
                        string audio = speech.Value<string>("audio");
                        if (ValidAudioPath(audio)) PublishSpokenReply(audio, reply, speech);
                        else { StatusChanged?.Invoke("Camera observation ready; speech unavailable."); ReleasePendingReply(); }
                    }
                    catch (Newtonsoft.Json.JsonException) { ReleasePendingReply(); }
                });
                completed?.Invoke(text, null);
            }
        }

        public void InterruptChat()
        {
            recoverableText = null;
            chatGeneration++;
            chatLifetime.Cancel();
            CancelScreenReaction();
            activeChat?.Abort(); activeChat = null;
            pendingReply = default;
            SetAwaitingReply(false);
            Busy = false;
        }

        private void SetAwaitingReply(bool awaiting)
        {
            if (AwaitingReply == awaiting) return;
            AwaitingReply = awaiting;
            AwaitingReplyChanged?.Invoke(awaiting);
        }

        private void DeliverReply(string text)
        {
            recoverableText = null;
            SetAwaitingReply(false);
            ReplyReceived?.Invoke(text);
        }

        private void ChatError(string error) { RestoreInterruptedText(); UnityEngine.Debug.LogWarning("[Sakura] chat failed: " + error); StatusChanged?.Invoke(error); DeliverReply("I could not reply: " + error); }

        public bool ReceivePhoneReply(string text)
        {
            if (VtuberEdition || Mode != "Companion" || string.IsNullOrWhiteSpace(text) || text.Length > 32768) return false;
            // The phone owns speech playback and the backend already saved this turn.
            DeliverReply(text);
            StatusChanged?.Invoke("Phone conversation synced.");
            return true;
        }

        public void LoadChatHistory(long before, Action<Newtonsoft.Json.Linq.JArray, long, string> completed)
        {
            Api("/api/unity/desktop-transcript?before=" + before, null, (json, error) =>
            {
                if (error != null) { completed(null, 0, error); return; }
                Newtonsoft.Json.Linq.JArray items;
                long next;
                try
                {
                    var history = Newtonsoft.Json.Linq.JObject.Parse(json);
                    items = history["messages"] as Newtonsoft.Json.Linq.JArray;
                    if (items == null || !long.TryParse(history["before"]?.ToString(), out next) ||
                        next < 0 || (before > 0 && next >= before))
                        throw new Newtonsoft.Json.JsonException();
                }
                catch (Newtonsoft.Json.JsonException)
                {
                    completed(null, 0, "Unreadable conversation history.");
                    return;
                }
                completed(items, next, null);
            });
        }

        public void UploadAudio(byte[] wav, Action<string, string> completed)
        {
            if (Mode != "Companion") { completed(null, "Voice conversation is available in Companion mode."); return; }
            if (wav == null || wav.Length < 44 || wav.Length > 20 * 1024 * 1024) { completed(null, "Audio must be a nonempty WAV under 20 MB."); return; }
            int generation = chatGeneration;
            PrepareVoiceServices(error =>
            {
                if (error != null) completed(null, error);
                else if (Mode != "Companion" || generation != chatGeneration) completed(null, "Mode changed before recognition.");
                else StartCoroutine(RecognizeAudio(wav, completed));
            });
        }

        public void WarmVoiceServices()
        {
            if (Connected && Mode == "Companion") PrepareVoiceServices(null);
        }

        public void NotifyRendererReady()
        {
            var connection = identity;
            if (!Connected || connection == null || Mode != "Companion" || rendererReadyConnection == connection ||
                Time.unscaledTime < rendererReadyRetryAfter) return;
            rendererReadyConnection = connection;
            void Retry()
            {
                if (rendererReadyConnection != connection) return;
                rendererReadyConnection = null;
                rendererReadyRetryAfter = Time.unscaledTime + 5f;
            }
            PrepareVoiceServices(error =>
            {
                if (error != null || Mode != "Companion" || identity != connection) { Retry(); return; }
                Api("/api/renderer/ready", "{}", (_, failure) => { if (failure != null) Retry(); });
            });
        }

        private void PrepareVoiceServices(Action<string> completed)
        {
            var connection = identity;
            if (!Connected || connection == null)
            {
                if (completed != null) Api("/api/unity/start-services", "{}", (_, error) => completed(error));
                return;
            }
            if (warmedVoice == connection) { completed?.Invoke(null); return; }
            if (warmingVoice == connection) { voiceWarmWaiter += completed; return; }
            var interrupted = voiceWarmWaiter;
            warmingVoice = connection;
            voiceWarmWaiter = completed;
            interrupted?.Invoke("Sakura reconnected before voice services were ready.");
            Api("/api/unity/start-services", "{}", (_, error) =>
            {
                if (warmingVoice != connection) return;
                var ready = voiceWarmWaiter;
                voiceWarmWaiter = null; warmingVoice = null;
                if (identity != connection) { ready?.Invoke("Sakura reconnected before voice services were ready."); return; }
                if (error == null && Mode == "Companion") warmedVoice = connection;
                ready?.Invoke(error);
            });
        }

        private IEnumerator RecognizeAudio(byte[] wav, Action<string, string> completed)
        {
            var form = new WWWForm(); form.AddBinaryData("audio", wav, "speech.wav", "audio/wav");
            using (var request = Request("/api/stt"))
            {
                request.method = "POST"; request.uploadHandler = new UploadHandlerRaw(form.data);
                foreach (var header in form.headers) request.SetRequestHeader(header.Key, header.Value);
                yield return request.SendWebRequest();
                if (request.result == UnityWebRequest.Result.Success) completed(request.downloadHandler.text, null);
                else
                {
                    completed(null, ResponseError(request.downloadHandler?.text, request.error));
                }
            }
        }

        public static bool ValidAudioPath(string relative) => relative != null && Regex.IsMatch(relative, @"\A/audio/[A-Za-z0-9_-]+\.(?:wav|mp3|ogg)\z", RegexOptions.IgnoreCase);

        public static string ResponseError(string json, string fallback)
        {
            if (!string.IsNullOrWhiteSpace(json))
            {
                try
                {
                    var reply = Newtonsoft.Json.Linq.JObject.Parse(json);
                    foreach (string key in new[] { "error", "detail" })
                        if (reply[key]?.Type == Newtonsoft.Json.Linq.JTokenType.String && !string.IsNullOrWhiteSpace((string)reply[key])) return (string)reply[key];
                }
                catch (Newtonsoft.Json.JsonException) { }
            }
            return string.IsNullOrWhiteSpace(fallback) ? "The backend returned no response. Check the selected model and retry." : fallback;
        }

        public void DownloadAudio(string relative, Action<AudioClip, string> completed)
        {
            if (!Connected || !ValidAudioPath(relative)) { completed(null, "Speech must come from Sakura’s local audio folder."); return; }
            StartCoroutine(GetSpeechAudio(relative, completed));
        }

        private IEnumerator GetSpeechAudio(string relative, Action<AudioClip, string> completed)
        {
            AudioType type = relative.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) ? AudioType.MPEG : relative.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase) ? AudioType.OGGVORBIS : AudioType.WAV;
            using (var request = UnityWebRequestMultimedia.GetAudioClip("http://127.0.0.1:" + identity.port + relative, type))
            {
                request.redirectLimit = 0; request.timeout = 120;
                request.SetRequestHeader("X-Sakura-Desktop", identity.token);
                request.SetRequestHeader("Origin", "http://127.0.0.1:" + identity.port);
                yield return request.SendWebRequest();
                if (request.result != UnityWebRequest.Result.Success) completed(null, request.error);
                else completed(DownloadHandlerAudioClip.GetContent(request), null);
            }
        }

        private IEnumerator Chat(string text, string mode, int generation, string task, string[] attachmentIds, bool waveWithReply)
        {
            Busy = true;
            StatusChanged?.Invoke("Preparing reply…");
            using (var request = Request("/api/chat"))
            {
                activeChat = request;
                request.method = "POST";
                // A cold local model can take well over two minutes to answer the first message.
                request.timeout = 600;
                var payload = Newtonsoft.Json.Linq.JObject.FromObject(new ChatRequest { text = text, surface = mode == "Agent" ? "agent" : "companion", agent_task = mode == "Agent" ? task : null });
                if (attachmentIds.Length > 0) payload["attachments"] = new Newtonsoft.Json.Linq.JArray(attachmentIds);
                if (mode == "Companion" && !IsDirectGreeting(text))
                    GetComponent<SakuraScreenFeatures>()?.AddChatContext(payload);
                if (mode == "Companion" && attachmentIds.Length == 0 && IsDesktopVisionRequest(text) && payload["screen_image"] == null)
                {
                    activeChat = null;
                    Busy = false;
                    DeliverLocalExchange(text, DesktopVisionHelp());
                    yield break;
                }
                var actions = GetComponent<SakuraAvatarActions>();
                var viewport = GetComponent<SakuraAvatarViewport>();
                if (mode == "Companion" && viewport != null)
                {
                    payload["avatar_model"] = viewport.LoadedModelPath;
                    payload["avatar_format"] = viewport.LoadedFormat;
                    bool canDance = viewport.HasAvatar && viewport.LoadedFormat != "Live2D";
                    payload["avatar_can_dance"] = canDance;
                    // Without these flags the backend never attaches avatar_motion to a reply.
                    bool canGesture = canDance && actions != null && actions.CanGesture;
                    payload["avatar_can_greet"] = canGesture && !waveWithReply;
                    payload["avatar_can_chest_tap"] = canGesture;
                    if (actions != null)
                    {
                        payload["room_context"] = actions.Context;
                        payload["avatar_room"] = new Newtonsoft.Json.Linq.JArray(actions.Capabilities);
                        if (actions.RoomEnabled && IsRoomQuestion(text))
                        {
                            string frame = viewport.CaptureVisionFrame();
                            if (frame != null)
                            {
                                payload["screen_image"] = frame;
                                payload.Remove("screen_frames");
                                payload["screen_source"] = "virtual_room";
                            }
                        }
                    }
                    if (payload["screen_image"] != null && payload["screen_source"] == null
                        && Regex.IsMatch(text, @"\b(?:your|ur|hair|eyes?|clothes|outfit|avatar|appearance|that girl)\b|बाल|आँख|कपड़े", RegexOptions.IgnoreCase))
                        payload["avatar_image"] = viewport.CaptureVisionFrame();
                }
                request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(payload.ToString(Newtonsoft.Json.Formatting.None)));
                request.SetRequestHeader("Content-Type", "application/json");
                yield return request.SendWebRequest();
                if (activeChat == request) activeChat = null;
                if (Mode != mode || generation != chatGeneration) yield break;
                Busy = false;
                if (request.result != UnityWebRequest.Result.Success)
                {
                    ChatError(ResponseError(request.downloadHandler?.text, request.error)); yield break;
                }
                ChatResponse response = null;
                try { response = JsonUtility.FromJson<ChatResponse>(request.downloadHandler.text); }
                catch (ArgumentException) { }
                if (response == null) ChatError("The backend returned an invalid response.");
                else if (!string.IsNullOrWhiteSpace(response.error)) ChatError(response.error);
                else if (string.IsNullOrWhiteSpace(response.reply)) ChatError("The selected model returned an empty reply.");
                else
                {
                    var reply = Newtonsoft.Json.Linq.JObject.Parse(request.downloadHandler.text);
                    if (mode == "Companion" && reply["avatar_model"] != null)
                    {
                        Busy = true;
                        var load = ApplyModelSelection(reply, chatLifetime.Token);
                        while (!load.IsCompleted) yield return null;
                        if (mode != Mode || generation != chatGeneration) yield break;
                        Busy = false;
                        response.reply = load.IsFaulted ? "The outfit did not load. Please choose it in Models." : load.Result;
                        response.speech_reply = response.reply;
                        reply["reply"] = response.reply;
                    }
                    ChatAttachments.RemoveAll(item => Array.IndexOf(attachmentIds, (string)item["id"]) >= 0);
                    AttachmentsChanged?.Invoke();
                    if (mode == "Companion")
                    {
                        // Keep the gesture with this reply until playback or text-only fallback.
                        if ((string)reply["avatar_motion"] == "greeting_wave")
                        {
                            waveWithReply = true;
                            reply.Remove("avatar_motion");
                        }
                        pendingReply = (null, waveWithReply);
                    }
                    DeliverReply(response.reply);
                    UnityEngine.Debug.Log($"[Sakura] chat text ready dsp={UnityEngine.AudioSettings.dspTime:F3}");
                    StatusChanged?.Invoke((bool?)reply["transcript_unsaved"] == true
                        ? "Reply received, but this exchange could not be saved." : "Ready");
                    ReplyDataReceived?.Invoke(reply);
                    if (mode != "Companion") yield break;
                    if (Quiet) { ReleasePendingReply(); yield break; }
                    Api("/api/tts/speak", JsonUtility.ToJson(new SpeechStartRequest { text = string.IsNullOrWhiteSpace(response.speech_reply) ? response.reply : response.speech_reply }), (json, error) =>
                    {
                        if (mode != Mode || generation != chatGeneration) return;
                        if (error != null) { UnityEngine.Debug.LogWarning("[Sakura] speech request failed: " + error); StatusChanged?.Invoke("Reply ready; speech unavailable: " + error); ReleasePendingReply(); return; }
                        try
                        {
                            var speech = Newtonsoft.Json.Linq.JObject.Parse(json);
                            var audio = speech.Value<string>("audio");
                            if (ValidAudioPath(audio))
                            {
                                UnityEngine.Debug.Log("[Sakura] speech response " + audio);
                                var voice = GetComponent<SakuraVoice>();
                                string rest = speech.Value<string>("continuation");
                                if (!string.IsNullOrEmpty(rest)) voice?.SetSpeechCaption(speech.Value<string>("first_text"));
                                PublishSpokenReply(audio, reply, speech);
                                if (!string.IsNullOrEmpty(rest) && voice != null && voice.isActiveAndEnabled)
                                {
                                    voice.QueueContinuation(rest, speech["performance"]?["key"]?.ToString(),
                                        () => generation == chatGeneration && mode == Mode);
                                }
                            }
                            else { StatusChanged?.Invoke("Reply ready; speech unavailable: " + (speech.Value<string>("voice_notice") ?? "the voice service returned no audio.")); ReleasePendingReply(); }
                        }
                        catch (Exception) { UnityEngine.Debug.LogWarning("[Sakura] speech response unreadable: " + json); StatusChanged?.Invoke("Reply ready; invalid speech response."); ReleasePendingReply(); }
                    });
                }
            }
        }

        private void PublishSpokenReply(string audio, Newtonsoft.Json.Linq.JObject reply, Newtonsoft.Json.Linq.JObject speech)
        {
            var performance = speech["performance"] as Newtonsoft.Json.Linq.JObject;
            string visualMood = performance?.Value<string>("emotion");
            if (string.IsNullOrEmpty(visualMood) || visualMood == "neutral") visualMood = reply.Value<string>("emotion");
            string mood = reply["avatar_expression"] != null ? null : visualMood ?? "neutral";
            if (AudioReplyReceived == null) ReleasePendingReply();
            else AudioReplyReceived.Invoke(audio, mood);
        }

        public async System.Threading.Tasks.Task<string> ApplyModelSelection(Newtonsoft.Json.Linq.JObject reply, System.Threading.CancellationToken cancellation = default)
        {
            if (Mode != "Companion" || VtuberEdition) return "Character changes through chat are available in Companion mode.";
            var viewport = GetComponent<SakuraAvatarViewport>();
            if (viewport == null || viewport.Loading) return "A character is already loading. Please try again when it finishes.";
            string model = reply?["avatar_model"]?.Type == Newtonsoft.Json.Linq.JTokenType.String ? (string)reply["avatar_model"] : null;
            try
            {
                SakuraAvatarViewport.ResolveCharacterPath(SourceFolder, model);
                await viewport.LoadModel(SourceFolder, model, cancellation);
                cancellation.ThrowIfCancellationRequested();
                if (viewport.LoadedModelPath != model || viewport.LastImportError != null || !viewport.HasAvatar)
                    return "The outfit did not load: " + (viewport.LastImportError ?? "The requested character could not be loaded.");
                return "Changed to " + System.IO.Path.GetFileName(model).Replace(".model3.json", "").Replace(".pmx", "").Replace(".vrm", "") + ".";
            }
            catch (Exception) { return "The outfit did not load. Choose an installed character in Models."; }
        }

        public static bool IsRoomQuestion(string text) => Regex.IsMatch(text ?? "", @"\b(?:room|surroundings|where (?:are|do) (?:you|u) (?:live|stay)?|look around)\b|कमरा|कमरे", RegexOptions.IgnoreCase);

        private void OnDestroy()
        {
            shuttingDown = true;
            chatLifetime.Cancel(); chatLifetime.Dispose();
            foreach (var process in new[] { server, catalogProcess, importProcess, modelToolProcess })
            {
                if (process == null) continue;
                try
                {
                    if (!process.HasExited)
                    {
                        process.StandardInput.Close();
                        if (!process.WaitForExit(1500)) process.Kill();
                    }
                }
                catch (InvalidOperationException) { }
                process.Dispose();
            }
            identity = null; agentToken = null;
        }
    }
}
