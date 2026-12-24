from pathlib import Path
import sys
import types
import unittest
from unittest.mock import Mock, patch


BACKEND = Path(__file__).resolve().parents[2] / "Sakura"


@unittest.skipUnless((BACKEND / "companion_performance.py").is_file(), "Sakura backend unavailable")
class ExpressiveSpeechTests(unittest.TestCase):
    def test_kokoro_prepare_leaves_first_synthesis_for_real_speech(self):
        with patch.object(sys, 'path', [str(BACKEND), *sys.path]):
            import kokoro_speech as speech
            engine = Mock()
            kokoro = types.SimpleNamespace(from_session=Mock(return_value=engine))
            ort = types.SimpleNamespace(SessionOptions=Mock(), InferenceSession=Mock())
            with (patch.dict(sys.modules, soundfile=Mock(), onnxruntime=ort, kokoro_onnx=types.SimpleNamespace(Kokoro=kokoro)),
                  patch.object(speech, 'ensure_assets'), patch.object(speech, '_engine', None),
                  patch.object(speech, '_status', {})):
                self.assertEqual(speech.prepare()['phase'], 'ready')
                self.assertEqual(speech.prepare()['phase'], 'ready')
                ort.InferenceSession.assert_called_once()
                engine.create.assert_not_called()

    def test_expressive_defaults_and_user_override(self):
        with patch.object(sys, "path", [str(BACKEND), *sys.path]):
            from companion_performance import sentence_performance
            from companion_studio_settings import DEFAULT

            self.assertTrue(DEFAULT["performance"])
            with patch("companion_performance.settings") as settings:
                settings.return_value.read.return_value = DEFAULT
                self.assertGreater(sentence_performance("Great!", "casual_happy")["rate"], 0)
                self.assertLess(sentence_performance("Take your time.", "casual_caring")["rate"], 0)
                settings.return_value.read.return_value = {
                    "performance": True, "voice_map": {"casual_happy": {"rate": -2, "pause": 0}}
                }
                self.assertEqual(sentence_performance("Great!", "casual_happy")["rate"], -2)
                self.assertEqual(sentence_performance("Great!", "casual_happy")["pause"], 0)
                settings.return_value.read.return_value["performance"] = False
                self.assertIsNone(sentence_performance("Great!", "casual_happy"))

    def test_phrase_dynamics_keep_words_and_acronyms(self):
        with patch.object(sys, "path", [str(BACKEND), *sys.path]):
            from companion_performance import speech_phrases

            parts = speech_phrases("Ask Dr. Rao for 2.5 liters. Ready? Let's go!", 5, 0.18)
            self.assertEqual([phrase for phrase, _, _ in parts],
                             ["Ask Dr. Rao for 2.5 liters.", "Ready?", "Let's go!"])
            self.assertLess(parts[1][1], parts[0][1])
            self.assertGreater(parts[2][1], parts[0][1])
            self.assertEqual(parts[-1][2], 0)
            self.assertEqual([phrase for phrase, _, _ in speech_phrases("すごい！！大丈夫。", 0, 0.18)],
                             ["すごい！！", "大丈夫。"])
            self.assertLessEqual(len(speech_phrases("Yes. " * 20, 0, 0.18)), 8)
