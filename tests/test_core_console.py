"""Exercise post-exit cleanup with real files and a simulated Core Console."""
from pathlib import Path
import os
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch, MagicMock

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools"))
import core_console as core


@unittest.skipUnless(os.name == "nt", "Windows Core Console")
class Recovery(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory(prefix="dwg 输出 ")
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name).absolute()
        self.log = self.root / "probe.log"
        self.folder = self.root / "probe-temp"
        self.path = self.folder / "accc12342"
        self.extra = self.folder / "accc23452"
        self.proc = MagicMock(pid=1234)
        self.proc.__enter__.return_value = self.proc
        self.proc.wait.return_value = 0

    def run_job(self, payload=core._TAIL, target=None, suffix="", before="OK", mutate=None):
        target = target or self.path
        self.raw = (f"Redirect stdout (file: {self.path}).\r\n{before}\r\n"
                    f"ERROR: Can't delete temp file {target}. (errno=13).\r\n{suffix}").encode("utf-16-le")

        def launch(command, **opts):
            self.assertEqual(opts["env"]["TEMP"], str(self.folder))
            self.assertEqual(opts["env"]["TMP"], str(self.folder))
            self.extra.write_bytes(core._TAIL)
            if payload is not None:
                self.path.write_bytes(payload)
            if mutate:
                mutate()
            opts["stdout"].write(self.raw)
            return self.proc

        with patch.object(subprocess, "Popen", side_effect=launch):
            return core.run_console(["accoreconsole.exe"], self.log)

    def test_recovery_preserves_errors_and_raw_output(self):
        self.proc.wait.return_value = 17
        result = self.run_job(before="; error: failure")
        self.assertEqual((result.returncode, result.cleanup), (17, "removed"))
        self.assertIn("; error: failure", result.text)
        self.assertFalse(self.path.exists())
        self.assertEqual(self.extra.read_bytes(), core._TAIL)
        self.assertEqual(self.log.with_suffix(".native.log").read_bytes(), self.raw)
        self.assertEqual(self.log.read_bytes().decode("utf-16-le"), result.text)
        self.assertNotIn("Can't delete temp file", result.text)

    def test_file_already_gone(self):
        self.assertEqual(self.run_job(None).cleanup, "absent")
        self.assertTrue(self.extra.is_file())

    def test_different_pid(self):
        with self.assertRaises(RuntimeError):
            self.run_job(target=self.extra)
        self.assertTrue(self.extra.exists() and self.path.exists())
        self.assertEqual(self.log.read_bytes(), self.raw)

    def test_changed_content_same_length(self):
        with self.assertRaises(RuntimeError):
            self.run_job(b"x" * len(core._TAIL))
        self.assertEqual(self.path.read_bytes(), b"x" * len(core._TAIL))

    def test_no_hardlinks(self):
        with self.assertRaises(RuntimeError):
            self.run_job(mutate=lambda: os.link(self.path, self.root / "other"))
        self.assertTrue(self.path.exists())

    def test_extra_diagnostic(self):
        with self.assertRaises(RuntimeError):
            self.run_job(suffix="ERROR: unrelated\r\n")
        self.assertEqual(self.log.read_bytes(), self.raw)
        self.assertTrue(self.path.exists())

    def test_retry_and_permanent_failure(self):
        error = PermissionError()
        error.winerror = 32
        with patch.object(core, "_remove_tail", side_effect=error) as remove, patch.object(core.time, "sleep"):
            with self.assertRaises(RuntimeError):
                self.run_job()
        self.assertEqual(remove.call_count, 5)
        self.assertTrue(self.path.exists())
        self.assertEqual(self.log.read_bytes(), self.raw)

    def test_timeout_does_not_claim_recovery(self):
        self.proc.wait.side_effect = [subprocess.TimeoutExpired("accoreconsole.exe", 1), 1]
        with self.assertRaises(subprocess.TimeoutExpired):
            self.run_job()
        self.proc.kill.assert_called_once()
        self.assertTrue(self.path.exists())
        self.assertEqual(self.log.read_bytes(), self.raw)

    def test_existing_directory(self):
        self.folder.mkdir()
        with self.assertRaises(FileExistsError):
            self.run_job()
        self.assertFalse(self.log.exists())


if __name__ == "__main__":
    unittest.main()
