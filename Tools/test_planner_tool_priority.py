import importlib.util
from pathlib import Path
import sys
from threading import RLock
import unittest


BACKEND = Path(__file__).resolve().parents[2] / "Sakura" / "planner_tool_catalog.py"


@unittest.skipUnless(BACKEND.is_file(), "Sakura desktop backend unavailable")
class PlannerToolPriorityTests(unittest.TestCase):
    def test_clipboard_read_requires_approval_in_every_access_mode(self):
        sys.path.insert(0, str(BACKEND.parent))
        self.addCleanup(sys.path.remove, str(BACKEND.parent))
        from agent_runtime import AgentRuntime
        runtime = AgentRuntime.__new__(AgentRuntime)
        runtime.lock = RLock()
        runtime.runs = {}
        for mode in ('ask', 'balanced', 'full'):
            with self.subTest(mode=mode):
                runtime.approval_mode = mode
                self.assertFalse(runtime._auto_allowed({'tool': 'clipboard.read'}))
                self.assertTrue(runtime._auto_allowed({'tool': 'files.list'}))

    def test_exact_tool_name_survives_a_small_catalog_budget(self):
        spec = importlib.util.spec_from_file_location("planner_catalog", BACKEND)
        planner = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(planner)
        available = [
            {"name": "mcp:demo:read", "description": "Read a text file and return exact contents"},
            {"name": "files.read", "description": "Read a file"},
        ]
        result = planner.planner_tools(available, "Use files.read to read the text file and return its exact contents", max_tools=1)
        self.assertEqual([tool["name"] for tool in result], ["files.read"])
