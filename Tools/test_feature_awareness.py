import sys
import unittest
from pathlib import Path
from unittest.mock import patch


BACKEND = Path(__file__).resolve().parents[2] / 'Sakura'


@unittest.skipUnless((BACKEND / 'conversation_modes.py').is_file(), 'Sakura backend unavailable')
class FeatureAwarenessTests(unittest.TestCase):
    def setUp(self):
        with patch.object(sys, 'path', [str(BACKEND), *sys.path]):
            import conversation_modes
        self.guide = conversation_modes

    def test_feature_help_points_to_actual_controls(self):
        for question, expected in (
            ('Where can I enable screen sharing?', 'Screen settings'),
            ('How do I connect my iPhone for face tracking?', 'Sakura Mobile'),
            ('Where is Auto Bone Fix for PMX?', 'Bones'),
            ('Can Sakura VTuber use Ollama?', 'Companion'),
            ('How do I output to OBS?', 'Streaming & output'),
            ('How do I convert PMX to VRM?', 'VRM ↔ PMX Converter'),
            ('Where do I load more Agent skills?', 'Agent mode → Skills'),
        ):
            with self.subTest(question=question):
                self.assertIn(expected, self.guide.feature_help(question))

    def test_overview_and_mixed_questions_cover_both_editions(self):
        self.assertIn('VTuber', self.guide.feature_help('What features do you have?'))
        answer = self.guide.feature_help('How do I enable screen sharing and stream to OBS?')
        self.assertIn('Screen settings', answer)
        self.assertIn('Streaming & output', answer)

    def test_actions_are_not_replaced_by_documentation(self):
        for message in ('Turn on screen sharing', 'Fix the bones in my avatar', 'What is on my screen?', 'How do I modify a Python file?'):
            self.assertIsNone(self.guide.feature_help(message))

    def test_context_is_bounded_and_topic_specific(self):
        self.assertEqual(self.guide.feature_context('Good morning'), '')
        context = self.guide.feature_context('Tell me about your Twitch support and phone pairing')
        self.assertIn('Twitch', context)
        self.assertIn('Sakura Mobile', context)
        self.assertNotIn('Texture remapping', context)
        self.assertLess(len(context), 1100)
