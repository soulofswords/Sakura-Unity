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
