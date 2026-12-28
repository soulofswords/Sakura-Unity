using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Live2D.Cubism.Core;
using Live2D.Cubism.Framework;
using Live2D.Cubism.Framework.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UniVRM10;

namespace Sakura.Unity
{
    [DefaultExecutionOrder(-20)]
    public sealed class SakuraIdleMotion : MonoBehaviour, ICubismUpdatable
    {
        public bool Breathing = true, Blinking = true, IdleMotions = true, MotionOwned;
        public float BreathStrength = 1, BreathSpeed = 1;
        public bool HasUpdateController { get; set; }
        public int ExecutionOrder => 560;
        public bool NeedsUpdateOnEditing => false;
        public int AuthoredIdleCount => clips.Count;
        public float BreathValue { get; private set; }
        public float BlinkValue { get; private set; }
        public bool Companion = true;
        CubismModel cubism;
        SakuraLive2DMotions playback;
        readonly Dictionary<string, CubismParameter> channels = new Dictionary<string, CubismParameter>();
        readonly Dictionary<CubismParameter, (float before, float after)> idleWrites = new Dictionary<CubismParameter, (float, float)>();
        Vector3 torso;
        float hair, hairVelocity;
        public float Sway = 1;

        void Start()
        {
            if (cubism == null) return;
            playback = GetComponent<SakuraLive2DMotions>();
            foreach (var parameter in cubism.Parameters) channels[parameter.Id] = parameter;
            // Leave physics outputs to the model's own solver.
            var rig = GetComponent<SakuraModelTools>()?.Live2DPhysicsRig;
            if (rig?.SubRigs == null) return;
            var drivers = new Dictionary<string, string>();
            foreach (var chain in rig.SubRigs)
            {
                if (chain?.Output == null) continue;
                foreach (var output in chain.Output)
                {
                    string id = output.DestinationId;
                    if (string.IsNullOrEmpty(id)) continue;
                    channels.Remove(id);
                    if (chain.Input == null) continue;
                    foreach (var input in chain.Input)
                        if (MatchesIdleDriver(id, input.SourceId)) drivers[id] = input.SourceId;
                }
            }
            // Resolve after filtering all outputs. Never write a different chain's derived value.
            var bindings = new Dictionary<string, CubismParameter>();
            foreach (var driver in drivers)
                if (channels.TryGetValue(driver.Value, out var parameter)) bindings[driver.Key] = parameter;
            foreach (var binding in bindings) channels[binding.Key] = binding.Value;
        }

        public static bool MatchesIdleDriver(string output, string input)
        {
            if (string.IsNullOrEmpty(input) || string.IsNullOrEmpty(output)) return false;
            bool head = output == "ParamAngleX" || output == "ParamAngleY" || output == "ParamAngleZ";
            bool body = output == "ParamBodyAngleX" || output == "ParamBodyAngleY" || output == "ParamBodyAngleZ";
            if (!head && !body) return false;
            string axis = output.Substring(output.Length - 1);
            if (input == (head ? "Angle" : "Position") + axis) return true;
            return input.StartsWith(output, StringComparison.Ordinal)
                && input.Length >= output.Length + 5
                && input.EndsWith("input", StringComparison.OrdinalIgnoreCase)
                && input.Substring(output.Length, input.Length - output.Length - 5).All(char.IsDigit);
        }

        void RestoreIdle()
        {
            foreach (var pair in idleWrites)
                if (pair.Key != null && Mathf.Approximately(pair.Key.Value, pair.Value.after))
                    pair.Key.Value = pair.Value.before;
            idleWrites.Clear();
        }

        void Offset(string id, float amount)
        {
            if (!channels.TryGetValue(id, out var p)) return;
            float before = p.Value;
            p.Value = Mathf.Clamp(before + amount * (p.MaximumValue - p.MinimumValue) * .5f, p.MinimumValue, p.MaximumValue);
            idleWrites[p] = (before, p.Value);
        }

        public static Vector3 IdleTurn(float seconds)
        {
            return new Vector3(.12f * Mathf.Sin(seconds * .91f) + .05f * Mathf.Sin(seconds * .38f),
                .07f * Mathf.Sin(seconds * 1.36f), .09f * Mathf.Sin(seconds * .73f));
        }

