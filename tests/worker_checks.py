"""Exercise the worker without downloading the model or any Python packages."""

import io
import json
import os
from pathlib import Path
import runpy
import sys
from types import SimpleNamespace
import unittest
from unittest.mock import patch


class Codec:
    def __init__(self, model_file):
        pass

    def encode(self, text, out_type):
        return text.split()

    def decode(self, tokens):
        return " ".join(tokens)


class Model:
    def __init__(self, *args, **kwargs):
        pass

    def translate_batch(self, batch, **kwargs):
        if batch[0][0] == "fail":
            raise RuntimeError("private engine error")
        return [SimpleNamespace(hypotheses=[row[:-1]]) for row in batch]


class WorkerChecks(unittest.TestCase):
    def worker(self, inputs):
        path = Path(__file__).resolve().parents[1] / "worker" / "translate.py"
        self.addCleanup(os.chdir, Path.cwd())
        lines = "".join(json.dumps(row) + "\n" for row in inputs)
        stdin = io.TextIOWrapper(io.BytesIO(lines.encode("utf-8-sig")))
        stdout = io.TextIOWrapper(io.BytesIO())
        stderr = io.StringIO()
        modules = {"ctranslate2": SimpleNamespace(Translator=Model),
                   "sentencepiece": SimpleNamespace(SentencePieceProcessor=Codec)}
        with patch.dict(sys.modules, modules), patch.multiple(sys, stdin=stdin, stdout=stdout, stderr=stderr):
            with self.assertRaises(SystemExit) as exit_status:
                runpy.run_path(str(path), run_name="__main__")
        self.assertEqual(stderr.getvalue(), "")
        stdout.flush()
        output = stdout.buffer.getvalue().decode("utf-8").splitlines()
        self.assertEqual(output[0], "READY")
        return exit_status.exception.code, [json.loads(line) for line in output[1:]]

    def test_skip_and_continue(self):
        rows = [None, ["first", "", "word " * 513, "word " * 128, "last"], ["next"]]
        self.assertEqual(self.worker(rows), (None, [[], ["first", "", "", "", "last"], ["next"]]))

    def test_failure_ends_stream_without_echo(self):
        self.assertEqual(self.worker([["before"], ["fail private phrase"], ["after"]]), (1, [["before"]]))


if __name__ == "__main__":
    unittest.main()
