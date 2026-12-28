using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace Sakura.Unity
{
    internal enum OutsidePhysicsState { None, Ride, Land, Stumble, Squeeze, Rope, Peek, CornerHead }

    public sealed partial class SakuraWindow
    {
        public bool Outside { get; private set; }
        internal bool OutsideAirborne { get; private set; }
        internal bool OutsideOnWindow { get; private set; }
        internal Vector2 OutsideAttention { get; private set; }
        internal OutsidePhysicsState PhysicsState { get; private set; }
        internal float PhysicsPhase { get; private set; }
        internal float OutsideRideVelocity { get; private set; }
        internal float OutsidePhysicsRide { get; private set; }
        internal float OutsidePhysicsSide { get; private set; }
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        private bool outsideWasAirborne;
        private float outsidePhysicsCooldown, outsideLateralSpeed;
        private float supportShift;
        private bool narrowRegion, squeezeLatched;
        private float nextEdgeReaction;
#endif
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
            PhysicsState = OutsidePhysicsState.None;
            PhysicsPhase = 0;
            outsideWasAirborne = false;
            outsidePhysicsCooldown = 0;
            OutsideRideVelocity = OutsidePhysicsRide = 0;
            supportShift = 0;
            squeezeLatched = false;
            nextEdgeReaction = 0;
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
            PhysicsState = OutsidePhysicsState.None;
            PhysicsPhase = 0;
            OutsideRideVelocity = OutsidePhysicsRide = 0;
            OutsideAttention = Vector2.zero;
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            outsideWasAirborne = false;
            outsidePhysicsCooldown = 0;
            supportShift = 0;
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

            }
            else ResizeOutside(lyingDown);

            // Track the active edge every frame. Work area and DPI remain throttled.
            RefreshOutsideSurface(windowSurfaces);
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
            float impactSpeed = outsideWasAirborne && desktopY == floor ? Mathf.Max(0, desktopVelocityY) : 0f;
            float lateralSpeed = outsideLateralSpeed;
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
                outsideLateralSpeed = Mathf.Abs(desktopVelocityX);
            }
            else { desktopVelocityX = 0; if (!OutsideAirborne) outsideLateralSpeed = 0; }
            OutsideOnWindow = overSurface && supportWindow != IntPtr.Zero && !OutsideAirborne;
            // Free the transparent side gutters over title bars, keeping clearance for accessories.
            bool narrow = OutsideOnWindow && !lyingDown;
            if (narrow != narrowRegion) { narrowRegion = narrow; ApplyOutsideRegion(); }

            StepOutsidePhysics(dt, scale, speed, impactSpeed, lateralSpeed, overSurface, hovering, roam,
                left, right, OutsideOnWindow);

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

        public static bool NarrowEdge(bool perched, float usableWidth, int avatarWidth) =>
            perched && usableWidth < avatarWidth * .92f;

        public static int OutsideMargin(int width, int height) =>
            Mathf.Max(0, Mathf.Min(width / 5, (width - Mathf.RoundToInt(height * .5f)) / 2));

        public static float RideSpeed(float previous, float shift, float dt, bool onEdge) =>
            onEdge && dt > 0 ? Mathf.Lerp(previous, shift / dt, 1 - Mathf.Exp(-16f * dt)) : 0;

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
            narrowRegion = false;
            ApplyOutsideRegion();
        }

        private void RefreshOutsideSurface(bool windowSurfaces)
        {
            IntPtr foreground = GetForegroundWindow();
            if (foreground != handle && foreground != IntPtr.Zero && !IsPlayerWindow(foreground))
                desktopSurface = foreground;
            supportShift = 0;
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
            supportShift = shift;
            desktopX += shift;
            desktopTargetX += shift;
        }

        private void ApplyOutsideRegion()
        {
            // Tall ears and accessories can occupy the top of the avatar camera frame.
            int margin = narrowRegion ? OutsideMargin(desktopWidth, desktopHeight) : 0;
            var body = CreateRoundRectRgn(margin, 0, desktopWidth - margin, desktopHeight, 32, 36);
            if (body != IntPtr.Zero && SetWindowRgn(handle, body, true) == 0) DeleteObject(body);
        }

        // Nudgeling-style physics triggers
        private void StepOutsidePhysics(float dt, float scale, float speed, float impactSpeed, float lateralSpeed,
            bool overSurface, bool hovering, bool roam, float left, float right, bool perched)
        {
            outsidePhysicsCooldown = Mathf.Max(0, outsidePhysicsCooldown - dt);
            float shift = supportShift;
            OutsideRideVelocity = RideSpeed(OutsideRideVelocity, shift, dt, perched);
            OutsidePhysicsRide = speed > 0 ? Mathf.Clamp(OutsideRideVelocity / (speed * 2.2f), -1f, 1f) : 0f;
            OutsidePhysicsSide = desktopX - left < right - desktopX ? -1f : 1f;
            float edge = Mathf.Min(desktopX - left, right - desktopX);
            float gap = right - left;
            bool narrow = NarrowEdge(perched, gap, desktopWidth);
            if (!narrow) squeezeLatched = false;
            bool landed = outsideWasAirborne && !OutsideAirborne && impactSpeed > 0;
            bool carried = perched && Mathf.Abs(OutsideRideVelocity) > 30f * scale;
            outsideWasAirborne = OutsideAirborne;

            // A real movement or drop supersedes decorative ledge poses.
            if (OutsideAirborne || landed || (carried && PhysicsState != OutsidePhysicsState.Ride &&
                PhysicsState != OutsidePhysicsState.CornerHead))
            {
                if (PhysicsState != OutsidePhysicsState.None) EndPhysics(0);
                if (OutsideAirborne) return;
            }
            switch (PhysicsState)
            {
                case OutsidePhysicsState.Ride:
                    if (!carried) EndPhysics(.4f);
                    break;
                case OutsidePhysicsState.Land:
                    if (PhysicsPhase > .55f) EndPhysics(.6f);
                    break;
                case OutsidePhysicsState.Stumble:
                    if (PhysicsPhase > 1.2f || OutsideAirborne) EndPhysics(1.4f);
                    break;
                case OutsidePhysicsState.Squeeze:
                    if (PhysicsPhase > 1.1f || gap > desktopWidth * 1.15f) EndPhysics(1.6f);
                    break;
                case OutsidePhysicsState.Rope:
                    if (PhysicsPhase > 2.4f || !perched || OutsideAirborne) EndPhysics(1.2f);
                    break;
                case OutsidePhysicsState.Peek:
                    if (PhysicsPhase > 1.7f) EndPhysics(1f);
                    break;
                case OutsidePhysicsState.CornerHead:
                    if (PhysicsPhase > .75f) EndPhysics(2f);
                    break;
            }

            if (PhysicsState != OutsidePhysicsState.None)
            {
                PhysicsPhase += dt;
                return;
            }

            // Corner-head: a moving window jams her against the edge of its perch.
            if (perched && Mathf.Abs(shift) > 2f && edge < desktopWidth * .13f && outsidePhysicsCooldown <= 0)
                BeginPhysics(OutsidePhysicsState.CornerHead);
            // Ride: a dragged window carries her along its top edge.
            else if (carried)
                BeginPhysics(OutsidePhysicsState.Ride);
            // Stumble: a fast, low landing on the taskbar keeps her momentum.
            else if (landed && impactSpeed > 480f * scale && lateralSpeed > speed * .45f)
                BeginPhysics(OutsidePhysicsState.Stumble);
            // Land: any real drop, onto a window or the desktop floor.
            else if (landed && impactSpeed > 120f * scale)
                BeginPhysics(OutsidePhysicsState.Land);
            // Squeeze: the perching band is narrower than her body, so she shuffles in.
            else if (narrow && roam && !squeezeLatched && outsidePhysicsCooldown <= 0)
            {
                squeezeLatched = true;
                BeginPhysics(OutsidePhysicsState.Squeeze);
            }
            // Rope or peek: she is perched right on the corner of a window.
            else if (perched && !hovering && outsidePhysicsCooldown <= 0 && edge < desktopWidth * .11f
                && Time.unscaledTime >= nextEdgeReaction)
            {
                nextEdgeReaction = Time.unscaledTime + UnityEngine.Random.Range(7f, 14f);
                float roll = UnityEngine.Random.value;
                if (roll < .5f) BeginPhysics(roll < .23f ? OutsidePhysicsState.Rope : OutsidePhysicsState.Peek);
            }
        }

        private void BeginPhysics(OutsidePhysicsState state)
        {
            if (System.IO.File.Exists(System.IO.Path.Combine(Application.dataPath, "..", "TEST-BUILD.txt")))
                Debug.Log("[Outside] " + state + " position=" + desktopX + "," + desktopY);
            PhysicsState = state;
            PhysicsPhase = 0;
        }

        private void EndPhysics(float cooldown)
        {
            PhysicsState = OutsidePhysicsState.None;
            PhysicsPhase = 0;
            outsidePhysicsCooldown = cooldown;
        }

        // A pointer poke makes her lose her balance on the ledge.
        internal void NudgeOutsidePhysics()
        {
            if (!Outside || !OutsideOnWindow) return;
            BeginPhysics(OutsidePhysicsState.Stumble);
            outsidePhysicsCooldown = 0;
        }
#endif

        public static bool CanPerchOnWindow(int left, int right, int top, int workTop, int workBottom, int avatarHeight)
            => right - left >= 150 && top >= workTop + avatarHeight && top < workBottom - 28;
    }
}
