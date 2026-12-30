"""Recoverable AutoLISP errors must fail even when the console exits successfully."""
import importlib.util
from pathlib import Path
import unittest

spec = importlib.util.spec_from_file_location("make_fixtures", Path(__file__).with_name("make_fixtures.py"))
fixture = importlib.util.module_from_spec(spec)
spec.loader.exec_module(fixture)


class Transcript(unittest.TestCase):
    marker = "WINDOW_SHAPE_OK"
    echo = '命令: (if winok (princ "\\nWINDOW_SHAPE_OK\\n"))\r\n'
    success = echo + '\r\nWINDOW_SHAPE_OK\r\n"\\nWINDOW_SHAPE_OK\\n"\r\n'

    def test_single_fresh_marker(self):
        fixture.verify_console(self.success, self.marker, 0, "test")

    def test_no_marker_echo_or_duplicates(self):
        for text in ("", self.echo, self.success*2, self.marker+"_PARTIAL", '"'+self.marker+'"'):
            with self.assertRaises(RuntimeError):
                fixture.verify_console(text, self.marker, 0, "test")

    def test_recovered_errors_fail(self):
        for problem in ("; 错误: 参数类型错误: lentityp nil", "; error: bad argument type: lentityp nil",
                        "Command: ; error: too few arguments", "; 错誤: 無效的參數",
                        "Unknown command 'ERROR_DEMO'", "致命错误: Problem with setting up current profile.",
                        "FATAL ERROR: Problem with setting up current profile.", "unhandled exception"):
            for text in (self.success + problem, problem + "\n" + self.success):
                with self.subTest(problem=problem), self.assertRaises(RuntimeError):
                    fixture.verify_console(text, self.marker, 0, "test")

    def test_exit_status_wins(self):
        with self.assertRaises(RuntimeError):
            fixture.verify_console(self.success, self.marker, 2, "test")


if __name__ == "__main__":
    unittest.main(verbosity=2)
