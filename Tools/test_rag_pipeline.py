"""Exercise local example matching without downloading a model."""
import json
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

class RetrievalTests(unittest.TestCase):
    def test_style_examples_are_scoped(self):
        import rag_pipeline as rag
        with tempfile.TemporaryDirectory() as folder:
            dataset = Path(folder) / 'rows.jsonl'
            rows = []
            query = 'Today I had a really difficult day at work'
            for mode, spice, example in [('friend','bold','excluded'),('teacher','mild','step'),('friend','mild','support')]:
                rows.append(dict(mode=mode, language='English', spice=spice, teacher=example,
                                 messages=[dict(role='user',content=query)]))
            dataset.write_text(''.join(json.dumps(row)+'\n' for row in rows), encoding='utf8')
            with patch.object(rag, 'DATA_PATH', dataset):
                lookup = rag._lexical_examples()
        self.assertEqual(lookup(query, 'friend', 'English'), 'support')
        self.assertEqual(lookup(query, 'teacher', 'English'), 'step')
        self.assertFalse(lookup(query, 'friend', 'Hindi'))
        self.assertFalse(lookup('Please show a list of planets', 'friend', 'English'))

    def test_paraphrases_with_and_without_research_corpus(self):
        import rag_pipeline as rag
        examples = {
            "friend": [
                ("I feel lonely tonight", "Lately I feel isolated"),
                ("I had a rough day at work", "A tough day at the office"),
                ("I can't fall asleep tonight", "I'm having trouble sleeping"),
                ("I am really happy right now", "I feel delighted today"),
            ],
            "teacher": [
                ("How do I resolve a Git merge conflict?", "Fixing merge conflicts in git"),
                ("What is the difference between a Python list and a tuple?", "Compare Python lists versus tuples"),
                ("Why does my Python code raise IndexError?", "What is the Python index out of range error?"),
                ("What is retrieval augmented generation or RAG?", "Explain retrieval-augmented generation"),
            ]
        }
        def record(mode, question, reply):
            return json.dumps(dict(mode=mode, language="English", spice="mild", teacher=reply,
                                   messages=[dict(role="user",content=question)])) + "\n"
        with tempfile.TemporaryDirectory() as folder:
            original = Path(folder) / "combined.jsonl"
            for mode, examples_by_mode in examples.items():
                rows = [record(mode, q, q) for q, _ in examples_by_mode]
                rows += ["not valid json\n", record("other", "Bad metadata in curated file", "invalid")]
                (original.parent / (mode + "-en.jsonl")).write_text("".join(rows), encoding="utf8")
            with patch.object(rag, "DATA_PATH", original), patch.object(rag, "_resources", side_effect=AssertionError):
                for with_original in (False, True):
                    if with_original:
                        original.write_text(record("friend", examples["friend"][1][0], "legacy"), encoding="utf8")
                    lookup = rag._lexical_examples()
                    for mode, pairs in examples.items():
                        for question, paraphrase in pairs:
                            with self.subTest(mode=mode, query=paraphrase, original=with_original):
                                self.assertEqual(lookup(paraphrase, mode, "English"), question)
                                other = "teacher" if mode == "friend" else "friend"
                                self.assertEqual(lookup(paraphrase, other, "English"), "")
                                self.assertEqual(lookup(paraphrase, mode, "Hindi"), "")
                    for question in ("I am not lonely tonight", "I had a wonderful day at work", "work", "Python",
                                     "How do I sort a Python list by name?", "Compare Java lists versus tuples",
                                     "What's the weather?", "How do I book a train ticket?", ""):
                        for mode in examples:
                            with self.subTest(mode=mode, query=question):
                                self.assertEqual(lookup(question, mode, "English"), "")

    def test_conflicting_examples_abstain(self):
        import rag_pipeline as rag
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "friend-en.jsonl"
            question = "I feel lonely tonight"
            path.write_text("".join(json.dumps(dict(mode="friend", language="English", spice="mild",
                messages=[dict(role="user", content=question)], teacher=reply)) + "\n"
                for reply in ("one", "two")), encoding="utf8")
            with patch.object(rag, "DATA_PATH", path.parent / "missing.jsonl"):
                self.assertEqual(rag._lexical_examples()(question, "friend", "English"), "")
    def test_shipped_examples_and_held_out_wording(self):
        import rag_pipeline as rag
        # This is the layout of a build without the development training corpus.
        with patch.object(rag, "DATA_PATH", rag.DATA_PATH.parent / "absent.jsonl"):
            lookup = rag._lexical_examples()
        replies = {}
        for mode in ("friend", "teacher"):
            path = rag.DATA_PATH.parent / (mode + "-en.jsonl")
            with path.open(encoding="utf-8-sig") as src:
                for line in src:
                    row = json.loads(line)
                    question = row["messages"][-1]["content"]
                    reply = row["teacher"][:300]
                    self.assertEqual(lookup(question, mode, "English"), reply, question)
                    replies[question] = reply
        for mode, question, source in (
            ("friend", "I feel isolated lately", "I feel lonely tonight"),
            ("friend", "The office was tough today", "I had a rough day at work"),
            ("friend", "I have insomnia", "I can't fall asleep tonight"),
            ("friend", "I'm in a wonderful mood", "I am really happy right now"),
            ("teacher", "Can you compare Python lists versus tuples?", "What is the difference between a Python list and a tuple?"),
            ("teacher", "Explain RAG", "What is retrieval augmented generation or RAG?"),
            ("teacher", "How can I convert fractions to percent?", "How do I turn a fraction into a percentage?"),
            ("teacher", "PMX vs VRM", "How are PMX and VRM avatar formats different?"),
            ("teacher", "What's photosynthesis?", "Can you explain photosynthesis in simple words?"),
        ):
            self.assertEqual(lookup(question, mode, "English"), replies[source], question)
        for query in ("Where did I put my phone?", "I am not lonely tonight", "Tell me about my vacation last year"):
            for mode in ("friend", "teacher"):
                self.assertFalse(lookup(query, mode, "English"), query)
