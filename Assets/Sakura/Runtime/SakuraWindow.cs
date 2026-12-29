using System;
using System.Collections;
using System.Runtime.InteropServices;
using UnityEngine;

namespace Sakura.Unity
{
    public sealed partial class SakuraWindow : MonoBehaviour
    {
        private bool startupChooser;
        public const float StartupDesignWidth = 620f;
        public const float StartupDesignHeight = 695f;
        public const float StartupBodyWidth = 618f;
        public const float StartupBodyHeight = 692f;
        public const string WindowsStartupArgument = "--windows-startup";

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        private const string WindowsRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string WindowsStartupName = "Sakura Companion";
        private const int WindowsRunCommandLimit = 260;
        private static readonly IntPtr CurrentUser = new IntPtr(unchecked((int)0x80000001));
        private static string QuotedExecutablePath =>
            "\"" + System.IO.Path.GetFullPath(Environment.GetCommandLineArgs()[0]) + "\"";

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegGetValueW")]
        private static extern int ReadRegistryString(IntPtr key, string path, string name, uint flags,
            IntPtr type, [Out] byte[] value, ref uint bytes);

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, EntryPoint = "SHSetValueW")]
        private static extern int WriteRegistryString(IntPtr key, string path, string name, uint type, string value, uint bytes);

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, EntryPoint = "SHDeleteValueW")]
        private static extern int DeleteRegistryValue(IntPtr key, string path, string name);

        public static bool IsWindowsStartupRegistered()
        {
            const uint readStringOnly = 2;
            var buffer = new byte[(WindowsRunCommandLimit + 1) * sizeof(char)];
            uint bytes = (uint)buffer.Length;
            int result = ReadRegistryString(CurrentUser, WindowsRunKey, WindowsStartupName, readStringOnly, IntPtr.Zero, buffer, ref bytes);
            if (result == 2 || result == 234) return false;
            if (result != 0) throw new InvalidOperationException($"Could not read Windows startup settings ({result}).");
            string registered = System.Text.Encoding.Unicode.GetString(buffer, 0, (int)bytes).TrimEnd('\0');
            string executable = QuotedExecutablePath;
            return string.Equals(registered, executable, StringComparison.OrdinalIgnoreCase)
                || string.Equals(registered, executable + " " + WindowsStartupArgument, StringComparison.OrdinalIgnoreCase);
        }

        public static void SetWindowsStartup(bool enabled)
        {
            if (!enabled && !IsWindowsStartupRegistered()) return;
            string command = QuotedExecutablePath + " " + WindowsStartupArgument;
            if (enabled && command.Length > WindowsRunCommandLimit)
                throw new InvalidOperationException("The Sakura executable path is too long for Windows startup.");
            const uint stringValue = 1;
            int result = enabled
                ? WriteRegistryString(CurrentUser, WindowsRunKey, WindowsStartupName, stringValue, command, (uint)(command.Length + 1) * sizeof(char))
                : DeleteRegistryValue(CurrentUser, WindowsRunKey, WindowsStartupName);
            if (result != 0 && (enabled || result != 2))
                throw new InvalidOperationException($"Could not update Windows startup settings ({result}).");
        }
#endif
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        // Invoked from SakuraWindowTransparency.Update() only in the Windows player.
        public event Action<bool> VisibilityShortcut;
        public event Action CommandShortcut;
#endif
        public Vector2Int DisplayWorkArea
        {
            get
            {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
                if (TryWorkArea(out var work) && work.right > work.left && work.bottom > work.top)
                    return new Vector2Int(work.right - work.left, work.bottom - work.top);
#endif
                int width = Display.main.systemWidth > 0 ? Display.main.systemWidth : Screen.width;
                int height = Display.main.systemHeight > 0 ? Display.main.systemHeight : Screen.height;
                return new Vector2Int(Mathf.Max(1, width), Mathf.Max(1, height));
            }
        }
        public static float StartupChooserScale(Vector2Int workArea)
        {
            float availableWidth = Mathf.Max(360f, workArea.x - 32f);
            float availableHeight = Mathf.Max(420f, workArea.y - 48f);
            return Mathf.Clamp(Mathf.Min(availableWidth / StartupBodyWidth, availableHeight / StartupBodyHeight), .65f, 1.25f);
        }
        public bool IsMinimized
        {
            get
            {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
                return handle != IntPtr.Zero && IsIconic(handle);
#else
                return false;
#endif
            }
        }
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegGetValueW")]
        private static extern int ReadRegistryValue(IntPtr key, string path, string name, uint flags, IntPtr type, out uint value, ref uint bytes);
