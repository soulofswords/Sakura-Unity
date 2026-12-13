using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace Sakura.Unity
{
    public sealed partial class SakuraWindow
    {
        public bool Outside { get; private set; }
        internal bool OutsideAirborne { get; private set; }
        internal bool OutsideOnWindow { get; private set; }
        internal Vector2 OutsideAttention { get; private set; }
        public bool SupportsOutside => Application.platform == RuntimePlatform.WindowsPlayer;
        private const string WorkspacePin = "sakura.workspace-pinned";
        internal const float OutsideSpeedPerViewHeight = 125f / 326f;
        public bool WorkspacePinned => PlayerPrefs.GetInt(WorkspacePin, 0) == 1;
        private bool restoreOutsideTopmost;

        internal void PinWorkspace(bool pinned)
        {
            PlayerPrefs.SetInt(WorkspacePin, pinned ? 1 : 0);
            PlayerPrefs.Save();
            if (!Outside) SetTopmost(pinned);
        }

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        private Placement outsidePlacement;
        private IntPtr desktopSurface, supportWindow;
        private float desktopX, desktopTargetX, desktopY, desktopNextDestination;
        private float desktopNextSurface, desktopVelocityX, desktopVelocityY;
        private float desktopDpi, desktopSize;
        private Rectangle desktopWork;
        private int desktopWidth, desktopHeight, desktopLastX, desktopLastY;
        private int surfaceLeft, surfaceRight, surfaceTop;

        [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
        private static extern int GetDesktopFrame(IntPtr window, int attribute, out Rectangle bounds, int length);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr window);
        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out Point cursor);
#endif

        internal bool BeginOutside(float size)
        {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            if (Outside || !Transparent || handle == IntPtr.Zero || !TryWorkArea(out desktopWork)) return false;
            outsidePlacement = new Placement { length = Marshal.SizeOf<Placement>() };
            if (!GetWindowPlacement(handle, ref outsidePlacement)) return false;
            restoreOutsideTopmost = Topmost;
            Outside = true;
            if (IsZoomed(handle)) ShowWindow(handle, 9);
            SetTopmost(true);
            desktopDpi = Mathf.Clamp(GetDpiForWindow(handle) / 96f, 1f, 3f);
            desktopSize = Mathf.Clamp(size, .8f, 1.75f);
            desktopWidth = desktopHeight = 0;
            ResizeOutside();
            desktopSurface = supportWindow = IntPtr.Zero;
            desktopVelocityX = desktopVelocityY = 0;
            OutsideAirborne = false;
            OutsideOnWindow = false;
            desktopX = desktopTargetX = desktopWork.left + (desktopWork.right - desktopWork.left) * .23f;
            desktopY = desktopWork.bottom;
            desktopNextSurface = 0;
            desktopNextDestination = Time.unscaledTime + 4;
            desktopLastX = desktopLastY = int.MinValue;
            return true;
#else
            return false;
#endif
        }

        internal void EndOutside()
        {
            if (!Outside) return;
            Outside = OutsideAirborne = false;
            OutsideOnWindow = false;
            OutsideAttention = Vector2.zero;
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            if (!IsPlayerWindow(handle)) return;
            SetWindowRgn(handle, IntPtr.Zero, true);
            SetWindowPlacement(handle, ref outsidePlacement);
            ApplyBorderless();
            SetTopmost(restoreOutsideTopmost);
#endif
        }

        internal void DragOutside()
        {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            if (!Outside) return;
            if (!GetWindowRect(handle, out var before)) return;
            Drag();
            if (!GetWindowRect(handle, out var moved)) return;
            desktopX = desktopTargetX = (moved.left + moved.right) * .5f;
            desktopY += moved.top - before.top;
            desktopLastX = moved.left;
            desktopLastY = moved.top;
            desktopVelocityX = desktopVelocityY = 0;
            OutsideAirborne = true;
            desktopNextDestination = Time.unscaledTime + 8;
            desktopNextSurface = 0;
#endif
        }

        internal bool IsPointerOverOutsideAvatar()
        {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            return Outside && desktopLastX != int.MinValue && GetCursorPos(out var cursor) &&
                IsOutsideModelHover(cursor.x - desktopLastX, cursor.y - desktopLastY, desktopWidth, desktopHeight);
#else
            return false;
#endif
        }

        internal float UpdateOutside(float footOrSeatY, bool roam, bool windowSurfaces, float dt, bool lyingDown = false)
        {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            if (!Outside || !IsPlayerWindow(handle)) return 0;
            bool hasCursor = GetCursorPos(out var cursor) && desktopLastX != int.MinValue;
            int localX = hasCursor ? cursor.x - desktopLastX : -1;
            int localY = hasCursor ? cursor.y - desktopLastY : -1;
            bool hovering = hasCursor && (lyingDown ? localX >= 0 && localX < desktopWidth && localY >= 0 && localY < desktopHeight :
                IsOutsideModelHover(localX, localY, desktopWidth, desktopHeight));
            float now = Time.unscaledTime;
            var attention = hasCursor
                ? new Vector2((cursor.x - (desktopLastX + desktopWidth * .5f)) / desktopWidth,
                    ((desktopLastY + desktopHeight * .4f) - cursor.y) / desktopHeight)
                : Vector2.zero;
            OutsideAttention = attention.sqrMagnitude <= 1 ? attention : Vector2.zero;

            if (now >= desktopNextSurface)
            {
                desktopNextSurface = now + .15f;
                if (TryWorkArea(out var work)) desktopWork = work;
                desktopDpi = Mathf.Clamp(GetDpiForWindow(handle) / 96f, 1f, 3f);
                ResizeOutside(lyingDown);
                RefreshOutsideSurface(windowSurfaces);
            }
            else ResizeOutside(lyingDown);

            float inset = desktopWidth * .5f;
            float workLeft = desktopWork.left + inset;
            float workRight = desktopWork.right - inset;
            float left = Mathf.Max(workLeft, surfaceLeft + inset * .45f);
            float right = Mathf.Min(workRight, surfaceRight - inset * .45f);
            if (right < left) left = right = Mathf.Clamp((surfaceLeft + surfaceRight) * .5f, workLeft, workRight);
            desktopX = Mathf.Clamp(desktopX, workLeft, workRight);
            bool overSurface = desktopX >= left - .5f && desktopX <= right + .5f;
            float floor = overSurface ? surfaceTop : desktopWork.bottom;
            float scale = desktopHeight / 326f;
            float speed = desktopHeight * OutsideSpeedPerViewHeight;
            float previousX = desktopX;
            if (Mathf.Abs(floor - desktopY) <= 1f)
                desktopY = floor;
            else if (desktopY < floor)
            {
                desktopVelocityY = Mathf.Min(Mathf.Max(0, desktopVelocityY) + 1850f * scale * dt, 900f * scale);
                desktopY = Mathf.Min(floor, desktopY + desktopVelocityY * dt);
            }
            else
            {
                desktopVelocityY = Mathf.Min(desktopVelocityY, 0);
                desktopY = Mathf.SmoothDamp(desktopY, floor, ref desktopVelocityY, .16f, 1000f * scale, dt);
            }
            OutsideAirborne = desktopY != floor;
            if (!OutsideAirborne) desktopVelocityY = 0;

            if (!roam)
            {
                desktopTargetX = desktopX;
                desktopNextDestination = now + 2f;
            }
            else if (!hovering && !overSurface)
            {
                desktopTargetX = Mathf.Clamp(desktopX, left, right);
            }
            else if (!hovering && !OutsideAirborne && now >= desktopNextDestination)
            {
                desktopNextDestination = now + UnityEngine.Random.Range(2.5f, 6f);
                if (UnityEngine.Random.value < .55f)
                    desktopTargetX = PickOutsideDestination(desktopX, left, right, 181f * scale);
            }

            if (!hovering && !OutsideAirborne && roam)
            {
                desktopTargetX = Mathf.Clamp(desktopTargetX, left, right);
                desktopX = StepOutsideWalk(desktopX, desktopTargetX, ref desktopVelocityX, speed, dt);
            }
            else desktopVelocityX = 0;
            OutsideOnWindow = overSurface && supportWindow != IntPtr.Zero && !OutsideAirborne;

            int x = Mathf.RoundToInt(desktopX - inset);
            int y = Mathf.Max(desktopWork.top, Mathf.RoundToInt(desktopY - (1 - Mathf.Clamp01(footOrSeatY)) * desktopHeight));
            if (x != desktopLastX || y != desktopLastY)
            {
                if (SetWindowPos(handle, IntPtr.Zero, x, y, desktopWidth, desktopHeight, 0x0004 | 0x0010))
                {
                    desktopLastX = x;
                    desktopLastY = y;
                }
            }
            return dt > 0 ? Mathf.Clamp((desktopX - previousX) / (speed * dt), -1f, 1f) : 0;
#else
            return 0;
#endif
        }

        public static float StepOutsideWalk(float position, float target, ref float velocity, float maxSpeed, float dt)
        {
            float distance = target - position;
            float deceleration = maxSpeed / .36f;
            float desired = Mathf.Sign(distance) * Mathf.Min(maxSpeed, Mathf.Sqrt(2f * deceleration * Mathf.Abs(distance)));
            float previous = velocity;
            float ramp = Mathf.Abs(desired) > Mathf.Abs(velocity) ? maxSpeed / .15f : deceleration;
            velocity = Mathf.MoveTowards(velocity, desired, ramp * dt);
            float next = position + (previous + velocity) * (.5f * dt);
            if (distance * (target - next) > 0) return next;
            velocity = 0;
            return target;
        }

        public static bool IsOutsideModelHover(int x, int y, int width, int height) =>
            y >= height * .125f && y < height &&
            Mathf.Abs(x - width * .5f) <= Mathf.Min(width * .28f, height * .28f);

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        private static float PickOutsideDestination(float x, float left, float right, float maximum)
        {
            float stride = UnityEngine.Random.Range(maximum * .2f, maximum);
            bool goLeft = x - left >= stride && (right - x < stride || UnityEngine.Random.value < .5f);
            float destination = Mathf.Clamp(x + (goLeft ? -stride : stride), left, right);
            return Mathf.Abs(destination - x) >= maximum * .2f ? destination : x;
        }

        private void ResizeOutside(bool lyingDown = false)
        {
            float scale = desktopDpi * desktopSize;
            int height = Mathf.Min(Mathf.RoundToInt(326 * scale), desktopWork.bottom - desktopWork.top);
            float widthForPose = lyingDown ? height * 1.16f : 252 * scale;
            int width = Mathf.Min(Mathf.RoundToInt(Mathf.Max(300 * desktopDpi, widthForPose)), desktopWork.right - desktopWork.left);
            if (width == desktopWidth && height == desktopHeight) return;
            desktopWidth = width;
            desktopHeight = height;
            desktopLastX = desktopLastY = int.MinValue;
            ApplyOutsideRegion();
        }

        private void RefreshOutsideSurface(bool windowSurfaces)
        {
            IntPtr foreground = GetForegroundWindow();
            if (foreground != handle && foreground != IntPtr.Zero && !IsPlayerWindow(foreground))
                desktopSurface = foreground;
            var previousWindow = supportWindow;
            var previousLeft = surfaceLeft;
            var previousRight = surfaceRight;
            var previousTop = surfaceTop;
            supportWindow = IntPtr.Zero;
            surfaceLeft = desktopWork.left;
            surfaceRight = desktopWork.right;
            surfaceTop = desktopWork.bottom;

            var target = desktopSurface;
            if (!windowSurfaces || target == IntPtr.Zero || !IsWindow(target) || IsZoomed(target) ||
                IsIconic(target) || !IsWindowVisible(target) || (GetStyle(target, -20).ToInt64() & 0x80L) != 0 ||
                MonitorFromWindow(target, 2) != MonitorFromWindow(handle, 2)) return;
            if (GetDesktopFrame(target, 9, out var bounds, Marshal.SizeOf<Rectangle>()) != 0 &&
                !GetWindowRect(target, out bounds)) return;
            int left = Mathf.Max(bounds.left, desktopWork.left), right = Mathf.Min(bounds.right, desktopWork.right);
            if (!CanPerchOnWindow(left, right, bounds.top, desktopWork.top, desktopWork.bottom, desktopHeight)
                || bounds.bottom - bounds.top < 140) return;

            supportWindow = target;
            surfaceLeft = left;
            surfaceRight = right;
            surfaceTop = bounds.top;
            if (previousWindow != supportWindow || OutsideAirborne || Mathf.Abs(desktopY - previousTop) > 1f) return;
            desktopY = surfaceTop;
            int shift = left - previousLeft;
            if (shift != right - previousRight) return;
            desktopX += shift;
            desktopTargetX += shift;
        }

        private void ApplyOutsideRegion()
        {
            // Tall ears and accessories can occupy the top of the avatar camera frame.
            var body = CreateRoundRectRgn(0, 0, desktopWidth, desktopHeight, 32, 36);
            if (body != IntPtr.Zero && SetWindowRgn(handle, body, true) == 0) DeleteObject(body);
        }
#endif

        public static bool CanPerchOnWindow(int left, int right, int top, int workTop, int workBottom, int avatarHeight)
            => right - left >= 150 && top >= workTop + avatarHeight && top < workBottom - 28;
    }
}
