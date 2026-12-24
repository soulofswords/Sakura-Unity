using System;
using System.IO;
using System.Linq;
using System.Threading;
using Mmd.Physics;
using Mmd.UnityIntegration;
using UnityEditor;
using UnityEngine;

namespace Sakura.Unity.Editor
{
    public static class SakuraRigReview
    {
        [Serializable] private class SavedRig { public string fingerprint = ""; public string[] frozen = Array.Empty<string>(); }
        public static async void Run()
        {
            if (!Application.isBatchMode) throw new InvalidOperationException("Batch mode only.");
            var dir = Environment.GetEnvironmentVariable("SAKURA_REVIEW_FOLDER");
            var report = Path.Combine(dir, "physics.tsv");
            File.WriteAllText(report, "index\tbone\tname\tsamples\tbad\tjitter\tbends\tfrozen\n");
            int count = 0, errors = 0;
            foreach (var path in File.ReadAllLines(Path.Combine(dir, "paths.txt")))
            {
                count++;
                GameObject root = null;
                try
                {
                    root = await SakuraModelImport.LoadPmx(path, CancellationToken.None, _ => {});
                    var model = root.GetComponent<SakuraPmxModel>();
                    if (Environment.GetEnvironmentVariable("SAKURA_REVIEW_SAVED_RIG") == "1")
                    {
                        var key = BitConverter.ToString(System.Security.Cryptography.SHA256.Create().ComputeHash(File.ReadAllBytes(path))).Replace("-", "");
                        var saved = Path.Combine(Application.persistentDataPath, "rig-checks", key + ".json");
                        if (File.Exists(saved))
                        {
                            var state = JsonUtility.FromJson<SavedRig>(File.ReadAllText(saved));
                            if (state.fingerprint == key)
                                foreach (var id in state.frozen)
                                    if (id.StartsWith("pmx:") && int.TryParse(id.Substring(4), out int bone)
                                        && bone >= 0 && bone < model.Instance.BoneTransforms.Length && !model.Settings.frozen.Contains(bone))
                                        model.Settings.frozen.Add(bone);
                        }
                    }
                    var inst = model.Instance;
                    var samples = Enumerable.Range(0, inst.BoneTransforms.Length)
                        .Where(i => SakuraAvatarViewport.IsBreastBone(model.Definition.bones[i].name))
                        .ToDictionary(i => i, i => new SakuraRigMonitor.Measurement { name = model.Definition.bones[i].name });
                    var prev = inst.BoneTransforms.Select(b => b.localRotation).ToArray();
                    using (var physics = MmdUnityPlaybackBinding.CreateRuntimePosePhysics(inst, model.Definition))
                    {
                        physics.SetPhysicsMode(MmdPhysicsMode.Live);
                        for (int frame = 0; frame <= 480; frame++)
                        {
                            physics.StepRuntimePosePhysics(frame, 1f / 60, frame == 0);
                            model.ApplyFrozenBones();
                            if (frame % 6 != 0) continue;
                            foreach (var pair in samples)
                            {
                                int i = pair.Key;
                                var t = inst.BoneTransforms[i];
                                pair.Value.Add(t.localPosition, inst.BindLocalPositions[i], t.localRotation,
                                    inst.BindLocalRotations[i], prev[i], inst.ImportScale, 18, false);
                                prev[i] = t.localRotation;
                            }
                        }
                    }
                    foreach (var pair in samples)
                    {
                        var m = pair.Value;
                        File.AppendAllText(report, $"{count}\t{pair.Key}\t{m.name}\t{m.total}\t{m.bad}\t{m.jitter}\t{m.outsideLimit}\t{model.Settings.frozen.Contains(pair.Key)}\n");
                    }
                }
                catch (Exception e) { Debug.LogException(e); errors++; }
                finally { if (root != null) UnityEngine.Object.DestroyImmediate(root); }
            }
            EditorApplication.Exit(errors > 0 ? 1 : 0);
        }
    }
}