#endif
        public static bool SystemUsesLightTheme()
        {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            uint bytes = 4;
            return ReadRegistryValue(CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0x10, IntPtr.Zero, out uint value, ref bytes) == 0 && value != 0;
#else
            return false;
#endif
        }
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        private IntPtr handle;
        [StructLayout(LayoutKind.Sequential)] struct Point { public int x, y; }
        [StructLayout(LayoutKind.Sequential)] struct Rectangle { public int left, top, right, bottom; }
        [StructLayout(LayoutKind.Sequential)] struct Placement
        { public int length, flags, show; public Point minimum, maximum; public Rectangle normal; }
        Placement startupPlacement;
        bool restoreStartup;
        IntPtr styledHandle;
        IntPtr roundedStartupWindow;
        int roundedStartupWidth, roundedStartupHeight;
        IntPtr shortcutWindow;
        bool closing, quitting;
        bool saveClosingPlacement;
        Placement closingPlacement;
        const string WorkspacePlacement = "sakura.workspace-placement";
        const uint WindowClose = 0x0010, WindowDestroyed = 0x0082;
        static readonly UIntPtr ShortcutSubclassId = new UIntPtr(1);
        delegate IntPtr WindowSubclass(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data);
        WindowSubclass shortcutCallback;
        [DllImport("comctl32.dll")] static extern bool SetWindowSubclass(IntPtr window, WindowSubclass callback, UIntPtr id, UIntPtr data);
        [DllImport("comctl32.dll")] static extern bool RemoveWindowSubclass(IntPtr window, WindowSubclass callback, UIntPtr id);
        [DllImport("comctl32.dll")] static extern IntPtr DefSubclassProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] static extern short GetKeyState(int virtualKey);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterWindowMessageW")]
        private static extern uint RegisterWindowMessage(string name);
        static readonly uint ForwardedTransparencyMessage = RegisterWindowMessage("SoulOfSwords.Sakura.ToggleTransparency");
        [DllImport("user32.dll")] private static extern IntPtr GetActiveWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern bool FlashWindow(IntPtr window, bool invert);
        [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")] private static extern IntPtr GetStyle(IntPtr window,int index);
        [DllImport("user32.dll",EntryPoint="SetWindowLongPtrW")] private static extern IntPtr SetStyle(IntPtr window,int index,IntPtr value);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int ellipseWidth, int ellipseHeight);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr value);
        [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr window, IntPtr region, bool redraw);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window,int command);
        [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window,uint message,IntPtr wParam,IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr window, ref Placement placement);
        [DllImport("user32.dll")] private static extern bool SetWindowPlacement(IntPtr window, ref Placement placement);
        [StructLayout(LayoutKind.Sequential)]
        struct MonitorInfo { public int size; public Rectangle monitor, work; public uint flags; }
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
        [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

        bool TryWorkArea(out Rectangle area)
        {
            var info = new MonitorInfo { size = Marshal.SizeOf<MonitorInfo>() };
            bool found = GetMonitorInfo(MonitorFromWindow(handle, 2), ref info);
            area = info.work;
            return found;
        }
#endif
        internal void FocusAgentWindow(IntPtr target)
        {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            // Let Windows negotiate focus from the active Sakura window. If the
            // person has switched apps during planning, leave their focus alone.
            if (IsPlayerWindow(GetForegroundWindow()) && IsWindow(target))
                SetForegroundWindow(target);
#endif
        }

        private IEnumerator Start()
        {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            for(int attempt = 0; attempt < 60 && handle == IntPtr.Zero; attempt++) { handle = FindPlayerWindow(); yield return null; }
            if(handle != IntPtr.Zero)
                RestoreAndActivateWindow();
#else
            yield break;
#endif
        }
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        IntPtr restoredHandle;
        void RestoreAndActivateWindow()
        {
            if (quitting || restoredHandle == handle || !IsPlayerWindow(handle)) return;
            restoredHandle = handle;
            ApplyBorderless();
            RestoreWorkspacePlacement();
            ShowWindow(handle, 9);
            // Respect Windows foreground restrictions. Signal the taskbar if the user is in another app.
            if (GetForegroundWindow() != handle && !SetForegroundWindow(handle))
                FlashWindow(handle, true);
            if (WorkspacePinned) SetTopmost(true);
            RefreshTransparency();
            if (startupChooser) SetStartupChooser(true);
        }

        // Unity can replace its splash window with the player window after the
        // first frames, and maximizing can restore the native caption. Keep the
        // native frame removed so the in-app header is the only title bar.
        void MaintainWindowFrame()
        {
            if (quitting) return;
            if (handle == IntPtr.Zero || !IsPlayerWindow(handle))
            {
                handle = FindPlayerWindow();
                if (handle != IntPtr.Zero) RestoreAndActivateWindow();
            }
            if (handle == IntPtr.Zero) return;
            long style = GetStyle(handle, -16).ToInt64();
            if (handle != styledHandle || (style & 0x00C00000L) != 0) ApplyBorderless();
            AttachVisibilityShortcuts();
            UpdateStartupCorners();
        }

        void UpdateStartupCorners()
        {
            if (!startupChooser)
            {
                if (roundedStartupWindow == handle && SetWindowRgn(handle, IntPtr.Zero, true) == 0) return;
                roundedStartupWindow = IntPtr.Zero;
                return;
            }
            if (!GetWindowRect(handle, out var bounds)) return;
            int width = bounds.right - bounds.left;
            int height = bounds.bottom - bounds.top;
            if (width <= 0 || height <= 0 || (roundedStartupWindow == handle &&
                roundedStartupWidth == width && roundedStartupHeight == height)) return;

            int diameter = Mathf.RoundToInt(48 * Mathf.Clamp(width / StartupDesignWidth, .65f, 1.25f));
            IntPtr region = CreateRoundRectRgn(0, 0, width + 1, height + 1, diameter, diameter);
            if (region == IntPtr.Zero) return;
            // Windows owns the region after SetWindowRgn succeeds.
            if (SetWindowRgn(handle, region, true) == 0) { DeleteObject(region); return; }
            roundedStartupWindow = handle;
            roundedStartupWidth = width;
            roundedStartupHeight = height;
        }

        void ApplyBorderless()
        {
            if (handle == IntPtr.Zero) return;
            AttachVisibilityShortcuts();
            SetStyle(handle, -16, new IntPtr(GetStyle(handle, -16).ToInt64() & ~0x00C00000L));
            int noBorder = -2; // DWMWA_COLOR_NONE on Windows 11. Older Windows ignores attribute 34.
            DwmSetWindowAttribute(handle, 34, ref noBorder, sizeof(int));
            SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0, 0x0020 | 0x0001 | 0x0002 | 0x0004 | 0x0010);
            styledHandle = handle;
        }

        [DllImport("user32.dll", EntryPoint = "PostMessageW")]
        static extern bool PostCloseMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

        void AttachVisibilityShortcuts()
        {
            if (closing || quitting || shortcutWindow == handle) return;
            RemoveVisibilityShortcuts();
            if (shortcutWindow != IntPtr.Zero) return;
            shortcutCallback ??= VisibilityKeyMessage;
            if (SetWindowSubclass(handle, shortcutCallback, ShortcutSubclassId, UIntPtr.Zero)) shortcutWindow = handle;
        }

        IntPtr VisibilityKeyMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data)
        {
            // Windows can destroy the HWND after Unity has torn down managed callbacks.
            if (message == WindowClose || message == WindowDestroyed)
            {
                if (message == WindowClose) closing = true;
                bool removed = RemoveWindowSubclass(window, shortcutCallback, id);
                if (shortcutWindow == window && (removed || message == WindowDestroyed)) shortcutWindow = IntPtr.Zero;
                // DefSubclassProc can tear down Mono before this managed callback returns.
                // Requeue the native close only after detaching, so it cannot recurse here.
                if (message == WindowClose)
                {
                    if (!removed || !PostCloseMessage(window, message, wParam, lParam))
                        System.Threading.Interlocked.Exchange(ref pendingClose, 1);
                    return IntPtr.Zero;
                }
                return DefSubclassProc(window, message, wParam, lParam);
            }
            // WS_THICKFRAME reserves an accent-coloured top strip even without a caption.
            // Keep native side/bottom hit testing and the maximized work-area insets.
            if (message == 0x0083 && lParam != IntPtr.Zero && !IsZoomed(window)) // WM_NCCALCSIZE
            {
                int top = Marshal.ReadInt32(lParam, sizeof(int));
                DefSubclassProc(window, message, wParam, lParam);
                Marshal.WriteInt32(lParam, sizeof(int), top);
                return IntPtr.Zero;
            }
            if (message == 0x0084 && !IsZoomed(window) && (GetStyle(window, -16).ToInt64() & ResizeFrame) != 0)
            {
                var hit = DefSubclassProc(window, message, wParam, lParam);
                if (hit == new IntPtr(1) && GetWindowRect(window, out var rect))
                {
                    int y = unchecked((short)(lParam.ToInt64() >> 16));
                    if (y >= rect.top && y - rect.top < Math.Max(3, (int)GetDpiForWindow(window) / 24))
                        return new IntPtr(12); // HTTOP
                }
                return hit;
            }
            long key = wParam.ToInt64();
            if (!startupChooser && ForwardedTransparencyMessage != 0 && message == ForwardedTransparencyMessage)
                visibilityRequest = 2;
            else if (message == 0x0100 && !startupChooser && (key == 'H' || key == 'T') &&
                (lParam.ToInt64() & (1L << 30)) == 0 && GetKeyState(0x11) < 0 && GetKeyState(0x10) < 0 && GetKeyState(0x12) >= 0)
                visibilityRequest = key == 'T' ? 2 : 1;
            else if (message == 0x0100 && !startupChooser && key == 'K' &&
                (lParam.ToInt64() & (1L << 30)) == 0 && GetKeyState(0x11) < 0 && GetKeyState(0x10) >= 0 && GetKeyState(0x12) >= 0)
                commandRequest = 1;
            return DefSubclassProc(window, message, wParam, lParam);
        }

        int visibilityRequest, commandRequest, pendingClose;
        void RemoveVisibilityShortcuts()
        {
            if (shortcutWindow != IntPtr.Zero &&
                (!IsWindow(shortcutWindow) || RemoveWindowSubclass(shortcutWindow, shortcutCallback, ShortcutSubclassId)))
                shortcutWindow = IntPtr.Zero;
        }

        void RestoreWorkspacePlacement()
        {
            if (SakuraInstances.IsSecondary) return;
            if (!TryWorkArea(out var work)) return;
            int workWidth = work.right - work.left;
            int workHeight = work.bottom - work.top;
            int width = Math.Min(1260, workWidth * 85 / 100);
            int height = Math.Min(900, workHeight * 85 / 100);
            var saved = PlayerPrefs.GetString(WorkspacePlacement, "").Split(',');
            if (saved.Length == 5 && int.TryParse(saved[0], out int left) && int.TryParse(saved[1], out int top)
                && int.TryParse(saved[2], out int right) && int.TryParse(saved[3], out int bottom)
                && right > left && bottom > top && right - left >= Math.Min(720, width)
                && right - left < workWidth && bottom - top < workHeight)
            {
                var placement = new Placement
                {
                    length = Marshal.SizeOf<Placement>(),
                    show = 1,
                    normal = new Rectangle { left = left, top = top, right = right, bottom = bottom }
                };
                if (SetWindowPlacement(handle, ref placement) && GetWindowRect(handle, out var bounds) &&
                    TryWorkArea(out work) && bounds.left >= work.left && bounds.top >= work.top &&
                    bounds.right <= work.right && bounds.bottom <= work.bottom) return;
                if (!TryWorkArea(out work)) return;
                workWidth = work.right - work.left;
                workHeight = work.bottom - work.top;
                width = Math.Min(1260, workWidth * 85 / 100);
                height = Math.Min(900, workHeight * 85 / 100);
            }
            if (IsZoomed(handle)) ShowWindow(handle, 9);
            SetWindowPos(handle, IntPtr.Zero, work.left + (workWidth - width) / 2,
                work.top + (workHeight - height) / 2, width, height, 0x0004 | 0x0010);
        }

        void HideForShutdown(IntPtr window)
        {
            if (quitting || window == IntPtr.Zero) return;
            quitting = true;
            RemoveVisibilityShortcuts();

            // Capture the workspace before SW_HIDE can change its show state.
            closingPlacement = new Placement { length = Marshal.SizeOf<Placement>() };
            saveClosingPlacement = !SakuraInstances.IsSecondary &&
                (restoreStartup || GetWindowPlacement(window, ref closingPlacement));
            if (restoreStartup) closingPlacement = startupPlacement;
            if (Outside) closingPlacement = outsidePlacement;
            ShowWindow(window, 0);
        }

        void OnApplicationQuit()
        {
            HideForShutdown(IsPlayerWindow(handle) ? handle : FindPlayerWindow());
#if SAKURA_PREVIEW_VERIFY && UNITY_STANDALONE_WIN && !UNITY_EDITOR
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "--sakura-verify-layout") >= 0)
                saveClosingPlacement = false;
