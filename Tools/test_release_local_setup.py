import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import MagicMock, Mock, patch

from unity_tracking_api import TrackingProcess


class LocalSetupChecks(unittest.TestCase):
    def test_kokoro_startup_only_applies_to_voices_that_use_it(self):
        source = Path(__file__).resolve().parents[2] / 'Sakura'
        if not (source / 'voice_catalog.py').is_file():
            self.skipTest('Sakura backend source is staged separately')
        sys.path.insert(0, str(source))
        self.addCleanup(sys.path.remove, str(source))
        from voice_catalog import uses_kokoro
        for voice, expected in [('kokoro_af_heart', True), ('rvc_sample', True),
                                ('system_sample', False), ('gpt_sovits_en', False),
                                ('removed_legacy_voice', True)]:
            with self.subTest(voice=voice):
                self.assertEqual(uses_kokoro(voice), expected)

    def test_local_warmup_starts_default_ollama_before_preloading(self):
        from threading import RLock
        source = Path(__file__).resolve().parents[2] / 'Sakura'
        if not (source / 'llm.py').is_file():
            self.skipTest('Sakura backend source is staged separately')
        sys.path.insert(0, str(source))
        self.addCleanup(sys.path.remove, str(source))
        import llm

        model = llm.LLM.__new__(llm.LLM)
        model._provider_lock = RLock()
        model.provider = 'ollama'
        model.base_url = llm.OLLAMA_BASE_URL
        model.model = 'qwen3-vl:4b-instruct'
        model.context_length = 4096
        calls = Mock()
        calls.start.return_value = True
        calls.post.return_value.status_code = 200
        with (patch('ollama_runtime.ensure_default_server', calls.start),
              patch.object(llm.requests, 'post', calls.post)):
            model.warmup()
        self.assertEqual([item[0] for item in calls.mock_calls[:2]], ['start', 'post'])
        # Prime inference with a single disposable token, never chat history.
        calls.post.assert_called_once()
        payload = calls.post.call_args.kwargs['json']
        self.assertEqual(payload['prompt'], 'Hi')
        self.assertIs(payload['raw'], True)
        self.assertEqual(payload['options'], {'num_ctx': 4096, 'num_predict': 1})
        self.assertNotIn('messages', payload)
        self.assertNotIn('context', payload)

    def test_private_ollama_survives_slow_gpu_discovery(self):
        source = Path(__file__).resolve().parents[2] / 'Sakura'
        if not (source / 'ollama_runtime.py').is_file():
            self.skipTest('Sakura backend source is staged separately')
        sys.path.insert(0, str(source))
        self.addCleanup(sys.path.remove, str(source))
        import ollama_runtime as runtime
        elapsed = 0.0

        def sleep(seconds):
            nonlocal elapsed
            elapsed += seconds

        worker = Mock()
        worker.poll.return_value = None
        listener = MagicMock()
        with (patch.object(runtime, 'validate_folder', return_value='custom-model-store'),
              patch.object(runtime, '_bundled_executable', return_value='ollama'),
              patch.object(runtime, '_worker', None), patch.object(runtime, '_job', None),
              patch.object(runtime, '_folder', None), patch.object(runtime, '_url', None),
              patch.object(runtime.socket, 'socket', return_value=listener),
              patch.object(runtime, 'gpu_env', return_value={}),
              patch.object(runtime, '_spawn_serve', return_value=(Mock(), worker)) as spawn,
              patch.object(runtime, '_ollama_alive', side_effect=lambda *a, **kw: elapsed >= 25),
              patch.object(runtime.time, 'monotonic', side_effect=lambda: elapsed),
              patch.object(runtime.time, 'sleep', side_effect=sleep)):
            self.assertEqual(runtime.server_for_folder('custom-model-store'), 'http://127.0.0.1:11435')
            spawn.assert_called_once()
        self.assertLess(elapsed, 26)

    def test_download_bootstraps_before_sending_pull(self):
        source = Path(__file__).resolve().parents[2] / 'Sakura'
        if not (source / 'local_model_manager.py').is_file():
            self.skipTest('Sakura backend source is staged separately')
        sys.path.insert(0, str(source))
        self.addCleanup(sys.path.remove, str(source))
        import local_model_manager as models
        from requests.exceptions import ConnectionError
        manager = models.ModelManager()
        class PullResponse:
            def __enter__(self): return self
            def __exit__(self, *args): pass
            def raise_for_status(self): pass
            def iter_lines(self): return [b'{"status":"success"}']
            def json(self): return {'capabilities': ['vision']}
        ready = False
        def start(*args, **kwargs):
            nonlocal ready
            ready = True
            return True
        def post(*args, **kwargs):
            if not ready:
                raise ConnectionError('Connection refused')
            return PullResponse()
        with patch('ollama_runtime.ensure_default_server', side_effect=start), patch.object(models.requests, 'post', side_effect=post), patch.object(models.threading, 'Thread') as thread:
            thread.side_effect = lambda **kw: type('Worker', (), {'start': staticmethod(lambda: kw['target'](*kw['args']))})()
            job = manager.download('qwen3-vl:2b-instruct', '')
        self.assertTrue(job['vision'], job)
        self.assertEqual(job['percent'], 100)

    def test_missing_runtime_is_installed_before_retrying_default_server(self):
        source = Path(__file__).resolve().parents[2] / 'Sakura'
        if not (source / 'local_model_manager.py').is_file():
            self.skipTest('Sakura backend source is staged separately')
        sys.path.insert(0, str(source))
        self.addCleanup(sys.path.remove, str(source))
        import local_model_manager as models
        from unittest.mock import Mock
        calls = Mock()
        calls.start.side_effect = [False, True]
        with tempfile.TemporaryDirectory() as directory:
            base = Path(directory)
            with (patch.object(models.ollama_runtime, 'BASE_DIR', base),
                  patch.object(models.ollama_runtime, '_bundled_executable', return_value=None),
                  patch.object(models.ollama_runtime, 'ensure_default_server', calls.start),
                  patch.object(models, 'ensure_runtime', calls.install)):
                self.assertEqual(models.ModelManager()._download_server(''), models.ollama_runtime.OLLAMA_BASE_URL)
            self.assertTrue((base / 'llm-models/blobs').is_dir())
            self.assertTrue((base / 'llm-models/manifests').is_dir())
        self.assertEqual([entry[0] for entry in calls.mock_calls], ['start', 'install', 'start'])
        calls.start.assert_called_with(timeout=90, retry=True)

    def test_tracking_uses_packaged_python_instead_of_copied_venv(self):
        with tempfile.TemporaryDirectory() as directory:
            tools = Path(directory)
            site = tools / 'SakuraTracking-venv' / 'Lib' / 'site-packages'
            (site / 'mediapipe').mkdir(parents=True)
            stale_venv = tools / 'SakuraTracking-venv' / 'Scripts' / 'python.exe'
            stale_venv.parent.mkdir()
            stale_venv.touch()
            with patch('unity_tracking_api.__file__', str(tools / 'unity_tracking_api.py')), patch('unity_tracking_api.os.environ.get', return_value=None):
                tracker = TrackingProcess(tools)
            self.assertEqual(tracker.python, Path(sys.executable))
            self.assertEqual(tracker.packages, site)