        private Vector3 moodTilt, targetTilt;
        private float moodUntil;
        public static Vector3 MoodTilt(string mood)
        {
            switch ((mood ?? "").ToLowerInvariant())
            {
                case "happy": case "amused": case "excited": case "joy": return new Vector3(-3, 0, 4);
                case "sad": case "concerned": case "worried": return new Vector3(5, 0, -2);
                case "curious": case "surprised": return new Vector3(-2, 2, -6);
                case "shy": case "embarrassed": return new Vector3(4, -4, 3);
                case "focused": case "serious": return new Vector3(2, 0, 0);
                default: return Vector3.zero;
            }
        }

        internal void SpeakMood(string mood, float seconds)
        {
            targetTilt = MoodTilt(mood);
            moodUntil = Time.unscaledTime + Mathf.Max(0, seconds);
        }

        void SwayLive2D()
        {
            if (!Companion || !IdleMotions || clips.Count != 0 || Sway <= 0 || (playback != null && playback.Playing)) return;
            var dt = Mathf.Min(Time.deltaTime, .05f);
            var headTurn = IdleTurn(time) * (Sway * idleBlend) + new Vector3(moodTilt.y, -moodTilt.x, moodTilt.z) * idleBlend;
            torso = Vector3.Lerp(torso, headTurn, 1 - Mathf.Exp(-4 * dt));
            Offset("ParamAngleX", headTurn.x);
            Offset("ParamAngleY", headTurn.y);
            Offset("ParamAngleZ", headTurn.z);
            Offset("ParamBodyAngleX", torso.x * .6f);
            Offset("ParamBodyAngleY", torso.y * .4f);
            Offset("ParamBodyAngleZ", torso.z * .65f);
            // Only drive continuous sway channels, never hair visibility or costume switches.
            float lag = (torso.x - headTurn.x + torso.z - headTurn.z) * 2;
            hair = Mathf.SmoothDamp(hair, lag, ref hairVelocity, .18f, 2, dt);
            Offset("ParamHairFront", hair);
            Offset("ParamHairSide", hair * .8f);
            Offset("ParamHairBack", hair * .55f);
            Offset("ParamRibbonSwing", hair * .7f);
        }
        CubismParameter[] blinkParameters;
        readonly List<(CubismParameter parameter, float strength)> breathParameters = new List<(CubismParameter, float)>();
        Vrm10Instance vrm;
        SkinnedMeshRenderer face;
        int blinkIndex = -1;
        readonly List<AnimationClip> clips = new List<AnimationClip>();
        readonly Dictionary<Transform, (Quaternion before, Quaternion after)> offsets = new Dictionary<Transform, (Quaternion, Quaternion)>();
        Transform chest, head, neck;
        readonly Dictionary<string, Transform> bones = new Dictionary<string, Transform>();
        float poseTime, idleBlend;
        int poseIndex, posePhase;
        static readonly Dictionary<string, Vector3>[] Poses =
        {
            new Dictionary<string, Vector3> { ["head"] = new Vector3(0,.025f,.045f), ["neck"] = new Vector3(0,0,-.018f), ["chest"] = new Vector3(0,-.012f,0) },
            new Dictionary<string, Vector3> { ["chest"] = new Vector3(-.025f,0,0), ["leftArm"] = new Vector3(.025f,-.03f,.055f), ["rightArm"] = new Vector3(.025f,.03f,-.055f) },
            new Dictionary<string, Vector3> { ["head"] = new Vector3(.025f,0,-.025f), ["leftElbow"] = new Vector3(0,-.14f,0), ["rightElbow"] = new Vector3(0,.14f,0), ["leftWrist"] = new Vector3(.04f,0,.025f), ["rightWrist"] = new Vector3(.04f,0,-.025f) },
            new Dictionary<string, Vector3> { ["torso"] = new Vector3(0,0,.018f), ["chest"] = new Vector3(0,.018f,-.01f), ["neck"] = new Vector3(0,0,-.008f), ["head"] = new Vector3(.018f,-.025f,-.012f), ["leftArm"] = new Vector3(.015f,0,.035f), ["rightArm"] = new Vector3(.01f,0,-.02f) },
            new Dictionary<string, Vector3> { ["chest"] = new Vector3(-.028f,0,0), ["neck"] = new Vector3(.012f,0,0), ["leftArm"] = new Vector3(-.03f,-.04f,.07f), ["rightArm"] = new Vector3(-.03f,.04f,-.07f), ["leftElbow"] = new Vector3(0,-.06f,0), ["rightElbow"] = new Vector3(0,.06f,0) },
            new Dictionary<string, Vector3> { ["torso"] = new Vector3(0,-.008f,-.012f), ["chest"] = new Vector3(0,.015f,.006f), ["neck"] = new Vector3(0,.025f,.008f), ["head"] = new Vector3(.008f,.055f,.018f), ["rightWrist"] = new Vector3(.025f,0,-.035f) }
        };
        float time, nextBlink = 3, blinkStart = -1;
        string preference;
        [Serializable] class Options { public bool breathing = true, blinking = true, idle = true; public float strength = 1, speed = 1; public float sway; public bool hasSway; }

