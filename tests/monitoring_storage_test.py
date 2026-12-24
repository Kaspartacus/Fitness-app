import contextlib
import io
import runpy
import tempfile
import types
import unittest
from pathlib import Path
from unittest import mock


SCRIPT = Path(__file__).resolve().parents[1] / "monitoring/check-storage.py"
CHECK = runpy.run_path(str(SCRIPT))["check_storage"]


class MonitoringStorageTests(unittest.TestCase):
    def report(self, spool, blocks, free):
        output = io.StringIO()
        status = types.SimpleNamespace(f_blocks=blocks, f_bavail=free, f_frsize=1024**2)
        with mock.patch("os.statvfs", return_value=status), contextlib.redirect_stdout(output), contextlib.redirect_stderr(output):
            result = CHECK(spool, spool)
        return result, output.getvalue()

    def test_counts_only_the_fixed_spool_slots(self):
        with tempfile.TemporaryDirectory() as working:
            spool = Path(working)
            (spool / "fitness-0.jsonl").write_bytes(b"synthetic")
            (spool / "unrelated.jsonl").write_bytes(b"outside monitoring")
            status, details = self.report(spool, 20 * 1024, 3 * 1024)
        self.assertEqual(status, 0)
        self.assertIn("9 bytes in the known log slots", details)

    def test_warns_for_both_absolute_and_relative_headroom(self):
        with tempfile.TemporaryDirectory() as working:
            spool = Path(working)
            for capacity, free in ((8 * 1024, 1024), (50 * 1024, 4 * 1024)):
                with self.subTest(capacity=capacity, free=free):
                    status, details = self.report(spool, capacity, free)
                    self.assertEqual(status, 1)
                    self.assertIn("LOW SPACE", details)

    def test_measurement_failure_does_not_follow_links(self):
        with tempfile.TemporaryDirectory() as working:
            spool = Path(working)
            (spool / "fitness-1.jsonl").symlink_to(spool / "unrelated-file")
            status, details = self.report(spool, 8 * 1024, 4 * 1024)
        self.assertEqual(status, 2)
        self.assertIn("could not be measured", details)
