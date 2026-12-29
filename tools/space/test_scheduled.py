from datetime import datetime
import json
import os
from pathlib import Path
import socket
import stat
import subprocess
import sys
import tempfile
import unittest
from types import SimpleNamespace
from unittest.mock import patch

import collect
import inventory
import scheduled


class ScheduledTest(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        home = Path(temp.name).resolve()
        self.root, self.state = home / "project", home / "state"
        self.root.mkdir()
        self.state.mkdir()
        self.row = dict(id="sample", label="样例", host=socket.gethostname(),
                        state="active", root=str(self.root), deep=True)
        for name in ("left.bin", "right.bin"):
            (self.root / name).write_bytes(b"sample")
        self.registry = home / "registry.json"
        self.registry.write_text(json.dumps([self.row]), encoding="utf-8")
        self.snapshot = self.state / "space.json"
        self.index = self.state / "index-sample.json"

    def read(self, **args):
        return scheduled.run([self.row], self.state, **args)["projects"][0]

    def test_mount_preflight_before_lock(self):
        from unittest.mock import mock_open
        check = collect._check_mounts
        base = f"1 0 8:1 / {Path(self.state.anchor).as_posix()} - ext4 local rw\n"
        # Escape the mount point as in Linux mountinfo, also in Windows fixtures.
        def entry(mount, source="/subdir", fs="ext4", dev="8:1"):
            name = mount.as_posix().replace(" ", r"\040")
            return f"2 1 {dev} {source} {name} - {fs} local rw\n"

        self.state = self.state.with_name("outside　state")
        self.state.mkdir()
        for item in (entry(self.state), entry(self.root), entry(self.state / "nested"),
                     entry(self.state, "/", "nfs", "0:9"), entry(self.state, "/")):
            with patch("collect._local", side_effect=check), \
                 patch("collect.open", mock_open(read_data=base + item)), \
                 patch("scheduled._exclusive", side_effect=AssertionError):
                with self.assertRaises(ValueError):
                    self.read()
                with self.assertRaises(ValueError):
                    collect._check_mounts(self.root if item == entry(self.root) else self.state)
            self.assertEqual(list(self.state.iterdir()), [])
        with patch("collect.open", mock_open(read_data=base)):
            check(self.state)

    def test_calendar_boundary_and_stamps(self):
        def scan(day, hour=0):
            now = datetime(2026, 12, day, hour).timestamp()
            with patch("scheduled.time.time", return_value=now):
                return self.read()

        a = scan(5, 23)
        b = scan(11)
        c = scan(12)
        self.assertEqual([x["schedule"]["mode"] for x in [a, b, c]], ["full", "incremental", "full"])
        self.assertEqual([x["stats"]["hashed"] for x in [a, b, c]], [2, 0, 2])
        self.assertEqual(b["schedule"]["lastFull"], a["schedule"]["lastFull"])
        self.assertGreater(c["schedule"]["lastFull"], a["schedule"]["lastFull"])
        self.assertEqual(b["schedule"]["reused"], 2)
        self.assertTrue(b["duplicatesChecked"])
        self.assertEqual(b["duplicates"], 6)
        self.assertEqual(a["batches"], b["batches"])
        self.assertEqual(a["batches"], c["batches"])

    def test_new_changed_removed_moved(self):
        p = self.read()
        (self.root / "left.bin").write_bytes(b"change")
        (self.root / "add.bin").write_bytes(b"sample")
        with patch("inventory._hash", wraps=inventory._hash) as h:
            q = self.read()
            self.assertEqual(h.call_count, 2)
        self.assertEqual(q["schedule"]["modified"], 1)
        self.assertEqual(q["schedule"]["added"], 1)
        self.assertEqual(q["schedule"]["reused"], 1)
        self.assertEqual(q["duplicates"], 6)
        self.assertFalse({b["stamp"] for b in p["batches"]} & {b["stamp"] for b in q["batches"]})
        (self.root / "add.bin").rename(self.root / "new.bin")
        (self.root / "right.bin").unlink()
        q = self.read()
        self.assertEqual((q["schedule"]["added"], q["schedule"]["removed"]), (1, 2))
        self.assertEqual(q["duplicates"], 0)

    def test_digest_change_with_unchanged_metadata(self):
        # Model a filesystem that preserved all the metadata used by the index.
        with patch("inventory._version", return_value="1" * 64):
            self.assertEqual(self.read()["duplicates"], 6)
            (self.root / "left.bin").write_bytes(b"change")
            p = self.read(full=True)
            self.assertEqual(p["stats"]["hashed"], 2)
            self.assertEqual(p["duplicates"], 0)
            self.assertEqual(p["schedule"]["modified"], 1)
            # Losing or gaining a size peer alone does not change the file.
            (self.root / "right.bin").unlink()
            self.assertEqual(self.read(full=True)["schedule"]["modified"], 0)
            (self.root / "peer.bin").write_bytes(b"sample")
            self.assertEqual(self.read(full=True)["schedule"]["modified"], 0)

    def test_pilot_is_manual_only(self):
        other = self.root.parent / "trial"
        other.mkdir()
        (other / "solo").write_bytes(b"trial")
        pilot = dict(self.row, state="pilot", root=str(other), id="trial")
        self.assertEqual(collect.collect([pilot])["projects"][0]["files"], 1)
        for day, mode in ((5, "full"), (6, "incremental"), (12, "full")):
            now = datetime(2026, 12, day).timestamp()
            with patch("scheduled.time.time", return_value=now), patch("collect.scan", wraps=inventory.scan) as scan:
                doc = scheduled.run([pilot, self.row], self.state)
            self.assertEqual([call.args[0] for call in scan.call_args_list], [self.root])
            self.assertTrue(doc["complete"])
            trial, active = doc["projects"]
            self.assertEqual(trial["schedule"]["mode"], "skipped")
            self.assertIn("未扫描", trial["coverage"])
            self.assertFalse((self.state / "index-trial.json").exists())
            self.assertEqual(active["schedule"]["mode"], mode)
            self.assertEqual(active["files"], 2)

    def test_offline_entry_prevents_removal_and_forces_recovery(self):
        folder = self.root / "folder"
        folder.mkdir()
        (folder / "inside").write_bytes(b"abc")
        lstat = Path.lstat
        for entry in (self.root / "left.bin", folder):
            prev = self.read()
            self.assertEqual(prev["files"], 3)
            contents = self.index.read_bytes()
            def unavailable(path):
                if path == entry:
                    return SimpleNamespace(st_mode=lstat(path).st_mode, st_file_attributes=stat.FILE_ATTRIBUTE_OFFLINE)
                return lstat(path)
            with patch.object(Path, "lstat", unavailable):
                p = self.read()
            self.assertFalse(p["schedule"]["complete"])
            self.assertIn("未覆盖", p["coverage"])
            self.assertEqual(p["schedule"]["removed"], 0)
            self.assertEqual(p["schedule"]["lastFull"], prev["schedule"]["lastFull"])
            self.assertEqual(self.index.read_bytes(), contents)
            recovered = self.read()
            self.assertEqual(recovered["schedule"]["mode"], "full")
            self.assertTrue(recovered["schedule"]["complete"])
            self.assertEqual(recovered["schedule"]["added"], 0)
            self.assertEqual(recovered["files"], 3)

    def test_read_boundaries(self):
        self.row.update(exclude=["omit"])
        (self.root / "omit").mkdir()
        for name in ("ignore.db", "archive.bak", "omit/data", ".env"):
            (self.root / name).write_bytes(b"sample")
        with patch("inventory._hash", wraps=inventory._hash) as h:
            p = self.read()
            self.assertEqual({call.args[0].name for call in h.call_args_list}, {"left.bin", "right.bin"})
            self.assertEqual(p["files"], 4)
            self.assertEqual(p["stats"]["metadata_only"], 2)
        self.row["deep"] = False
        with patch("inventory._hash", side_effect=AssertionError):
            for mode in ("full", "incremental"):
                q = self.read()
                self.assertEqual(q["schedule"]["mode"], mode)
                self.assertEqual(q["schedule"]["reused"], 0)
                self.assertFalse(q["duplicatesChecked"])
        self.assertNotIn("left.bin", self.index.read_text(encoding="utf-8"))

    def test_incomplete_preserves_cache(self):
        prev = self.read()
        contents = self.index.read_bytes()
        with patch("inventory._hash", side_effect=OSError):
            p = self.read(full=True)
        self.assertIn("未覆盖", p["coverage"])
        self.assertFalse(p["schedule"]["complete"])
        self.assertEqual(p["schedule"]["lastFull"], prev["schedule"]["lastFull"])
        self.assertEqual(self.index.read_bytes(), contents)
        self.assertEqual(self.read()["schedule"]["mode"], "full")
        self.assertFalse(self.read(seconds=0)["schedule"]["complete"])
        self.assertEqual(self.read()["schedule"]["mode"], "full")
        with patch("inventory.os.scandir"):
            p = self.read()
        self.assertFalse(p["schedule"]["complete"])
        self.assertEqual(self.index.read_bytes(), contents)
        self.assertEqual(self.read()["schedule"]["mode"], "full")

    def test_disconnected_and_healthy(self):
        other = self.root.parent / "other"
        other.mkdir()
        (other / "solo").write_bytes(b"kept")
        rows = [self.row, {**self.row, "id": "other", "root": str(other)}]
        self.assertTrue(scheduled.run(rows, self.state)["complete"])
        self.root.rename(self.root.parent / "detached")
        doc = scheduled.run(rows, self.state)
        self.assertFalse(doc["complete"])
        a, b = doc["projects"]
        self.assertFalse(a["schedule"]["complete"])
        self.assertTrue(b["schedule"]["complete"])
        self.assertEqual(b["schedule"]["mode"], "incremental")
        self.assertEqual(b["files"], 1)
        self.assertEqual(json.loads(self.snapshot.read_bytes()), doc)

    def test_cached_identity_rechecked(self):
        self.read()
        with patch("inventory._match", return_value=False):
            p = self.read()
        self.assertGreater(p["stats"]["changed"], 0)
        self.assertFalse(p["schedule"]["complete"])
        self.assertFalse(p["batches"])

    def test_git_is_separate(self):
        self.row["base"] = "main"
        def git(*args, **kwargs):
            return dict(summary=dict(unread=1, objects_verified=False), batches=[], coverage="异机未读")
        with patch("collect.audit", side_effect=git) as audit:
            for _ in range(2):
                p = self.read()
                self.assertTrue(p["schedule"]["complete"])
                self.assertIn("异机未读", p["coverage"])
            self.assertEqual(audit.call_count, 2)

    def test_corruption_and_publish_failure(self):
        self.read()
        for file in (self.index, self.snapshot):
            file.write_bytes(b"{")
            self.assertEqual(self.read()["stats"]["hashed"], 2)
        previous = self.snapshot.read_bytes(), self.index.read_bytes()
        (self.root / "added.bin").write_bytes(b"x")
        with patch("scheduled.os.replace", side_effect=PermissionError), self.assertRaises(PermissionError):
            self.read()
        self.assertEqual(previous, (self.snapshot.read_bytes(), self.index.read_bytes()))
        self.assertEqual(self.read()["schedule"]["added"], 1)

    def test_interrupted_index_rename_recovers_full_scan(self):
        self.read()
        previous = self.index.read_bytes()
        (self.root / "new.bin").write_bytes(b"added")
        replace = os.replace

        def fail_index(src, dst):
            if dst == self.index:
                raise PermissionError
            replace(src, dst)

        with patch("scheduled.os.replace", side_effect=fail_index), self.assertRaises(PermissionError):
            self.read()
        self.assertEqual(self.index.read_bytes(), previous)
        self.assertEqual(json.loads(self.snapshot.read_bytes())["projects"][0]["files"], 3)
        p = self.read()["schedule"]
        self.assertEqual((p["mode"], p["added"], p["removed"], p["reused"]), ("full", 3, 0, 0))
        self.assertEqual(self.read()["schedule"]["added"], 0)

    def test_zero_coverage_and_output_boundaries(self):
        with self.assertRaises(ValueError):
            scheduled.run([], self.state)
        for root in (self.root, self.root.parent):
            with self.assertRaises(ValueError):
                scheduled.run([self.row], root)
        with self.assertRaises(ValueError):
            self.read(seconds=2401)
        for args in (dict(state="paused"), dict(state="pilot"), dict(host="offline")):
            with patch("collect.scan", side_effect=AssertionError):
                doc = scheduled.run([{**self.row, **args}], self.state)
            self.assertFalse(doc["complete"])
            self.assertEqual(doc["projects"][0]["schedule"]["mode"], "skipped")
        self.row["exclude"] = ["."]
        self.assertFalse(self.read()["schedule"]["complete"])

    def test_registry_cannot_overwrite_itself(self):
        raw = self.registry.read_bytes()
        self.snapshot.write_bytes(raw)
        paths = [(self.snapshot, self.state)]
        if os.name == "nt":
            paths.extend([(self.state / "space.json.", self.state),
                          (self.snapshot, self.state.with_name("state."))])
        for registry, state in paths:
            with patch.object(sys, "argv", ["scheduled.py", str(registry), str(state)]):
                with self.assertRaises(ValueError):
                    scheduled.main()
            self.assertEqual(self.snapshot.read_bytes(), raw)
            self.assertFalse((self.state / "scan.lock").exists())

    def test_refuse_linked_destination(self):
        file = self.root / "left.bin"
        os.link(file, self.snapshot)
        with self.assertRaises(ValueError):
            self.read()
        self.assertEqual(file.read_bytes(), b"sample")

    def test_real_cli_and_lock(self):
        def invoke(*args):
            result = subprocess.run([sys.executable, "-B", "-X", "utf8", scheduled.__file__,
                                     self.registry, self.state, *args], capture_output=True, timeout=30,
                                    creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
            return result.returncode
        self.assertEqual(invoke(), 0)
        with scheduled._exclusive(self.state):
            self.assertNotEqual(invoke(), 0)
        self.assertEqual(invoke(), 0)
        self.assertEqual(json.loads(self.snapshot.read_bytes())["projects"][0]["schedule"]["reused"], 2)
        self.assertEqual(invoke("--full"), 0)
        self.assertEqual(json.loads(self.snapshot.read_bytes())["projects"][0]["stats"]["hashed"], 2)
        self.assertEqual(invoke("--seconds", "0"), 2)
        self.assertFalse(json.loads(self.snapshot.read_bytes())["complete"])

    def test_state_outside_all_worktrees(self):
        env = {k: v for k, v in os.environ.items() if not k.startswith("GIT_")}
        env.update(GIT_CONFIG_GLOBAL=os.devnull, GIT_CONFIG_NOSYSTEM="1", GIT_ALLOW_PROTOCOL="")
        linked = self.state.parent / "linked"
        (self.root / "space.json").write_bytes(b"original")
        for args in (["init", "-q", "-b", "master"], ["add", "space.json"],
                     ["-c", "user.name=Sample", "-c", "user.email=sample@example.invalid",
                      "commit", "-qm", "root"], ["worktree", "add", "-q", "--detach", str(linked)]):
            subprocess.run(["git", *args], cwd=self.root, env=env, check=True, timeout=15,
                           creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        (linked / "sub").mkdir()
        for directory in (linked, linked / "sub"):
            with self.assertRaises(ValueError):
                scheduled.run([dict(self.row, base="master")], directory)
            self.assertFalse((directory / "scan.lock").exists())
            self.assertEqual((linked / "space.json").read_bytes(), b"original")

    def test_new_state_cannot_take_over_existing_data(self):
        self.snapshot.write_bytes(b"unrelated file")
        with self.assertRaises(ValueError):
            self.read()
        self.assertFalse((self.state / "scan.lock").exists())
        self.assertEqual(self.snapshot.read_bytes(), b"unrelated file")
