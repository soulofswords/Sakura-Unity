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
    def test_grouped_japanese_keeps_empty_slots(self):
        from llm import LLM
        from unittest.mock import Mock
        model=Mock()
        model._request_raw.return_value='{"A":{"source":"ありがとう"},"C":{"source":"待って"}}'
        model.translate_lines.return_value=['Thank you','Wait']
        buf=io.BytesIO()
        Image.new('L',(54,80),255).save(buf,'PNG')
        self.assertEqual(LLM.japanese_dialogue(model,[buf.getvalue()]*3),['Thank you','','Wait'])
        model.translate_lines.assert_called_once_with(['ありがとう','待って'])

    def test_browser_chrome_does_not_restart_translation(self):
        from live_reader import _thumbnail_hash
        page=Image.new('RGB',(500,600),'white')
        def signature():
            buf=io.BytesIO()
            page.save(buf,'PNG')
            return _thumbnail_hash(buf.getvalue(),True)
        first=signature()
        self.assertEqual(first,_thumbnail_hash(page,True))
        ImageDraw.Draw(page).rectangle((0,0,499,65),fill='black')
        self.assertEqual(first,signature())
        ImageDraw.Draw(page).rectangle((100,240,280,245),fill='black')
        self.assertNotEqual(first,signature())

    def test_faint_ink_gets_contrast(self):
        from live_reader import _prepare_ink
        page=Image.new('L',(80,80),240)
        ImageDraw.Draw(page).line((10,10,65,70),fill=156,width=4)
        self.assertLess(_prepare_ink(page).getextrema()[0],100)

    def test_japanese_columns_keep_right_to_left_order(self):
        from live_reader import _vertical_groups
        rows = [dict(text=str(x),box=[x,128,13,78]) for x in [60,100,80,200]]
        self.assertEqual([[r['text'] for r in group] for group in _vertical_groups(rows)],
                         [['200'],['100','80','60']])

    def test_outer_panel_does_not_overwrite_bubble(self):
        from live_reader import _inner_regions
        panel = (1,(637,93,269,176),None)
        bubble = (2,(828,141,60,90),None)
        self.assertEqual(list(_inner_regions([panel,bubble])),[bubble])

    def test_watermark_domain_and_logo_share_exclusion(self):
        from live_reader import _logo_regions
        for text in ("漫画站 ＢＯＯＫ．ＥＸＡＭＰＬＥ．ＣＯＭ", "book example c0m"):
            self.assertEqual(list(_logo_regions([dict(text=text,box=[15,40,115,17])])),
                             [(15,23,115,34)])
        self.assertEqual(list(_logo_regions([dict(text="没有Ace",box=[0,0,100,30])])),[])

    def test_yellow_panel_is_not_a_white_balloon(self):
        page = Image.new("RGB", (520, 550), "#506987")
        draw = ImageDraw.Draw(page)
        draw.rectangle((190,70,330,265),fill="#fff0b7",outline="black",width=3)
        draw.rectangle((230,140,270,160),fill="black")
        frame = io.BytesIO()
        page.save(frame,format="PNG")
        self.assertEqual(list(comic_regions(frame.getvalue())),[])

    def test_language_hints_and_captions(self):
        from live_reader import _language_hint, _caption, _group
        self.assertEqual([_language_hint(t) for t in ("翻盘", "マンガ", "만화")],
                         ["zh-Hans-CN", "ja", "ko"])
        self.assertFalse(_caption("漫画阅读 www.example.com"))
        self.assertTrue(_caption("今天我们一起走吧"))
        self.assertEqual(len(_group([dict(text="你好", box=[5,20,60,15]),
                                     dict(text="再见", box=[105,20,60,15])])), 2)

    def test_reader_redraws_after_capture_loss_or_aborted_scroll(self):
        from live_reader import LiveReader, _thumbnail_hash
        from unittest.mock import Mock, patch
        page = Image.new("RGB", (360, 500), "white")
        other = Image.new("RGB", page.size, "gray")
        for interruption in ([b""], [other, page]):
            with self.subTest(captures=len(interruption)):
                reader = LiveReader()
                reader.reader_title = "Chapter"
                reader.browser = True
                reader._running = True
                reader.SETTLE = 0
                reader.overlay = Mock(target=1)
                reader._signature = _thumbnail_hash(page, True)
                reader.rows = [{"english": "Old"}]
                reader._read = Mock(return_value=([{"english":"Back", "box":[10,120,80,50]}], "ocr", True))
                info = dict(title="Chapter", width=360, height=500)
                with patch("screen_reader.describe", return_value=info), patch("screen_reader.capture", side_effect=interruption+[page]*3):
                    reader._tick(reader.overlay)
                    self.assertEqual(reader.rows, [])
                    reader.overlay.set_content.assert_called_with([], page.size)
                    reader._tick(reader.overlay)
                    self.assertEqual(reader.overlay.set_content.call_args.args[0][0]["english"], "Back")
                    self.assertFalse(reader.error)

    def test_browser_title_change_clears_without_capture(self):
        from live_reader import LiveReader
        from unittest.mock import Mock, patch
        reader = LiveReader()
        reader.reader_title = "Chapter - Edge"
        reader.overlay = Mock(target=42)
        reader.rows = [{"english":"Previous"}]
        with patch("screen_reader.describe", return_value=dict(title="Other",width=800,height=600)), \
             patch("screen_reader.capture") as capture:
            reader._tick(reader.overlay)
            capture.assert_not_called()
            reader.overlay.set_content.assert_called_once_with([], (800,600))
            self.assertFalse(reader.rows)

    def test_local_bubble_preserves_mixed_words_and_rejects_blank(self):
        from llm import LLM
        from unittest.mock import Mock
        model = Mock(provider="ollama", model="vl", vision_model="vl")
        model._request_raw.side_effect = ['{"source":"没有Ace","english":"No Ace"}',
                                          '{"source":"","english":"Imagined"}']
        self.assertEqual(LLM.translate_bubble(model,b"frame"), "No Ace")
        self.assertTrue(model._request_raw.call_args.args[0][-1]["images"])
        self.assertEqual(LLM.translate_bubble(model,b"frame"), "")

    def test_overlay_fits_a_small_bubble(self):
        from overlay_window import render
        box = [30,40,132,69]
        image = render([dict(box=box, english="No... no Ace", bubble=True)], 240,150)
        self.assertEqual(image.getbbox(), (30,40,162,109))
        self.assertGreater(len(image.crop((36,46,156,103)).getcolors(65536)), 2)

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


