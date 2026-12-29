using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using UniVRM10;
using UnityEngine;
using UnityEngine.UIElements;

namespace Sakura.Unity
{
    [DefaultExecutionOrder(31000)]
    public sealed class SakuraRigMonitor : MonoBehaviour
    {
        [Serializable] public sealed class Measurement
        {
            public string id, name;
            public int total, bad, jitter, outsideLimit, persistentBend;
            public bool Unstable => ShouldRepair(total, bad, jitter, outsideLimit, persistentBend, false);
            public static bool ShouldRepair(int total, int bad, int jitter, int outsideLimit, int persistentBend, bool manualRepair)
                => bad >= 3 || (total >= 30 && (jitter >= 12 || outsideLimit >= Math.Max(20, (total * 7 + 9) / 10) ||
                    (manualRepair && persistentBend * 5 >= total * 2)));
            // Chest motion alone can exceed the generic jitter threshold.
            public bool CanAutoFix(bool isPmx) =>
                !isPmx || bad >= 3 || !SakuraAvatarViewport.IsBreastBone(name);

            public void Add(Vector3 position, Vector3 rest, Quaternion rotation, Quaternion reference, Quaternion previous,
                float unit, float maxAngle, bool hair)
            {
                total++;
                bool finite = float.IsFinite(position.x) && float.IsFinite(position.y) && float.IsFinite(position.z) &&
                    float.IsFinite(rotation.x) && float.IsFinite(rotation.y) && float.IsFinite(rotation.z) && float.IsFinite(rotation.w);
                if (!finite || Vector3.Distance(position, rest) > Mathf.Max(.5f * unit, rest.magnitude * 1.5f)) bad++;
                float angle = finite ? Quaternion.Angle(rotation, reference) : 180;
                if (!finite || (angle > 2.6f && Quaternion.Angle(rotation, previous) > 1.2f)) jitter++;
                if (finite && angle > maxAngle + 15) outsideLimit++;
                if (hair && finite && angle > Mathf.Max(25, maxAngle * .6f)) persistentBend++;
            }
        }
        [Serializable] public sealed class RigidbodyDamping { public int index; public float linear, angular; }
        [Serializable] public sealed class JointSpring
        {
            public int index;
            public float[] linear = Array.Empty<float>();
            public float[] angular = Array.Empty<float>();
        }
        [Serializable] public sealed class PhysicsBackup
        {
            public string kind;
            public List<RigidbodyDamping> rigidbodies = new List<RigidbodyDamping>();
            public List<JointSpring> joints = new List<JointSpring>();
            public SakuraModelTools.VrmSpringSettings vrmSprings;
        }
        [Serializable] sealed class Report
        {
            public int version = 1;
            public string fingerprint, checkedAt;
            public List<string> frozen = new List<string>();
            public List<Measurement> measurements = new List<Measurement>();
            public bool repaired;
            public PhysicsBackup backup;
        }
        sealed class Node
        {
            public Transform bone;
            public Vector3 rest;
            public Quaternion reference, previous;
            public Measurement data;
            public float maxAngle;
            public Action freeze;
            public Func<bool> frozen;
            public bool ignored, hair;
        }
        readonly List<Node> nodes = new List<Node>();
        Report report;
        string storage;
        float started, next;
        bool running, repair, verifyRepair, referenceCaptured;
        PhysicsBackup pendingBackup;
        SakuraPmxModel pmx;
        public bool RepairApplied { get; private set; }
        public string Status { get; private set; } = "Physics diagnosis not started.";
        public string ReferenceSnapshot { get; private set; }
        public string DiagnosticSnapshot { get; private set; }
        public string RepairStatus => RepairApplied
            ? "Repair active: spring and damping forces were stabilized without freezing bones. Use Undo repair to restore authored physics."
            : "Repair not active: if bones remain unstable, use Freeze below to fix them in their rest pose.";

