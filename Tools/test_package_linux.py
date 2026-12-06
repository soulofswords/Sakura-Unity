from pathlib import Path
import tarfile
import tempfile
import unittest

from package_linux import package


class LinuxPackageTests(unittest.TestCase):
    def test_launcher_package_preserves_modes_and_excludes_debug_files(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            player = root / 'Sakura Companion'
            player.mkdir()
            files = {
                'Sakura Companion.x86_64': b'\x7fELF',
                'UnityPlayer.so': b'\x7fELF',
                'Tools/backend_bridge.py': b'# bridge',
                'Sakura Companion_Data/Plugins/libmmd_runtime_ffi.so': b'\x7fELF',
                'Sakura Companion_Data/Plugins/libLive2DCubismCore.so': b'\x7fELF',
                'Sakura Companion_BurstDebugInformation_DoNotShip/debug.txt': b'debug',
            }
            for name, content in files.items():
                path = player / name
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(content)
            archive = root / 'launcher.tar.gz'
            package(player, archive)
            with tarfile.open(archive) as result:
                base = 'Sakura Companion/'
                self.assertEqual(result.getmember(base + 'Sakura Companion.x86_64').mode, 0o755)
                self.assertEqual(result.getmember(base + 'Tools/backend_bridge.py').mode, 0o644)
                self.assertNotIn(base + 'Sakura Companion_BurstDebugInformation_DoNotShip/debug.txt', result.getnames())
            (player / 'Sakura Companion_Data/Plugins/libmmd_runtime_ffi.so').unlink()
            with self.assertRaises(FileNotFoundError):
                package(player, root / 'broken.tar.gz')


if __name__ == '__main__':
    unittest.main()
