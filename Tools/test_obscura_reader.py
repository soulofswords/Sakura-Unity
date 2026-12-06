import importlib.util
import os
from pathlib import Path
import unittest
from unittest.mock import patch


BACKEND = Path(os.environ.get("SAKURA_EDITOR_SOURCE") or Path(__file__).resolve().parents[2] / "Sakura")


@unittest.skipUnless((BACKEND / "agent_web.py").is_file(), "Sakura desktop backend unavailable")
class ObscuraReaderTests(unittest.TestCase):
    def setUp(self):
        spec = importlib.util.spec_from_file_location("sakura_agent_web", BACKEND / "agent_web.py")
        self.web = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(self.web)

    def test_rendered_text_uses_the_validated_final_url_and_requested_limit(self):
        page = "https://93.184.216.34/"
        final = page + "example"
        with patch.object(self.web, "_obscura_output",
                          return_value=b'{"url":"' + final.encode() + b'","text":"' + b"x" * 600 + b'"}'):
            result = self.web.render(page, 500)
        self.assertEqual(result.get("url"), final)
        self.assertEqual(result.get("text"), "x" * 500)

    def test_local_url_is_rejected_before_loading_a_browser(self):
        with patch.object(self.web, "_obscura_output") as engine:
            with self.assertRaisesRegex(ValueError, "public URLs only"):
                self.web.render("http://127.0.0.1/")
            engine.assert_not_called()

    def test_reported_redirect_must_also_be_public(self):
        with patch.object(self.web, "_obscura_output",
                          return_value=b'{"url":"http://127.0.0.1/","text":"test"}'):
            with self.assertRaisesRegex(ValueError, "public URLs only"):
                self.web.render("https://93.184.216.34/")
