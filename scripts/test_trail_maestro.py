import importlib.util
import os
from pathlib import Path
import sys
import tempfile
import unittest
from unittest import mock

SPEC = importlib.util.spec_from_file_location("trail_maestro", Path(__file__).with_name("trail-maestro.py"))
MODULE = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(MODULE)


class TrailMaestroTests(unittest.TestCase):
    def test_missing_maestro_is_clear_error(self):
        with mock.patch.dict(os.environ, {"TRAIL_MAESTRO_BIN": "definitely-not-maestro-xyz"}):
            with self.assertRaises(SystemExit) as caught:
                MODULE.maestro_bin()
        self.assertIn("Maestro not found", str(caught.exception))

    def test_run_passes_argv_and_explicit_env_only(self):
        with tempfile.TemporaryDirectory() as temporary:
            flow = Path(temporary) / "flow.yaml"
            flow.write_text("appId: example\n---\n- launchApp\n", encoding="utf-8")
            fake = Path(temporary) / "maestro"
            fake.write_text("fake", encoding="utf-8")
            completed = mock.Mock(returncode=0)
            with mock.patch.dict(os.environ, {"TRAIL_MAESTRO_BIN": str(fake), "SECRET_TOKEN": "nope"}), \
                    mock.patch.object(MODULE.subprocess, "run", return_value=completed) as run:
                code = MODULE.main(["run", str(flow), "--device", "emu-1", "--env", "USER=qa"])
            self.assertEqual(code, 0)
            argv = run.call_args.args[0]
            self.assertEqual(argv, [str(fake), "test", "--device", "emu-1", "--env", "USER=qa", str(flow)])
            env = run.call_args.kwargs["env"]
            self.assertEqual(env["USER"], "qa")
            self.assertNotIn("SECRET_TOKEN", env)

    def test_bad_env_rejected(self):
        with tempfile.TemporaryDirectory() as temporary:
            flow = Path(temporary) / "flow.yaml"
            flow.write_text("x", encoding="utf-8")
            with self.assertRaises(SystemExit):
                MODULE.main(["run", str(flow), "--env", "NOEQUALS"])


if __name__ == "__main__":
    unittest.main()
