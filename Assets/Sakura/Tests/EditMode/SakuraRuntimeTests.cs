using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Newtonsoft.Json.Linq;
using Sakura.Unity;
using UnityEngine;

namespace Sakura.Unity.Tests
{
    public sealed class SakuraRuntimeTests
    {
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
