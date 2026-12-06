from pathlib import Path
import unittest


ROOT = Path(__file__).resolve().parents[1] / "Assets"


class UiRefreshTests(unittest.TestCase):
    def test_desktop_and_mobile_load_the_shared_skin(self):
        runtime = ROOT / "Sakura" / "Runtime"
        for name in ("SakuraStudio.cs", "SakuraMobile.cs"):
            with self.subTest(name=name):
                self.assertIn('"Sakura/SakugaStudio"', (runtime / name).read_text(encoding="utf-8-sig"))

    def test_compact_navigation_retains_icon_targets(self):
        styles = ROOT / "Resources" / "Sakura" / "SakugaStudio.uss"
        self.assertTrue(styles.is_file())
        self.assertRegex(styles.read_text(encoding="utf-8"), r"\.compact[^{}]*\.dock-label\s*\{\s*display:\s*none")
