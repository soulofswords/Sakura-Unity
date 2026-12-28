using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Sakura.Unity
{
    [DefaultExecutionOrder(100)]
    public sealed class SakuraAvatarActions : MonoBehaviour
    {
        public SakuraAvatarViewport Viewport;
        public SakuraStage Stage;
        public bool TrackingOwnsMotion;
        public bool RoomEnabled { get; private set; }
        public bool ImportedRoom { get; private set; }
        public bool Sleeping => action == "bed" && elapsed >= duration;
        public bool Active => action != null;
        public string CurrentAction => action;
        public string[] Capabilities => !RoomEnabled || TrackingOwnsMotion || avatar == null || Viewport == null || avatar != Viewport.AvatarRoot ? Array.Empty<string>() : RoomActions.Where(a => (!Sleeping || a == "home") && (a == "roam" ? ImportedRoom && roomItem?.route?.Count >= 2 : new[] { "walk", "sit" }.Contains(a) ? ImportedRoom && roomItem?.markers?.Any(m => m.action == a) == true : !ImportedRoom || !new[] { "desk", "mirror", "bed" }.Contains(a) || roomItem?.markers?.Any(m => m.action == a) == true)).ToArray();
        public event Action<string> StatusChanged;
        public event Action<bool> SleepChanged;
        public JObject Context => RoomEnabled ? new JObject { ["enabled"] = true, ["mode"] = ImportedRoom ? "imported" : "simple", ["name"] = ImportedRoom ? roomItem?.name : "Simple Companion room", ["location"] = location, ["motion"] = action, ["route_points"] = roomItem?.route?.Count ?? 0, ["furniture"] = new JArray(ImportedRoom ? (roomItem?.markers ?? new List<SakuraStage.Marker>()).Select(m => m.action).Where(a => a != "walk") : new[] { "desk", "mirror", "bed" }) } : null;
        GameObject avatar, simple;
        SakuraStage.Item roomItem;
        SakuraIdleMotion idle;
        readonly Dictionary<string, Transform> bones = new Dictionary<string, Transform>();
        readonly Dictionary<Transform, Quaternion> rest = new Dictionary<Transform, Quaternion>();
        readonly List<Vector3> route = new List<Vector3>();
        Vector3 home, start, target, bodyCenter;
        Quaternion homeRotation, startRotation, targetRotation;
        float height = 1.6f, bodyDepth, elapsed, duration, routeLength, riseTime;
        string action, location = "home";
        bool looping, wasSleeping;
        int roamIndex;
        private bool desktopPose;
        private float desktopGait, desktopYaw, desktopSit, desktopWalk, desktopHumanHeight;
        private float desktopTurnFrom, desktopTurnTo, desktopTurnTime;
        private int desktopWalkDirection;
        private const float DesktopStrideSeconds = 1.2f;
        private const float DesktopStanceFraction = .6f;
        private float desktopReactionTime, desktopWaveTime;
        private readonly SakuraDesktopIdle desktopIdle = new();
        private SakuraDesktopProps desktopProps;
        internal bool DesktopActivityHoldsPosition => desktopPose && desktopIdle.HoldsPosition;
        internal bool DesktopNapNeedsSpace => desktopIdle.Activity == SakuraDesktopActivity.Nap;
        private bool desktopHeadPat;
        private Vector3 desktopForward, desktopGround;
        private Vector2 desktopAttention;
        private readonly DesktopLeg[] desktopLegs = new DesktopLeg[2];

        private struct DesktopLeg
        {
            internal Transform Thigh, Knee, Foot;
            internal float UpperLength, LowerLength;
            internal Vector3 RestFoot;
        }
        static readonly string[] RoomActions = { "home", "desk", "mirror", "bed", "sit", "walk", "roam", "explore", "nod", "shake_head", "stretch" };
        static readonly string[] Gestures = { "groove", "step", "wave", "twist", "disco", "march", "hands_both", "hand_left", "hand_right", "greeting_wave", "chest_tap", "laugh", "laugh_bend" };

        bool Bind()
        {
            var root = Viewport == null ? null : Viewport.AvatarRoot;
            if (root == null || Viewport.LoadedFormat == "Live2D") return false;
            if (avatar == root && bones.ContainsKey("torso")) return true;
            Stop(); avatar = root; idle = root.GetComponent<SakuraIdleMotion>(); bones.Clear();
            var all = root.GetComponentsInChildren<Transform>(true);
            var animator = root.GetComponentInChildren<Animator>();
            void Bone(string key, HumanBodyBones human, params string[] names)
            {
                Transform bone = animator != null && animator.isHuman ? animator.GetBoneTransform(human) : all.FirstOrDefault(t => names.Any(n => string.Equals(t.name, n, StringComparison.OrdinalIgnoreCase)));
                if (bone != null) bones[key] = bone;
            }
            Bone("torso", HumanBodyBones.Spine, "上半身", "spine"); Bone("chest", HumanBodyBones.Chest, "上半身2", "chest");
            Bone("head", HumanBodyBones.Head, "頭", "head");
            Bone("leftArm", HumanBodyBones.LeftUpperArm, "左腕", "leftArm"); Bone("rightArm", HumanBodyBones.RightUpperArm, "右腕", "rightArm");
            Bone("leftElbow", HumanBodyBones.LeftLowerArm, "左ひじ", "左肘", "leftElbow"); Bone("rightElbow", HumanBodyBones.RightLowerArm, "右ひじ", "右肘", "rightElbow");
            Bone("leftWrist", HumanBodyBones.LeftHand, "左手首", "leftWrist"); Bone("rightWrist", HumanBodyBones.RightHand, "右手首", "rightWrist");
            Bone("leftThigh", HumanBodyBones.LeftUpperLeg, "左足", "leftLeg", "leftThigh"); Bone("rightThigh", HumanBodyBones.RightUpperLeg, "右足", "rightLeg", "rightThigh");
            Bone("leftFoot", HumanBodyBones.LeftFoot, "左足首", "leftFoot", "leftAnkle"); Bone("rightFoot", HumanBodyBones.RightFoot, "右足首", "rightFoot", "rightAnkle");
            Bone("leftKnee", HumanBodyBones.LeftLowerLeg, "左ひざ", "左膝", "leftKnee"); Bone("rightKnee", HumanBodyBones.RightLowerLeg, "右ひざ", "右膝", "rightKnee");
            var renderers = root.GetComponentsInChildren<Renderer>();
            if (renderers.Length == 0) return false;
            var bounds = renderers[0].bounds; foreach (var r in renderers) bounds.Encapsulate(r.bounds);
            height = Mathf.Max(.01f, bounds.size.y); bodyDepth = bounds.size.z; bodyCenter = root.transform.InverseTransformPoint(bounds.center);
            home = root.transform.position; homeRotation = root.transform.rotation;
            return bones.ContainsKey("torso");
        }
        public void EnableRoom(bool imported)
        {
            DisableRoom();
            if (TrackingOwnsMotion || !Bind()) throw new InvalidOperationException("Load a rigged PMX or VRM character and stop tracking first.");
            roomItem = imported ? Stage.Selected : null;
            if (imported && (roomItem?.root == null || !Stage.Settings.enabled)) throw new InvalidOperationException("Enable scenery and select a loaded stage first.");
            ImportedRoom = imported; RoomEnabled = true; home = avatar.transform.position; homeRotation = avatar.transform.rotation;
            if (!imported) BuildSimple();
            StatusChanged?.Invoke("Room enabled. Mark clear walking paths; scenery has no automatic wall detection.");
        }
        public void DisableRoom() { Stop(); RoomEnabled = false; roomItem = null; if (simple != null) Destroy(simple); simple = null; }
        public void Stop()
        {
            SakuraHandRaising.Cancel(avatar);
            if (desktopPose)
            {
                desktopIdle.Reset();
                desktopProps?.Dispose();
                desktopProps = null;
                idle?.SetDesktopEyeClosure(0);
            }
            Restore(); action = null; desktopPose = false; looping = false; route.Clear();
            if (idle != null) idle.MotionOwned = false;
            if (avatar != null) { avatar.transform.position = home; avatar.transform.rotation = homeRotation; }
            if (wasSleeping) { wasSleeping = false; SleepChanged?.Invoke(false); }
            location = "home";
        }
        void Restore() { foreach (var entry in rest) if (entry.Key != null) entry.Key.localRotation = entry.Value; rest.Clear(); }
        public void Mark(string kind)
        {
            if (!RoomEnabled || !ImportedRoom || Active || roomItem?.root == null || TrackingOwnsMotion) throw new InvalidOperationException("Enable imported room motion and stop movement before marking.");
            if (!new[] { "desk", "mirror", "bed", "sit", "walk" }.Contains(kind)) throw new ArgumentException("Unknown room point.");
            var room = roomItem.root.transform;
            Vector3 point = room.InverseTransformPoint(avatar.transform.position);
            if (!SakuraStage.Finite(point)) throw new ArgumentException("Room point is invalid.");
            if (kind == "walk") { if (roomItem.route.Count >= 24) throw new InvalidOperationException("Walking route limit is 24 points."); roomItem.route.Add(point); }
            roomItem.markers.RemoveAll(m => m.action == kind);
            roomItem.markers.Add(new SakuraStage.Marker { action = kind, position = point, rotation = Quaternion.Inverse(room.rotation) * avatar.transform.rotation }); Stage.Save();
        }
        public void ClearPoints() { Stop(); if (roomItem == null) return; roomItem.markers.Clear(); roomItem.route.Clear(); Stage.Save(); }
        public bool Dispatch(JObject reply)
        {
            if (desktopPose || reply == null) return false;
            string motion = (string)reply?["avatar_motion"];
            if (!string.IsNullOrEmpty(motion)) Debug.Log("[Sakura] motion " + motion);
            string room = reply?["room_action"]?.Type == JTokenType.String ? (string)reply["room_action"] : (string)reply?["room_action"]?["action"];
            if (motion == "stop") { Stop(); return true; }
            if (motion?.StartsWith("room:", StringComparison.Ordinal) == true) return Act(motion.Substring(5));
            if (!string.IsNullOrEmpty(room)) return Act(room);
            return !string.IsNullOrEmpty(motion) && Gesture(motion);
        }
        // The web app only advertises greeting gestures when these bones exist; the
        // backend strips avatar_motion from chat replies otherwise.
        public bool CanGesture
        {
            get
            {
                if (!Bind()) return false;
                return bones.ContainsKey("chest") && bones.ContainsKey("rightArm")
                    && bones.ContainsKey("rightElbow") && bones.ContainsKey("rightWrist");
            }
        }
        public bool Gesture(string name)
        {
            if (desktopPose || !Gestures.Contains(name) || TrackingOwnsMotion || !Bind()) return false;
            if (name == "greeting_wave") return SakuraHandRaising.Play(avatar, this);
            Stop(); Begin(name); duration = 0; looping = new[] { "groove", "step", "wave", "twist", "disco", "march", "hands_both", "hand_left", "hand_right" }.Contains(name); return true;
        }
        internal bool BeginDesktopPose()
        {
            if (TrackingOwnsMotion || !Bind()) return false;
            for (int i = 0; i < desktopLegs.Length; i++)
            {
                string side = i == 0 ? "left" : "right";
                if (!bones.TryGetValue(side + "Thigh", out var thigh) ||
                    !bones.TryGetValue(side + "Knee", out var knee) ||
                    !bones.TryGetValue(side + "Foot", out var foot)) return false;
                desktopLegs[i] = new DesktopLeg { Thigh = thigh, Knee = knee, Foot = foot };
            }
            Stop();
            Begin("desktop");
            desktopPose = true;
            idle?.SetDesktopEyeClosure(0, force: true);
            desktopGait = desktopYaw = desktopSit = desktopWalk = desktopReactionTime = desktopWaveTime = 0;
            desktopWalkDirection = 0;
            desktopTurnFrom = desktopTurnTo = desktopTurnTime = 0;
            desktopIdle.Reset();
            desktopAttention = Vector2.zero;
            desktopForward = avatar.transform.InverseTransformDirection(Vector3.Cross(Vector3.up,
                desktopLegs[0].Thigh.position - desktopLegs[1].Thigh.position).normalized);
            var renderers = avatar.GetComponentsInChildren<SkinnedMeshRenderer>();
            var feet = (desktopLegs[0].Foot.position + desktopLegs[1].Foot.position) * .5f;
            float ground = float.PositiveInfinity;
            foreach (var renderer in renderers)
            {
                float bottom = renderer.bounds.min.y;
                if (bottom >= feet.y - height * .12f && bottom <= feet.y) ground = Mathf.Min(ground, bottom);
            }
            if (float.IsPositiveInfinity(ground)) ground = feet.y - .045f * height;
            desktopGround = avatar.transform.InverseTransformPoint(new Vector3(feet.x, ground, feet.z));
            desktopHumanHeight = bones.TryGetValue("head", out var desktopHead)
                ? Mathf.Max(.05f, desktopHead.position.y - ground) : height;
            for (int i = 0; i < desktopLegs.Length; i++)
            {
                ref var leg = ref desktopLegs[i];
                leg.UpperLength = Vector3.Distance(leg.Thigh.position, leg.Knee.position);
                leg.LowerLength = Vector3.Distance(leg.Knee.position, leg.Foot.position);
                leg.RestFoot = avatar.transform.InverseTransformPoint(leg.Foot.position);
            }
            return true;
        }

        // The stance foot moves back linearly as the window moves forward.
        // The other foot lifts and eases out into its next contact.
        public static Vector2 DesktopFootStep(float cycle)
        {
            float phase = Mathf.Repeat(cycle, 1f);
            if (phase <= DesktopStanceFraction) return new Vector2(1f - 2f * phase / DesktopStanceFraction, 0);
            float swing = (phase - DesktopStanceFraction) / (1 - DesktopStanceFraction);
            float lift = Mathf.Sin(Mathf.PI * swing);
            return new Vector2(Mathf.SmoothStep(-1, 1, swing), lift * lift);
        }

        public static float AdvanceDesktopStride(float phase, float normalizedSpeed, float seconds) =>
            Mathf.Repeat(phase + Mathf.Abs(normalizedSpeed) * seconds / DesktopStrideSeconds, 1);

        public static float DesktopArmSwing(float phase) =>
            (DesktopFootStep(phase + .5f).x - DesktopFootStep(phase).x) * .5f;

        public static float DesktopHalfStride(float viewHeight) =>
            viewHeight * SakuraWindow.OutsideSpeedPerViewHeight * DesktopStrideSeconds * DesktopStanceFraction * .5f;

        internal float UpdateDesktopPose(bool sit, bool airborne, float movement, bool animateIdle, Vector2 attention, float seconds)
        {
            if (!desktopPose || avatar == null || avatar != Viewport.AvatarRoot || Viewport.RenderCamera == null)
                return .18f;
            foreach (var entry in rest)
                if (entry.Key != null) entry.Key.localRotation = entry.Value;

            var body = avatar.transform;
            var camera = Viewport.RenderCamera;
            Vector3 viewer = Vector3.ProjectOnPlane(-camera.transform.forward, Vector3.up).normalized;
            Vector3 neutral = homeRotation * desktopForward;
            float turn = Vector3.SignedAngle(neutral, viewer, Vector3.up);
            bool walking = Mathf.Abs(movement) > .004f && !airborne;
            int direction = walking ? (movement < 0 ? -1 : 1) : 0;
            if (walking)
                turn += Vector3.SignedAngle(viewer, camera.transform.right * direction, Vector3.up);
            desktopIdle.Tick(seconds, animateIdle && desktopWaveTime <= 0 && desktopReactionTime <= 0,
                !walking && desktopWalk <= .01f, airborne, sit && !walking && !airborne);
            float activityWeight = desktopIdle.Weight;
            var activity = desktopIdle.Activity;
            float nap = activity == SakuraDesktopActivity.Nap ? activityWeight : 0;
            float restPose = activity == SakuraDesktopActivity.Rest ? activityWeight : 0;
            float sway = activity == SakuraDesktopActivity.Sway ? activityWeight * Mathf.Sin(desktopIdle.PoseTime * 5) : 0;
            if (direction != desktopWalkDirection || Mathf.Abs(Mathf.DeltaAngle(desktopTurnTo, turn)) > 1)
            {
                desktopTurnFrom = desktopYaw;
                desktopTurnTo = turn;
                desktopTurnTime = 0;
                desktopWalkDirection = direction;
                if (walking && desktopWalk <= .01f) desktopGait = .17f;
            }
            desktopTurnTime += seconds;
            desktopYaw = Mathf.LerpAngle(desktopTurnFrom, desktopTurnTo,
                Smooth(desktopTurnTime / (walking ? .29f : .35f)));
            desktopWalk = Mathf.MoveTowards(desktopWalk, walking ? 1 : 0, seconds / (walking ? .15f : .22f));
            desktopSit = Mathf.MoveTowards(desktopSit, sit && !airborne && !walking ? 1 : 0, seconds * 2.7f);
            if (walking) desktopGait = AdvanceDesktopStride(desktopGait, movement, seconds);

            body.rotation = Quaternion.AngleAxis(desktopYaw, Vector3.up) * homeRotation;
            Vector3 forward = body.TransformDirection(desktopForward);
            Vector3 across = Vector3.Cross(Vector3.up, forward);
            float seat = Mathf.SmoothStep(0, 1, desktopSit);
            float legLength = desktopLegs[0].UpperLength + desktopLegs[0].LowerLength;
            float cycle = desktopGait * Mathf.PI * 2;
            float bounce = .5f - .5f * Mathf.Cos(2 * cycle);
            float strideBlend = Smooth(desktopWalk);
            float crouch = Mathf.Lerp(.036f + .024f * bounce, .26f, seat);
            float dip = Mathf.Max(crouch * Mathf.Max(desktopWalk, seat), (1 - seat) * (.46f * nap + .12f * restPose));
            body.position = home - Vector3.up * (legLength * dip) + across *
                (legLength * (sway * .07f + Mathf.Sin(cycle) * .012f * strideBlend));

            float armSwing = DesktopArmSwing(desktopGait) * desktopWalk;
            desktopAttention = Vector2.Lerp(desktopAttention, walking || airborne || !animateIdle ? Vector2.zero : attention,
                1 - Mathf.Exp(-7 * seconds));
            Rotate("head", -desktopAttention.y * .24f, desktopAttention.x * .42f);
            Rotate("torso", -.04f * desktopWalk + .04f * seat, .07f * armSwing);
            PoseDesktopArm("left", forward * (armSwing * .33f) - across * .19f, desktopWalk * .82f);
            PoseDesktopArm("right", forward * (-armSwing * .33f) + across * .19f, desktopWalk * .82f);
            if (strideBlend > 0)
            {
                TiltDesktopBone("leftElbow", across, (9 + 9 * Mathf.Max(0, armSwing)) * strideBlend);
                TiltDesktopBone("rightElbow", across, (11 + 8 * Mathf.Max(0, -armSwing)) * strideBlend);
                TiltDesktopBone("head", Vector3.up, Mathf.DeltaAngle(desktopYaw, desktopTurnTo) * .16f);
            }
            else if (animateIdle && !airborne && nap == 0 && activityWeight < 1)
            {
                float weight = 1 - activityWeight;
                float shift = Mathf.Sin(Time.unscaledTime * 1.18f) * weight;
                TiltDesktopBone("torso", forward, shift * 2.6f);
                TiltDesktopBone("head", forward, -shift * 1.8f);
                TiltDesktopBone("leftElbow", across, 9 * weight);
                TiltDesktopBone("rightElbow", across, 12 * weight);
            }
            if (!walking && !airborne) PoseDesktopIdle(activity, activityWeight, forward, across, animateIdle);
            else desktopProps?.Hide();
            float blinkPhase = Mathf.Repeat(Time.unscaledTime, 4.35f) / .18f;
            float blink = idle?.Blinking == true ? Mathf.Sin(Mathf.PI * Mathf.Clamp01(blinkPhase)) : 0;
            idle?.SetDesktopEyeClosure(Mathf.Max(blink, nap * Smooth((desktopIdle.PoseTime - .35f) / .9f)));
            UpdateDesktopReactions(forward, across, seconds);

            float groundY = float.PositiveInfinity;
            float groundViewport = 0;
            var ground = body.TransformPoint(desktopGround);
            float cameraDepth = camera.WorldToViewportPoint(ground).z;
            float viewHeight = camera.orthographic ? camera.orthographicSize * 2 :
                2 * cameraDepth * Mathf.Tan(camera.fieldOfView * .5f * Mathf.Deg2Rad);
            float halfStride = Mathf.Clamp(DesktopHalfStride(viewHeight), 0, legLength * .38f);
            float turnAge = desktopTurnTime / (walking ? .29f : .35f);
            float pivotAngle = Mathf.DeltaAngle(desktopTurnFrom, desktopTurnTo);
            for (int i = 0; i < desktopLegs.Length; i++)
            {
                var leg = desktopLegs[i];
                float lateral = i == 0 ? -1 : 1;
                float phase = Mathf.Repeat(desktopGait + .5f * i, 1);
                var step = DesktopFootStep(phase);
                var ankleRest = home + body.rotation * Vector3.Scale(leg.RestFoot, body.lossyScale);
                float push = Smooth((phase - .43f) / .17f) * (1 - Smooth((phase - .6f) / .23f));
                float heel = 1 - Smooth(phase / .12f);
                float heelHeight = legLength * (.029f * push + .018f * heel);
                var ankleGoal = ankleRest + strideBlend * (halfStride * step.x * forward +
                    (legLength * .084f * step.y + heelHeight) * Vector3.up);
                if (turnAge < 1 && Mathf.Abs(pivotAngle) > 7)
                {
                    bool leadFoot = (pivotAngle < 0) == (i == 0);
                    float stepProgress = leadFoot ? Mathf.Clamp01(turnAge / .64f) : Mathf.Clamp01((turnAge - .36f) / .64f);
                    float feetYaw = Mathf.LerpAngle(desktopTurnFrom, desktopTurnTo, Smooth(stepProgress));
                    Vector3 footRest = home + Quaternion.AngleAxis(feetYaw, Vector3.up) * homeRotation * Vector3.Scale(leg.RestFoot, body.lossyScale);
                    float pivot = Mathf.Sin(Mathf.PI * stepProgress) * legLength * .032f * (1 - seat);
                    ankleGoal += (footRest - ankleRest) * (1 - seat) + Vector3.up * pivot;
                }
                var seatedAnkle = leg.Thigh.position + leg.UpperLength * (forward * .94f + across * lateral * .1f)
                    + leg.LowerLength * (Vector3.down * .92f + forward * (.15f + .07f * Mathf.Sin(Time.unscaledTime * 2 + i)));
                if (nap > 0)
                    ankleGoal = Vector3.Lerp(ankleGoal, ankleRest + legLength * (.27f * forward + lateral * .07f * across), nap);
                ankleGoal = Vector3.Lerp(ankleGoal, seatedAnkle, seat);
                if (airborne) ankleGoal += legLength * (.12f * Vector3.up + lateral * .08f * across);
                Quaternion footRotation = leg.Foot.rotation;
                if (desktopWalk > 0 || turnAge < 1 || seat > 0 || airborne || nap > 0 || restPose > 0 || sway != 0)
                {
                    SolveDesktopLeg(leg, ankleGoal, forward);
                    var rolled = Quaternion.AngleAxis((22f * push - 13f * heel) * strideBlend * (1 - seat), across) * footRotation;
                    leg.Foot.rotation = Quaternion.Slerp(rolled, leg.Foot.rotation, seat * .65f + (airborne ? .45f : 0));
                }
                var sole = leg.Foot.position - Vector3.up * Mathf.Max(0, ankleRest.y - ground.y - (home.y - body.position.y) +
                    heelHeight * strideBlend * (1 - seat));
                // Use the lowest planted sole; projection alone varies with distance from the camera.
                if (sole.y < groundY)
                {
                    groundY = sole.y;
                    groundViewport = camera.WorldToViewportPoint(sole).y;
                }
            }
            if (nap > 0 && seat < .99f)
            {
                // Roll into a side nap around the torso. Use the body contact for the window anchor.
                var support = body.position + Vector3.up * desktopHumanHeight * .49f;
                var roll = Quaternion.AngleAxis(87f * nap * (1 - seat), forward);
                body.SetPositionAndRotation(support + roll * (body.position - support), roll * body.rotation);
                float napGround = camera.WorldToViewportPoint(support - Vector3.up * desktopHumanHeight * .13f).y;
                groundViewport = Mathf.Lerp(groundViewport, napGround, nap * (1 - seat));
            }
            var hips = (desktopLegs[0].Thigh.position + desktopLegs[1].Thigh.position) * .5f;
            float seatAnchor = camera.WorldToViewportPoint(hips).y;
            return Mathf.Clamp(Mathf.Lerp(groundViewport, seatAnchor, seat), .02f, .7f);
        }

        private static void SolveDesktopLeg(DesktopLeg leg, Vector3 ankle, Vector3 forward)
        {
            SolveDesktopChain(leg.Thigh, leg.Knee, leg.Foot, leg.UpperLength, leg.LowerLength, ankle, forward, 1);
        }

        private static void SolveDesktopChain(Transform upper, Transform lower, Transform end,
            float upperLength, float lowerLength, Vector3 target, Vector3 bendDirection, float weight)
        {
            var origin = upper.position;
            var delta = target - origin;
            if (delta.sqrMagnitude < .000001f || upperLength < .001f || lowerLength < .001f) return;
            var axis = delta.normalized;
            var bend = Vector3.ProjectOnPlane(bendDirection, axis).normalized;
            float distance = Mathf.Clamp(delta.magnitude,
                Mathf.Abs(upperLength - lowerLength) + .0001f, upperLength + lowerLength - .0001f);
            float along = (upperLength * upperLength + distance * distance - lowerLength * lowerLength) / (2 * distance);
            float depth = Mathf.Sqrt(Mathf.Max(0, upperLength * upperLength - along * along));
            var joint = origin + axis * along + bend * depth;
            AimDesktopBone(upper, lower, joint - origin, weight);
            AimDesktopBone(lower, end, origin + axis * distance - lower.position, weight);
        }

        private static void AimDesktopBone(Transform bone, Transform end, Vector3 direction, float blend)
        {
            if (direction.sqrMagnitude < .000001f) return;
            bone.rotation = Quaternion.Slerp(bone.rotation,
                Quaternion.FromToRotation(end.position - bone.position, direction) * bone.rotation, blend);
        }

        private void PoseDesktopArm(string side, Vector3 offset, float blend)
        {
            if (bones.TryGetValue(side + "Arm", out var arm) && bones.TryGetValue(side + "Elbow", out var elbow))
                AimDesktopBone(arm, elbow, Vector3.down + offset, blend);
        }

        internal void DesktopReact(bool head)
        {
            if (!desktopPose) return;
            bool waking = desktopIdle.Activity == SakuraDesktopActivity.Nap;
            desktopIdle.Wake();
            if (waking) return;
            desktopHeadPat = head;
            desktopReactionTime = 1.15f;
        }

        internal void WaveOutside()
        {
            if (!desktopPose || desktopWaveTime > 0) return;
            desktopIdle.Wake();
            desktopWaveTime = 1.8f;
        }

        internal void ChooseDesktopActivity(SakuraDesktopActivity choice)
        {
            if (!desktopPose) return;
            if (choice == SakuraDesktopActivity.None) desktopIdle.Wake();
            else desktopIdle.Start(choice);
        }

        internal void WakeDesktopNap()
        {
            if (desktopIdle.Activity == SakuraDesktopActivity.Nap) desktopIdle.Wake();
        }

        private void UpdateDesktopReactions(Vector3 forward, Vector3 across, float dt)
        {
            if (desktopWaveTime > 0)
            {
                desktopWaveTime = Mathf.Max(0, desktopWaveTime - dt);
                float amount = Mathf.Sin(Mathf.PI * desktopWaveTime / 1.8f);
                StretchDesktopArm("right", forward * 1.9f, across, amount);
                if (bones.TryGetValue("rightElbow", out var elbow) && bones.TryGetValue("rightWrist", out var wrist))
                    AimDesktopBone(elbow, wrist, Vector3.up + across * Mathf.Sin(desktopWaveTime * 19f) * .65f, amount);
                Rotate("head", -.08f * amount, 0, .14f * amount);
                return;
            }
            if (desktopReactionTime <= 0) return;
            desktopReactionTime = Mathf.Max(0, desktopReactionTime - dt);
            float reaction = Mathf.Sin(Mathf.PI * desktopReactionTime / 1.15f);
            Rotate("head", -.16f * reaction, 0, .17f * reaction * (desktopHeadPat ? 1 : -1));
            if (!desktopHeadPat) PoseDesktopArm("right", forward * .55f + across * .6f, reaction * .65f);
        }

        // Nudgeling-style reactions to the window physics in SakuraWindow.
        // ride is the signed window speed (-1..1), side the edge she is pressed against (-1 left, 1 right).
        internal void ApplyOutsidePhysics(OutsidePhysicsState state, float phase, float ride, float side)
        {
            if (!desktopPose || avatar == null) return;
            var body = avatar.transform;
            Vector3 forward = body.TransformDirection(desktopForward);
            Vector3 across = Vector3.Cross(Vector3.up, forward);
            float lean = Mathf.Clamp(ride, -1f, 1f);
            float sway = Mathf.Clamp(side, -1f, 1f);

            switch (state)
            {
                case OutsidePhysicsState.Land:
                    float dip = Mathf.Sin(Mathf.PI * Mathf.Clamp01(phase / .55f));
                    TiltDesktopBone("torso", forward, 15 * dip);
                    TiltDesktopBone("head", forward, -11 * dip);
                    TiltDesktopBone("chest", forward, 7 * dip);
                    PoseDesktopArm("left", across * .45f - forward * .2f, dip * .55f);
                    PoseDesktopArm("right", -across * .45f - forward * .2f, dip * .55f);
                    break;
                case OutsidePhysicsState.Stumble:
                    float recover = Mathf.Exp(-3.1f * phase);
                    float wobble = Mathf.Sin(phase * 17f) * recover;
                    TiltDesktopBone("torso", forward, 21 * recover + 9 * wobble);
                    TiltDesktopBone("head", forward, -13 * recover - 8 * wobble);
                    TiltDesktopBone("torso", across, 10 * wobble);
                    PoseDesktopArm("left", across * .9f + Vector3.up * .35f, recover * .8f);
                    PoseDesktopArm("right", -across * .7f + Vector3.up * .55f, recover * .8f);
                    break;
                case OutsidePhysicsState.Ride:
                    float grip = Mathf.Min(1f, phase * 4f);
                    TiltDesktopBone("torso", across, -19 * lean * grip);
                    TiltDesktopBone("head", across, 11 * lean * grip);
                    TiltDesktopBone("chest", forward, Mathf.Sin(phase * 7.5f) * 3.5f * Mathf.Abs(lean));
                    PoseDesktopArm("left", across * .3f * Mathf.Sign(-lean + .001f), grip * .5f);
                    break;
                case OutsidePhysicsState.Squeeze:
                    float crush = Mathf.Sin(Mathf.PI * Mathf.Clamp01(phase / 1.1f));
                    TiltDesktopBone("torso", across, 17 * crush * sway);
                    TiltDesktopBone("head", Vector3.up, -14 * crush * sway);
                    TiltDesktopBone("head", across, 8 * crush * sway);
                    TiltDesktopBone("leftArm", forward, 11 * crush);
                    TiltDesktopBone("rightArm", forward, 13 * crush);
                    break;
                case OutsidePhysicsState.Rope:
                    float swing = Mathf.Sin(phase * 3.4f) * Mathf.Min(1f, phase * 2f);
                    TiltDesktopBone("torso", forward, -9 - 5 * swing);
                    TiltDesktopBone("head", forward, 11 * Mathf.Sin(phase * 2.1f));
                    TiltDesktopBone("leftThigh", across, 15 * swing);
                    TiltDesktopBone("rightThigh", across, -15 * swing);
                    TiltDesktopBone("leftKnee", across, 11 * Mathf.Max(0, swing));
                    TiltDesktopBone("rightKnee", across, 11 * Mathf.Max(0, -swing));
                    break;
                case OutsidePhysicsState.Peek:
                    float crane = Mathf.Sin(Mathf.PI * Mathf.Clamp01(phase / 1.7f));
                    TiltDesktopBone("torso", forward, 19 * crane);
                    TiltDesktopBone("head", forward, 13 * crane);
                    TiltDesktopBone("head", across, 9 * crane * sway);
                    TiltDesktopBone("leftArm", forward, -8 * crane);
                    body.position += forward * desktopHumanHeight * .05f * crane;
                    break;
                case OutsidePhysicsState.CornerHead:
                    float bonk = Mathf.Sin(Mathf.PI * Mathf.Clamp01(phase / .75f));
                    TiltDesktopBone("head", forward, -25 * bonk);
                    TiltDesktopBone("torso", forward, -9 * bonk);
                    TiltDesktopBone("head", Vector3.up, Mathf.Sin(phase * 26f) * Mathf.Exp(-5f * phase) * 9f);
                    break;
            }
        }

        private void TiltDesktopBone(string key, Vector3 axis, float degrees)
        {
            if (bones.TryGetValue(key, out var bone))
                bone.rotation = Quaternion.AngleAxis(degrees, axis) * bone.rotation;
        }

        private void ReachDesktop(string side, Vector3 point, Vector3 bend, float weight)
        {
            if (!bones.TryGetValue(side + "Arm", out var arm) || !bones.TryGetValue(side + "Elbow", out var elbow) ||
                !bones.TryGetValue(side + "Wrist", out var wrist)) return;
            SolveDesktopChain(arm, elbow, wrist, Vector3.Distance(arm.position, elbow.position),
                Vector3.Distance(elbow.position, wrist.position), point, bend, weight);
        }

        private void PoseDesktopIdle(SakuraDesktopActivity activity, float weight, Vector3 forward, Vector3 across, bool breathe)
        {
            float time = desktopIdle.PoseTime;
            if (breathe || weight > 0) Rotate("chest", Mathf.Sin(Time.unscaledTime * 2f) * .022f);
            if (weight <= .32f || (activity != SakuraDesktopActivity.Read && activity != SakuraDesktopActivity.Sip &&
                activity != SakuraDesktopActivity.Phone))
                desktopProps?.Hide();
            if (weight <= 0) return;
            switch (activity)
            {
                case SakuraDesktopActivity.Look:
                    TiltDesktopBone("head", Vector3.up, 26f * Mathf.Sin(time * 2.5f) * weight);
                    TiltDesktopBone("head", across, 8f * Mathf.Cos(time * 2f) * weight);
                    break;
                case SakuraDesktopActivity.Stretch:
                    float lift = weight * Mathf.SmoothStep(.6f, 1, Mathf.Sin(Mathf.PI * Mathf.Clamp01(time / 4)));
                    StretchDesktopArm("left", forward, -across, lift);
                    StretchDesktopArm("right", forward, across, lift);
                    TiltDesktopBone("head", across, -12 * lift);
                    break;
                case SakuraDesktopActivity.Read:
                    PoseReading(forward, across, time, weight);
                    break;
                case SakuraDesktopActivity.Nap:
                    PoseNap(forward, across, time, weight);
                    break;
                case SakuraDesktopActivity.Sip:
                    PoseSip(forward, across, time, weight);
                    break;
                case SakuraDesktopActivity.Phone:
                    PosePhone(forward, across, time, weight);
                    break;
                case SakuraDesktopActivity.Sway:
                    float sway = Mathf.Sin(time * 5) * weight;
                    TiltDesktopBone("chest", forward, sway * 9);
                    TiltDesktopBone("head", forward, -sway * 8);
                    PoseDesktopArm("left", forward * .5f - across * .8f, (1 + sway) * weight * .4f);
                    PoseDesktopArm("right", forward * .5f + across * .8f, (1 - sway) * weight * .4f);
                    break;
                case SakuraDesktopActivity.Rest:
                    TiltDesktopBone("torso", across, 12 * weight);
                    TiltDesktopBone("head", forward, 10 * weight);
                    PoseDesktopArm("left", forward * .4f, weight * .55f);
                    PoseDesktopArm("right", forward * .4f, weight * .55f);
                    break;
            }
        }

        private Vector3 DesktopChest()
        {
            if (bones.TryGetValue("leftArm", out var left) && bones.TryGetValue("rightArm", out var right))
                return (left.position + right.position) * .5f;
            return avatar.transform.position + Vector3.up * desktopHumanHeight * .78f;
        }

        private void PoseReading(Vector3 forward, Vector3 across, float time, float weight)
        {
            float pageTurn = Mathf.Clamp01((Mathf.Repeat(time, 4.6f) - 3.48f) / .77f);
            float turnReach = Mathf.Sin(Mathf.PI * pageTurn);
            TiltDesktopBone("head", across, (26 + Mathf.Sin(time * 2) * 3) * weight);
            TiltDesktopBone("head", Vector3.up, Mathf.Sin(time * 2.3f) * 7 * weight);
            float raising = Smooth(time / .77f);
            var center = DesktopChest() + desktopHumanHeight * (forward * Mathf.Lerp(.17f, .225f, raising) -
                Vector3.up * Mathf.Lerp(.3f, .165f, raising));
            Vector3 open = (Vector3.up + forward * Mathf.Lerp(.30f, .85f, raising)).normalized;
            Quaternion rotation = Quaternion.LookRotation(Vector3.ProjectOnPlane(forward, open), open);
            var readingWidth = desktopHumanHeight * .108f * across;
            var grip = center - desktopHumanHeight * (Vector3.up * .015f + forward * .037f);
            ReachDesktop("left", grip - readingWidth, Vector3.down - across, weight);
            ReachDesktop("right", grip + readingWidth * (1 - turnReach * 1.05f)
                + open * (desktopHumanHeight * turnReach * .062f), Vector3.down + across, weight);
            if (weight > .32f)
            {
                desktopProps ??= new SakuraDesktopProps();
                desktopProps.SetBook(center, rotation, desktopHumanHeight, pageTurn);
            }
        }

        private void PoseNap(Vector3 forward, Vector3 across, float time, float weight)
        {
            float breathing = Mathf.Sin(time * Mathf.PI * 2 / 7.65f);
            float nod = breathing * 1.6f;
            float settle = Smooth(time / 1.1f);
            TiltDesktopBone("torso", across, (14 + 14 * settle) * weight);
            TiltDesktopBone("chest", across, (6 + breathing * 2.75f) * weight);
            TiltDesktopBone("head", across, Mathf.Lerp(-11, 34 + nod, settle) * weight);
            TiltDesktopBone("head", forward, (17 * settle) * weight);
            var lap = DesktopChest() + desktopHumanHeight * (forward * .21f - Vector3.up * .235f);
            ReachDesktop("left", lap - across * desktopHumanHeight * .044f, Vector3.down - across, weight);
            var rightHand = lap + across * desktopHumanHeight * .042f;
            if (time < 1.2f && bones.TryGetValue("head", out var head))
            {
                float yawn = Mathf.Sin(Mathf.PI * time / 1.2f);
                rightHand = Vector3.Lerp(rightHand, head.position + desktopHumanHeight *
                    (forward * .11f - Vector3.up * .055f + across * .026f), yawn);
            }
            ReachDesktop("right", rightHand, Vector3.down + across, weight);
        }

        private void PosePhone(Vector3 forward, Vector3 across, float time, float weight)
        {
            float scrollTime = Mathf.Repeat(time, 1.15f) / 1.15f;
            float scroll = Mathf.Sin(Mathf.PI * scrollTime);
            TiltDesktopBone("head", across, 23 * weight);
            TiltDesktopBone("head", Vector3.up, -9 * weight);
            var screen = DesktopChest() + desktopHumanHeight * (forward * .205f - across * .07f - Vector3.up * .13f);
            var rotation = Quaternion.LookRotation((-forward * .70f + Vector3.up).normalized, Vector3.up);
            ReachDesktop("left", screen + desktopHumanHeight * (-across * .033f - Vector3.up * .039f), Vector3.down - across, weight);
            ReachDesktop("right", screen + desktopHumanHeight * (across * .068f + Vector3.up * (.052f - scroll * .036f)),
                Vector3.down + across, weight);
            if (weight > .32f)
            {
                desktopProps ??= new SakuraDesktopProps();
                desktopProps.SetPhone(screen, rotation, desktopHumanHeight);
            }
        }

        private void PoseSip(Vector3 forward, Vector3 across, float time, float weight)
        {
            float lift = Smooth((time - .65f) / 1.15f) * Smooth((4.6f - time) / .95f);
            if (!bones.TryGetValue("head", out var head)) return;
            var basePosition = DesktopChest() + desktopHumanHeight * (forward * .17f + across * .14f - Vector3.up * .20f);
            var mouth = head.position + desktopHumanHeight * (forward * .144f - Vector3.up * .049f + across * .016f);
            var center = Vector3.Lerp(basePosition, mouth, lift);
            var tilt = Quaternion.AngleAxis(-(20 + Mathf.Sin(time * 7) * 3) * lift, across);
            var rotation = tilt * Quaternion.LookRotation(forward);
            ReachDesktop("right", center + desktopHumanHeight * (across * .054f - Vector3.up * .017f),
                Vector3.down + across, weight);
            TiltDesktopBone("head", across, -10 * lift * weight);
            if (weight > .32f)
            {
                desktopProps ??= new SakuraDesktopProps();
                desktopProps.SetCup(center, rotation, desktopHumanHeight);
            }
        }

        private void StretchDesktopArm(string side, Vector3 forward, Vector3 outward, float amount)
        {
            if (bones.TryGetValue(side + "Arm", out var arm) && bones.TryGetValue(side + "Elbow", out var elbow))
                AimDesktopBone(arm, elbow, outward * .75f + Vector3.up + forward * .25f, amount);
        }

        internal void EndDesktopPose()
        {
            if (desktopPose) Stop();
        }

        public void ReactToTouch(bool head)
        {
            if (desktopPose) { DesktopReact(head); return; }
            if (Active || TrackingOwnsMotion || !Bind() || !bones.ContainsKey("head")) return;
            Begin(head ? "touch_headpat" : "touch_poke");
            duration = 0;
        }
        void Begin(string next)
        {
            SakuraHandRaising.Cancel(avatar);
            Restore();
            if (idle != null) { idle.enabled = false; idle.enabled = true; idle.MotionOwned = true; }
            foreach (var bone in bones.Values.Distinct()) rest[bone] = bone.localRotation;
            action = next; elapsed = 0; start = avatar.transform.position; startRotation = avatar.transform.rotation; riseTime = 0; targetRotation = homeRotation; route.Clear(); looping = false;
        }
        public bool Act(string next)
        {
            if (desktopPose || !RoomActions.Contains(next) || !RoomEnabled || TrackingOwnsMotion || avatar == null || avatar != Viewport.AvatarRoot || Sleeping && next != "home") return false;
            if (ImportedRoom && (roomItem?.root == null || !Stage.Settings.enabled)) return false;
            if (new[] { "home", "desk", "mirror", "bed", "sit", "walk", "roam" }.Contains(next) && (!bones.ContainsKey("leftThigh") || !bones.ContainsKey("rightThigh") || !bones.ContainsKey("leftKnee") || !bones.ContainsKey("rightKnee"))) return false;
            bool rising = Sleeping;
            Vector3 destination = home; Quaternion facing = homeRotation;
            if (ImportedRoom && new[] { "desk", "mirror", "bed", "sit", "walk", "roam" }.Contains(next))
            {
                var marker = roomItem.markers.FirstOrDefault(m => m.action == next);
                if (next == "roam") { if (roomItem.route.Count < 2) return false; destination = roomItem.root.transform.TransformPoint(roomItem.route[roamIndex++ % roomItem.route.Count]); }
                else { if (marker == null) return false; destination = roomItem.root.transform.TransformPoint(marker.position); facing = roomItem.root.transform.rotation * marker.rotation; }
            }
            else if (!ImportedRoom)
            {
                if (next == "sit" || next == "walk" || next == "roam") return false;
                if (next == "desk") destination += new Vector3(-1.05f, 0, -.23f) * height;
                if (next == "mirror") destination += new Vector3(-.04f, 0, -1.3f) * height;
                if (next == "bed") destination += new Vector3(1.05f, 0, .08f) * height;
            }
            if (!SakuraStage.Finite(destination) || Vector3.Distance(destination, home) > height * 100) return false;
            Begin(next); targetRotation = facing; target = destination;
            if (rising) { riseTime = .8f; wasSleeping = false; SleepChanged?.Invoke(false); }
            if (new[] { "nod", "shake_head", "stretch", "explore" }.Contains(next)) { target = start; duration = 0; return true; }
            if (ImportedRoom && roomItem.route.Count > 0)
            {
                var points = roomItem.route.Select(p => roomItem.root.transform.TransformPoint(p)).ToList();
                if (points.Any(p => !SakuraStage.Finite(p) || Vector3.Distance(p, home) > height * 100)) { Stop(); return false; }
                int first = Enumerable.Range(0, points.Count).OrderBy(i => (points[i] - start).sqrMagnitude).First(), last = Enumerable.Range(0, points.Count).OrderBy(i => (points[i] - target).sqrMagnitude).First();
                for (int i = first; ; i += last >= first ? 1 : -1) { route.Add(points[i]); if (i == last) break; }
            }
            route.Add(target); routeLength = 0; Vector3 prev = start;
            foreach (var point in route) { routeLength += Vector3.Distance(prev, point); prev = point; }
            duration = Mathf.Max(.8f, routeLength / height * 3.6f); looping = next == "roam";
            return true;
        }
        static float Smooth(float v) => Mathf.SmoothStep(0, 1, Mathf.Clamp01(v));
        void Rotate(string key, float x = 0, float y = 0, float z = 0) { if (bones.TryGetValue(key, out var bone) && rest.TryGetValue(bone, out var rotation)) bone.localRotation = rotation * Quaternion.Euler(x * Mathf.Rad2Deg, y * Mathf.Rad2Deg, z * Mathf.Rad2Deg); }
        void LateUpdate()
        {
            Tick(Mathf.Clamp(Time.deltaTime, 0, .05f));
        }
        public void Tick(float delta)
        {
            if (avatar != null && (Viewport == null || avatar != Viewport.AvatarRoot || TrackingOwnsMotion)) { DisableRoom(); avatar = null; return; }
            if (RoomEnabled && ImportedRoom && (roomItem?.root == null || !Stage.Settings.enabled)) { DisableRoom(); return; }
            if (action == null || avatar == null || desktopPose) return;
            elapsed += Mathf.Clamp(delta, 0, .05f);
            if (riseTime > 0)
            {
                Vector3 standing = start; standing.y = home.y;
                avatar.transform.position = Vector3.Lerp(start, standing, Smooth(elapsed / riseTime)); avatar.transform.rotation = Quaternion.Slerp(startRotation, homeRotation, Smooth(elapsed / riseTime));
                if (elapsed < riseTime) return;
                start = standing; elapsed = 0; riseTime = 0;
                routeLength = 0; Vector3 last = start; foreach (var point in route) { routeLength += Vector3.Distance(last, point); last = point; }
                duration = Mathf.Max(.8f, routeLength / height * 3.6f);
            }
            foreach (var pair in rest) if (pair.Key != null) pair.Key.localRotation = pair.Value;
            if (duration > 0 && elapsed < duration)
            {
                float t = Smooth(elapsed / duration), remaining = t * routeLength; Vector3 previous = start, direction = target - start;
                foreach (var point in route) { float distance = Vector3.Distance(previous, point); if (remaining <= distance) { avatar.transform.position = Vector3.Lerp(previous, point, distance > 0 ? remaining / distance : 1); direction = point - previous; break; } remaining -= distance; previous = point; }
                float weight = Mathf.Min(1, elapsed / .25f, (duration - elapsed) / .25f), gait = Mathf.Sin(elapsed * 7) * .38f * weight;
                if (direction.sqrMagnitude > .0001f) avatar.transform.rotation = Quaternion.Slerp(homeRotation, Quaternion.LookRotation(new Vector3(direction.x, 0, direction.z)), weight);
                Rotate("leftThigh", gait); Rotate("rightThigh", -gait); Rotate("leftKnee", Mathf.Max(0, -gait) * 1.35f); Rotate("rightKnee", Mathf.Max(0, gait) * 1.35f); Rotate("leftArm", -gait * .4f); Rotate("rightArm", gait * .4f); return;
            }
            float after = Mathf.Max(0, elapsed - duration), blend = Smooth(after / .6f), wave = Mathf.Sin(after * 5);
            if (action == "touch_headpat" || action == "touch_poke")
            {
                const float seconds = .65f;
                float weight = Mathf.Sin(Mathf.PI * Mathf.Clamp01(after / seconds));
                Rotate("head", (action == "touch_headpat" ? .17f : -.23f) * weight, 0, .10f * weight);
                if (after >= seconds) { Restore(); action = null; if (idle != null) idle.MotionOwned = false; }
                return;
            }
            if (duration > 0) { avatar.transform.position = target; avatar.transform.rotation = Quaternion.Slerp(homeRotation, targetRotation, blend); }
            if (action == "bed")
            {
                Quaternion lying = targetRotation * Quaternion.Euler(-90, 0, 0);
                Vector3 mattress = ImportedRoom ? target : home + new Vector3(1.05f, .32f, -.62f) * height;
                Vector3 offset = lying * Vector3.Scale(bodyCenter, avatar.transform.lossyScale);
                Vector3 lyingOrigin = mattress + Vector3.up * Mathf.Min(bodyDepth, height * .25f) * .5f - offset;
                avatar.transform.position = Vector3.Lerp(target, lyingOrigin, blend); avatar.transform.rotation = Quaternion.Slerp(homeRotation, lying, blend);
                if (!wasSleeping && blend >= 1) { location = "bed"; wasSleeping = true; SleepChanged?.Invoke(true); } return;
            }
            if (action == "sit") { location = "sit"; avatar.transform.position = target - Vector3.up * height * .25f * blend; Rotate("leftThigh", -1.4f * blend); Rotate("rightThigh", -1.4f * blend); Rotate("leftKnee", 1.4f * blend); Rotate("rightKnee", 1.4f * blend); return; }
            if (action == "desk") { location = "desk"; Rotate("leftArm", .25f * blend, 0, -.35f * blend); Rotate("rightArm", .25f * blend, 0, .35f * blend); Rotate("leftElbow", 0, -.7f * blend); Rotate("rightElbow", 0, .7f * blend); return; }
            if (action == "mirror") { location = "mirror"; return; }
            if (action == "roam" && after > 6) { Act("roam"); return; }
            if (action == "nod") Rotate("head", wave * .12f);
            else if (action == "shake_head" || action == "explore") Rotate("head", 0, wave * (action == "explore" ? .35f : .12f));
            else if (action == "stretch") { float lift = Mathf.Sin(Mathf.Clamp01(after / 3) * Mathf.PI) * .8f; Rotate("leftArm", 0, 0, -lift); Rotate("rightArm", 0, 0, lift); }
            else if (Gestures.Contains(action))
            {
                float sign = Viewport.LoadedFormat == "VRM" ? -1 : 1;
                if (action == "chest_tap") { Rotate("rightArm", .3f, 0, -.65f * sign); Rotate("rightElbow", 0, .9f + wave * .08f); }
                else if (action.StartsWith("laugh")) { Rotate("torso", .12f + Mathf.Abs(wave) * .07f); Rotate("head", wave * .06f); }
                else DanceStep(after);
            }
            if (Gestures.Contains(action)) ClearArms();
            if (!looping && after > (duration > 0 ? .6f : 3))
            {
                location = action;
                Restore();
                if (duration <= 0) { avatar.transform.position = start; avatar.transform.rotation = startRotation; }
                action = null;
                if (idle != null) idle.MotionOwned = false;
            }
        }
        // Ported from the web app's model-dance.js. The old Unity version only
        // lifted one arm; the reference routine also moves the root, chest,
        // head, wrists and legs with the beat.
        void DanceStep(float time)
        {
            bool vrm = Viewport != null && Viewport.LoadedFormat == "VRM";
            float sign = vrm ? -1 : 1;
            float beat = time * Mathf.PI * 2 * 1.6f, sway = Mathf.Sin(beat * .5f), pulse = Mathf.Sin(beat);
            float bounce = (1 - Mathf.Cos(beat)) * .5f;
            float blend = Smooth(time / .35f);
            bool twist = action == "twist", disco = action == "disco", march = action == "march";
            bool hands = action == "hands_both" || action == "hand_left" || action == "hand_right";
            bool waveStyle = action == "wave";
            Vector3 motion = Vector3.zero;
            float turn = 0;
            if (twist) { motion.y = .015f * bounce; turn = pulse * .20f; }
            else if (disco) motion.y = .035f * bounce;
            else if (march) motion.y = .07f * bounce;
            else { motion.x = sway * (action == "step" ? .45f : .16f); motion.y = bounce * .12f; turn = sway * .06f; }
            avatar.transform.position = start + motion * blend;
            avatar.transform.rotation = startRotation * Quaternion.Euler(0, turn * Mathf.Rad2Deg * blend, 0);

            void Pose(string key, float x = 0, float y = 0, float z = 0)
            {
                if (!bones.TryGetValue(key, out var bone) || !rest.TryGetValue(bone, out var origin)) return;
                Quaternion target = origin * Quaternion.Euler(x * Mathf.Rad2Deg, y * Mathf.Rad2Deg, z * Mathf.Rad2Deg);
                bone.localRotation = Quaternion.Slerp(origin, target, blend);
            }

            if (hands)
            {
                bool left = action != "hand_right", right = action != "hand_left";
                Pose("torso"); Pose("chest"); Pose("neck"); Pose("head");
                Pose("leftArm", 0, -.10f, vrm ? 1.35f : -.72f);
                Pose("rightArm", 0, .10f, vrm ? -1.35f : .72f);
                Pose("leftElbow", 0, -.18f); Pose("rightElbow", 0, .18f);
                Pose("leftWrist"); Pose("rightWrist");
                return;
            }
            if (twist || disco || march)
            {
                Pose("torso", 0, twist ? pulse * .16f : 0, disco ? sway * .10f : 0);
                Pose("chest", 0, twist ? -pulse * .20f : 0);
                Pose("head", 0, twist ? -pulse * .08f : 0, disco ? -sway * .06f : 0);
                float left = disco ? .95f + .35f * pulse : twist ? .30f : .20f + .15f * pulse;
                float right = disco ? .18f : twist ? .30f : .20f - .15f * pulse;
                Pose("leftArm", disco ? -.35f : -pulse * .12f, -.15f, vrm ? 1.35f - left : -.72f + left);
                Pose("rightArm", pulse * .12f, .15f, vrm ? -1.35f + right : .72f - right);
                Pose("leftElbow", 0, twist ? -.9f : -.35f);
                Pose("rightElbow", 0, twist ? .9f : .35f);
                Pose("leftWrist", disco ? pulse * .25f : 0);
                Pose("rightWrist");
                float lift = march ? .32f : 0;
                Pose("leftThigh", Mathf.Max(0, pulse) * lift, twist ? pulse * .12f : 0);
                Pose("rightThigh", Mathf.Max(0, -pulse) * lift, twist ? pulse * .12f : 0);
                Pose("leftKnee", -Mathf.Max(0, pulse) * lift * .6f);
                Pose("rightKnee", -Mathf.Max(0, -pulse) * lift * .6f);
                return;
            }
            Pose("torso", pulse * .035f, sway * .1f, sway * .075f);
            Pose("chest", -.025f, -sway * .06f, -sway * .035f);
            Pose("head", bounce * .035f, -sway * .08f, -sway * .04f);
            float liftL = waveStyle ? .42f + (Mathf.Sin(beat * .5f) + 1) * .28f : .18f + (sway + 1) * .14f;
            float liftR = waveStyle ? .42f + (Mathf.Sin(beat * .5f + 1.2f) + 1) * .28f : .18f + (1 - sway) * .14f;
            Pose("leftArm", pulse * .10f, -.10f - liftL * .2f, vrm ? 1.35f - liftL : -.72f + liftL);
            Pose("rightArm", -pulse * .10f, .10f + liftR * .2f, vrm ? -1.35f + liftR : .72f - liftR);
            Pose("leftElbow", 0, -.24f - liftL * .55f, -.04f);
            Pose("rightElbow", 0, .24f + liftR * .55f, .04f);
            Pose("leftWrist", pulse * .12f, 0, -.05f + liftL * .12f);
            Pose("rightWrist", -pulse * .12f, 0, .05f - liftR * .12f);
            Pose("leftThigh", Mathf.Max(0, pulse) * .08f, 0, sway * .025f);
            Pose("rightThigh", Mathf.Max(0, -pulse) * .08f, 0, sway * .025f);
            Pose("leftKnee", -.06f - bounce * .06f);
            Pose("rightKnee", -.06f - bounce * .06f);
        }

        void ClearArms()
        {
            if (!bones.ContainsKey("torso") || avatar == null) return;
            float radius = height * .105f, sign = Viewport.LoadedFormat == "VRM" ? -1 : 1;
            Vector3 center = avatar.transform.InverseTransformPoint(bones["torso"].position);
            foreach (string side in new[] { "left", "right" })
            {
                if (!bones.TryGetValue(side + "Arm", out var upper) || !bones.TryGetValue(side + "Elbow", out var elbow)) continue;
                Vector3 point = avatar.transform.InverseTransformPoint(elbow.position);
                bool inside = Mathf.Abs(point.x - center.x) < radius && Mathf.Abs(point.z - center.z) < radius * .9f && point.y > center.y && point.y < center.y + height * .38f;
                if (!inside && bones.TryGetValue(side + "Wrist", out var wrist))
                {
                    point = avatar.transform.InverseTransformPoint(wrist.position);
                    inside = Mathf.Abs(point.x - center.x) < radius * .8f && Mathf.Abs(point.z - center.z) < radius * .8f && point.y > center.y && point.y < center.y + height * .38f;
                }
                if (inside) upper.localRotation *= Quaternion.Euler(0, 0, (side == "left" ? -.18f : .18f) * sign);
            }
        }

        void BuildSimple()
        {
            simple = new GameObject("Simple Companion room"); simple.transform.SetParent(transform, false);
            void Box(Vector3 size, Vector3 position, Color color)
            {
                var box = GameObject.CreatePrimitive(PrimitiveType.Cube); box.name = "Room furniture"; box.transform.SetParent(simple.transform, false); box.transform.position = home + position * height; box.transform.localScale = size * height; box.layer = 30; Destroy(box.GetComponent<Collider>());
                var material = new Material(Shader.Find("Universal Render Pipeline/Lit")); material.color = color; box.GetComponent<Renderer>().sharedMaterial = material;
                var assets = box.AddComponent<SakuraImportedAssets>(); assets.Owned.Add(material);
            }
            Box(new Vector3(3.5f,.04f,3.5f), new Vector3(0,-.03f,-.4f), new Color(.22f,.25f,.32f));
            Box(new Vector3(.95f,.06f,.5f), new Vector3(-1.05f,.53f,-.62f), new Color(.48f,.34f,.29f));
            Box(new Vector3(.75f,.25f,1.2f), new Vector3(1.05f,.125f,-.62f), new Color(.64f,.57f,.71f));
            Box(new Vector3(.7f,.07f,1.15f), new Vector3(1.05f,.285f,-.62f), new Color(.93f,.87f,.91f));
            Box(new Vector3(.56f,1.04f,.04f), new Vector3(-.04f,.6f,-1.85f), new Color(.55f,.68f,.76f));
            Box(new Vector3(.48f,.3f,.04f), new Vector3(-1.05f,.72f,-.8f), new Color(.08f,.15f,.2f));
        }
        void OnDisable() { DisableRoom(); }
    }
}