        public void Initialize(string modelFile)
        {
            string fingerprint;
            using (var sha = SHA256.Create()) fingerprint = BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(modelFile))).Replace("-", "");
            storage = Path.Combine(Application.persistentDataPath, "rig-checks", fingerprint + ".json");
            report = new Report { fingerprint = fingerprint };
            pmx = GetComponent<SakuraPmxModel>();
            if (pmx != null)
            {
                var indices = pmx.Definition.physics.rigidbodies.Where(body => body.physicsKind == "dynamic" || body.physicsKind == "dynamicBone" || body.physicsKind == "dynamic-orientation")
                    .Select(body => body.boneIndex).Where(index => index >= 0 && index < pmx.Instance.BoneTransforms.Length).Distinct().Take(2048);
                foreach (int index in indices)
                {
                    var bone = pmx.Instance.BoneTransforms[index]; var (maxAngle, hair) = Classify(bone.name);
                    Add("pmx:" + index, bone, pmx.Instance.BindLocalPositions[index], pmx.Instance.BindLocalRotations[index], maxAngle, hair,
                        () => pmx.Freeze(index, true), () => pmx.Settings.frozen.Contains(index));
                }
            }
            else
            {
                var tools = GetComponent<SakuraModelTools>();
                if (tools != null)
                    foreach (var joint in GetComponentsInChildren<VRM10SpringBoneJoint>(true).Take(2048))
                    {
                        int index = tools.GetBoneIndex(joint.transform);
                        if (index < 0) continue;
                        var bone = tools.Bones[index];
                        var (maxAngle, hair) = Classify(bone.Name);
                        Add(bone.Id, bone.Transform, bone.position, bone.rotation, maxAngle, hair,
                            () => tools.Freeze(index, true), () => tools.IsFrozen(index));
                    }
            }
            try
            {
                if (File.Exists(storage) && new FileInfo(storage).Length <= 1024 * 1024)
                {
                    var saved = JsonUtility.FromJson<Report>(File.ReadAllText(storage));
                    if (saved != null && saved.version == 1 && saved.fingerprint == fingerprint && saved.frozen != null)
                    {
                        report.frozen = saved.frozen.Where(id => nodes.Any(node => node.data.id == id)).Distinct().ToList();
                        foreach (var node in nodes.Where(node => report.frozen.Contains(node.data.id))) node.freeze();
                        if (saved.repaired && saved.backup != null)
                        {
                            RestoreRepairSettings(saved.backup);
                            report.repaired = true; report.backup = saved.backup; RepairApplied = true;
                        }
                    }
                }
                Check(false);
            }
            catch (Exception error) { Status = "Saved rig check could not be restored: " + error.Message; }
        }

        static (float maxAngle, bool hair) Classify(string name)
        {
            string value = (name ?? "").ToLowerInvariant();
            bool has(params string[] terms) => terms.Any(term => value.Contains(term));
            if (has("胸", "乳", "bust", "breast", "boob", "oppai")) return (18, false);
            if (has("髪", "发", "髮", "辫", "ツインテール", "おさげ", "ポニーテール", "hair", "ponytail", "twintail", "pigtail", "ahoge", "braid")) return (50, true);
            if (has("スカート", "裾", "下摆", "下擺", "フリル", "裙", "skirt", "frill", "scarf", "muffler")) return (38, false);
            if (has("cloth", "shirt", "jacket", "bodice", "blouse", "衣服", "上衣", "襟")) return (18, false);
            if (has("尻尾", "しっぽ", "尾巴", "tail")) return (35, false);
            if (has("ネクタイ", "领带", "領帶", "necktie", "neck_tie", "tie")) return (22, false);
            if (has("リボン", "丝带", "飘带", "ribbon", "earring", "pendant", "bow")) return (28, false);
            return (48, false);
        }

        void Add(string id, Transform bone, Vector3 rest, Quaternion rotation, float maxAngle, bool hair, Action freeze, Func<bool> frozen)
            => nodes.Add(new Node { bone = bone, rest = rest, reference = rotation, previous = rotation,
                maxAngle = maxAngle, hair = hair, data = new Measurement { id = id, name = bone.name }, freeze = freeze, frozen = frozen });

        // Self-repair: stabilize physics parameters and re-seed the simulation, then verify over eight seconds.
        // Freeze is only the fallback when this verification still finds unstable bones.
        public void Repair()
        {
            if (nodes.Count == 0) { Status = "No simulated physics bones were found."; return; }
            if (running) return;
            var backup = CaptureBackup();
            if (backup == null) { Status = "No adjustable physics parameters were found for this model."; return; }
            try
            {
                ApplyRepairSettings(backup);
                pendingBackup = backup;
                StartCheck(false, true);
                Status = "Self-repair applied (damping and spring forces stabilized); verifying for eight seconds…";
            }
            catch (Exception error)
            {
                RestoreRepairSettings(backup);
                pendingBackup = null;
                Status = "Repair could not be applied: " + error.Message;
            }
        }

        public void UndoRepair()
        {
            if (report == null || !report.repaired || report.backup == null)
            { Status = "No active self-repair to undo for this model."; return; }
            try
            {
                RestoreRepairSettings(report.backup);
                report.backup = null; report.repaired = false; RepairApplied = false; Save();
                Status = "Original physics restored. Unstable bones can still be fixed with Freeze.";
            }
            catch (Exception error) { Status = "Could not restore original physics: " + error.Message; }
        }

        PhysicsBackup CaptureBackup()
        {
            var backup = new PhysicsBackup { kind = pmx != null ? "pmx" : "vrm" };
            if (pmx != null && pmx.Definition?.physics != null)
            {
                foreach (var body in pmx.Definition.physics.rigidbodies)
                    if (body.physicsKind == "dynamic" || body.physicsKind == "dynamicBone" || body.physicsKind == "dynamic-orientation")
                        backup.rigidbodies.Add(new RigidbodyDamping { index = body.index, linear = body.linearDamping, angular = body.angularDamping });
                foreach (var joint in pmx.Definition.physics.joints)
                    backup.joints.Add(new JointSpring { index = joint.index,
                        linear = joint.linearSpring == null ? Array.Empty<float>() : (float[])joint.linearSpring.Clone(),
                        angular = joint.angularSpring == null ? Array.Empty<float>() : (float[])joint.angularSpring.Clone() });
                return backup;
            }
            var tools = GetComponent<SakuraModelTools>();
            if (tools == null || !tools.HasVrmSprings) return null;
            backup.vrmSprings = new SakuraModelTools.VrmSpringSettings { stiffness = tools.VrmSprings.stiffness, gravity = tools.VrmSprings.gravity, drag = tools.VrmSprings.drag };
            return backup;
        }

        void ApplyRepairSettings(PhysicsBackup backup)
        {
            if (backup.kind == "pmx" && pmx != null)
            {
                // Extra viscous damping plus weaker joint springs stop Bullet overshoot at the 0.08 import scale.
                foreach (var body in pmx.Definition.physics.rigidbodies)
                    if (body.physicsKind == "dynamic" || body.physicsKind == "dynamicBone" || body.physicsKind == "dynamic-orientation")
                    {
                        body.linearDamping = Mathf.Clamp(Mathf.Max(body.linearDamping * 1.8f, .12f), 0, .95f);
                        body.angularDamping = Mathf.Clamp(Mathf.Max(body.angularDamping * 1.8f, .18f), 0, .95f);
                    }
                foreach (var joint in pmx.Definition.physics.joints)
                {
                    if (joint.linearSpring != null) for (int i = 0; i < joint.linearSpring.Length; i++) joint.linearSpring[i] *= .5f;
                    if (joint.angularSpring != null) for (int i = 0; i < joint.angularSpring.Length; i++) joint.angularSpring[i] *= .45f;
                }
                GetComponent<SakuraPmxPhysics>()?.Reinitialize();
            }
            else if (backup.kind == "vrm")
                GetComponent<SakuraModelTools>()?.ApplyRepairSprings();
            ReseedBones();
        }

        void RestoreRepairSettings(PhysicsBackup backup)
        {
            if (backup == null) return;
            if (backup.kind == "pmx" && pmx != null)
            {
                var bodies = backup.rigidbodies.ToDictionary(entry => entry.index);
                var joints = backup.joints.ToDictionary(entry => entry.index);
                foreach (var body in pmx.Definition.physics.rigidbodies)
                    if (bodies.TryGetValue(body.index, out var saved))
                    { body.linearDamping = saved.linear; body.angularDamping = saved.angular; }
                foreach (var joint in pmx.Definition.physics.joints)
                    if (joints.TryGetValue(joint.index, out var saved))
                    {
                        if (saved.linear != null && saved.linear.Length == joint.linearSpring.Length) Array.Copy(saved.linear, joint.linearSpring, saved.linear.Length);
                        if (saved.angular != null && saved.angular.Length == joint.angularSpring.Length) Array.Copy(saved.angular, joint.angularSpring, saved.angular.Length);
                    }
                GetComponent<SakuraPmxPhysics>()?.Reinitialize();
            }
            else if (backup.kind == "vrm")
                GetComponent<SakuraModelTools>()?.RestoreRepairSprings(backup.vrmSprings);
            ReseedBones();
        }

        void ReseedBones()
        {
            foreach (var node in nodes)
            {
                if (node.bone == null || node.frozen()) continue;
                node.bone.localPosition = node.rest;
                node.bone.localRotation = node.reference;
                node.previous = node.reference;
            }
        }

        public void Check(bool applyRepairs)
        {
            if (applyRepairs) { Repair(); return; }
            StartCheck(false);
        }

        void StartCheck(bool applyRepairs, bool verifyRepair = false)
        {
            if (nodes.Count == 0) { Status = "No simulated physics bones were found."; return; }
            foreach (var node in nodes) { node.data.total = node.data.bad = node.data.jitter = node.data.outsideLimit = node.data.persistentBend = 0; node.previous = node.bone.localRotation; node.ignored = false; }
            started = Time.unscaledTime; next = started; repair = applyRepairs; this.verifyRepair = verifyRepair;
            running = true; referenceCaptured = false;
            ReferenceSnapshot = null; DiagnosticSnapshot = null;
            Status = verifyRepair ? "Verifying the repaired physics for eight seconds: stretch, jitter and spring-limit bends."
                : "Checking simulated bones for eight seconds: stretch, jitter and spring-limit bends.";
        }

        async void Capture(bool reference)
        {
            try
            {
                var viewport = GetComponentInParent<SakuraAvatarViewport>();
                if (viewport == null || viewport.AvatarRoot != gameObject) return;
                string file = await viewport.SaveSnapshotNextFrame(reference ? "rig-reference" : "rig-diagnostic");
                if (this == null) return;
                if (reference) ReferenceSnapshot = file; else DiagnosticSnapshot = file;
            }
            catch (Exception error) { Debug.LogWarning("Rig snapshot unavailable: " + error.Message); }
        }

        void LateUpdate()
        {
            if (!running || Time.unscaledTime < next) return;
            next = Time.unscaledTime + .1f;
            if (!referenceCaptured && Time.unscaledTime - started >= 2) { referenceCaptured = true; Capture(true); }
            bool simulation = pmx == null ? GetComponent<SakuraModelTools>()?.PhysicsEnabled == true : GetComponent<SakuraPmxPhysics>()?.Simulating == true;
            if (simulation && (pmx == null || !pmx.AppearanceMatching))
                foreach (var node in nodes)
                {
                    if (node.bone == null || node.ignored || node.frozen()) continue;
                    node.data.Add(node.bone.localPosition, node.rest, node.bone.localRotation, node.reference, node.previous,
                        pmx == null ? 1 : pmx.Instance.ImportScale, node.maxAngle, node.hair);
                    node.previous = node.bone.localRotation;
                }
            if (Time.unscaledTime - started < 8) return;
            running = false;
            try
            {
                report.measurements = nodes.Select(node => node.data).ToList();
                bool manual = repair || verifyRepair;
                var candidates = nodes.Where(node => !node.ignored && !node.frozen() && node.data.CanAutoFix(pmx != null) && Measurement.ShouldRepair(
                    node.data.total, node.data.bad, node.data.jitter, node.data.outsideLimit, node.data.persistentBend, manual))
                    .ToArray();
                if (verifyRepair)
                {
                    if (candidates.Length == 0)
                    {
                        report.repaired = true; report.backup = pendingBackup; RepairApplied = true;
                        Status = "Repair stabilized the physics bones without freezing them. Use Undo repair to restore authored physics.";
                    }
                    else
                    {
                        RestoreRepairSettings(pendingBackup);
                        report.repaired = false; report.backup = null; RepairApplied = false;
                        Status = $"Repair could not stabilize {candidates.Length} bone(s) — original physics restored. Use Freeze below to fix them individually.";
                    }
                    pendingBackup = null; verifyRepair = false;
                }
                else if (repair)
                {
                    report.frozen = report.frozen.Concat(candidates.Select(node => node.data.id)).Distinct().ToList();
                    foreach (var node in candidates) node.freeze();
                    Status = candidates.Length == 0 ? "Physics check complete. No new unstable bones detected."
                        : $"Fixed and saved {candidates.Length} unstable physics bone(s).";
                }
                else if (nodes.All(node => node.data.total == 0)) Status = "No moving physics bones were sampled. Enable model physics or release fixed bones before checking again.";
                else if (candidates.Length == 0) Status = "Physics check complete. No new unstable bones detected.";
                else Status = $"Found {candidates.Length} unstable physics bone(s). Select Repair bones to self-stabilize them, or Freeze below.";
                report.checkedAt = DateTime.UtcNow.ToString("O"); Save();
                Capture(false);
            }
            catch (Exception error) { Status = "Physics check could not be saved/applied: " + error.Message; }
        }

        void Save()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(storage));
            string temporary = storage + ".tmp"; File.WriteAllText(temporary, JsonUtility.ToJson(report, true));
            if (File.Exists(storage)) File.Replace(temporary, storage, null); else File.Move(temporary, storage);
        }

        public void Forget(string id = null)
        {
            if (report == null) return;
            foreach (var node in nodes.Where(node => id == null || node.data.id == id)) node.ignored = true;
            report.frozen.RemoveAll(value => id == null || value == id);
            Save();
        }

        public static void BuildPanel(GameObject avatar, VisualElement parent)
        {
            var monitor = avatar.GetComponent<SakuraRigMonitor>();
            if (monitor == null) return;
            parent.Add(new Button(() => monitor.Repair()) { text = "Repair bones (self-stabilize)" });
            parent.Add(new Button(() => monitor.UndoRepair()) { text = "Undo repair" });
            parent.Add(new Button(() => monitor.Check(false)) { text = "Check physics for eight seconds" });
            var status = new Label(monitor.Status); status.AddToClassList("description"); parent.Add(status);
            var repairStatus = new Label(monitor.RepairStatus); repairStatus.AddToClassList("description"); parent.Add(repairStatus);
            var poll = status.schedule.Execute(() => { if (monitor != null) { status.text = monitor.Status; repairStatus.text = monitor.RepairStatus; } }).Every(200);
            status.RegisterCallback<DetachFromPanelEvent>(_ => poll.Pause());
        }
    }
}
