import importlib.util
from pathlib import Path
import sys
import unittest
from unittest.mock import patch


CATALOG = Path(__file__).resolve().parents[2] / "Sakura" / "voice_catalog.py"


@unittest.skipUnless(CATALOG.is_file(), "Sakura desktop backend unavailable")
class AvatarVoiceTests(unittest.TestCase):
    def test_automatic_voice_preserves_language_and_custom_backends(self):
        spec = importlib.util.spec_from_file_location("avatar_voice_catalog", CATALOG)
        catalog = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(catalog)
        for saved, gender, expected in (
            ("kokoro_af_heart", "male", "kokoro_am_michael"),
            ("kokoro_am_michael", "female", "kokoro_af_heart"),
            ("kokoro_af_bella", "female", "kokoro_af_bella"),
            ("kokoro_hf_alpha_hindi", "male", "kokoro_hm_omega_hindi"),
            ("kokoro_hm_psi_hinglish", "female", "kokoro_hf_beta_hinglish"),
            ("rvc_custom", "male", "rvc_custom"),
            ("gpt_sovits_ja", "male", "gpt_sovits_ja"),
        ):
            with self.subTest(saved=saved, gender=gender):
                self.assertEqual(catalog.avatar_voice_preset(saved, gender), expected)


@unittest.skipUnless(CATALOG.is_file(), "Sakura desktop backend unavailable")
class AvatarSpeechTests(unittest.IsolatedAsyncioTestCase):
    async def test_request_uses_rig_voice_without_changing_saved_voice(self):
        with patch.object(sys, "path", [str(CATALOG.parent), *sys.path]):
            from tts import TextToSpeech
            engine = TextToSpeech()
            engine.set_voice_preset("kokoro_af_heart")

            async def voice_name(voice, text):
                return voice.current_voice

            with patch.object(TextToSpeech, "_generate_kokoro_async", voice_name):
                self.assertEqual(await engine.speak_to_file_async("Hello there.", avatar_gender="male"), "am_michael")
                self.assertEqual(await engine.speak_to_file_async("Hello there.", avatar_gender="female"), "af_heart")
            self.assertEqual(engine.selected_preset_id, "kokoro_af_heart")


    async def test_manual_preset_wins_over_rig_and_emotion_voice(self):
        with patch.object(sys, "path", [str(CATALOG.parent), *sys.path]):
            from tts import TextToSpeech
            engine = TextToSpeech()
            engine.set_voice_preset("kokoro_af_bella")
            engine.avatar_voice_mode = "preset"
            engine.companion_studio_allowed = lambda: True

            async def voice_name(voice, text):
                return voice.current_voice, voice.current_rate

            with (patch.object(TextToSpeech, "_generate_kokoro_async", voice_name),
                  patch("companion_performance.sentence_performance",
                        return_value={"voice": "kokoro_am_michael", "rate": 8, "pause": .2}),
                  patch("companion_studio_settings.settings")):
                self.assertEqual(await engine.speak_to_file_async("Hello there.", avatar_gender="male"),
                                 ("af_bella", "+8%"))

    async def test_saved_voice_selection_survives_restart_and_can_restore_automatic(self):
        from tempfile import TemporaryDirectory
        with patch.object(sys, "path", [str(CATALOG.parent), *sys.path]):
            import app
            with TemporaryDirectory() as tmp, patch.object(app, "SETTINGS_FILE", Path(tmp) / "settings.json"):
                self.assertEqual(app.get_settings()["avatar_voice_mode"], "automatic")
                app.save_settings({"selected_voice": "kokoro_af_heart"})
                saved = app.get_settings()
                self.assertEqual(saved["avatar_voice_mode"], "preset")
                self.assertEqual(saved["selected_voice"], "kokoro_af_heart")
                app.save_settings({"selected_voice": "kokoro_hf_alpha_hindi", "avatar_voice_mode": "automatic"})
                self.assertEqual(app.get_settings()["avatar_voice_mode"], "automatic")


    async def test_preview_and_live_reply_use_the_same_explicit_preset(self):
        from tempfile import TemporaryDirectory
        from unittest.mock import AsyncMock
        with patch.object(sys, "path", [str(CATALOG.parent), *sys.path]):
            import app
            from tts import TextToSpeech
            engine = TextToSpeech()
            engine.set_voice_preset("kokoro_am_michael")
            engine.companion_studio_allowed = lambda: True

            async def voice_sample(voice, text):
                return f"{voice.current_voice}.wav"

            with (TemporaryDirectory() as tmp,
                  patch.object(app, "SETTINGS_FILE", Path(tmp) / "settings.json"),
                  patch.object(app, "_started_locally", return_value=True),
                  patch.object(app, "tts", engine),
                  patch.object(app, "llm", None),
                  patch.object(app, "sync_selected_rvc_service", new_callable=AsyncMock),
                  patch.object(TextToSpeech, "_generate_kokoro_async", voice_sample),
                  patch("companion_performance.sentence_performance",
                        return_value={"key": "casual_happy", "voice": "kokoro_am_fenrir", "rate": 8, "pause": .2}),
                  patch("companion_studio_settings.settings"),
                  patch.object(app, "speech_notice", return_value=None)):
                preview = await app.test_tts_voice({"voice": "kokoro_af_bella", "text": "Hello!"})
                self.assertEqual(preview["audio"], "/audio/af_bella.wav")
                self.assertEqual(engine.current_voice, "am_michael")
                selection = await app.update_app_settings(None, {"selected_voice": "kokoro_af_bella"})
                self.assertTrue(selection["ok"])
                spoken = await app.generate_reply_speech({"text": "Hello!", "avatar_gender": "male"})
                self.assertEqual(spoken["audio"], preview["audio"])
