import tempfile
import os
import struct
import asyncio
import sys
import threading
import types
import unittest
from pathlib import Path
from unittest.mock import patch

import httpx
from fastapi import FastAPI
from backend_bridge import install_unity_lifecycle

from unity_meetings import Meetings


class MeetingTests(unittest.TestCase):
    def test_meeting_requires_desktop_and_an_explicit_source(self):
        app = FastAPI()
        install_unity_lifecycle(types.SimpleNamespace(app=app))
        access = types.SimpleNamespace(desktop_access_allowed=lambda req: req.headers.get('x-test') == 'owner')
        async def check():
            async with httpx.AsyncClient(transport=httpx.ASGITransport(app=app), base_url='http://localhost') as client:
                path = '/api/unity/meetings'
                payload = {'action': 'start', 'system': False, 'microphone': False}
                self.assertEqual(403, (await client.get(path)).status_code)
                self.assertEqual(403, (await client.post(path, json=payload)).status_code)
                response = await client.post(path, headers={'x-test': 'owner'}, json=payload)
                self.assertEqual(400, response.status_code)
        with patch.dict(sys.modules, {'local_api_security': access}):
            asyncio.run(check())

    @unittest.skipUnless(os.environ.get('SAKURA_KNOWLEDGE_TEST_BACKEND'), 'Requires the local audio backend')
    def test_stopping_preserves_the_captured_part_for_meeting_notes(self):
        from contextlib import nullcontext
        stop = threading.Event()
        samples = struct.pack('<' + 'f' * 1600, *([.25] * 1600))
        def read(*args, **kwargs):
            stop.set()
            return samples
        device = {'defaultSampleRate': 16000, 'maxInputChannels': 1, 'index': 0}
        manager = types.SimpleNamespace(get_default_wasapi_loopback=lambda: device,
                                        open=lambda **kwargs: nullcontext(types.SimpleNamespace(read=read)))
        pa = types.SimpleNamespace(PyAudio=lambda: nullcontext(manager), paFloat32=1)
        sys.path.insert(0, os.environ['SAKURA_KNOWLEDGE_TEST_BACKEND'])
        try:
            from screen_audio import capture
            with patch.dict(sys.modules, pyaudiowpatch=pa):
                with patch.object(sys, 'platform', 'win32'):
                    self.assertEqual(1600, len(capture('default-output', stop, lambda: False, keep_partial=True)))
                    stop.clear()
                    self.assertEqual(0, len(capture('default-output', stop, lambda: False)))
        finally:
            sys.path.pop(0)

    def test_recording_checkpoints_labels_and_searches(self):
        with tempfile.TemporaryDirectory() as root:
            spoken = threading.Event()
            continuing = threading.Event()

            def capture(source, stop, _paused):
                if not spoken.is_set():
                    spoken.set()
                    return [.5] * 40
                stop.wait(1)
                return []

            def transcribe(_samples):
                continuing.set()
                return 'Action item: send the report.'

            notes = Meetings(root, capture, transcribe)
            notes.start([('default-output', 'Computer audio')])
            self.assertTrue(continuing.wait(4))
            self.assertEqual('recording', notes.status()['state'])
            with self.assertRaises(ValueError):
                notes.start([('default-output', 'Computer audio')])
            notes.stop()
            notes.thread.join(5)
            self.assertEqual('idle', notes.status()['state'])
            name, = notes.library('REPORT')
            self.assertIn('Computer audio: Action item: send the report.', Path(root, name).read_text(encoding='utf-8'))
            self.assertEqual(1, len(notes.read(name)['action_candidates']))
            with self.assertRaises(ValueError):
                notes.read('../private.md')
