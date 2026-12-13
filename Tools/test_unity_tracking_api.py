import io
import unittest
from pathlib import Path

from unity_tracking_api import TrackingProcess


class TrackingChecks(unittest.TestCase):
    def test_packaged_bridge_uses_tracking_module_beside_tools(self):
        import subprocess
        import sys
        import tempfile
        with tempfile.TemporaryDirectory() as directory:
            source = Path(directory)
            (source / 'unity_tracking_api.py').write_text("raise RuntimeError('shadowed worker')")
            # Stop before the server starts. The bridge must already have loaded
            # the module that resolves MediaPipe relative to Tools.
            (source / 'product.py').write_text(
                "import sys, pathlib\n"
                "worker = pathlib.Path(sys.modules['unity_tracking_api'].__file__)\n"
                "assert worker.parent == pathlib.Path(sys.argv[1])\n"
                "raise SystemExit(0)\n")
            subprocess.run([sys.executable, '-I', '-c',
                            "import sys; sys.path.insert(0, sys.argv[1]); import backend_bridge; backend_bridge.serve(sys.argv[2], 'vtuber')",
                            str(Path(__file__).resolve().parent), str(source)], check=True, timeout=10)

    def test_frame_bounds(self):
        tracker = TrackingProcess(Path('.'))
        for data, width, height in [(b'', 640, 480), (b'x' * (4 * 1024 * 1024 + 1), 640, 480), (b'jpeg', 0, 480), (b'jpeg', 640, 1081)]:
            with self.assertRaises(ValueError):
                tracker.frame(data, width, height, False, False)

    def test_stopped_frame_rejected(self):
        tracker = TrackingProcess(Path('.'))
        with self.assertRaises(RuntimeError):
            tracker.frame(b'jpeg', 640, 480, False, False)

    def test_stop_is_idempotent(self):
        tracker = TrackingProcess(Path('.'))
        tracker.stop()
        tracker.stop()
        self.assertIsNone(tracker.process)

    def test_python_override_and_bundled_path_resolution(self):
        from unittest.mock import patch
        import unity_tracking_api
        with patch.object(unity_tracking_api.os.environ, 'get', return_value='C:/custom/python.exe'):
            self.assertEqual(unity_tracking_api.resolve_python(), Path('C:/custom/python.exe'))
        self.assertEqual(unity_tracking_api.resolve_python('D:/other/python.exe'), Path('D:/other/python.exe'))
        with patch.object(unity_tracking_api.os.environ, 'get', return_value=None), patch.object(Path, 'is_file', return_value=False):
            self.assertTrue(unity_tracking_api.resolve_python().as_posix().endswith('SakuraTracking-venv/Scripts/python.exe'))


if __name__ == '__main__':
    unittest.main()