        public void Initialize(string path)
        {
            preference = "sakura-motion:" + Path.GetFullPath(path).ToLowerInvariant();
            if (PlayerPrefs.HasKey(preference))
            {
                try { var saved = JsonUtility.FromJson<Options>(PlayerPrefs.GetString(preference)); Sway = saved.hasSway ? Mathf.Clamp(saved.sway, 0, 2) : 1; Breathing = saved.breathing; Blinking = saved.blinking; IdleMotions = saved.idle; BreathStrength = Mathf.Clamp(saved.strength, 0, 2); BreathSpeed = Mathf.Clamp(saved.speed, .25f, 3); }
                catch (ArgumentException) { }
            }
            cubism = GetComponent<CubismModel>();
            if (cubism != null)
            {
                blinkParameters = cubism.Parameters.Where(parameter => parameter.Id == "ParamEyeLOpen" || parameter.Id == "ParamEyeROpen" || parameter.GetComponent<CubismEyeBlinkParameter>() != null).ToArray();
                foreach (string kind in new[] { "breath", "shoulder", "chest" })
                {
                    var parameter = cubism.Parameters.FirstOrDefault(value => value.Id.IndexOf(kind, StringComparison.OrdinalIgnoreCase) >= 0 && (kind == "breath" || value.Id.IndexOf('Y') >= 0));
                    if (parameter != null) breathParameters.Add((parameter, kind == "breath" ? 1 : .15f));
                }
                if (breathParameters.Count == 0)
                {
                    var sway = cubism.Parameters.FirstOrDefault(parameter => parameter.Id == "ParamBodyAngleZ");
                    if (sway != null) breathParameters.Add((sway, .004f));
                }
                var json = JObject.Parse(File.ReadAllText(path));
                var motions = json["FileReferences"]?["Motions"] as JObject;
                if (motions != null)
                    foreach (var group in motions.Properties().Where(group => group.Name.IndexOf("idle", StringComparison.OrdinalIgnoreCase) >= 0))
                        foreach (var entry in ((JArray)group.Value).Take(20))
                        {
                            string motionPath = SakuraModelImport.ResolveFile(Path.GetDirectoryName(path), entry.Value<string>("File"));
                            if (!File.Exists(motionPath) || new FileInfo(motionPath).Length > 8 * 1024 * 1024) continue;
                            try { clips.Add(CubismMotion3Json.LoadFrom(File.ReadAllText(motionPath)).ToAnimationClip()); }
                            catch (Exception error) { Debug.LogWarning("Idle motion not loaded: " + error.Message); }
                        }
                var update = GetComponent<CubismUpdateController>(); HasUpdateController = update != null; if (update != null) update.Refresh();
                return;
            }
            vrm = GetComponent<Vrm10Instance>();
            // UniVRM builds its control rig lazily. Caching the original skeleton first
            // makes every idle rotation disappear when the rig processes LateUpdate.
            var controlRig = vrm != null ? vrm.Runtime.ControlRig : null;
            var animator = GetComponentInChildren<Animator>();
            Transform Bone(HumanBodyBones id) => controlRig != null ? controlRig.GetBoneTransform(id) : animator.GetBoneTransform(id);
            if (controlRig != null || (animator != null && animator.isHuman))
            {
                chest = Bone(HumanBodyBones.UpperChest) ?? Bone(HumanBodyBones.Chest);
                head = Bone(HumanBodyBones.Head); neck = Bone(HumanBodyBones.Neck);
                bones["torso"] = Bone(HumanBodyBones.Spine);
                bones["leftArm"] = Bone(HumanBodyBones.LeftUpperArm); bones["rightArm"] = Bone(HumanBodyBones.RightUpperArm);
                bones["leftElbow"] = Bone(HumanBodyBones.LeftLowerArm); bones["rightElbow"] = Bone(HumanBodyBones.RightLowerArm);
                bones["leftWrist"] = Bone(HumanBodyBones.LeftHand); bones["rightWrist"] = Bone(HumanBodyBones.RightHand);
            }
            else
            {
                var transforms = GetComponentsInChildren<Transform>();
                Transform Find(params string[] names) => transforms.FirstOrDefault(bone => names.Any(name => bone.name.Equals(name, StringComparison.OrdinalIgnoreCase)));
                chest = Find("上半身2", "上半身", "chest", "upperchest"); head = Find("頭", "head"); neck = Find("首", "neck");
                bones["torso"] = Find("上半身", "spine"); bones["leftArm"] = Find("左腕", "leftArm"); bones["rightArm"] = Find("右腕", "rightArm");
                bones["leftElbow"] = Find("左ひじ", "左肘", "leftElbow"); bones["rightElbow"] = Find("右ひじ", "右肘", "rightElbow");
                bones["leftWrist"] = Find("左手首", "leftWrist"); bones["rightWrist"] = Find("右手首", "rightWrist");
            }
            bones["head"] = head; bones["neck"] = neck; bones["chest"] = chest;
            // Match the reference app's rig-derived relaxed pose, rather than assuming arm axes.
            foreach (string side in new[] { "left","right" })
            {
                if (!bones.TryGetValue(side + "Arm",out var arm) || arm == null || !bones.TryGetValue(side + "Elbow",out var elbow) || elbow == null) continue;
                var direction = elbow.position - arm.position;
                if (direction.sqrMagnitude < .000001f) continue;
                float sign = Mathf.Sign(transform.InverseTransformPoint(arm.position).x);
                if (sign == 0) sign = side == "left" ? 1 : -1;
                var lowered = transform.TransformDirection(new Vector3(sign * .18f,-1,.06f).normalized);
                arm.rotation = Quaternion.FromToRotation(direction.normalized,lowered) * arm.rotation;
                elbow.localRotation *= Quaternion.Euler(.1f * Mathf.Rad2Deg,0,0);
                if (bones.TryGetValue(side + "Wrist",out var wrist) && wrist != null) wrist.localRotation *= Quaternion.Euler(.04f * Mathf.Rad2Deg,0,0);
            }
            Debug.Log("[Sakura] idle rig chest=" + (chest != null) + " head=" + (head != null) + " neck=" + (neck != null)
                + " arms=" + (bones.ContainsKey("leftArm") && bones.ContainsKey("rightArm")) + " torso=" + bones.ContainsKey("torso")
                + " enabled=" + IdleMotions + " companion=" + Companion);
            foreach (var mesh in GetComponentsInChildren<SkinnedMeshRenderer>())
            {
                for (int index = 0; index < mesh.sharedMesh.blendShapeCount; index++)
                    if (new[] { "まばたき", "blink", "目_まばたき" }.Contains(mesh.sharedMesh.GetBlendShapeName(index).ToLowerInvariant()))
                    { face = mesh; blinkIndex = index; break; }
                if (face != null) break;
            }
        }
        public void Save()
        {
            PlayerPrefs.SetString(preference, JsonUtility.ToJson(new Options { breathing = Breathing, blinking = Blinking, idle = IdleMotions, strength = BreathStrength, speed = BreathSpeed, hasSway = true, sway = Sway })); PlayerPrefs.Save();
        }
        void Update()
        {
            foreach (var item in offsets) if (item.Key != null && item.Key.localRotation.Equals(item.Value.after)) item.Key.localRotation = item.Value.before;
            offsets.Clear();
            moodTilt = Vector3.Lerp(moodTilt, Time.unscaledTime < moodUntil && !MotionOwned ? targetTilt : Vector3.zero,
                1 - Mathf.Exp(-Time.unscaledDeltaTime * 5f));
            if (MotionOwned) { poseTime = idleBlend = 0; posePhase = 0; torso = Vector3.zero; hair = hairVelocity = 0; return; }
            idleBlend = Mathf.MoveTowards(idleBlend, Companion && IdleMotions ? 1 : 0, Mathf.Min(Time.deltaTime, .05f) * 1.5f);
            time += Mathf.Min(Time.deltaTime, .05f);
            poseTime += Mathf.Min(Time.deltaTime, .05f);
            float duration = posePhase == 0 ? 3 + poseIndex % 3 * 1.5f : posePhase == 1 ? 1.2f : posePhase == 2 ? 2.2f : 1.4f;
            if (poseTime >= duration) { poseTime = 0; posePhase = (posePhase + 1) % 4; if (posePhase == 0) poseIndex++; }
            if (blinkStart < 0 && time >= nextBlink) blinkStart = time;
            float progress = blinkStart < 0 ? 0 : (time - blinkStart) * 7;
            if (progress >= Mathf.PI) { blinkStart = -1; nextBlink = time + UnityEngine.Random.Range(2.5f, 6.5f); progress = 0; }
            BlinkValue = Blinking ? Mathf.Sin(progress) : 0;
            if (vrm != null) vrm.Runtime.Expression.SetWeight(ExpressionKey.Blink, BlinkValue);
            float wave = .5f - .5f * Mathf.Cos(time * Mathf.PI * 2 / 4.5f * BreathSpeed);
            BreathValue = Breathing ? wave * wave * (3 - 2 * wave) * BreathStrength : 0;
            if (cubism != null && IdleMotions && clips.Count > 0 && (playback == null || !playback.Playing))
            {
                var clip = clips[(int)(time / 30) % clips.Count]; clip.SampleAnimation(gameObject, clip.length > 0 ? time % clip.length : 0);
            }
        }
        public void OnLateUpdate()
        {
            RestoreIdle();
            if (!isActiveAndEnabled || MotionOwned || cubism == null) return;
            if (playback != null && playback.Playing) return;
            if (Breathing) foreach (var entry in breathParameters)
            {
                var parameter = entry.parameter;
                parameter.Value = Mathf.Clamp(parameter.DefaultValue + (parameter.MaximumValue - parameter.DefaultValue) * BreathValue * entry.strength, parameter.MinimumValue, parameter.MaximumValue);
            }
            SwayLive2D();
            if (Blinking) foreach (var parameter in blinkParameters) parameter.Value = Mathf.Lerp(parameter.DefaultValue, parameter.MinimumValue, BlinkValue);
        }
        private float desktopEyeClosure;

