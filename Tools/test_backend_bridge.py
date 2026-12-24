import importlib.util
from pathlib import Path
import tempfile
import unittest
import types
from unittest.mock import patch
from contextlib import asynccontextmanager


class BridgeTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        spec = importlib.util.spec_from_file_location('bridge', Path(__file__).with_name('backend_bridge.py'))
        cls.bridge = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(cls.bridge)

    def test_only_prime_saved_private_companion_runtime(self):
        import json
        import sys
        from unittest.mock import Mock
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            cfg = root / 'settings.json'
            prime = Mock()
            runtime = types.SimpleNamespace(server_for_folder=prime)
            local = dict(llm_provider='ollama', ollama_model='qwen3-vl:4b-instruct',
                         ollama_models_folder=str(root / 'SakuraFastCache' / 'models'))
            with patch.dict(sys.modules, {'ollama_runtime': runtime}), patch.object(
                    self.bridge.os, 'environ', dict(self.bridge.os.environ, LOCALAPPDATA=tmp)):
                for override in (dict(llm_provider='gemini'), dict(vtuber_tracking_only=True),
                                 dict(ollama_models_folder=''), dict(ollama_model='sakura-native:abc')):
                    cfg.write_text(json.dumps({**local, **override}))
                    self.bridge._prime_private_runtime(root)
                prime.assert_not_called()
                cfg.write_text(json.dumps(local))
                self.bridge._prime_private_runtime(root)
                prime.assert_called_once_with(local['ollama_models_folder'])

    def test_comic_translation_waits_for_scroll_and_skips_unchanged_views(self):
        gate = self.bridge.TranslationFrames()
        first, scrolled = bytes(4096), bytes([180]) * 4096
        self.assertEqual(gate.observe(first, 1.0), "settling")
        self.assertEqual(gate.observe(first, 1.7), "translate")
        gate.translated(first)
        self.assertEqual(gate.observe(first, 2.5), "unchanged")
        self.assertEqual(gate.observe(scrolled, 3.0), "settling")
        self.assertEqual(gate.observe(scrolled, 3.7), "translate")
        gate.reset()
        self.assertEqual(gate.observe(scrolled, 4.4), "settling")

    def test_comic_transcript_only_response_gets_english_text_pass(self):
        import sys
        from unittest.mock import Mock

        backend = Path(__file__).resolve().parents[2] / "Sakura"
        if not (backend / "llm.py").is_file():
            self.skipTest("Sakura backend unavailable")
        with patch.object(sys, "path", [str(backend), *sys.path]):
            from llm import LLM
            native = Mock()
            native._request_raw.side_effect = ['{"lines":["\ube68\uac04 \uc6b0\uc0b0"]}', "Red umbrella."]
            model = types.SimpleNamespace(native_camera_model=lambda: native)
            self.assertEqual(LLM.translate_screen(model, "fixture"), "Red umbrella.")
            first, second = native._request_raw.call_args_list
            self.assertTrue(first.kwargs["structured"])
            self.assertEqual(first.args[0][-1]["content"][0]["type"], "image_url")
            self.assertFalse(second.kwargs["structured"])
            self.assertIn("Translate every line above into English", second.args[0][-1]["content"])

    def test_missing_source_is_rejected(self):
        with tempfile.TemporaryDirectory() as folder:
            with self.assertRaises(ValueError):
                self.bridge.validate_source(folder)

    def test_chat_mode_reaffirmation_does_not_restart_local_ai(self):
        import asyncio
        import httpx
        import sys
        from fastapi import FastAPI
        from unittest.mock import AsyncMock

        app = FastAPI()
        switch = AsyncMock(return_value={'ok': True})
        self.bridge.install_unity_lifecycle(types.SimpleNamespace(app=app, EDITION='companion', set_tracking_mode=switch))

        async def run():
            async with app.router.lifespan_context(app):
                async with httpx.AsyncClient(transport=httpx.ASGITransport(app=app), base_url='http://localhost') as client:
                    self.assertEqual((await client.post('/api/unity/start-services')).status_code, 200)
                    for revision in (1, 2):
                        response = await client.post('/api/unity/mode', json={'mode': 'Companion', 'revision': revision})
                        self.assertEqual(response.status_code, 200)
                    switch.assert_not_awaited()
                    await client.post('/api/unity/mode', json={'mode': 'VTuber', 'revision': 3})
                    switch.assert_awaited_once_with({'enabled': True})

        with patch.dict(sys.modules, kokoro_speech=types.SimpleNamespace(prepare=lambda: None)):
            asyncio.run(run())

    def test_camera_driver_status_and_setup_use_the_desktop_backend(self):
        import asyncio
        import httpx
        import sys
        from fastapi import FastAPI
        from unittest.mock import Mock
        app = FastAPI()
        self.bridge.install_unity_lifecycle(types.SimpleNamespace(app=app))
        install = Mock(return_value={'installed': True, 'device': 'Sakura Virtual Camera'})
        remove = Mock(return_value={'installed': False, 'device': 'Sakura Virtual Camera'})
        driver = types.SimpleNamespace(CAMERA_NAME='Sakura Virtual Camera', DRIVER_DLL=Path(__file__),
                                       driver_installed=lambda: False, install_driver=install, uninstall_driver=remove)
        capability = types.SimpleNamespace(desktop_access_allowed=lambda request: request.headers.get('x-test-desktop') == 'yes')
        route = '/api/unity/camera-driver'

        async def run():
            async with httpx.AsyncClient(transport=httpx.ASGITransport(app=app), base_url='http://localhost') as client:
                self.assertFalse((await client.get(route)).json()['installed'])
                self.assertEqual((await client.post(route, json={'action': 'install'})).status_code, 403)
                install.assert_not_called()
                headers = {'x-test-desktop': 'yes'}
                self.assertEqual((await client.post(route, json={'action': 'invalid'}, headers=headers)).status_code, 400)
                self.assertTrue((await client.post(route, json={'action': 'install'}, headers=headers)).json()['installed'])
                self.assertFalse((await client.post(route, json={'action': 'remove'}, headers=headers)).json()['installed'])

        with patch.dict(sys.modules, sakura_camera_native=driver, local_api_security=capability):
            asyncio.run(run())
        install.assert_called_once_with()
        remove.assert_called_once_with()

    def test_chat_history_returns_only_dialogue_and_honours_limit(self):
        import asyncio
        import httpx
        import threading
        from fastapi import FastAPI

        class FakeModel:
            _lock = threading.RLock()
            def _dialogue_tail(self):
                return [
                    {'role': 'user', 'content': 'hello'},
                    {'role': 'assistant', 'content': 'hi'},
                    {'role': 'user', 'content': 'third'},
                ]

        app = FastAPI()
        self.bridge.install_unity_lifecycle(types.SimpleNamespace(app=app, EDITION='companion', llm=FakeModel()))

        async def run():
            async with httpx.AsyncClient(transport=httpx.ASGITransport(app=app), base_url='http://localhost') as client:
                result = await client.get('/api/unity/chat-history?limit=2')
                self.assertEqual(result.status_code, 200)
                self.assertEqual(result.json(), {'messages': [
                    {'role': 'assistant', 'text': 'hi'},
                    {'role': 'user', 'text': 'third'},
                ]})
                empty = await client.get('/api/unity/chat-history?limit=0')
                self.assertEqual(empty.json()['messages'][0]['text'], 'third')

        asyncio.run(run())

    def test_chat_history_is_deferred_until_ai_is_loaded(self):
        import asyncio
        import httpx
        from fastapi import FastAPI

        app = FastAPI()
        self.bridge.install_unity_lifecycle(types.SimpleNamespace(app=app, EDITION='companion'))

        async def run():
            async with httpx.AsyncClient(transport=httpx.ASGITransport(app=app), base_url='http://localhost') as client:
                self.assertEqual((await client.get('/api/unity/chat-history')).json(),
                                 {'messages': [], 'ready': False})

        asyncio.run(run())

    def test_offline_wake_route_is_bounded_and_mode_gated(self):
        import asyncio
        import httpx
        import sys
        from fastapi import FastAPI
        pack = types.SimpleNamespace(state=lambda: {'installed': False}, close=lambda: None,
                                     check=lambda *_: {'available': False, 'detected': False})
        app = FastAPI()
        module = types.SimpleNamespace(app=app, EDITION='companion', get_settings=lambda: {'wake_word': 'hey sakura'})
        self.bridge.install_unity_lifecycle(module)
        async def run():
            async with httpx.AsyncClient(transport=httpx.ASGITransport(app=app), base_url='http://localhost') as client:
                self.assertEqual((await client.post('/api/unity/wake/state', json={})).json(), {'installed': False})
                self.assertEqual((await client.post('/api/unity/wake/check', json={'audio': '!bad!'})).status_code, 400)
                self.assertEqual((await client.post('/api/unity/wake/check', json={'audio': 'x' * 2_000_001})).status_code, 400)
                await client.post('/api/unity/mode', json={'mode': 'Agent', 'revision': 1})
                self.assertEqual((await client.post('/api/unity/wake/install', json={})).status_code, 409)
        with patch.dict(sys.modules, unity_wake=types.SimpleNamespace(UnityWake=lambda *_: pack)):
            asyncio.run(run())

    def test_standalone_edition_cannot_enable_companion_capture_or_ai(self):
        import asyncio
        import httpx
        from fastapi import FastAPI
        app = FastAPI()
        self.bridge.install_unity_lifecycle(types.SimpleNamespace(app=app, EDITION='vtuber'))
        async def run():
            async with httpx.AsyncClient(transport=httpx.ASGITransport(app=app), base_url='http://localhost') as client:
                for mode in ('Companion', 'Agent'):
                    result = await client.post('/api/unity/mode', json={'mode': mode, 'revision': 1})
                    self.assertEqual(result.status_code, 409)
                self.assertEqual((await client.post('/api/unity/start-services', json={})).status_code, 409)
                self.assertEqual((await client.post('/api/unity/screen', json={'enabled': True})).status_code, 409)
                self.assertEqual((await client.get('/api/unity/screen/snapshot')).status_code, 409)
                for action in ('state', 'install', 'check'):
                    self.assertEqual((await client.post('/api/unity/wake/' + action, json={})).status_code, 409)
        asyncio.run(run())

    def test_texture_picker_accepts_each_imported_format_and_rejects_escape(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            models = root / 'models'
            models.mkdir()
            for name in ('avatar.pmx', 'avatar.vrm', 'avatar.model3.json'):
                target = models / name
                target.write_bytes(b'fixture')
                self.assertEqual(self.bridge.texture_model(root, name), target.resolve())
            (root / 'external.pmx').write_bytes(b'fixture')
            for value in ('../external.pmx', str(models / 'avatar.pmx'), 'missing.vrm', 'settings.json', None, ''):
                with self.assertRaises(ValueError):
                    self.bridge.texture_model(root, value)

    def test_cancelled_visual_picker_returns_without_reading_a_file(self):
        window = types.SimpleNamespace(withdraw=lambda: None, attributes=lambda *args: None, destroy=lambda: None)
        dialog = types.SimpleNamespace(askopenfilename=lambda **kwargs: '')
        tk = types.SimpleNamespace(Tk=lambda: window, filedialog=dialog)
        with patch.dict('sys.modules', {'tkinter': tk, 'tkinter.filedialog': dialog}):
            self.assertEqual(self.bridge.pick_visual_asset(), {'cancelled': True})

    def test_visual_picker_rejects_network_path_before_resolving_it(self):
        window = types.SimpleNamespace(withdraw=lambda: None, attributes=lambda *args: None, destroy=lambda: None)
        dialog = types.SimpleNamespace(askopenfilename=lambda **kwargs: '//server/share/texture.png')
        tk = types.SimpleNamespace(Tk=lambda: window, filedialog=dialog)
        with patch.dict('sys.modules', {'tkinter': tk, 'tkinter.filedialog': dialog}), patch.object(self.bridge, 'Path') as path:
            with self.assertRaisesRegex(ValueError, 'stored on this PC'):
                self.bridge.pick_visual_asset()
            path.assert_not_called()

    def test_texture_picker_accepts_linked_live2d_within_its_library(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder).resolve()
            library = root / 'Live2D'
            library.mkdir()
            model = library / 'avatar.model3.json'
            model.touch()
            (root / 'outside.model3.json').touch()
            (library / 'prop.pmx').touch()
            (root / 'linked-live2d-library.txt').write_text(str(library), encoding='utf-8')
            self.assertEqual(self.bridge.texture_model(root, '@linked-live2d/avatar.model3.json'), model)
            for path in ('../outside.model3.json', 'prop.pmx', 'items/prop.model3.json'):
                with self.assertRaises(ValueError):
                    self.bridge.texture_model(root, '@linked-live2d/' + path)

    def test_chat_attachment_picker_cancellation_and_size_bounds(self):
        window = types.SimpleNamespace(withdraw=lambda: None, attributes=lambda *args: None, destroy=lambda: None)
        dialog = types.SimpleNamespace(askopenfilename=lambda **kwargs: '')
        tk = types.SimpleNamespace(Tk=lambda: window, filedialog=dialog)
        with tempfile.TemporaryDirectory() as folder, patch.dict('sys.modules', {'tkinter': tk, 'tkinter.filedialog': dialog}):
            root = Path(folder)
            self.assertEqual(self.bridge.pmx_tool(root, 'chat-attachment', {}), {'cancelled': True})
            file = root / 'notes.txt'
            dialog.askopenfilename = lambda **kwargs: str(file)
            file.write_text('attachment fixture')
            self.assertEqual(self.bridge.pmx_tool(root, 'chat-attachment', {}), {'path': str(file.resolve())})
            file.write_bytes(b'')
            with self.assertRaises(ValueError): self.bridge.pmx_tool(root, 'chat-attachment', {})
            with file.open('wb') as output: output.truncate(10 * 1024 * 1024 + 1)
            with self.assertRaises(ValueError): self.bridge.pmx_tool(root, 'chat-attachment', {})

    def test_video_picker_rejects_other_file_extensions(self):
        with tempfile.TemporaryDirectory() as folder:
            selected = Path(folder) / 'script.exe'
            selected.write_bytes(b'fixture')
            window = types.SimpleNamespace(withdraw=lambda: None, attributes=lambda *args: None, destroy=lambda: None)
            dialog = types.SimpleNamespace(askopenfilename=lambda **kwargs: str(selected))
            tk = types.SimpleNamespace(Tk=lambda: window, filedialog=dialog)
            with patch.dict('sys.modules', {'tkinter': tk, 'tkinter.filedialog': dialog}):
                with self.assertRaises(ValueError):
                    self.bridge.pick_visual_asset(video=True)

    def test_screen_capture_requires_explicit_opt_in_and_resets_outside_companion(self):
        import asyncio
        import httpx
        from fastapi import FastAPI
        app = FastAPI()
        module = types.SimpleNamespace(app=app)
        self.bridge.install_unity_lifecycle(module)

        async def run():
            async with httpx.AsyncClient(transport=httpx.ASGITransport(app=app), base_url='http://localhost') as client:
                self.assertEqual((await client.get('/api/unity/screen/snapshot')).status_code, 409)
                self.assertEqual((await client.get('/api/unity/game-status')).status_code, 409)
                self.assertEqual((await client.post('/api/unity/screen', json={'enabled': 'true'})).status_code, 400)
                with patch.object(self.bridge, 'capture_desktop', return_value='fixture') as capture:
                    self.assertEqual((await client.post('/api/unity/screen', json={'enabled': True})).status_code, 200)
                    self.assertEqual((await client.get('/api/unity/screen/snapshot')).json(), {'image': 'fixture'})
                    await client.post('/api/unity/screen', json={'enabled': False})
                    self.assertEqual((await client.get('/api/unity/screen/snapshot')).status_code, 409)
                    await client.post('/api/unity/screen', json={'enabled': True})
                    await client.post('/api/unity/mode', json={'mode': 'Agent', 'revision': 1})
                    self.assertEqual((await client.post('/api/unity/screen', json={'enabled': True})).status_code, 409)
                    self.assertEqual((await client.get('/api/unity/screen/snapshot')).status_code, 409)
                    await client.post('/api/unity/mode', json={'mode': 'Companion', 'revision': 2})
                    self.assertEqual((await client.get('/api/unity/screen/snapshot')).status_code, 409)
                    self.assertEqual(capture.call_count, 1)
        asyncio.run(run())

    def test_published_preview_normalizes_frames_without_flattening_animation(self):
        import io
        from PIL import Image
        encoded = io.BytesIO()
        frames = [Image.new('RGBA', (20, 30), color) for color in ('red', 'blue')]
        frames[0].save(encoded, 'WEBP', save_all=True, append_images=frames[1:], duration=100, lossless=True)
        content, count, columns = self.bridge.preview_sheet(encoded.getvalue())
        self.assertEqual((count, columns), (2, 2))
        with Image.open(io.BytesIO(content)) as output:
            self.assertEqual(output.size, (320, 160))
            self.assertEqual(output.getpixel((80, 80)), (255, 0, 0, 255))
            self.assertEqual(output.getpixel((240, 80)), (0, 0, 255, 255))
        with self.assertRaises(ValueError):
            self.bridge.preview_sheet(b'not a preview')

    def test_preview_alias_keeps_existing_account_authorization(self):
        import asyncio
        import httpx
        from fastapi import FastAPI, Request
        from starlette.responses import JSONResponse
        app = FastAPI()
        @app.get('/api/model-library/models/{identifier}/preview')
        async def protected(identifier: str, request: Request):
            return JSONResponse({'error': 'Sign in first.'}, 403)
        self.bridge.install_unity_lifecycle(types.SimpleNamespace(app=app))
        async def run():
            async with httpx.AsyncClient(transport=httpx.ASGITransport(app=app), base_url='http://localhost') as client:
                result = await client.get('/api/unity/library-preview/model1')
                self.assertEqual(result.status_code, 403)
                self.assertEqual(result.json()['error'], 'Sign in first.')
                self.assertEqual((await client.post('/api/unity/game-vram/confirm', json={'adapter': 'fixture'})).status_code, 409)
        asyncio.run(run())

    def test_vram_close_confirmation_rechecks_settings_and_measurements(self):
        import asyncio
        import httpx
        from fastapi import FastAPI
        app = FastAPI()
        settings = {'game_vram_auto_close_enabled': False}
        self.bridge.install_unity_lifecycle(types.SimpleNamespace(app=app, get_settings=lambda: settings))
        game = {'detected': True, 'name': 'fixture.exe', 'gpus': [{'name': 'fixture GPU'}]}
        modules = {
            'game_detection': types.SimpleNamespace(game_session=lambda _: game.copy()),
            'hardware_metrics': types.SimpleNamespace(sample_windows=lambda: {'gpus': game['gpus']}),
            'game_vram_guard': types.SimpleNamespace(critical_adapter=lambda rows, name: rows[0] if rows and name == 'fixture GPU' else None),
        }
        async def run():
            with patch.dict('sys.modules', modules):
                async with httpx.AsyncClient(transport=httpx.ASGITransport(app=app), base_url='http://localhost') as client:
                    await client.post('/api/unity/screen', json={'auto_game': True})
                    self.assertEqual((await client.post('/api/unity/game-vram/confirm', json={'adapter': 'fixture GPU'})).status_code, 409)
                    settings['game_vram_auto_close_enabled'] = True
                    self.assertEqual((await client.post('/api/unity/game-vram/confirm', json={'adapter': 'other GPU'})).status_code, 409)
                    self.assertEqual((await client.post('/api/unity/game-vram/confirm', json={'adapter': 'fixture GPU'})).json(), {'ok': True})
                    game['detected'] = False
                    self.assertEqual((await client.post('/api/unity/game-vram/confirm', json={'adapter': 'fixture GPU'})).status_code, 409)
        asyncio.run(run())

    def test_source_with_backend_entry_point_resolves(self):
        with tempfile.TemporaryDirectory() as folder:
            source = Path(folder)
            (source / 'app.py').touch()
            (source / 'local_api_security.py').touch()
            self.assertEqual(self.bridge.validate_source(folder), source.resolve())

    def test_local_catalog_retains_format_and_relative_path(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            (root / 'models/pmx/Game/Character').mkdir(parents=True)
            (root / 'models/pmx/Game/Character/avatar.pmx').write_bytes(b'PMX ')
            (root / 'models/live2d/Character').mkdir(parents=True)
            (root / 'models/live2d/Character/avatar.model3.json').write_text('{}')
            items = self.bridge.read_catalog(root)
            self.assertEqual({item['format'] for item in items}, {'PMX', 'Live2D'})
            self.assertTrue(all('\\' not in item['path'] for item in items))

    def test_linked_pmx_library_is_additive_and_format_limited(self):
        with tempfile.TemporaryDirectory() as folder:
            parent = Path(folder)
            source = parent / 'Sakura'
            local = source / 'models/pmx/Local'
            external = parent / 'D drive library'
            local.mkdir(parents=True)
            (external / 'PGR/Avatar').mkdir(parents=True)
            (local / 'local.pmx').touch()
            (external / 'PGR/Avatar/model.PMX').touch()
            (external / 'ignore.vrm').touch()
            for folder_name, file_name in (('Stages', 'Stage.pmx'), ('Tools & Props', 'Prop.pmx'), ('PGR/Avatar/FX', 'Parallax Joints.pmx')):
                path = external / folder_name / file_name
                path.parent.mkdir(parents=True)
                path.touch()
            (local.parent / 'Tools & Props').mkdir()
            (local.parent / 'Tools & Props' / 'Prop.pmx').touch()
            config = source / 'linked-pmx-library.txt'
            config.write_text(str(external), encoding='utf-8')
            self.assertEqual({item['path'] for item in self.bridge.read_catalog(source)},
                             {'pmx/Local/local.pmx', '@linked-pmx/PGR/Avatar/model.PMX'})
            self.assertEqual(self.bridge.texture_model(source, '@linked-pmx/PGR/Avatar/model.PMX'),
                             external / 'PGR/Avatar/model.PMX')
            for value in ('@linked-pmx/../escape.pmx', '@linked-pmx/ignore.vrm'):
                with self.assertRaises(ValueError):
                    self.bridge.texture_model(source, value)
            config.write_text(str(parent / 'disconnected'), encoding='utf-8')
            self.assertEqual([item['path'] for item in self.bridge.read_catalog(source)], ['pmx/Local/local.pmx'])

    def test_linked_live2d_character_discovery_retains_unicode_package_paths(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            source = root / 'Sakura'
            local = source / 'models/live2d/Local/local.model3.json'
            linked = root / 'Live2D library'
            for path in (local, linked / '魔女' / '魔女.MODEL3.JSON', linked / 'items/eye/eye.model3.json',
                         linked / 'bear/polar/Avatar.model3.json', linked / 'ignore.vrm'):
                path.parent.mkdir(parents=True, exist_ok=True)
                path.touch()
            config = source / 'linked-live2d-library.txt'
            config.write_text(str(linked), encoding='utf-8')
            items = self.bridge.read_catalog(source)
            self.assertEqual({item['path'] for item in items}, {'live2d/Local/local.model3.json',
                             '@linked-live2d/魔女/魔女.MODEL3.JSON', '@linked-live2d/bear/polar/Avatar.model3.json'})
            self.assertTrue(all(item['format'] == 'Live2D' for item in items))
            config.write_text(str(root / 'disconnected'), encoding='utf-8')
            self.assertEqual([item['path'] for item in self.bridge.read_catalog(source)], ['live2d/Local/local.model3.json'])

    def test_catalog_preview_is_a_copy_and_never_replaces_full_result(self):
        with tempfile.TemporaryDirectory() as folder:
            source = Path(folder)
            models = source / "models"
            models.mkdir()
            for i in range(33):
                (models / f"Model{i}.vrm").touch()
            pages = []
            result = self.bridge.read_catalog(source, on_preview=pages.append)
            self.assertEqual(pages, [result[:16]])
            self.assertEqual(len(result), 33)
            self.assertEqual(result, self.bridge.read_catalog(source))

    def test_catalog_progress_keeps_stdout_as_one_json_result(self):
        import json
        from contextlib import redirect_stderr, redirect_stdout
        from io import StringIO
        with tempfile.TemporaryDirectory() as folder:
            source = Path(folder)
            (source / 'app.py').touch()
            (source / 'local_api_security.py').touch()
            (source / 'models' / 'avatars').mkdir(parents=True)
            (source / 'models' / 'avatars' / 'avatar.pmx').touch()
            output, progress = StringIO(), StringIO()
            with patch('sys.argv', ['backend_bridge.py', '--source', folder, '--catalog-progress']), \
                 patch.object(self.bridge.time, 'monotonic', side_effect=[0.0, 0.5, 1.5]), \
                 redirect_stdout(output), redirect_stderr(progress):
                self.assertEqual(self.bridge.main(), 0)
            self.assertEqual(json.loads(output.getvalue())['items'][0]['path'], 'avatars/avatar.pmx')
            self.assertEqual(progress.getvalue().splitlines(), ['CATALOG_PROGRESS'] * 2)

    def test_linked_pmx_scan_skips_windows_junctions_before_descending(self):
        import os
        if os.name != 'nt':
            self.skipTest('Windows directory junctions')
        import _winapi
        with tempfile.TemporaryDirectory() as folder:
            parent = Path(folder)
            source = parent / 'source'
            linked = parent / 'linked'
            elsewhere = parent / 'elsewhere'
            source.mkdir()
            linked.mkdir()
            elsewhere.mkdir()
            (linked / 'avatar.pmx').touch()
            (elsewhere / 'outside.pmx').touch()
            junction = linked / 'junction'
            _winapi.CreateJunction(str(elsewhere), str(junction))
            (source / 'linked-pmx-library.txt').write_text(str(linked), encoding='utf-8')
            scandir = os.scandir

            def guarded_scan(path):
                self.assertNotEqual(Path(path), junction)
                return scandir(path)

            with patch.object(os, 'scandir', side_effect=guarded_scan):
                paths = [entry['path'] for entry in self.bridge.read_catalog(source)]
            self.assertEqual(paths, ['@linked-pmx/avatar.pmx'])

    def test_services_are_lazy_and_started_once(self):
        import asyncio
        import httpx
        from fastapi import FastAPI
        calls = []

        @asynccontextmanager
        async def service_lifetime(app):
            calls.append('start')
            yield
            calls.append('stop')

        module = types.SimpleNamespace(app=FastAPI(), lifespan=service_lifetime)
        module.app.router.lifespan_context = service_lifetime
        self.bridge.install_unity_lifecycle(module)
        self.assertEqual(calls, [])

        async def run():
            async with module.app.router.lifespan_context(module.app):
                async with httpx.AsyncClient(transport=httpx.ASGITransport(app=module.app), base_url='http://localhost') as client:
                    for _ in range(2):
                        response = await client.post('/api/unity/start-services')
                        self.assertEqual(response.status_code, 200)
                    self.assertEqual(calls, ['start'])
            self.assertEqual(calls, ['start', 'stop'])

        asyncio.run(run())

    def test_cold_vtuber_shutdown_stops_started_output_without_starting_ai(self):
        import asyncio
        from fastapi import FastAPI
        calls = []
        app = FastAPI()
        @asynccontextmanager
        async def ai_lifetime(app):
            self.fail('Cold output shutdown must not start AI')
            yield
        app.router.lifespan_context = ai_lifetime
        self.bridge.install_unity_lifecycle(types.SimpleNamespace(app=app))
        async def run():
            with patch.dict('sys.modules', {'spout_output': types.SimpleNamespace(output=types.SimpleNamespace(stop=lambda: calls.append('stop'))) }):
                async with app.router.lifespan_context(app):
                    self.assertEqual(calls, [])
                self.assertEqual(calls, ['stop'])
        asyncio.run(run())

    def test_lazy_start_keeps_included_router_lifespans(self):
        import asyncio
        import httpx
        from fastapi import APIRouter, FastAPI
        calls = []

        @asynccontextmanager
        async def app_lifetime(app):
            calls.append('app start')
            yield
            calls.append('app stop')

        @asynccontextmanager
        async def router_lifetime(app):
            calls.append('router start')
            yield
            calls.append('router stop')

        app = FastAPI(lifespan=app_lifetime)
        app.include_router(APIRouter(lifespan=router_lifetime))
        self.bridge.install_unity_lifecycle(types.SimpleNamespace(app=app, lifespan=app_lifetime))

        async def run():
            async with app.router.lifespan_context(app):
                self.assertEqual(calls, [])
                async with httpx.AsyncClient(transport=httpx.ASGITransport(app=app), base_url='http://localhost') as client:
                    self.assertEqual((await client.post('/api/unity/start-services')).status_code, 200)
                    self.assertEqual(calls, ['app start', 'router start'])
            self.assertEqual(calls, ['app start', 'router start', 'router stop', 'app stop'])
        asyncio.run(run())

    def test_package_files_retain_hierarchy_and_reject_links(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            (root / 'textures').mkdir()
            (root / 'model.pmx').write_bytes(b'PMX ')
            (root / 'textures/body.png').write_bytes(b'image')
            records = list(self.bridge.package_files(root, 100, 10))
            self.assertEqual({name for name, _ in records}, {'model.pmx', 'textures/body.png'})
            self.assertEqual(list(self.bridge.package_files(root / 'model.pmx', 100, 10)), [('model.pmx', b'PMX ')])

    def test_package_picker_rejects_linked_selection_before_traversal(self):
        import stat
        from unittest.mock import patch

        with tempfile.TemporaryDirectory() as folder:
            selection = Path(folder)
            with patch.object(type(selection), 'lstat', return_value=types.SimpleNamespace(st_mode=stat.S_IFLNK)), \
                 patch.object(type(selection), 'rglob', side_effect=AssertionError('Traversed linked selection')):
                with self.assertRaisesRegex(ValueError, 'symbolic links or junctions'):
                    list(self.bridge.package_files(selection, 100, 10))

    def test_package_picker_rejects_reparse_directories_without_is_junction(self):
        import stat

        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            subfolder = root / 'textures'
            subfolder.mkdir()
            original_lstat = type(root).lstat

            def lstat(path):
                result = original_lstat(path)
                if path == subfolder:
                    return types.SimpleNamespace(st_mode=result.st_mode, st_file_attributes=stat.FILE_ATTRIBUTE_REPARSE_POINT)
                return result

            with patch.object(type(root), 'is_junction', return_value=False, create=True), \
                 patch.object(type(root), 'lstat', lstat):
                with self.assertRaisesRegex(ValueError, 'symbolic links or junctions'):
                    list(self.bridge.package_files(root, 100, 10))

    def test_mode_switching_does_not_start_ai_in_vtuber(self):
        import asyncio
        import httpx
        from fastapi import FastAPI
        calls = []
        app = FastAPI()
        @asynccontextmanager
        async def lifetime(app):
            calls.append('start')
            yield
            calls.append('stop')
        async def set_mode(payload):
            calls.append(('tracking', payload['enabled']))
            app.state.tracking_only = payload['enabled']
            return {'ok': True}
        module = types.SimpleNamespace(app=app, lifespan=lifetime, set_tracking_mode=set_mode)
        app.router.lifespan_context = lifetime
        self.bridge.install_unity_lifecycle(module)
        async def run():
            async with app.router.lifespan_context(app):
                async with httpx.AsyncClient(transport=httpx.ASGITransport(app=app), base_url='http://localhost') as client:
                    self.assertEqual((await client.post('/api/unity/mode', json={'mode': 'VTuber', 'revision': 2})).status_code, 200)
                    self.assertTrue(app.state.tracking_only)
                    self.assertEqual((await client.post('/api/unity/start-services')).status_code, 409)
                    self.assertEqual(calls, [])
                    await client.post('/api/unity/mode', json={'mode': 'Companion', 'revision': 3})
                    await client.post('/api/unity/start-services')
                    await client.post('/api/unity/mode', json={'mode': 'VTuber', 'revision': 4})
                    await client.post('/api/unity/mode', json={'mode': 'Agent', 'revision': 5})
                    await client.post('/api/unity/mode', json={'mode': 'VTuber', 'revision': 1})
                    status = (await client.get('/api/unity/status')).json()
                    self.assertEqual(status['mode'], 'Agent')
                    self.assertFalse(app.state.tracking_only)
                    self.assertEqual(calls, ['start', ('tracking', True), ('tracking', False)])
                    self.assertEqual((await client.post('/api/unity/mode', json={'mode': 'invalid', 'revision': 6})).status_code, 400)
        asyncio.run(run())

    def test_package_size_and_count_are_bounded(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            (root / 'model.pmx').write_bytes(b'PMX ')
            (root / 'image.png').write_bytes(b'image')
            with self.assertRaises(ValueError):
                list(self.bridge.package_files(root, 3, 10))
            with self.assertRaises(ValueError):
                list(self.bridge.package_files(root, 100, 1))

    def test_pmx_tool_validates_model_before_opening_editor(self):
        with tempfile.TemporaryDirectory() as folder:
            source = Path(folder)
            (source / 'settings.json').write_text('{"pmx_editor_path":"installed-editor"}')
            checked = []
            opened = []
            def model_file(model):
                checked.append(model)
                if model != 'pmx/example.pmx':
                    raise ValueError('Outside model root')
            def open_model(model, executable):
                opened.append((model, executable))
                return {'opened': True, 'model': model}
            module = types.SimpleNamespace(model_file=model_file, open_model=open_model)
            with patch.dict('sys.modules', {'pmx_editor': module}):
                with self.assertRaises(ValueError):
                    self.bridge.pmx_tool(source, 'editor', {'model': '../outside.pmx'})
                self.assertEqual(opened, [])
                result = self.bridge.pmx_tool(source, 'editor', {'model': 'pmx/example.pmx'})
            self.assertTrue(result['opened'])
            self.assertEqual(opened, [('pmx/example.pmx', 'installed-editor')])

    def test_pmx_tools_reject_unknown_action(self):
        with tempfile.TemporaryDirectory() as folder:
            source = Path(folder)
            (source / 'settings.json').write_text('{}')
            module = types.SimpleNamespace(model_file=lambda model: None, open_model=lambda *args: self.fail('Should not launch'))
            with patch.dict('sys.modules', {'pmx_editor': module}):
                with self.assertRaisesRegex(ValueError, 'Unsupported PMX tool'):
                    self.bridge.pmx_tool(source, 'shell', {'model': 'pmx/example.pmx'})

    def test_pmx_launchers_accept_only_models_inside_the_linked_library(self):
        with tempfile.TemporaryDirectory() as folder:
            parent = Path(folder)
            source = parent / 'source'
            library = parent / 'D drive library'
            source.mkdir()
            (library / 'PGR').mkdir(parents=True)
            (library / 'PGR/avatar.pmx').touch()
            (library / 'PGR/avatar.vrm').touch()
            (parent / 'outside.pmx').touch()
            (source / 'linked-pmx-library.txt').write_text(str(library), encoding='utf-8')
            (source / 'settings.json').write_text('{"pmx_editor_path":"editor", "mmd_path":"mmd"}')
            launches = []

            def open_editor(model, executable, *, model_root):
                launches.append((executable, model, model_root))
                return {'opened': True}

            modules = {
                'pmx_editor': types.SimpleNamespace(open_model=open_editor, model_file=lambda _: self.fail('Used installed model root')),
                'mmd_launcher': types.SimpleNamespace(open_mmd=lambda executable, model, *, model_root: open_editor(model, executable, model_root=model_root)),
            }
            with patch.dict('sys.modules', modules):
                for tool in ('editor', 'mmd'):
                    self.assertTrue(self.bridge.pmx_tool(source, tool, {'model': '@linked-pmx/PGR/avatar.pmx'})['opened'])
                    for invalid in ('../outside.pmx', 'PGR/avatar.vrm', 'PGR/missing.pmx', str(parent / 'outside.pmx')):
                        with self.assertRaises(ValueError):
                            self.bridge.pmx_tool(source, tool, {'model': '@linked-pmx/' + invalid})
            self.assertEqual(launches, [(tool, 'PGR/avatar.pmx', library.resolve()) for tool in ('editor', 'mmd')])

    def test_pmx_launcher_input_decodes_utf8_independent_of_console_encoding(self):
        import io
        import json
        from contextlib import redirect_stdout

        payload = {'model': '@linked-pmx/PGR/艾莲.pmx'}
        line = (json.dumps(payload, ensure_ascii=False) + '\n').encode('utf-8')
        with io.TextIOWrapper(io.BytesIO(line), encoding='cp1252') as console:
            with patch('sys.stdin', console), patch('sys.argv', ['bridge', '--source', '.', '--pmx-tool', 'mmd']), \
                    patch.object(self.bridge, 'validate_source', return_value=Path('.')), \
                    patch.object(self.bridge, 'pmx_tool', return_value={'opened': True}) as launch, redirect_stdout(io.StringIO()):
                self.assertEqual(self.bridge.main(), 0)
        launch.assert_called_once_with(Path('.'), 'mmd', payload)


if __name__ == '__main__':
    unittest.main()
