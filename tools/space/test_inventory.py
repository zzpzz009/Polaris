import contextlib
import io
import json
import os
import stat
import tempfile
import time
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch

import inventory
from inventory import scan


class InventoryTests(unittest.TestCase):
    def setUp(self):
        area = tempfile.TemporaryDirectory()
        self.addCleanup(area.cleanup)
        self.root = Path(area.name) / "sand"
        self.root.mkdir()

    def put(self, rel, data=b"abc"):
        path = self.root / rel
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data)
        return path

    def test_unfamiliar_project_and_contract(self):
        for i in range(7):
            self.put(f"缓存/take_{i:04d}.exr", bytes([i]) * 100)
        for name in ("build/new.bin", "asset/model.skp", "review/选片.jpg",
                     "notes/demo.txt", "deliver/交付.pdf", "other/keep.dat"):
            self.put(name)
        with patch("inventory.os.open", side_effect=AssertionError), \
                contextlib.redirect_stdout(io.StringIO()) as out:
            data = scan(self.root, protect=["other\\keep.dat", "notes"])
        self.assertEqual(out.getvalue(), "")
        self.assertEqual((data["files"], data["bytes"], data["duplicates"]), (13, 718, 0))
        self.assertIn("未核验", data["coverage"])
        rows = data["batches"]
        self.assertEqual(len(rows), 7)
        self.assertIn("帧序列", rows[0]["title"])
        self.assertEqual(rows[0]["count"], 7)
        self.assertEqual(rows[0]["bytes"], 700)
        self.assertNotIn(str(self.root), json.dumps(data, ensure_ascii=False))
        self.assertEqual(len({r["id"] for r in rows}), len(rows))
        for row in rows:
            self.assertRegex(row["stamp"], r"^[a-f0-9]{64}$")
            for key in ("id", "category", "status", "reason", "keep", "missing", "trace", "samples"):
                self.assertTrue(row[key])
            self.assertLessEqual(len(row["samples"]), 5)
            if row["samples"][0].startswith(("asset/", "review/", "notes/", "other/", "deliver/")):
                self.assertEqual(row["status"], "保护")
            else:
                self.assertEqual(row["status"], "待核")

    def test_only_equal_size_candidates_and_full_digest(self):
        first = b"a" * (1024 * 1024)
        for name in ("a", "b", "c"):
            self.put(f"{name}/part.dwg", first + b"-")
        self.put("d/part.dwg", first + b"+")
        self.put("unique")
        self.put("empty", b"")
        data = scan(self.root, deep=True)
        self.assertEqual(data["stats"]["hashed"], 4)
        self.assertEqual(data["duplicates"], (len(first) + 1) * 2)
        copies = [b for b in data["batches"] if "SHA-256" in b["reason"]]
        self.assertEqual(len(copies), 1)
        self.assertEqual(copies[0]["status"], "保护")
        self.assertEqual(copies[0]["count"], 3)
        self.assertEqual(copies[0]["bytes"], (len(first) + 1) * 3)

    def test_database_backups_never_opened(self):
        for path in ("validation/v.sqlite3", "temp/u.sqlite-wal", "test/s.db",
                     "backup/part.bin", "回滚/z.sql.gz", "a.bak", "target.mdf"):
            self.put(path)
        with patch("inventory.os.open", side_effect=AssertionError):
            result = scan(self.root, deep=True)
        self.assertEqual(result["stats"]["metadata_only"], 7)
        self.assertEqual(result["duplicates"], 0)
        self.assertEqual(len(result["batches"]), 7)
        for row in result["batches"]:
            self.assertEqual(row["category"], "数据库及备份")
            self.assertEqual(row["status"], "保护")
            self.assertIn("元数据", row["reason"])

    def test_excluded_and_sensitive_never_stat_or_open(self):
        paths = (".env.local", "id_rsa", "vault.key", "api-token.json", "prod/data",
                 ".git/objects/ff", "secrets/x.txt", "真实数据/abc", "nested/ex", "skip/dir")
        for path in paths:
            self.put(path)
        self.put("build/ok")
        expected = {self.root / p.split("/")[0] for p in paths[:-2]}
        expected.update({self.root / "skip", self.root / "nested/ex"})
        lstat = Path.lstat

        def guarded(path):
            self.assertNotIn(path, expected)
            return lstat(path)

        with patch.object(Path, "lstat", guarded), patch("inventory.os.open", side_effect=AssertionError):
            data = scan(self.root, deep=True, exclude=["skip", "nested\\ex"])
        self.assertEqual(data["files"], 1)
        self.assertEqual(data["stats"]["sensitive"], 8)
        self.assertEqual(data["stats"]["excluded"], 2)
        for path in paths:
            self.assertNotIn(path, json.dumps(data))
        for bad in ("/x", "../x", "a\\..\\x", "X:\\other"):
            with self.assertRaises(ValueError):
                scan(self.root, exclude=[bad])

    def test_hardlinks_logical_only(self):
        source = self.put("x.out")
        (self.root / "y.out").hardlink_to(source)
        self.put("z.out")
        with patch("inventory.os.open", side_effect=AssertionError):
            data = scan(self.root, deep=True)
        self.assertEqual((data["files"], data["bytes"]), (3, 9))
        self.assertEqual(data["stats"]["hardlinks"], 2)
        self.assertEqual(data["duplicates"], 0)
        self.assertTrue(any(r["status"] == "保护" and r["count"] == 2 for r in data["batches"]))

    def test_linked_root_child_and_ancestor(self):
        self.put("origin/sub/abc")
        link = self.root / "link"
        try:
            link.symlink_to(self.root / "origin", target_is_directory=True)
        except OSError:
            # Windows without symlink privileges exposes junctions as reparse points.
            if os.name != "nt":
                raise
            import _winapi
            _winapi.CreateJunction(str(self.root / "origin"), str(link))
        data = scan(self.root, deep=True)
        self.assertEqual(data["files"], 1)
        self.assertEqual(data["stats"]["links"], 1)
        for path in (link, link / "sub"):
            with patch("inventory.os.scandir", side_effect=AssertionError):
                data = scan(path)
            self.assertEqual(data["files"], 0)
            self.assertEqual(data["stats"]["links"], 1)
            self.assertIn("空扫描", data["coverage"])

    def test_cross_device_and_reparse(self):
        foreign = self.put("foreign/huge").parent
        remote = self.put("remote.bin")
        lstat = Path.lstat

        def substitute(path):
            if path in (foreign, remote):
                return SimpleNamespace(st_mode=stat.S_IFDIR, st_dev=-1,
                                       st_file_attributes=0 if path == foreign else 0x400)
            return lstat(path)

        with patch.object(Path, "lstat", substitute):
            data = scan(self.root)
        self.assertEqual(data["files"], 0)
        self.assertEqual(data["stats"]["links"], 1)
        self.assertEqual(data["stats"]["volumes"], 1)

    def test_offline_file_and_folder_are_unread(self):
        available = self.put("ok")
        offline = self.put("placeholder")
        folder = self.put("remote/file").parent
        lstat = Path.lstat

        def substitute(path):
            self.assertNotEqual(path, folder / "file")
            if path in (offline, folder):
                flags = stat.FILE_ATTRIBUTE_OFFLINE | stat.FILE_ATTRIBUTE_REPARSE_POINT
                return SimpleNamespace(st_mode=lstat(path).st_mode, st_file_attributes=flags)
            return lstat(path)

        with patch.object(Path, "lstat", substitute), patch("inventory.os.open", side_effect=AssertionError):
            data = scan(self.root, deep=True)
        self.assertEqual(data["files"], 1)
        self.assertEqual(data["batches"][0]["samples"], [available.name])
        self.assertEqual(data["stats"]["unread"], 2)
        self.assertIn("不完整", data["coverage"])

    def test_empty_missing_unread_and_timeout(self):
        self.assertIn("空扫描", scan(self.root)["coverage"])
        self.assertEqual(scan(self.root / "missing")["stats"]["unread"], 1)
        self.put("a")
        self.put("b")
        with patch("inventory.os.open", side_effect=PermissionError):
            data = scan(self.root, deep=True)
        self.assertEqual(data["stats"]["unread"], 2)
        self.assertEqual(data["duplicates"], 0)
        self.assertIn("未读", data["coverage"])
        with patch("inventory.os.scandir", side_effect=AssertionError):
            data = scan(self.root, deadline=time.monotonic() - 1)
        self.assertEqual(data["stats"]["timed_out"], 1)
        self.assertIn("未覆盖", data["coverage"])

    def test_change_during_hash(self):
        self.put("a")
        self.put("b")
        self.put("c")
        real_hash = inventory._hash
        paths = []

        def changed(path, *args):
            paths.append(path)
            result = real_hash(path, *args)
            if len(paths) == 3:
                paths[0].write_bytes(b"changed")
            return result

        with patch("inventory._hash", changed):
            data = scan(self.root, deep=True)
        self.assertEqual(data["stats"]["changed"], 1)
        self.assertEqual(data["duplicates"], 3)
        self.assertIn("变化 1", data["coverage"])

    def test_deadline_during_hash(self):
        self.put("a")
        self.put("b")
        real_hash = inventory._hash
        now = 0

        def delayed(*args):
            nonlocal now
            now = 2
            return real_hash(*args)

        with patch("inventory.time.monotonic", lambda: now), patch("inventory._hash", delayed):
            data = scan(self.root, deep=True, deadline=1)
        self.assertEqual(data["files"], 2)
        self.assertEqual(data["stats"]["timed_out"], 1)
        self.assertEqual(data["stats"]["hashed"], 0)
        self.assertEqual(data["duplicates"], 0)
        self.assertIn("未覆盖", data["coverage"])

    def test_duplicate_frame_sampling_preserves_both_sides(self):
        for i in range(10):
            for dest in ("first", "second"):
                self.put(f"{dest}/shot_{i:04d}.png", bytes([i]) * 50)
        data = scan(self.root, deep=True, protect=["first"])
        self.assertEqual(data["duplicates"], 500)
        batch = data["batches"][0]
        self.assertEqual(batch["count"], 20)
        self.assertEqual(batch["status"], "保护")
        sides = [Path(s) for s in batch["samples"]]
        self.assertEqual({s.parent.name for s in sides}, {"first", "second"})
        self.assertEqual(len({s.name for s in sides}), 1)

    def test_stamp_stability_and_bound(self):
        for i in range(105):
            self.put(f"out{i}/test.bin", b"x" * (i + 1))
        first = scan(self.root)
        self.assertEqual(first, scan(self.root))
        self.assertEqual(first["stats"]["total_batches"], 105)
        self.assertEqual(len(first["batches"]), 100)
        self.assertEqual(first["batches"][0]["bytes"], 105)
        self.put("out104/test.bin", b"a" * 106)
        before = first["batches"][0]
        after = scan(self.root)["batches"][0]
        self.assertEqual(before["id"], after["id"])
        self.assertNotEqual(before["stamp"], after["stamp"])

    def test_refuse_ambiguous_scope_before_enumeration(self):
        self.put("omit/restricted")
        self.put("visible")
        with patch("inventory.os.scandir", side_effect=AssertionError("enumerated ambiguous scope")):
            for name in ("omit.", "omit ", "omit... /child", "parent/omit."):
                for key in ("exclude", "protect"):
                    with self.assertRaises(ValueError):
                        scan(self.root, deep=True, **{key: [name]})

    def test_require_long_selectors(self):
        for key in ("exclude", "protect"):
            for name in ("ARCHIT~1", "nested/A123~123.DWG", "ARCHIT~1/dir"):
                with self.assertRaises(ValueError):
                    scan(self.root, **{key: [name]})


if __name__ == "__main__":
    unittest.main()