        internal void SetDesktopEyeClosure(float value, bool force = false)
        {
            if (!force && Mathf.Approximately(desktopEyeClosure, value)) return;
            desktopEyeClosure = value;
            if (face != null && blinkIndex >= 0) face.SetBlendShapeWeight(blinkIndex, value * 100);
            vrm?.Runtime?.Expression?.SetWeight(ExpressionKey.Blink, value);
        }

        void LateUpdate()
        {
            if (cubism != null) { if (!HasUpdateController) OnLateUpdate(); return; }
            if (MotionOwned) return;
            if (face != null && blinkIndex >= 0) face.SetBlendShapeWeight(blinkIndex, BlinkValue * 100);
            void Rotate(Transform bone, Vector3 radians)
            {
                if (bone == null) return;
                var before = bone.localRotation; var after = before * Quaternion.Euler(radians * Mathf.Rad2Deg);
                bone.localRotation = after; after = bone.localRotation;
                offsets[bone] = (offsets.TryGetValue(bone, out var previous) ? previous.before : before, after);
            }
            if (Breathing) Rotate(chest, new Vector3(Mathf.Sin(time * Mathf.PI * 2 / 3.2f * BreathSpeed) * .009f * BreathStrength, 0, 0));
            if (!Companion) return;
            if (IdleMotions)
            {
                // Head leads the neck and upper body. Use local offsets so the feet stay planted.
                Rotate(head, moodTilt * (.75f * Mathf.Deg2Rad * idleBlend));
                Rotate(chest, moodTilt * (.25f * Mathf.Deg2Rad * idleBlend));
                float amount = Sway * idleBlend;
                var look = IdleTurn(time) * amount;
                var follow = IdleTurn(Mathf.Max(0, time - .22f)) * amount;
                Rotate(head, new Vector3(look.y, look.x, look.z) * .48f);
                Rotate(neck, new Vector3(follow.y, follow.x, follow.z) * .24f);
                Rotate(chest, new Vector3(0, follow.x, follow.z) * .18f);
                float Ease(float value) { float t = Mathf.Clamp01(value); return t*t*t*(t*(t*6-15)+10); }
                float weight = posePhase == 0 ? 0 : posePhase == 1 ? Ease(poseTime / 1.2f) : posePhase == 2 ? 1 : 1-Ease(poseTime / 1.4f);
                foreach (var entry in Poses[poseIndex % Poses.Length]) if (bones.TryGetValue(entry.Key, out var bone)) Rotate(bone, entry.Value * (weight * amount));
            }
        }
        void OnDisable()
        {
            RestoreIdle();
            foreach (var item in offsets) if (item.Key != null && Quaternion.Angle(item.Key.localRotation, item.Value.after) < .001f) item.Key.localRotation = item.Value.before;
            offsets.Clear();
        }
        void OnDestroy() { foreach (var clip in clips) if (clip != null) Destroy(clip); }
    }
}
