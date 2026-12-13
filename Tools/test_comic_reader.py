import io
import os
from pathlib import Path
import sys
import unittest

from PIL import Image, ImageDraw

backend = Path(os.environ.get("SAKURA_EDITOR_SOURCE") or Path(__file__).resolve().parents[2] / "Sakura")
sys.path.insert(0, str(backend))

from live_reader import comic_regions


class ComicRegionTests(unittest.TestCase):
    def test_small_vertical_bubble_is_localized_and_upscaled(self):
        page = Image.new("RGB", (700, 650), "#485672")
        draw = ImageDraw.Draw(page)
        draw.ellipse((290, 230, 391, 403), fill="white", outline="black", width=3)
        for y in (270, 288, 308, 328, 350):
            draw.rectangle((333, y, 346, y + 10), fill="black")
        frame = io.BytesIO()
        page.save(frame, format="PNG")
        regions = list(comic_regions(frame.getvalue()))
        self.assertEqual(len(regions), 1)
        box, crop = regions[0]
        self.assertLessEqual(box[0], 333)
        self.assertGreaterEqual(box[0] + box[2], 346)
        self.assertGreater(crop.height, 350)

    def test_caption_cut_by_viewport_chrome_is_not_overlaid(self):
        page = Image.new("RGB", (520, 550), "#506987")
        draw = ImageDraw.Draw(page)
        draw.rectangle((195, 70, 300, 258), fill="white")
        draw.line((195, 70, 195, 258, 300, 258, 300, 70), fill="black", width=3)
        for y in (110, 130, 150, 170, 190, 210):
            draw.rectangle((240, y, 255, y + 11), fill="black")
        frame = io.BytesIO()
        page.save(frame, format="PNG")
        self.assertEqual(list(comic_regions(frame.getvalue())), [])

    def test_intact_rectangular_caption_can_be_overlaid(self):
        page = Image.new("RGB", (520, 550), "#506987")
        draw = ImageDraw.Draw(page)
        draw.rectangle((195, 68, 300, 258), fill="white", outline="black", width=3)
        for y in (110, 130, 150, 170, 190, 210):
            draw.rectangle((240, y, 255, y + 11), fill="black")
        frame = io.BytesIO()
        page.save(frame, format="PNG")
        self.assertEqual(len(list(comic_regions(frame.getvalue()))), 1)

    def test_reader_starts_when_selected_browser_is_already_in_front(self):
        import types
        from unittest.mock import Mock, patch
        from live_reader import LiveReader

        reader = LiveReader()
        window = {"handle": 42, "title": "Reader", "width": 520, "height": 550}
        overlay = types.SimpleNamespace(OverlayWindow=Mock())
        with (patch("screen_reader.list_windows", return_value={"windows": [window]}),
              patch("screen_reader.describe", return_value=window),
              patch("screen_reader.foreground_handle", return_value=42),
              patch.object(reader, "pick_language", return_value="ja"),
              patch("threading.Thread"),
              patch.dict(sys.modules, {"overlay_window": overlay})):
            self.assertTrue(reader.start(42)["ok"])
            reader.stop()

    def test_translation_reuses_installed_vision_without_switching_chat(self):
        from pathlib import Path
        from tempfile import TemporaryDirectory
        from types import SimpleNamespace
        from unittest.mock import Mock, patch
        from local_model_manager import translation_engine

        model = SimpleNamespace(provider="ollama", model="text-only", base_url="chat-url",
                                native_camera_model=lambda: None)
        tag = "qwen3-vl:4b-instruct"
        with TemporaryDirectory() as folder:
            (Path(folder) / "manifests").mkdir()
            with (patch("ollama_runtime.server_for_folder", return_value="http://127.0.0.1:11435"),
                  patch("requests.get", return_value=Mock(json=lambda: {"models": [{"name": tag}]})),
                  patch("requests.post", return_value=Mock(ok=True, json=lambda: {"capabilities": ["vision"]}))):
                result = translation_engine(model, {"ready": False}, {"translation_ollama_folder": folder})
                self.assertEqual((result.model, result.vision_model), (tag, tag))
                self.assertEqual((model.model, model.base_url), ("text-only", "chat-url"))
                self.assertFalse(result.fallback_enabled)

    def test_translation_preserves_working_configured_provider(self):
        from types import SimpleNamespace
        from local_model_manager import translation_engine
        model = SimpleNamespace(native_camera_model=lambda: None)
        self.assertIs(translation_engine(model, {"ready": True}, {}), model)
