import json
import os
from pathlib import Path
import sys
import unittest
from unittest.mock import Mock

backend = Path(os.environ.get("SAKURA_EDITOR_SOURCE") or Path(__file__).resolve().parents[2] / "Sakura")
sys.path.insert(0, str(backend))

from companion_dialogue import group_turn


class GroupChatTests(unittest.TestCase):
    def test_turn_keeps_cast_order_and_canonical_names(self):
        model = Mock(assistant_name="Sakura", reply_language="English", personas=None)
        model._request_raw.return_value = json.dumps({"replies": [
            {"id": "nagi", "name": "Impostor", "text": "Let's take a step back."},
            {"id": "sakura", "text": "We can figure it out together."},
        ]})
        output = group_turn(model, ["sakura", "nagi"], "What do you think?", [])
        self.assertEqual([row["name"] for row in output], ["Sakura", "Nagi"])
        self.assertEqual(output[1]["text"], "Let's take a step back.")
        model._request_raw.assert_called_once()

    def test_duplicate_cast_is_rejected_before_request(self):
        model = Mock(assistant_name="Sakura", reply_language="English", personas=None)
        with self.assertRaisesRegex(ValueError, "different"):
            group_turn(model, ["sakura", "sakura"], "Hi", [])
        model._request_raw.assert_not_called()

    def test_removes_unavailable_cast_from_old_context(self):
        model = Mock(assistant_name="Sakura", reply_language="English", personas=None)
        model._request_raw.return_value = json.dumps({"replies": [
            {"id": "sakura", "text": "I remember."},
            {"id": "nagi", "text": "Can you expand on that?"},
        ]})
        group_turn(model, ["sakura", "nagi"], "Continue.", [
            {"id": "removed-role", "text": "Secret from another scene."},
            {"id": "user", "text": "We discussed lunch."},
        ])
        prompt = model._request_raw.call_args.args[0]
        self.assertIn("We discussed lunch.", prompt[1]["content"])
        self.assertNotIn("Secret from another scene.", prompt[1]["content"])

    def test_imported_character_can_join_without_becoming_active(self):
        import tempfile
        from personas import Personas

        with tempfile.TemporaryDirectory() as temporary:
            path = Path(temporary)
            cards = Personas(path, path / "personas.json")
            added = cards.add({"name": "Riku", "personality": "aspires to be a baker"})
            model = Mock(assistant_name="Sakura", reply_language="English", personas=cards)
            model._request_raw.return_value = json.dumps({"replies": [
                {"id": "sakura", "text": "Let's bake!"},
                {"id": added["id"], "text": "I will bring a recipe."},
            ]})
            replies = group_turn(model, ["sakura", added["id"]], "Any ideas?", [])
            self.assertEqual(replies[1]["name"], "Riku")
            self.assertIn("aspires to be a baker", model._request_raw.call_args.args[0][1]["content"])
            self.assertEqual(cards.status()["active"], "sakura")

    def test_missing_reply_is_reported_without_fabricating_dialogue(self):
        model = Mock(assistant_name="Sakura", reply_language="English", personas=None)
        model._request_raw.return_value = '{"replies":[{"id":"sakura","text":"Hi"}]}'
        with self.assertRaisesRegex(ValueError, "complete group reply"):
            group_turn(model, ["sakura", "nagi"], "Hi", [])
