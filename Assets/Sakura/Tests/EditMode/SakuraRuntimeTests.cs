using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using NUnit.Framework;
using Newtonsoft.Json.Linq;
using Sakura.Unity;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Sakura.Unity.Tests
{
    public sealed class SakuraRuntimeTests
    {
        [Test]
        public void RideStopsOnDetachAndDoesNotDependOnRefreshRate()
        {
            float slow = 0, fast = 0;
            for (int i = 0; i < 30; i++) slow = SakuraWindow.RideSpeed(slow, 4, 1f/30, true);
            for (int i = 0; i < 60; i++) fast = SakuraWindow.RideSpeed(fast, 2, 1f/60, true);
            Assert.AreEqual(slow, fast, .01f);
            Assert.AreEqual(0, SakuraWindow.RideSpeed(fast, 400, 1f/60, false));
            Assert.IsTrue(SakuraWindow.CanPerchOnWindow(0, 400, 510, 0, 1080, 408));
            Assert.IsFalse(SakuraWindow.CanPerchOnWindow(0, 400, 300, 0, 1080, 408));
            Assert.IsTrue(SakuraWindow.NarrowEdge(true, 260, 315));
            Assert.IsFalse(SakuraWindow.NarrowEdge(false, 260, 315));
            Assert.IsFalse(SakuraWindow.NarrowEdge(true, 340, 315));
            Assert.LessOrEqual(SakuraWindow.OutsideMargin(315, 408), 315 * .22f);
        }

        [Test]
        public void MeetingAndNightRulesRespectBoundaries()
        {
            Assert.IsTrue(SakuraDiscretion.During(22, 22, 7));
            Assert.IsTrue(SakuraDiscretion.During(0, 22, 7));
            Assert.IsFalse(SakuraDiscretion.During(7, 22, 7));
            Assert.IsFalse(SakuraDiscretion.During(10, 10, 10));
            Assert.IsTrue(SakuraDiscretion.MeetingTitle("Meet - abc-defg-hij - Chrome"));
            Assert.IsFalse(SakuraDiscretion.MeetingTitle("Meeting notes - Notepad"));
        }

        [Test]
        public void ReplyPostureIsBoundedAndNeutralClearsIt()
        {
            Assert.AreEqual(Vector3.zero, SakuraIdleMotion.MoodTilt("neutral"));
            Assert.Less(SakuraIdleMotion.MoodTilt("happy").x, 0);
            Assert.Greater(SakuraIdleMotion.MoodTilt("concerned").x, 0);
        }

        [Test]
        public void UnusedPmxVerticesCannotInflateBounds()
        {
            var model = new Mmd.Parser.MmdModelDefinition();
            foreach (float x in new[] { 1f, 1e38f, 2f, 3f })
                model.vertices.Add(new Mmd.Parser.MmdVertexDefinition { index = model.vertices.Count, position = new[] {x, 0f, 0f} });
            model.indices.AddRange(new[] { 2, 0, 3 });
            Assert.AreEqual(1, SakuraModelImport.RepairPmxReferences(model));
            CollectionAssert.AreEqual(new[] { 1f, 2f, 2f, 3f }, model.vertices.Select(v => v.position[0]));
            Assert.AreEqual(0, SakuraModelImport.RepairPmxReferences(model));
        }

        [Test]
        public void UpdatesNeverOfferXcodeOrTheOtherLinuxEdition()
        {
            JObject Asset(string suffix)
            {
                string name = "Sakura-v4.0-" + suffix;
                return new JObject { ["name"] = name, ["size"] = 456, ["state"] = "uploaded",
                    ["browser_download_url"] = "https://github.com/soulofswords/Sakura-Downloads/releases/download/v4.0/" + name };
            }
            var release = new JObject { ["tag_name"] = "v4.0", ["prerelease"] = false, ["draft"] = false,
                ["assets"] = new JArray(Asset("Mobile-iOS-Xcode-Export.zip"), Asset("VTuber-Linux-x64.tar.gz")) };
            Assert.That(SakuraUpdates.Resolve(release, "3.0", RuntimePlatform.IPhonePlayer, false).url, Is.Null);
            Assert.That(SakuraUpdates.Resolve(release, "3.0", RuntimePlatform.LinuxPlayer, false).url, Is.Null);
            ((JArray)release["assets"]).Add(Asset("Mobile-iOS-unsigned.ipa"));
            Assert.That(SakuraUpdates.Resolve(release, "3.0", RuntimePlatform.IPhonePlayer, true).url,
                Does.EndWith("Mobile-iOS-unsigned.ipa"));
        }

        [TestCase(RuntimePlatform.WindowsPlayer, false, "Companion-Setup-Windows-x64.exe")]
        [TestCase(RuntimePlatform.WindowsPlayer, true, "VTuber-Setup-Windows-x64.exe")]
        [TestCase(RuntimePlatform.OSXPlayer, false, "Companion-macOS-arm64.dmg")]
        [TestCase(RuntimePlatform.OSXPlayer, true, "VTuber-macOS-arm64.dmg")]
        [TestCase(RuntimePlatform.LinuxPlayer, true, "VTuber-Linux-x64.tar.gz")]
        [TestCase(RuntimePlatform.LinuxPlayer, false, "Companion-Linux-x64.tar.gz")]
        [TestCase(RuntimePlatform.Android, false, "Mobile-Android-arm64.apk")]
        [TestCase(RuntimePlatform.IPhonePlayer, false, "Mobile-iOS-unsigned.ipa")]
        public void UpdateChoosesOnlyMatchingStablePackage(RuntimePlatform platform, bool vtuber, string suffix)
        {
            var name = "Sakura-v3.10-" + suffix;
            var url = "https://github.com/soulofswords/Sakura-Downloads/releases/download/v3.10/" + name;
            var asset = new JObject { ["name"] = name, ["size"] = 123, ["state"] = "uploaded", ["browser_download_url"] = url };
            var release = new JObject { ["tag_name"] = "v3.10", ["prerelease"] = false, ["draft"] = false, ["assets"] = new JArray(asset) };
            Assert.That(SakuraUpdates.Resolve(release, "3.9.9", platform, vtuber).url, Is.EqualTo(url));
            Assert.That(SakuraUpdates.Resolve(release, "3.10.0", platform, vtuber).tag, Is.Null);
            Assert.That(SakuraUpdates.Resolve(release, "4.0", platform, vtuber).url, Is.Null);
            asset["browser_download_url"] = "https://example.org/" + name;
            Assert.That(SakuraUpdates.Resolve(release, "3.9", platform, vtuber).url, Is.Null);
            asset["browser_download_url"] = url;
            asset["state"] = "starter";
            Assert.That(SakuraUpdates.Resolve(release, "3.9", platform, vtuber).url, Is.Null);
            release["assets"] = new JArray();
            Assert.That(SakuraUpdates.Resolve(release, "3.9", platform, vtuber).url, Is.Null);
            release["prerelease"] = true;
            Assert.Throws<System.FormatException>(() => SakuraUpdates.Resolve(release, "3.9", platform, vtuber));
            release["prerelease"] = false;
            release["tag_name"] = "v4.0/other";
            Assert.Throws<System.FormatException>(() => SakuraUpdates.Resolve(release, "3.9", platform, vtuber));
        }

        [Test]
        public void EncoderSearchIgnoresWorkingDirectoryAndRelativeEntries()
        {
            var folder = Directory.CreateDirectory("encoder-test-" + System.Guid.NewGuid().ToString("N"));
            string encoder = Path.Combine(folder.FullName, "ffmpeg.exe");
            try
            {
                File.WriteAllBytes(encoder, System.Array.Empty<byte>());
                string relative = Path.PathSeparator + folder.Name;
                Assert.That(SakuraOutput.FindEncoder(relative, true), Is.Empty);
                Assert.That(SakuraOutput.FindEncoder(relative + Path.PathSeparator + folder.FullName, true), Is.EqualTo(encoder));
            }
            finally { File.Delete(encoder); folder.Delete(); }
        }

        [Test]
        public void CameraStopCancelsInFlightSessionEvenWhenSourceIsUnchanged()
        {
            var root = new GameObject("Camera session");
            try
            {
                var tracking = root.AddComponent<SakuraTracking>();
                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                var session = new System.Threading.CancellationTokenSource();
                var token = session.Token;
                var field = typeof(SakuraTracking).GetField("cameraSession", flags);
                field.SetValue(tracking, session);
                typeof(SakuraTracking).GetMethod("StopCamera", flags).Invoke(tracking, null);
                Assert.That(token.IsCancellationRequested, Is.True);
                Assert.That(field.GetValue(tracking), Is.Null);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void TrackingReplaysJointOffsetsUntilTheNextCameraPacket()
        {
            var root = new GameObject("Camera sample");
            try
            {
                var chest = new GameObject("chest").transform;
                chest.SetParent(root.transform);
                var finger = new GameObject("左親指0").transform;
                finger.SetParent(root.transform);
                var owner = root.AddComponent<SakuraTracking>();
                var rig = root.AddComponent<SakuraTrackingRig>();
                rig.Initialize(owner);
                rig.Active = true;
                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                var update = typeof(SakuraTrackingRig).GetMethod("Update", flags);
                var late = typeof(SakuraTrackingRig).GetMethod("LateUpdate", flags);
                JObject Point(int x, int y) => new JObject { ["x"] = x, ["y"] = y, ["z"] = 0 };
                var body = new JArray(Enumerable.Range(0, 33).Select(_ => Point(0, 0)));
                body[12] = Point(1, 1);
                var hand = new JArray(Enumerable.Range(0, 21).Select(_ => Point(0, 0)));
                hand[1] = Point(1, 0);
                hand[2] = Point(1, 1);
                rig.Accept(new JObject {
                    ["pose"] = new JObject { ["landmarks"] = body },
                    ["hands"] = new JArray(new JObject { ["side"] = "left", ["landmarks"] = hand })
                });
                for (int i = 0; i < 2; i++)
                {
                    update.Invoke(rig, null);
                    late.Invoke(rig, null);
                    Assert.That(Quaternion.Angle(chest.localRotation, Quaternion.identity), Is.EqualTo(20).Within(.01));
                    Assert.That(Quaternion.Angle(finger.localRotation, Quaternion.identity), Is.EqualTo(90).Within(.01));
                }
                rig.Accept(null);
                update.Invoke(rig, null);
                late.Invoke(rig, null);
                Assert.That(chest.localRotation, Is.EqualTo(Quaternion.identity));
                Assert.That(finger.localRotation, Is.EqualTo(Quaternion.identity));
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void TrackingToleratesMissingFaceAndPose()
        {
            var root = new GameObject("Tracking test");
            try
            {
                var owner = root.AddComponent<SakuraTracking>();
                var rig = root.AddComponent<SakuraTrackingRig>();
                rig.Initialize(owner);
                var frame = JObject.Parse(@"{""face"":null,""pose"":null,""hands"":[]}");
                owner.Receive(frame);
                rig.Accept(frame);
                rig.Active = true;
                typeof(SakuraTrackingRig).GetMethod("LateUpdate", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(rig, null);
                Assert.That(owner.DetectedFaces, Is.Zero);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void PhoneFacePacketMatchesDesktopRotationAndShapeProtocol()
        {
            Vector3 angles = new Vector3(12f, -24f, 7f);
            var packet = SakuraMobileCore.PhoneFacePacket(angles, new Vector4(.4f, .5f, .8f, .2f));
            Assert.That(SakuraTrackingRig.ValidFrame(packet), Is.True);
            Assert.That(SakuraTrackingRig.FaceRotation((JObject)packet["face"], out Quaternion rotation), Is.True);
            Assert.That(Quaternion.Angle(rotation, Quaternion.Euler(angles)), Is.LessThan(.1f));
            Assert.That((string)packet["face"]["blendshapes"][2]["categoryName"], Is.EqualTo("jawOpen"));
            Assert.That((bool)packet["handTrackingEnabled"], Is.False);
            var headOnly = SakuraMobileCore.PhoneFacePacket(angles, null);
            Assert.That((JArray)headOnly["face"]["blendshapes"], Is.Empty);
        }

        [Test]
        public void AgentHandoffIncludesVerificationWithoutCopyingPrivateArguments()
        {
            var task = new JObject
            {
                ["id"] = "fixture", ["status"] = "needs_reconciliation", ["goal"] = "private goal",
                ["workspace"] = Path.GetTempPath(),
                ["steps"] = new JArray(new JObject
                {
                    ["tool"] = "files.write", ["status"] = "completed", ["arguments"] = "private arguments",
                    ["result"] = new JObject { ["created"] = Path.Combine(Path.GetTempPath(), "handoff.txt"), ["evidence"] = "private evidence", ["verified_by_user"] = true }
                }, new JObject
                {
                    ["tool"] = "files.read", ["status"] = "completed",
                    ["arguments"] = new JObject { ["path"] = Path.Combine(Path.GetTempPath(), "source.txt") }
                }, new JObject
                {
                    ["tool"] = "files.write", ["status"] = "outcome_unknown",
                    ["arguments"] = new JObject { ["content"] = "private draft" }
                })
            };
            string summary = SakuraAgentPanel.BuildTaskHandoff(task);
            Assert.That(summary, Does.Contain("Created: handoff.txt"));
            Assert.That(summary, Does.Contain("Outcome recorded by the user"));
            Assert.That(summary, Does.Contain("Workspace sources:\n- source.txt"));
            Assert.That(summary, Does.Contain("Unresolved work:"));
            Assert.That(summary, Does.Contain("- files.write: outcome unknown"));
            Assert.That(summary, Does.Not.Contain("private"));
        }

        [Test]
        public void CatalogSnapshotIsBoundToItsInstallation()
        {
            const string source = "test-install";
            string file = Path.Combine(Path.GetTempPath(), System.Guid.NewGuid() + ".json");
            try
            {
                SakuraBackend.SaveCatalogSnapshot(file, source, "{\"items\":[{\"name\":\"Model\",\"path\":\"pmx/Model.pmx\",\"format\":\"PMX\"}]}");
                Assert.That(SakuraBackend.ReadCatalogSnapshot(file, source), Does.Contain("Model.pmx"));
                Assert.That(SakuraBackend.ReadCatalogSnapshot(file, "another-install"), Is.Null);
                File.WriteAllText(file, "interrupted");
                Assert.That(SakuraBackend.ReadCatalogSnapshot(file, source), Is.Null);
            }
            finally { File.Delete(file); }
        }

        [TestCase("Could you change my hair color to pink?", "hair", "pink")]
        [TestCase("Make the avatar's hair #C060FF", "hair", "#c060ff")]
        [TestCase("Restore original hair color", "restore-hair", "")]
        [TestCase("Change my hair color", "Texture coloring", "")]
        [TestCase("Change my outfit color to blue", "Texture coloring", "")]
        [TestCase("Open texture remapping", "Texture remapping", "")]
        [TestCase("Where can I find camera and tracking?", "Camera", "")]
        [TestCase("Set model zoom to 150%", "zoom", "150")]
        [TestCase("Make the avatar bigger", "zoom-by", "10")]
        [TestCase("Reset model framing", "reset-framing", "")]
        [TestCase("Apply the expression Happy", "expression", "happy")]
        [TestCase("Wave at me", "wave", "")]
        [TestCase("Open voice settings", "Voice & speech", "")]
        [TestCase("Hello what can you do", "app-overview", "")]
        [TestCase("Don't make my hair pink", null, null)]
        [TestCase("My hair is red", null, null)]
        [TestCase("Make my hair pink and delete the model", null, null)]
        public void CompanionCommandsResolveExplicitAppRequests(string text, string action, string value)
        {
            var command = SakuraChatAction.Parse(text);
            Assert.That(command?.Name, Is.EqualTo(action));
            Assert.That(command?.Value, Is.EqualTo(value));
        }

        [TestCase("HairFront", true)]
        [TestCase("front_hair_01", true)]
        [TestCase("前髪", true)]
        [TestCase("Hair and Face", false)]
        [TestCase("Hairpin", false)]
        [TestCase("HairShadow", false)]
        [TestCase("ArtMesh004", false)]
        public void ChatRecolorsOnlyRecognizableHairParts(string name, bool expected)
            => Assert.That(SakuraChatAction.IsHairMaterial(name), Is.EqualTo(expected));

        [TestCase("Where can I import Live2D?", false, "Import model from phone")]
        [TestCase("How do I connect to my PC?", false, "Connect to PC")]
        [TestCase("Where do I fix bones?", true, "desktop")]
        [TestCase("Where is Find models?", false, "Save settings")]
        public void MobileExplainsTheControlsAvailableOnItsOwnSurface(string text, bool paired, string expected)
            => Assert.That(SakuraMobileCore.AppHelp(text, paired), Does.Contain(expected));

        [TestCase("Can you fix bones in my model?", "open")]
        [TestCase("Open bone settings", "open")]
        [TestCase("Run check and repair on my model", "repair")]
        [TestCase("Please auto-fix the unstable physics bones", "repair")]
        [TestCase("Don't repair my bones", null)]
        [TestCase("Why do bones move?", null)]
        public void BoneChatRequestsRequireExplicitWordingForAutomaticRepair(string text, string action)
        {
            Assert.That(SakuraBackend.BoneChatAction(text), Is.EqualTo(action));
        }

        [TestCase("hmm can you see the screen ?", true)]
        [TestCase("I want you to see my screen.", true)]
        [TestCase("What is on my screen?", true)]
        [TestCase("Where can I enable screen sharing?", true)]
        [TestCase("Explain screen resolution.", false)]
        [TestCase("Don't look at my screen.", false)]
        public void ChatRecognizesRequestsForLiveDesktopVision(string text, bool expected)
        {
            Assert.That(SakuraBackend.IsDesktopVisionRequest(text), Is.EqualTo(expected));
        }

        [Test]
        public void Live2DTextureChecksApplyBeforeDecodeAndTrackRemainingPixels()
        {
            var texture = new Texture2D(4, 4, TextureFormat.RGBA32, false);
            try
            {
                foreach (var bytes in new[] { texture.EncodeToPNG(), texture.EncodeToJPG() })
                {
                    Assert.That(SakuraModelImport.Live2DTexturePixels(bytes, 16), Is.EqualTo(16));
                    Assert.Throws<InvalidDataException>(() => SakuraModelImport.Live2DTexturePixels(bytes, 15));
                }
                Assert.Throws<InvalidDataException>(() => SakuraModelImport.Live2DTexturePixels(new byte[32], 16));
            }
            finally { Object.DestroyImmediate(texture); }
        }

        [Test]
        public void CollabPrunesOnlyRetiredModelVersions()
        {
            string session = System.Guid.NewGuid().ToString("N");
            string root = SakuraNativeCollabPackage.SessionFolder(session);
            string active = Path.Combine(root, System.Guid.NewGuid().ToString("N"));
            string retired = Path.Combine(root, System.Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(active);
                Directory.CreateDirectory(retired);
                string transfer = Path.Combine(root, "incoming.zip");
                File.WriteAllText(transfer, "fixture");
                SakuraNativeCollabPackage.PruneModelVersions(session, active);
                Assert.That(Directory.Exists(active), Is.True);
                Assert.That(File.Exists(transfer), Is.True);
                Assert.That(Directory.Exists(retired), Is.False);
            }
            finally { SakuraNativeCollabPackage.DeleteSession(session); }
        }

        [TestCase("あ")]
        [TestCase("Parameter · ParamMouthOpenY")]
        [TestCase("Fcl_MTH_A")]
        [TestCase("mouth_a")]
        [TestCase("vrc.v_aa")]
        public void SpeechMouthMatchesImportedShapeNames(string shape)
        {
            Assert.That(SakuraLipSync.AutomaticMouthName(shape), Is.True);
        }

        [TestCase("J_Sec_L_Bust2", true)]
        [TestCase("breast.R", true)]
        [TestCase("右胸１", true)]
        [TestCase("Breast_L_C1", true)]
        [TestCase("OppaiBoneR00", true)]
        [TestCase("左乳", true)]
        [TestCase("左胸上2", true)]
        [TestCase("右胸下先", true)]
        [TestCase("左胸変形", true)]
        [TestCase("cf_s_bust01_L", true)]
        [TestCase("cf_j_bust01_R_01", true)]
        [TestCase("左胸飾り", false)]
        [TestCase("おっぱい調整", false)]
        [TestCase("UpperChest", false)]
        [TestCase("胸", false)]
        [TestCase("Breastplate_L", false)]
        public void OnlyBreastRigBonesSelectTheFeminineVoice(string bone, bool expected)
        {
            Assert.That(SakuraAvatarViewport.IsBreastBone(bone), Is.EqualTo(expected));
        }

        [Test]
        public void PmxRepairPreservesAuthoredMotionUnlessPositionsFail()
        {
            var sample = new SakuraRigMonitor.Measurement { name = "左胸上2", total = 80, jitter = 55 };
            Assert.That(sample.Unstable, Is.True);
            Assert.That(sample.CanAutoFix(true), Is.False);
            Assert.That(sample.CanAutoFix(false), Is.True);
            sample.bad = 3;
            Assert.That(sample.CanAutoFix(true), Is.True);
            sample.bad = 0;
            sample.name = "Hair_L";
            Assert.That(sample.CanAutoFix(true), Is.True);
        }

        [Test]
        public void Live2DDefaultsToAFeminineVoiceWithoutAnAvatarRig()
        {
            var detect = typeof(SakuraAvatarViewport).GetMethod("DetectVoiceGender",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.That(detect.Invoke(null, new object[] { null, "Live2D" }), Is.EqualTo("female"));
        }

        [Test]
        public void SharedSakugaSkinIsAvailableAsAPlayerResource()
        {
            Assert.That(Resources.Load<StyleSheet>("Sakura/SakugaStudio"), Is.Not.Null);
        }

        [Test]
        public void MobileSafeAreaMapsBottomOriginIntoPanelInsets()
        {
            var insets = SakuraMobileCore.SafeAreaInsets(new Rect(20, 30, 360, 740), new Vector2Int(400, 800));
            Assert.That(insets.x, Is.EqualTo(.05f).Within(.0001f));
            Assert.That(insets.y, Is.EqualTo(.0375f).Within(.0001f));
            Assert.That(insets.z, Is.EqualTo(.05f).Within(.0001f));
            Assert.That(insets.w, Is.EqualTo(.0375f).Within(.0001f));
            Assert.That(SakuraMobileCore.SafeAreaInsets(Rect.zero, Vector2Int.zero), Is.EqualTo(Vector4.zero));
        }

        [Test]
        public void SakugaImpactDecorationDoesNotInterceptInputOrDuplicate()
        {
            var button = new Button();
            SakuraUiImpact.Attach(button);
            SakuraUiImpact.Attach(button);
            var decorations = button.Query(className: "sakuga-burst").ToList();
            Assert.That(decorations, Has.Count.EqualTo(1));
            Assert.That(decorations[0].pickingMode, Is.EqualTo(PickingMode.Ignore));
            Assert.That(decorations[0].focusable, Is.False);
            Assert.That(button.ClassListContains("sakuga-press"), Is.True);
        }

        [TestCase("", true, null)]
        [TestCase("Companion", true, "Companion")]
        [TestCase("Agent", true, "Companion")]
        [TestCase("VTuber", true, "Companion")]
        [TestCase("Agent", false, "Agent")]
        [TestCase("VTuber", false, "VTuber")]
        public void WindowsStartupResumesCompanionOnlyAfterSetup(string previous, bool autoLaunch, string expected)
        {
            Assert.That(SakuraStudio.ResumeMode(previous, autoLaunch), Is.EqualTo(expected));
        }

        [TestCase(129UL, 128L, 0, true)]
        [TestCase(129UL, 128L, 200, true)]
        [TestCase(128UL, 128L, 200, false)]
        [TestCase(65537UL, 100000L, 503, true)]
        [TestCase(512UL, 100000L, 404, false)]
        public void MobileDownloadLimitAlsoAppliesBeforeHeadersAndOnHttpErrors(ulong received, long expected, long code, bool exceeds)
        {
            Assert.That(SakuraMobileCore.ExceedsPackageDownloadLimit(received, expected, code), Is.EqualTo(exceeds));
        }

        [Test]
        public void CopyAllKeepsBothSpeakersAndIgnoresChatControls()
        {
            var content = new VisualElement();
            Assert.That(SakuraStudio.ConversationText(content, "You"), Is.Empty);
            for (int i = 0; i < 24; i++)
            {
                var bubble = new VisualElement();
                bubble.AddToClassList("desktop-chat-bubble");
                bubble.AddToClassList(i % 2 == 0 ? "user-message" : "message");
                var label = new Label("Line " + i + "\nnext");
                label.AddToClassList("desktop-chat-text");
                bubble.Add(label);
                bubble.Add(new Label("Copy"));
                content.Add(bubble);
                content.Add(new Label("Thinking"));
            }
            var expected = Enumerable.Range(0, 24).Select(i => (i % 2 == 0 ? "You" : "Sakura") + ": Line " + i + "\nnext");
            Assert.That(SakuraStudio.ConversationText(content, "You"), Is.EqualTo(string.Join(System.Environment.NewLine + System.Environment.NewLine, expected)));
        }

        [Test]
        public void CompanionThinkingDotsFollowTheLatestUserMessage()
        {
            var instance = new GameObject("chat order test");
            instance.SetActive(false);
            try
            {
                var studio = instance.AddComponent<SakuraStudio>();
                var messages = new ScrollView();
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.NonPublic;
                var type = typeof(SakuraStudio);
                type.GetField("messages", flags).SetValue(studio, messages);
                var setTyping = type.GetMethod("SetTyping", flags);
                setTyping.Invoke(studio, new object[] { true });
                type.GetMethod("ReceiveUserMessage", flags).Invoke(studio, new object[] { "I am great" });

                var rows = messages.contentContainer.Children().ToArray();
                Assert.That(rows.Length, Is.EqualTo(2));
                Assert.That(rows[0].ClassListContains("user-message"), Is.True);
                var message = rows[0].Q<Label>(className: "desktop-chat-text");
                Assert.That(message.text, Is.EqualTo("I am great"));
                Assert.That(message.selection.isSelectable, Is.True);
                Assert.That(rows[1].ClassListContains("typing-indicator"), Is.True);
                Assert.That(rows[1].style.display.value, Is.EqualTo(DisplayStyle.Flex));
                setTyping.Invoke(studio, new object[] { false });
                Assert.That(rows[1].style.display.value, Is.EqualTo(DisplayStyle.None));
            }
            finally { Object.DestroyImmediate(instance); }
        }

        [Test]
        public void TrackingStatusUpdatesPreservePairedPhoneControls()
        {
            var host = new VisualElement();
            var instance = new GameObject("Paired phone panel test");
            try
            {
                var tracking = instance.AddComponent<SakuraTracking>();
                var devices = typeof(SakuraTracking).GetProperty(nameof(SakuraTracking.PhoneDevices));
                devices.SetValue(tracking, new JArray(new JObject { ["id"] = "phone", ["name"] = "Phone" }));
                new SakuraTrackingPanel(tracking, host, phoneOnly: true);
                var original = host.Query<Button>().ToList().Single(b => b.text == "Forget");
                tracking.Calibrate();
                Assert.That(host.Query<Button>().ToList().Single(b => b.text == "Forget"), Is.SameAs(original));
                devices.SetValue(tracking, new JArray());
                tracking.Calibrate();
                Assert.That(host.Query<Button>().ToList().Any(b => b.text == "Forget"), Is.False);
            }
            finally { Object.DestroyImmediate(instance); }
        }

        [Test]
        public void TrackingPanelPutsCameraAndActionsAboveOptions()
        {
            var host = new UnityEngine.UIElements.VisualElement();
            var instance = new GameObject("Tracking panel test");
            try
            {
                var tracking = instance.AddComponent<SakuraTracking>();
                new SakuraTrackingPanel(tracking, host);

                var panel = host[0];
                Assert.That(panel.childCount, Is.EqualTo(3));
                Assert.That(panel[0].name, Is.EqualTo("tracking-camera-card"));
                Assert.That(panel[1].name, Is.EqualTo("tracking-options-card"));
                Assert.That(panel[2].name, Is.EqualTo("tracking-phone-card"));

                var camera = panel[0];
                Assert.That(camera[1], Is.TypeOf<UnityEngine.UIElements.DropdownField>());
                var actions = camera[2];
                Assert.That(((UnityEngine.UIElements.Button)actions[0]).text, Is.EqualTo("Start tracking"));
                Assert.That(((UnityEngine.UIElements.Button)actions[1]).text, Is.EqualTo("Stop tracking"));
                Assert.That(((UnityEngine.UIElements.Label)camera[3]).text, Is.EqualTo(tracking.Status));

                var advanced = (UnityEngine.UIElements.Foldout)panel[1][4];
                Assert.That(advanced.value, Is.False);
                Assert.That(((UnityEngine.UIElements.Button)advanced.contentContainer[0]).text, Is.EqualTo("Calibrate neutral face"));

                var phoneHost = new UnityEngine.UIElements.VisualElement();
                new SakuraTrackingPanel(tracking, phoneHost, phoneOnly: true);
                Assert.That(phoneHost[0].childCount, Is.EqualTo(1));
                Assert.That(phoneHost[0][0].name, Is.EqualTo("tracking-phone-card"));
                Assert.That(((UnityEngine.UIElements.Foldout)phoneHost[0][0][1]).value, Is.True);
            }
            finally
            {
                Object.DestroyImmediate(instance);
            }
        }

        [Test]
        public void TrackingCalibrationRequiresAFaceFrame()
        {
            var instance = new GameObject("Tracking calibration test");
            try
            {
                var tracking = instance.AddComponent<SakuraTracking>();
                tracking.Calibrate();
                StringAssert.Contains("No usable face frame", tracking.Status);
            }
            finally { Object.DestroyImmediate(instance); }
        }

        [TestCase(SakuraTracking.InputSource.Cursor)]
        [TestCase(SakuraTracking.InputSource.VBridger)]
        [TestCase(SakuraTracking.InputSource.NvidiaExpressionApp)]
        public void TrackingStartKeepsTheSelectedExternalSource(SakuraTracking.InputSource source)
        {
            var instance = new GameObject("Tracking source test");
            try
            {
                var tracking = instance.AddComponent<SakuraTracking>();
                tracking.SetSource(source);
                string status = tracking.Status;
                tracking.StartSelectedTracking("Local camera");
                Assert.That(tracking.Source, Is.EqualTo(source));
                Assert.That(tracking.Status, Is.EqualTo(status));

                tracking.StopTracking();
                tracking.StartSelectedTracking("Sakura Mobile");
                Assert.That(tracking.Source, Is.EqualTo(source));
                Assert.That(tracking.Status, Is.EqualTo(status));
            }
            finally { Object.DestroyImmediate(instance); }
        }

        [Test]
        public void IosExpressionWeightsClampAndKeepBothEyesIndependent()
        {
            var convert = typeof(SakuraMobile).GetMethod("IosExpressionWeights",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            Assert.That(convert, Is.Not.Null);
            var weights = (Vector4)convert.Invoke(null, new object[] { -0.2f, 1.4f, 0.35f, 0.6f, 0.2f });
            Assert.That(weights.x, Is.Zero);
            Assert.That(weights.y, Is.EqualTo(1f));
            Assert.That(weights.z, Is.EqualTo(0.35f));
            Assert.That(weights.w, Is.EqualTo(0.4f).Within(0.001f));
        }

        [Test]
        public void PhoneRemembersTwoDesktopHostsWithTheSameEdition()
        {
            const string windows = "https://192.168.1.10:8771";
            const string mac = "https://192.168.1.11:8771";
            var preferences = new JObject { ["paired_companion"] = new JObject { ["host"] = windows, ["token"] = "original" } };
            SakuraMobileBackend.RememberDesktop(preferences, "companion", mac, "mac-pin", "mac-token");
            SakuraMobileBackend.RememberDesktop(preferences, "companion", windows, "win-pin", "updated");
            var desktops = SakuraMobileBackend.SavedDesktops(preferences).ToArray();
            Assert.That(desktops.Select(entry => (string)entry["host"]), Is.EqualTo(new[] { windows, mac }));
            Assert.That((string)desktops[0]["token"], Is.EqualTo("updated"));
            Assert.That(preferences["paired_companion"], Is.Null);
        }

        [TestCase(" AIza-fake ", "gemini", "Gemini")]
        [TestCase("AQ.sakura-test-fixture", "gemini", "Gemini")]
        [TestCase("sk-proj-fake", "openai", "OpenAI")]
        [TestCase("sk-svcacct-fake", "openai", "OpenAI")]
        [TestCase("sk-or-v1-fake", "openrouter", "OpenRouter")]
        [TestCase("gsk_fake", "groq", "Groq")]
        [TestCase("sk-ant-fake", "anthropic", null)]
        [TestCase("xai-fake", "xai", null)]
        [TestCase("sk-fake", null, null)]
        [TestCase("", null, null)]
        public void CloudAutoDetectionIsLocalAndOnlyChoosesRecognizedMobileProviders(string key, string expected, string mobile)
        {
            Assert.AreEqual(expected, SakuraCloudKey.DetectProvider(key));
            Assert.AreEqual(mobile, SakuraMobile.ResolvePhoneProvider("Auto-detect", key, out string error));
            Assert.AreEqual(mobile == null, !string.IsNullOrEmpty(error));
        }

        [Test]
        public void ExplicitMobileProviderAcceptsAnAmbiguousKeyWithoutDefaultingAnUnknownProvider()
        {
            Assert.AreEqual("DeepSeek", SakuraMobile.ResolvePhoneProvider("DeepSeek", "sk-fake", out _));
            Assert.AreEqual("OpenAI-compatible", SakuraMobile.ResolvePhoneProvider("OpenAI-compatible", "opaque", out _));
            Assert.IsNull(SakuraMobile.ResolvePhoneProvider("unknown", "opaque", out string error));
            Assert.IsNotEmpty(error);
        }

        [Test]
        public void AvatarKeyLightIlluminatesTheSideFacingTheCamera()
        {
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
            var rotation = (Quaternion)typeof(SakuraAvatarViewport).GetProperty("AvatarKeyRotation", flags).GetValue(null);
            Vector3 towardLight = -(rotation * Vector3.forward);
            Assert.Greater(Vector3.Dot(towardLight, Vector3.forward), .75f);
        }

        [TestCase("PMX", 40f, 500f)]
        [TestCase("Live2D", 10f, 1000f)]
        public void FramingUsesTheViewportLimitsAndNotifiesOnChange(string format, float minimum, float maximum)
        {
            var owner = new GameObject("Zoom test");
            try
            {
                var viewport = owner.AddComponent<SakuraAvatarViewport>();
                typeof(SakuraAvatarViewport).GetProperty(nameof(SakuraAvatarViewport.LoadedFormat)).SetValue(viewport, format);
                int updates = 0;
                viewport.ZoomChanged += () => updates++;
                Assert.AreEqual(minimum, viewport.MinimumZoomPercent);
                Assert.AreEqual(maximum, viewport.MaximumZoomPercent);
                viewport.SetZoomPercent(250);
                Assert.AreEqual(250, viewport.ZoomPercent);
                viewport.SetZoomPercent(maximum + 1);
                viewport.SetZoomPercent(maximum + 2);
                Assert.AreEqual(maximum, viewport.ZoomPercent);
                viewport.SetZoomPercent(0);
                Assert.AreEqual(minimum, viewport.ZoomPercent, .001f);
                viewport.ResetFraming();
                Assert.AreEqual(100, viewport.ZoomPercent);
                Assert.AreEqual(4, updates);
            }
            finally { Object.DestroyImmediate(owner); }
        }

        [Test]
        public void PmxCommentsRetainAuthorTextAndSkipAnIdenticalEnglishCopy()
        {
            var compose = typeof(SakuraStudio).GetMethod("PmxCommentText", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            Assert.IsNotNull(compose);
            string Text(string original, string english) => (string)compose.Invoke(null, new object[] { original, english });
            const string original = "作者：艾莲\n<b>原文</b>";
            Assert.AreEqual(original, Text(original, original + "\n"));
            Assert.AreEqual("English only", Text("  ", "English only"));
            Assert.AreEqual("", Text(null, " \n"));
            StringAssert.StartsWith(original + "\n\n", Text(original, "English comment"));
            StringAssert.EndsWith("\nEnglish comment", Text(original, "English comment"));
        }

        [Test]
        public void LinkedPmxPathsStayInsideTheConfiguredLibrary()
        {
            string folder = Path.Combine(Path.GetTempPath(), System.Guid.NewGuid().ToString("N"));
            string source = Path.Combine(folder, "Sakura");
            string library = Path.Combine(folder, "D drive library");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(library);
            try
            {
                File.WriteAllText(Path.Combine(source, "linked-pmx-library.txt"), library);
                Assert.AreEqual(Path.Combine(library, "PGR", "avatar.PMX"),
                    SakuraAvatarViewport.ResolveCharacterPath(source, "@linked-pmx/PGR/avatar.PMX"));
                Assert.Throws<System.ArgumentException>(() => SakuraAvatarViewport.ResolveCharacterPath(source, "@linked-pmx/../outside.pmx"));
                Assert.Throws<System.ArgumentException>(() => SakuraAvatarViewport.ResolveCharacterPath(source, "@linked-pmx/avatar.vrm"));
            }
            finally { Directory.Delete(folder, true); }
        }

        [Test]
        public void LinkedLive2DPathsAcceptCharactersAndRejectStageAndNetworkPaths()
        {
            string folder = Path.Combine(Path.GetTempPath(), System.Guid.NewGuid().ToString("N"));
            string source = Path.Combine(folder, "Sakura");
            string library = Path.Combine(folder, "Live2D Library");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(library);
            var config = Path.Combine(source, "linked-live2d-library.txt");
            try
            {
                File.WriteAllText(config, library);
                Assert.AreEqual(Path.Combine(library, "Miu", "Avatar.model3.json"),
                    SakuraAvatarViewport.ResolveCharacterPath(source, "@linked-live2d/Miu/Avatar.model3.json"));
                Directory.CreateDirectory(Path.Combine(library, "Miu"));
                File.WriteAllText(Path.Combine(library, "Miu", "Avatar.model3.json"), "{}");
                const string oldPath = "live2d/Miu/Avatar.model3.json";
                Assert.AreEqual("@linked-live2d/Miu/Avatar.model3.json", SakuraAvatarViewport.RestoreCharacterReference(source, oldPath));
                Assert.AreEqual("live2d/Other/Avatar.model3.json",
                    SakuraAvatarViewport.RestoreCharacterReference(source, "live2d/Other/Avatar.model3.json"));
                Directory.CreateDirectory(Path.Combine(source, "models", "live2d", "Miu"));
                File.WriteAllText(Path.Combine(source, "models", oldPath), "{}");
                Assert.AreEqual(oldPath, SakuraAvatarViewport.RestoreCharacterReference(source, oldPath));
                Assert.Throws<System.ArgumentException>(() => SakuraAvatarViewport.ResolveCharacterPath(source, "@linked-live2d/items/Avatar.model3.json"));
                Assert.Throws<System.ArgumentException>(() => SakuraAvatarViewport.ResolveCharacterPath(source, "@linked-live2d/../Avatar.model3.json"));
                File.WriteAllText(config, "//server/library");
                Assert.Throws<DirectoryNotFoundException>(() => SakuraAvatarViewport.ResolveCharacterPath(source, "@linked-live2d/Avatar.model3.json"));
            }
            finally { Directory.Delete(folder, true); }
        }

        [Test]
        public void ModelReferencesRejectCaseVariantSiblingFolders()
        {
            string root = Path.Combine(Path.GetTempPath(), "SakuraModelRoot");
            Assert.Throws<System.ArgumentException>(() => SakuraModelImport.ResolveFile(root, "../sakuramodelroot/entry.model3.json"));
            Assert.AreEqual(Path.Combine(root, "entry.model3.json"),
                SakuraModelImport.ResolveFile(root, "textures/../entry.model3.json"));
        }

        [Test]
        public void SetupGuideLeadsEachEditionToItsFirstTask()
        {
            var companion = SakuraSetupGuide.StepsFor("Companion");
            CollectionAssert.AreEqual(new[] { null, "Character", "Settings", "Voice & speech", null }, companion.Select(step => step.Panel));
            Assert.AreEqual("AI & LLM", companion[2].SettingsTab);
            var vtuber = SakuraSetupGuide.StepsFor("VTuber");
            CollectionAssert.AreEqual(new[] { null, "Character", "Camera", "Streaming & output" }, vtuber.Select(step => step.Panel));
            Assert.IsEmpty(SakuraSetupGuide.StepsFor("Agent"));
        }

        [TestCase("hello", true)]
        [TestCase("Hello, Sakura!", true)]
        [TestCase("hi?", true)]
        [TestCase("hello, tell me a story", false)]
        [TestCase("say hello to everyone", false)]
        public void ImmediateWaveRecognizesOnlyDirectGreetings(string text, bool expected)
        {
            Assert.AreEqual(expected, SakuraBackend.IsDirectGreeting(text));
        }

        [Test]
        public void GreetingClipContainsTheImportedWave()
        {
            var asset = Resources.Load<TextAsset>("Sakura/Animations/hand-raising");
            Assert.IsNotNull(asset);
            var clip = JObject.Parse(asset.text);
            Assert.AreEqual("Waving.fbx", (string)clip["source"]);
            var frames = (JArray)clip["frames"];
            Assert.Greater(frames.Count, 30);
            Assert.AreEqual((float)clip["duration"], (float)frames.Last["time"], .001f);
            Assert.Greater(frames.Select(frame => frame["rotations"]["rightWrist"].ToString()).Distinct().Count(), 10);
            Assert.IsTrue(frames.All(frame => ((JObject)frame["rotations"]).Properties().All(bone => bone.Name.StartsWith("right"))));
        }

        [Test]
        public void BundledCodexWorkflowsCanBeReviewedAndImported()
        {
            var asset = Resources.Load<TextAsset>("Sakura/CodexWorkflows");
            Assert.IsNotNull(asset);
            var workflows = SakuraWorkflowPack.Parse(asset.text);
            var names = workflows.Select(item => (string)item["name"]).ToArray();
            CollectionAssert.IsSubsetOf(new[] { "ponytail", "systematic-debugging", "test-driven-development",
                "verification-before-completion", "writing-plans", "bug-hunter", "understand", "understand-diff" }, names);
            foreach (var workflow in workflows.OfType<JObject>())
                StringAssert.StartsWith("---\nname: " + (string)workflow["name"] + "\n", SakuraWorkflowPack.Markdown(workflow));
        }

        [Test]
        public void BundledSkillLibrariesPreserveTheSharedPackDraft()
        {
            var window = ScriptableObject.CreateInstance<EditorWindow>();
            var backendObject = new GameObject("Agent skills UI test");
            try
            {
                window.Show();
                var root = window.rootVisualElement;
                Assert.That(root.panel, Is.Not.Null);
                new SakuraAgentPanel(backendObject.AddComponent<SakuraBackend>(), root, () => { });
                var skills = root.Query<Button>(className: "agent-page").ToList().Single(button => button.text == "Skills");
                using (var submit = NavigationSubmitEvent.GetPooled())
                {
                    submit.target = skills;
                    skills.SendEvent(submit);
                }

                var draft = root.Q<TextField>("agent-workflow-pack-input");
                draft.value = "Unsent workflow draft";
                var library = root.Q<Foldout>("agent-bundled-skills");
                library.value = true;
                var search = library.Q<TextField>();
                search.value = "test-driven-development";
                Assert.That(library.Query<Foldout>().ToList().Where(card => card != library).Select(card => card.text),
                    Is.EqualTo(new[] { "test-driven-development" }));
                Assert.That(library.Query<Button>().ToList().Any(button => button.text == "Import test-driven-development"), Is.True);
                var agency = root.Q<Foldout>("agent-agency-skills");
                Assert.That(agency, Is.Not.Null, "Agent Skills should expose the bundled Agency Agents library.");
                agency.value = true;
                CollectionAssert.AreEquivalent(
                    new[] { "agency-evidence-collector", "agency-release-review", "agency-technical-writer", "agency-marketing-brief" },
                    agency.Query<Foldout>().ToList().Where(card => card != agency).Select(card => card.text).ToArray());
                Assert.That(agency.Query<Button>().ToList().Count(button => button.text.StartsWith("Import agency-")), Is.EqualTo(4));
                Assert.That(draft.value, Is.EqualTo("Unsent workflow draft"));
            }
            finally
            {
                window.Close();
                Object.DestroyImmediate(backendObject);
            }
        }

        [Test]
        public void BargeInRequiresSustainedNearEndSpeech()
        {
            var detector = new SakuraVoice.BargeInDetector();
            for (int i = 0; i < 20; i++) Assert.AreEqual(SakuraVoice.BargeInState.Idle, detector.Push(.01f, .1f, .02f));
            Assert.IsTrue(detector.Armed);
            Assert.AreEqual(SakuraVoice.BargeInState.Confirmed, detector.Push(.2f, .1f, .3f));
        }

        [Test]
        public void BargeInDoesNotConfirmOnPlaybackOnly()
        {
            var detector = new SakuraVoice.BargeInDetector();
            for (int i = 0; i < 30; i++) Assert.AreNotEqual(SakuraVoice.BargeInState.Confirmed, detector.Push(.02f, .2f, .02f));
        }

        [Test]
        public void EchoGuardRejectsPlaybackWordsInsideItsWindow()
        {
            var guard = new SakuraVoice.PlaybackEchoGuard();
            guard.Remember("hello there my friend", 10f);
            Assert.IsTrue(guard.Matches("hello there my friend", 11f));
            Assert.IsFalse(guard.Matches("hello there my friend", 80f));
            Assert.IsFalse(guard.Matches("something completely different", 11f));
        }

        [Test]
        public void WakeCommandKeepsUnicodeAndRejectsPartialPhrase()
        {
            Assert.AreEqual("नमस्ते", SakuraVoice.ExtractWakeCommand("Hey, Sakura! नमस्ते", "hey sakura"));
            Assert.IsNull(SakuraVoice.ExtractWakeCommand("they sakurana", "hey sakura"));
        }

        [Test]
        public void SpeechInterruptParsesStopAndWait()
        {
            Assert.AreEqual("", SakuraVoice.ParseSpeechInterrupt("stop", "hey sakura"));
            Assert.AreEqual("", SakuraVoice.ParseSpeechInterrupt("wait a moment", "hey sakura"));
            Assert.AreEqual("what is this", SakuraVoice.ParseSpeechInterrupt("stop what is this", "hey sakura"));
        }

        [Test]
        public void WavEncoderWritesBoundedPcm()
        {
            byte[] wav = SakuraVoice.EncodeWav(new[] { -2f, -1f, 0f, 1f, 2f }, 16000);
            using var reader = new BinaryReader(new MemoryStream(wav));
            Assert.AreEqual("RIFF", new string(reader.ReadChars(4)));
            reader.BaseStream.Position = 22;
            Assert.AreEqual((short)1, reader.ReadInt16());
            Assert.AreEqual(16000, reader.ReadInt32());
            reader.BaseStream.Position = 40;
            Assert.AreEqual(10, reader.ReadInt32());
        }

        [Test]
        public void PluginRejectsMalformedOrOversizedMessages()
        {
            SakuraPluginBridge.ValidateMessage(new JObject { ["id"] = "1", ["command"] = "vts_state" });
            Assert.Throws<System.ArgumentException>(() => SakuraPluginBridge.ValidateMessage(new JObject { ["id"] = "", ["command"] = "vts_state" }));
            Assert.Throws<System.ArgumentException>(() => SakuraPluginBridge.ValidateMessage(new JObject { ["id"] = "1", ["command"] = "bad command" }));
            Assert.Throws<System.ArgumentException>(() => SakuraPluginBridge.ValidateMessage(new JObject { ["id"] = "1", ["command"] = "vts_state", ["args"] = new JArray() }));
        }

        [Test]
        public void BackendReconnectUsesBoundedExponentialBackoff()
        {
            var backoff = new ReconnectBackoff();
            Assert.IsTrue(backoff.TryNext(out float first));
            Assert.AreEqual(2f, first);
            Assert.IsTrue(backoff.TryNext(out float second));
            Assert.AreEqual(4f, second);
            Assert.IsTrue(backoff.TryNext(out float third));
            Assert.AreEqual(8f, third);
            Assert.IsFalse(backoff.TryNext(out _));
            Assert.IsTrue(backoff.Exhausted);
            Assert.AreEqual(ReconnectBackoff.MaxRetries, backoff.Retries);

            backoff.Reset();
            Assert.IsFalse(backoff.Exhausted);
            Assert.AreEqual(0, backoff.Retries);
            Assert.IsTrue(backoff.TryNext(out first));
            Assert.AreEqual(2f, first);
        }

        [Test]
        public void CatalogFailureIsDistinctFromAnEmptyLibrary()
        {
            var read = typeof(SakuraBackend).GetMethod("DecodeCatalog",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            Assert.IsNotNull(read);
            Assert.IsEmpty((CharacterEntry[])read.Invoke(null, new object[] { "{\"items\":[]}" }));
            foreach (string bad in new[] { "{}", "{\"error\":\"scan failed\"}", "not JSON" })
            {
                var failure = Assert.Throws<System.Reflection.TargetInvocationException>(() =>
                    read.Invoke(null, new object[] { bad }));
                Assert.IsInstanceOf<IOException>(failure.InnerException);
            }
        }

        [Test]
        public void StartupGreetingAndTypingIndicatorDoNotPreventChatHistoryRestore()
        {
            var canRestore = typeof(SakuraStudio).GetMethod("CanRestoreChatHistory",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            Assert.IsNotNull(canRestore);
            var chat = new UnityEngine.UIElements.VisualElement();
            var typing = new UnityEngine.UIElements.VisualElement();
            typing.AddToClassList("typing-indicator");
            chat.Add(typing);
            var greeting = new UnityEngine.UIElements.Label("Good afternoon, Ma’am.") { name = "startup-greeting" };
            greeting.AddToClassList("message");
            chat.Add(greeting);
            Assert.IsTrue((bool)canRestore.Invoke(null, new object[] { chat }));
            var message = new UnityEngine.UIElements.Label("Current conversation");
            message.AddToClassList("user-message");
            chat.Add(message);
            Assert.IsFalse((bool)canRestore.Invoke(null, new object[] { chat }));
        }

        [TestCase("Companion", true)]
        [TestCase("VTuber", true)]
        [TestCase("Agent", true)]
        [TestCase("", false)]
        [TestCase("unknown", false)]
        public void StartupOnlyResumesSupportedModes(string mode, bool expected)
        {
            Assert.AreEqual(expected, SakuraStudio.CanResumeMode(mode));
        }

        [Test]
        public void ExternalOutputCountsAsActiveCapture()
        {
            var owner = new GameObject("output test");
            try
            {
                var output = owner.AddComponent<SakuraOutput>();
                Assert.IsFalse(output.CaptureActive);
                output.SetDesktopState(false, true, false, true);
                Assert.IsTrue(output.CaptureActive);
                output.SetDesktopState(false, true, false, false);
                Assert.IsFalse(output.CaptureActive);
            }
            finally { Object.DestroyImmediate(owner); }
        }

        [Test]
        public void MascotIsDefaultWithoutOverridingImportedModels()
        {
            foreach (string old in new[] { null, "", "  ", "@sample/HumanoidSampleModel.pmx", "@sample/HumanoidSampleModelApple.vrm" })
                Assert.AreEqual(SakuraAvatarViewport.SampleAvatar, SakuraAvatarViewport.StartupAvatar(old));
            foreach (string saved in new[] { "pmx/Taffy.pmx", "vrm/Arisu.vrm", "live2d/Test.model3.json", "@linked-pmx/Test.pmx" })
                Assert.AreEqual(saved, SakuraAvatarViewport.StartupAvatar(saved));
        }

        [Test]
        public void DesktopMascotDetailSheetMatchesItsMapping()
        {
            string folder = Path.Combine(Application.dataPath, "..", "DesktopAssets");
            var map = JObject.Parse(File.ReadAllText(Path.Combine(folder, "kimono-v1.json")));
            Assert.AreEqual(65, map.Count);
            Assert.IsNull(map["IrisR_Ring"]);
            Assert.IsNull(map["MouthLip"]);
            Assert.IsTrue(map.Properties().All(p => p.Value is JArray pair && pair.Count == 2));
            Assert.IsNotNull(map["Kimono_BodiceR"]);
            var png = File.ReadAllBytes(Path.Combine(folder, "kimono-v1.png"));
            CollectionAssert.AreEqual(new byte[] {0,0,8,0,0,0,8,0}, png.Skip(16).Take(8));
        }

        [Test]
        public void StartupSampleBundlesTheMascotLive2DModel()
        {
            var asset = Resources.Load<TextAsset>("Sakura/SampleAvatar/MascotSample");
            Assert.IsNotNull(asset, "The starter avatar must be available with no backend or download.");
            CollectionAssert.AreEqual(new byte[] { 80, 75, 3, 4 }, asset.bytes.Take(4));
            using var zip = new ZipArchive(new MemoryStream(asset.bytes), ZipArchiveMode.Read);
            Assert.IsNotNull(zip.GetEntry("Sakura.model3.json"), "The mascot settings must be bundled.");
            Assert.IsNotNull(zip.GetEntry("Sakura.moc3"), "The mascot mesh must be bundled.");
            Assert.IsNotNull(zip.GetEntry("Sakura.8192/texture_00.png"), "The mascot texture must be bundled.");
            using var reader = new StreamReader(zip.GetEntry("Sakura.model3.json").Open());
            var textures = JObject.Parse(reader.ReadToEnd())["FileReferences"]["Textures"].Values<string>().ToArray();
            CollectionAssert.AreEqual(new[] { "Sakura.8192/texture_00.png", "master.png" }, textures);
            foreach (var name in textures) Assert.IsNotNull(zip.GetEntry(name), name);
            Assert.Greater(zip.Entries.Count, 100, "Expressions and motions ship with the sample.");
        }

        [Test]
        public void StartupChooserScaleAdaptsToTheDisplayWorkArea()
        {
            Assert.Less(SakuraWindow.StartupChooserScale(new Vector2Int(800, 600)), 1f);
            Assert.AreEqual(1f, SakuraWindow.StartupChooserScale(new Vector2Int(650, 740)), .0001f);
            Assert.AreEqual(1.25f, SakuraWindow.StartupChooserScale(new Vector2Int(3840, 2160)), .0001f);
        }

        [Test]
        public void MobileBackendBuildsPairedChatRequestsAndFallsBackSafely()
        {
            var preferences = new JObject
            {
                ["connection"] = "Desktop",
                ["backend_host"] = "192.168.1.20:8771",
                ["backend_token"] = new string('a', 32)
            };
            Assert.IsTrue(SakuraMobileBackend.PreferDesktop(preferences));
            Assert.IsTrue(SakuraMobileBackend.Configured(SakuraMobileBackend.Host(preferences), SakuraMobileBackend.Token(preferences)));
            Assert.AreEqual(SakuraMobileTransport.DesktopBackend, SakuraMobileBackend.Select(true, true));
            Assert.AreEqual(SakuraMobileTransport.DirectCloud, SakuraMobileBackend.Select(false, true));
            Assert.AreEqual(SakuraMobileTransport.DirectCloud, SakuraMobileBackend.Select(true, false));

            Assert.AreEqual("https://192.168.1.20:8771", SakuraMobileBackend.NormalizeHost(" https://192.168.1.20:8771/ "));
            Assert.AreEqual("https://example.test", SakuraMobileBackend.NormalizeHost("example.test"));
            Assert.IsNull(SakuraMobileBackend.NormalizeHost("http://example.test"));
            Assert.IsNull(SakuraMobileBackend.NormalizeHost("https://example.test/chat"));
            Assert.IsNull(SakuraMobileBackend.NormalizeHost("https://user:pass@example.test"));
            Assert.AreEqual(new string('a', 64), SakuraMobileBackend.NormalizeFingerprint(string.Join(":", Enumerable.Repeat("AA", 32))));
            Assert.IsNull(SakuraMobileBackend.NormalizeFingerprint(new string('g', 64)));
            Assert.AreEqual("https://192.168.1.20:8771/api/chat", SakuraMobileBackend.Endpoint(SakuraMobileBackend.Host(preferences), SakuraMobileBackend.ChatRoute));
            Assert.AreEqual("https://192.168.1.20:8771/api/unity/chat-history?limit=20", SakuraMobileBackend.HistoryEndpoint(SakuraMobileBackend.Host(preferences), 20));

            var request = SakuraMobileBackend.ChatRequest("  hello Sakura  ");
            Assert.AreEqual("hello Sakura", (string)request["text"]);
            Assert.IsTrue((bool)request["defer_audio"]);
            Assert.IsTrue((bool)request["phone"]);

            Assert.IsTrue(SakuraMobileBackend.CanFallback(true, true, 0));
            Assert.IsTrue(SakuraMobileBackend.CanFallback(true, true, 401));
            Assert.IsTrue(SakuraMobileBackend.CanFallback(true, true, 503));
            Assert.IsFalse(SakuraMobileBackend.CanFallback(true, true, 400));
            Assert.IsFalse(SakuraMobileBackend.CanFallback(false, true, 0));
            Assert.IsFalse(SakuraMobileBackend.CanFallback(true, false, 0));
        }

        [Test]
        public void VoiceReusesDownmixBufferAndOnePassRms()
        {
            var stereo = new[] { 1f, 0f, -1f, -1f, 1f, -1f };
            var mono = new[] { 99f, 99f, 99f };
            float level = SakuraVoice.Downmix(stereo, mono, 2);
            CollectionAssert.AreEqual(new[] { .5f, -1f, 0f }, mono);
            Assert.That(level, Is.EqualTo(SakuraVoice.Rms(mono)).Within(.00001f));
            SakuraVoice.Downmix(new[] { 0f, 0f, 0f }, mono, 1);
            CollectionAssert.AreEqual(new[] { 0f, 0f, 0f }, mono);
        }

        [Test]
        public void VoiceFastStopIsExactAndDictationPreservesTheDraft()
        {
            Assert.IsTrue(SakuraVoice.IsStopVoiceCommand(" Stop speaking! "));
            Assert.IsTrue(SakuraVoice.IsStopVoiceCommand("Microphone off."));
            Assert.IsFalse(SakuraVoice.IsStopVoiceCommand("How do I stop speaking?"));
            Assert.IsFalse(SakuraVoice.IsStopVoiceCommand("Stop speaking and tell me the time."));
            Assert.AreEqual("Write: नमस्ते Sakura", SakuraVoice.AppendDraft("Write: ", " नमस्ते Sakura "));
        }

        [Test]
        public void MobileCompanionPromptLoadsVersionedTemplateAndKeepsLiteralNames()
        {
            string prompt = SakuraMobileCore.CompanionPrompt("Sakura {friend}", "Teacher", "Japanese", "model.vrm");
            StringAssert.Contains("You are Sakura {friend}", prompt);
            StringAssert.Contains("Current mode is Teacher. Reply in Japanese.", prompt);
            StringAssert.Contains("Current avatar file is model.vrm", prompt);
            StringAssert.Contains("Do not guess its appearance.", prompt);
        }

        [Test]
        public void MobileMissingPcModelPackageReportsModelRecovery()
        {
            StringAssert.Contains("Request the character again", SakuraMobileBackend.ModelTransferError(404));
            Assert.IsNull(SakuraMobileBackend.ModelTransferError(0));
        }

        [Test]
        public void MobileCloudSearchMatchesTermsAcrossNameAndFormat()
        {
            bool Find(string query) => SakuraMobileCore.MatchesCloudModel("PGR / Lucia Crimson Weave", "pmx", query);
            Assert.IsTrue(Find("  Lucia  PMX "));
            Assert.IsTrue(Find("pgr WEAVE"));
            Assert.IsTrue(Find(" "));
            Assert.IsFalse(Find("Lucia vrm"));
        }

        [Test]
        public void MobileCloudPackageFailureReportsServerErrorBeforeCheckingFileSize()
        {
            string Error(long status) => SakuraMobileCore.CloudPackageHttpError(status);
            StringAssert.Contains("temporarily unavailable", Error(503));
            StringAssert.Contains("Refresh the library", Error(401));
            StringAssert.DoesNotContain("Sign in", Error(401));
            StringAssert.Contains("could not be found", Error(404));
            Assert.IsNull(Error(200));
        }

        [Test]
        public void MobilePmxImportKeepsTexturesBesideTheModel()
        {
            string directory = Path.Combine(Path.GetTempPath(), "sakura-mobile-" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                string source = Path.Combine(directory, "PMX Character.zip");
                using (var zip = ZipFile.Open(source, ZipArchiveMode.Create))
                {
                    zip.CreateEntry("character/avatar.PMX");
                    zip.CreateEntry("character/textures/diffuse.png");
                }
                string path = SakuraMobileCore.ImportModel(source, directory);
                var model = SakuraMobileCore.FindModels(directory).Single();
                Assert.AreEqual(path, model.path);
                Assert.AreEqual("PMX", model.format);
                Assert.AreEqual("avatar", model.name);
                Assert.IsTrue(File.Exists(Path.Combine(directory, "models", Path.GetDirectoryName(path), "textures", "diffuse.png")));
                Assert.AreEqual(path, SakuraMobileCore.ImportModel(source, directory));
            }
            finally { Directory.Delete(directory, true); }
        }

        [Test]
        public void MobileModelDiscoveryFiltersNonChatModels()
        {
            var gemini = JObject.Parse(@"{""models"":[
                {""name"":""models/gemini-flash"",""supportedGenerationMethods"":[""generateContent""]},
                {""name"":""models/gemini-flash-tts"",""supportedGenerationMethods"":[""generateContent""]},
                {""name"":""models/embed"",""supportedGenerationMethods"":[""embedContent""]}]}");
            var openAi = JObject.Parse(@"{""data"":[{""id"":""gpt-mini""},{""id"":""text-embedding-3""},{""id"":""whisper-1""}]}");
            CollectionAssert.AreEqual(new[] { "gemini-flash" }, SakuraMobile.ProviderModels(gemini, "Gemini"));
            CollectionAssert.AreEqual(new[] { "gpt-mini" }, SakuraMobile.ProviderModels(openAi, "OpenAI"));
        }

        [Test]
        public void MobileBackendHistoryKeepsOnlyTextTurnsInOrder()
        {
            var history = SakuraMobileBackend.ParseHistory(
                "{\"messages\":[{\"role\":\"user\",\"text\":\"Hi\"},{\"role\":\"assistant\",\"text\":\"Hello\"},{\"role\":\"system\",\"text\":\"secret\"},{\"role\":\"user\",\"text\":\"  \"}]}", 20);
            Assert.AreEqual(2, history.Count);
            Assert.AreEqual("Hi", (string)history[0]["content"]);
            Assert.AreEqual("user", (string)history[0]["role"]);
            Assert.AreEqual("assistant", (string)history[1]["role"]);
            Assert.IsFalse(history.Any(turn => (string)turn["content"] == "secret"));
            Assert.AreEqual(0, SakuraMobileBackend.ParseHistory("not json").Count);
            Assert.AreEqual(0, SakuraMobileBackend.ParseHistory("42").Count);
            Assert.AreEqual(2, SakuraMobileBackend.ParseHistory("{\"messages\":[{\"role\":\"user\",\"text\":\"1\"},{\"role\":\"user\",\"text\":\"2\"},{\"role\":\"user\",\"text\":\"3\"}]}", 2).Count);
        }

        [Test]
        public void LocalizationTablesAreCompleteAndConsistent()
        {
            var tables = new Dictionary<string, HashSet<string>>();
            foreach (string language in SakuraLocalization.SupportedLanguages)
            {
                var asset = Resources.Load<TextAsset>("Localization/" + language);
                Assert.IsNotNull(asset, "Missing localization table: " + language);
                var json = JObject.Parse(asset.text, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                var keys = new HashSet<string>();
                foreach (var property in json.Properties())
                {
                    Assert.AreEqual(JTokenType.String, property.Value.Type, language + ": " + property.Name);
                    Assert.IsFalse(string.IsNullOrWhiteSpace((string)property.Value), language + ": empty value for " + property.Name);
                    keys.Add(property.Name);
                }
                Assert.Greater(keys.Count, 100, language + " localization table is unexpectedly small");
                tables[language] = keys;
            }

            CollectionAssert.AreEquivalent(tables["en"], tables["ja"]);
            CollectionAssert.AreEquivalent(tables["en"], tables["hi"]);

            SakuraLocalization.SetLanguage("en");
            Assert.AreEqual("Welcome to Sakura", SakuraLocalization.L("startup.title", "fallback"));
            Assert.AreEqual("fallback", SakuraLocalization.L("missing.key", "fallback"));
            Assert.AreEqual("ja", SakuraLocalization.LanguageForVoiceLanguage("Japanese"));
            Assert.AreEqual("hi", SakuraLocalization.LanguageForVoiceLanguage("Hinglish"));
            Assert.AreEqual("en", SakuraLocalization.LanguageForVoiceLanguage("Spanish"));
        }

        [Test]
        public void StartupLanguageChoosesACompatibleReplyVoice()
        {
            var voices = JArray.Parse(@"[
                {""id"":""english"", ""language"":""English""},
                {""id"":""mixed"", ""language"":""Hinglish""},
                {""id"":""hindi"", ""language"":""Hindi""},
                {""id"":""japanese"", ""language"":""Japanese""}
            ]");
            string Voice(string current, string code) => SakuraStartupChooser.VoiceForLanguage(voices, current, code);
            Assert.AreEqual("mixed", Voice("mixed", "hi"));
            Assert.AreEqual("hindi", Voice("english", "hi"));
            Assert.AreEqual("japanese", Voice("english", "ja"));
            Assert.IsNull(SakuraStartupChooser.VoiceForLanguage(new JArray(voices[0]), "english", "ja"));
        }

        [Test]
        public void ChangingVoiceLanguageNotifiesTheUi()
        {
            string previous = SakuraLocalization.Language;
            var changes = new List<string>();
            try
            {
                SakuraLocalization.SetLanguage("en");
                SakuraLocalization.LanguageChanged += changes.Add;
                SakuraLocalization.SetLanguageFromVoiceLanguage("Japanese");
                Assert.AreEqual(SakuraLocalization.Table("ja")["startup.title"], SakuraLocalization.L("startup.title"));
                SakuraLocalization.SetLanguageFromVoiceLanguage("Hinglish");
                SakuraLocalization.SetLanguageFromVoiceLanguage("Hindi");
                Assert.AreEqual(SakuraLocalization.Table("hi")["startup.title"], SakuraLocalization.L("startup.title"));
                CollectionAssert.AreEqual(new[] { "ja", "hi" }, changes);
            }
            finally
            {
                SakuraLocalization.LanguageChanged -= changes.Add;
                SakuraLocalization.SetLanguage(previous);
            }
        }

        [Test]
        public void MotionClockStopsAtDurationUnlessRepeating()
        {
            Assert.AreEqual(1f, SakuraLive2DMotions.SampleTime(1.5f, 1f, false, out bool finished));
            Assert.IsTrue(finished);
            Assert.AreEqual(.5f, SakuraLive2DMotions.SampleTime(1.5f, 1f, true, out finished), .0001f);
            Assert.IsFalse(finished);
            Assert.Throws<System.ArgumentException>(() => SakuraLive2DMotions.SampleTime(1f, 0f, false, out _));
        }
    }
}
