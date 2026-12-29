import io
import json
import os
import unittest
from unittest.mock import patch

import lab


class BatchTests(unittest.TestCase):
    def test_keep_selected(self):
        self.assertEqual(lab._reject("keep_selected")["blocked"], "selection")

    def test_replaced_keep_same_bytes_and_mtime(self):
        self.assertEqual(lab._reject("swapped")["blocked"], "changed")

    def test_replaced_draft_invalidates_whole_batch_even_after_revert(self):
        with lab._Lab() as box:
            box.approve()
            target = box.root / "draft" / "frame-b.bin"
            saved = target.rename(box.root / "saved")
            target.write_bytes(saved.read_bytes())
            with self.assertRaisesRegex(lab._Blocked, "changed"):
                box.isolate()
            self.assertFalse(any((box.root / "vault").iterdir()))
            saved.replace(target)
            with self.assertRaisesRegex(lab._Blocked, "no-approval"):
                box.isolate()

    def test_approval_is_single_use_and_bound_to_one_batch(self):
        with lab._Lab() as a, lab._Lab() as b:
            a.approve()
            b.ticket = a.ticket
            with self.assertRaisesRegex(lab._Blocked, "changed"):
                b.isolate()
            a.isolate()
            a.restore()
            with self.assertRaisesRegex(lab._Blocked, "no-approval"):
                a.isolate()

    def test_changed_state(self):
        self.assertEqual(lab._reject("changed_state")["blocked"], "state")

    def test_directory_link_including_windows_junction(self):
        self.assertEqual(lab._reject("junction")["blocked"], "link")

    def test_hardlinked_copy_not_independent(self):
        with lab._Lab() as box:
            name = "frame-b.bin"
            (box.root / "keep" / name).rename(box.root / "spare")
            os.link(box.root / "draft" / name, box.root / "keep" / name)
            with self.assertRaisesRegex(lab._Blocked, "link"):
                box.approve()

    def test_old_relative_reference(self):
        self.assertEqual(lab._reject("old_reference")["blocked"], "reference")

    def test_modified_and_untracked_tree_entries(self):
        self.assertEqual(lab._reject("dirty_tree")["blocked"], "dirty")
        with lab._Lab() as box:
            box.approve()
            (box.root / "tree" / "extra").write_bytes(b"new")
            with self.assertRaisesRegex(lab._Blocked, "dirty"):
                box.isolate()

    def test_zero_scan(self):
        self.assertEqual(lab._reject("empty_scan")["blocked"], "uncovered")


class RecoveryTests(unittest.TestCase):
    def test_normal_per_file_reconciliation(self):
        with lab._Lab() as box:
            before = box._snapshot()
            box.approve()
            box.isolate()
            self.assertFalse(any((box.root / "draft").iterdir()))
            self.assertEqual(box.restore(), {"frame-a.bin": "restored", "frame-b.bin": "restored"})
            self.assertEqual(box._snapshot(), before)
            self.assertEqual(set(box.restore().values()), {"in-place"})

    def test_interrupted_after_first_move(self):
        self.assertEqual(lab._recover("interrupted")["items"],
                         {"frame-a.bin": "restored", "frame-b.bin": "in-place"})

    def test_new_same_name_untouched_and_other_file_restored(self):
        self.assertEqual(lab._recover("collision")["items"],
                         {"frame-a.bin": "conflict", "frame-b.bin": "restored"})

    def test_damaged_journal_and_damaged_vault_stop_restore(self):
        for file, code in (("journal.json", "journal"), ("vault/frame-a.bin", "damaged")):
            with self.subTest(file=file), lab._Lab() as box:
                box.approve()
                box.isolate()
                (box.root / file).write_bytes(b"damaged")
                with self.assertRaisesRegex(lab._Blocked, code):
                    box.restore()
                self.assertFalse(any((box.root / "draft").iterdir()))

    def test_trace_degrades_on_invalid_evidence(self):
        self.assertEqual(lab._trace()["grades"], ["recoverable", "resumable", "record-only"])
        for file in ("older/refs.txt", "journal.json"):
            with self.subTest(file=file), lab._Lab() as box:
                box.approve()
                box.isolate()
                box.restore()
                (box.root / file).write_bytes(b"../keep/frame-b.bin")
                self.assertEqual(box.trace(), "record-only")


class ScheduleTests(unittest.TestCase):
    def test_interval_boundaries(self):
        self.assertEqual(lab.due(0, 0, 0), "weekly")
        self.assertEqual(lab.due(1, 1, 86400), "none")
        self.assertEqual(lab.due(1, 1, 86401), "daily")
        self.assertEqual(lab.due(604800, 1, 604800), "none")
        self.assertEqual(lab.due(604800, 1, 604801), "weekly")

    def test_daily_delta_weekly_full_timeout_and_repeated_ticks(self):
        result = lab._schedule()
        self.assertEqual(result["results"], ["weekly", "none", "daily", "none", "uncovered", "weekly"])
        self.assertEqual(list(map(len, result["checked"])), [2, 1, 2])

    def test_zero_items_never_advance_cursor(self):
        clock = lab._Trigger()
        self.assertEqual(clock.tick(10, lambda _: []), "uncovered")
        self.assertTrue(clock.uncovered)
        self.assertEqual((clock.daily, clock.weekly), (0, 0))


class EntryTests(unittest.TestCase):
    def test_reject_arguments_before_creating_sandbox(self):
        with patch("sys.argv", ["lab.py", "--root", "elsewhere"]), patch("lab._Lab") as create, \
                patch("sys.stdout", new_callable=io.StringIO) as out:
            self.assertNotEqual(lab.main(), 0)
            create.assert_not_called()
            self.assertIn("error", json.loads(out.getvalue()))

    def test_failure_is_json_and_nonzero(self):
        with patch("sys.argv", ["lab.py"]), patch("lab._Lab._scan", return_value=[]), \
                patch("sys.stdout", new_callable=io.StringIO) as out:
            self.assertNotEqual(lab.main(), 0)
            self.assertFalse(json.loads(out.getvalue())["normal"]["ok"])


if __name__ == "__main__":
    unittest.main()