#endif
            var area = closingPlacement.normal;
            if (saveClosingPlacement && area.right > area.left && area.bottom > area.top)
            {
                PlayerPrefs.SetString(WorkspacePlacement, $"{area.left},{area.top},{area.right},{area.bottom},{closingPlacement.show}");
                PlayerPrefs.Save();
            }
            RemoveVisibilityShortcuts();
        }
#endif
        internal void RequestQuit()
        {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            HideForShutdown(IsPlayerWindow(handle) ? handle : FindPlayerWindow());
#endif
            Application.Quit();
        }

        public bool Topmost { get; private set; }
        /// <summary>Keeps the compact companion widget above every other window.</summary>
        public void SetTopmost(bool on)
        {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            if (!IsPlayerWindow(handle)) handle = FindPlayerWindow();
            if (handle == IntPtr.Zero) return;
            // HWND_TOPMOST / HWND_NOTOPMOST without moving or resizing the window.
            SetWindowPos(handle, new IntPtr(on ? -1 : -2), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
#endif
            Topmost = on;
        }
        public void Minimize(bool compactCompanion = false)
        {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            if (handle == IntPtr.Zero) return;
            if (!compactCompanion) { ShowWindow(handle, 6); return; }
            if (!TryWorkArea(out var work)) return;
            int width = Math.Min(460, work.right - work.left);
            int height = Math.Min(760, work.bottom - work.top);
            if (IsZoomed(handle)) ShowWindow(handle, 9);
            SetWindowPos(handle, IntPtr.Zero, Math.Max(work.left, work.right - width - 12),
                Math.Max(work.top, work.bottom - height - 12), width, height, 0x0004 | 0x0010);
            ApplyBorderless();
            SetTopmost(true);
#endif
        }
        public void SetStartupChooser(bool visible)
        {
            startupChooser = visible;
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            if (handle == IntPtr.Zero) return;
            if (visible && !restoreStartup)
            {
                var placement = new Placement { length = Marshal.SizeOf<Placement>() };
                if (!GetWindowPlacement(handle, ref placement)) return;
                startupPlacement = placement; restoreStartup = true;
                if (!TryWorkArea(out var work)) { restoreStartup = false; return; }
                float scale = StartupChooserScale(new Vector2Int(work.right - work.left, work.bottom - work.top));
                int width = Mathf.RoundToInt(StartupDesignWidth * scale);
                int height = Mathf.RoundToInt(StartupDesignHeight * scale);
                int x = work.left + (work.right - work.left - width) / 2;
                int y = work.top + (work.bottom - work.top - height) / 2;
                ShowWindow(handle, 9);
                SetWindowPos(handle, IntPtr.Zero, x, y, width, height, 0x0004 | 0x0010);
            }
            else if (!visible && restoreStartup)
            {
                UpdateStartupCorners();
                SetWindowPlacement(handle, ref startupPlacement); restoreStartup = false;
            }
            if (visible) UpdateStartupCorners();
#endif
        }
        public bool IsMaximized
        {
            get
            {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
                return handle != IntPtr.Zero && IsZoomed(handle);
#else
                return !Application.isEditor && Screen.fullScreen;
#endif
            }
        }

        public void Maximize()
        {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            if(handle != IntPtr.Zero) { ShowWindow(handle,IsZoomed(handle) ? 9 : 3); ApplyBorderless(); SetTopmost(WorkspacePinned); }
#else
            if(!Application.isEditor) Screen.fullScreen = !Screen.fullScreen;
#endif
        }
        public void Drag()
        {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            if(handle == IntPtr.Zero) return;
            ReleaseCapture(); SendMessage(handle,0x00A1,new IntPtr(2),IntPtr.Zero);
#endif
        }
        public void SetAgentMode(bool agent)
        {
            transparencyAgentMode = agent;
            RefreshTransparency();
        }
    }
}