class JapaneseReaderTests(unittest.TestCase):
    def test_sound_effects_are_not_dialogue(self):
        from comic_japanese import sound_effect
        self.assertEqual(sound_effect("ドーンッ！"),"BOOM")
        self.assertEqual(sound_effect("カサッ…"),"RUSTLE")
        self.assertEqual(sound_effect("ゴゴゴゴゴ"),"RUMBLE")
        self.assertEqual(sound_effect("どんぶり"),"")
        self.assertEqual(sound_effect("ドンさん！"),"")
        self.assertEqual(sound_effect("しん"),"")

    def test_interleaved_dialogue_preserves_order(self):
        from comic_japanese import JapaneseReader
        from unittest.mock import Mock
        reader=JapaneseReader.__new__(JapaneseReader)
        reader.tokenizer=Mock()
        reader.translator=Mock()
        reader.translator.translate_batch.return_value=[Mock(hypotheses=[['▁Not','▁yet.']])]
        self.assertEqual(reader.translate(['えっ！？','まだです','ドン！']),['Huh!?','Not yet.','BOOM'])
        reader.tokenizer.encode.assert_called_once_with('まだです',out_type=str)

    def test_optional_vertical_recognition(self):
        from comic_japanese import get_reader
        from PIL import ImageFont
        if not Path('C:/Windows/Fonts/msgothic.ttc').exists():
            self.skipTest('Japanese font unavailable')
        from importlib.util import find_spec
        if any(find_spec(name) is None for name in ('onnxruntime','ctranslate2','sentencepiece')):
            self.skipTest('optional manga runtime unavailable')
        reader=get_reader()
        if reader is None:
            self.skipTest('optional reader absent')
        font=ImageFont.truetype('C:/Windows/Fonts/msgothic.ttc',40)
        page=Image.new('L',(170,330),255)
        for n,char in enumerate('今日は晴れだ'):
            ImageDraw.Draw(page).text((70,n*48),char,font=font,fill=0)
        raw=io.BytesIO()
        page.save(raw,'PNG')
        self.assertIn('今日は晴れ',reader.recognize(raw.getvalue()))

    def test_rejected_crop_recovers_column_without_duplicate_on_success(self):
        from unittest.mock import Mock,patch
        from live_reader import LiveReader
        class Engine:
            provider='ollama'
            model='local'
            def japanese_dialogue(self,*args):raise AssertionError('unexpected fallback')
        data=io.BytesIO()
        Image.new('RGB',(320,320),'white').save(data,'PNG')
        region=((90,90,110,180),Image.new('L',(110,180),255))
        for reading in ('','未完です'):
            reader=LiveReader()
            reader._running=True
            reader.overlay=Mock()
            reader.language='ja'
            reader.browser=False
            reader.read_comic=Engine().japanese_dialogue
            reader.translate_lines=Mock()
            local=Mock()
            local.recognize.return_value=reading
            local.translate.side_effect=lambda lines:['English']*len(lines)
            scanned=[dict(text='明日は',box=(150,105,16,80)),dict(text='晴れます',box=(126,105,16,80))]
            with patch('comic_japanese.get_reader',return_value=local),patch('ocr.supports',return_value=False),patch('ocr.lines_with_boxes',return_value={'rows':scanned}),patch('live_reader.comic_regions',return_value=[region]):
                rows,_,_=reader._read(data.getvalue(),reader.overlay)
                self.assertEqual([r['source'] for r in rows],[reading or '明日は晴れます'])
                local.translate.assert_called_once_with([reading or '明日は晴れます'])
                reader.translate_lines.assert_not_called()

    def test_effect_with_ascii_punctuation_survives_caption_filter(self):
        from live_reader import LiveReader
        from unittest.mock import Mock, patch
        class Engine:
            provider = 'ollama'
            model = 'local'
            def japanese_dialogue(self, *args):
                raise AssertionError('unexpected fallback')
        page = io.BytesIO()
        Image.new('RGB', (420, 360), 'white').save(page, 'PNG')
        reader = LiveReader()
        reader.language = 'ja'
        reader.browser = False
        reader._running = True
        reader.overlay = Mock()
        reader.translate_lines = Mock()
        reader.read_comic = Engine().japanese_dialogue
        detected = [dict(text='ドン!!!', box=(70, 130, 46, 23)),
                    dict(text='www.example.com', box=(40, 240, 160, 18))]
        with (patch('comic_japanese.get_reader') as local,
              patch('ocr.supports', return_value=False),
              patch('ocr.lines_with_boxes', return_value={'rows': detected}),
              patch('live_reader.comic_regions', return_value=[])):
            rows, _, _ = reader._read(page.getvalue(), reader.overlay)
            self.assertEqual([r['english'] for r in rows], ['BOOM'])
            local.return_value.translate.assert_not_called()
