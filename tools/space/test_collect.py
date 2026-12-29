import os
import socket
import subprocess
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from collect import collect, validate, write_new


class ReportTest(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.folder = Path(tmp.name).resolve()
        self.root = self.folder/"mixed"
        self.root.mkdir()
        self.row = dict(id="mix", label="混合项目", root=str(self.root),
                        host=socket.gethostname(), state="active", deep=True)

    def test_denied_coverage(self):
        with patch("collect.scan", side_effect=AssertionError):
            for entry in [dict(state="paused"), dict(state="archived"), dict(state="clue"),
                          dict(host="remote"), dict(root=str(self.root/"missing")), dict(state=None)]:
                p = collect([{**self.row, **entry}])["projects"][0]
                self.assertEqual(p["files"], 0)
                self.assertIn("未知", p["coverage"])
            self.assertIn("超时", collect([self.row], 0)["projects"][0]["coverage"])

    def test_unique_and_outside(self):
        with self.assertRaises(ValueError):
            validate([self.row, {**self.row, "id": "inside", "root": str(self.root/"child")}])
        with self.assertRaises(ValueError):
            validate([])
        with self.assertRaises(ValueError):
            write_new(self.root/"out.json", {}, [self.root])
        write_new(self.folder/"out.json", {"projects":[], "generated":1}, [self.root])
        with self.assertRaises(FileExistsError):
            write_new(self.folder/"out.json", {"projects":[], "generated":1}, [self.root])

    def _git_fixture(self, *commands):
        env = {k: v for k, v in os.environ.items() if not k.startswith("GIT_")}
        env.update(GIT_CONFIG_GLOBAL=os.devnull, GIT_CONFIG_NOSYSTEM="1", GIT_ALLOW_PROTOCOL="")
        for args in (["init", "-q", "-b", "master"],
                     ["-c", "user.name=Sample", "-c", "user.email=sample@example.invalid",
                      "commit", "-qm", "root", "--allow-empty"], ["branch", "old"], *commands):
            subprocess.run(["git", *args], cwd=self.root, env=env, check=True, timeout=15,
                           creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))

    def test_git_respects_registered_exclusions(self):
        self._git_fixture()
        (self.root/"restricted").mkdir()
        (self.root/"restricted/private").write_text("private")
        (self.root/"ordinary").write_text("ordinary")
        row = dict(self.row, base="master", exclude=["restricted"])
        p = collect([row])["projects"][0]
        self.assertEqual(p["files"], 1)
        self.assertEqual(p["git"]["summary"]["merged"], 1)
        self.assertIsNone(p["git"]["worktrees"][0]["untracked"])
        self.assertIn("工作树内容未读", p["coverage"])
        self.assertTrue(all(b["status"] == "保护" for b in p["git"]["branches"]))

    def test_redirected_common_directory_skips_git(self):
        import scheduled
        self._git_fixture()
        (self.root / "visible").write_text("ok")
        (self.root / ".git" / "commondir").write_text("../hidden/.git")
        row = dict(self.row, base="master", exclude=["hidden"])
        state = self.folder / "state"
        state.mkdir()
        with patch("git_audit._git", side_effect=AssertionError):
            for doc in (collect([row]), scheduled.run([row], state)):
                p, = doc["projects"]
                self.assertEqual(p["files"], 1)
                self.assertFalse(p["git"]["summary"]["objects_verified"])
                self.assertEqual(p["git"]["branches"], [])
                self.assertIn("公共目录", p["coverage"])

    def test_registered_git_never_inspects_worktree_contents(self):
        import scheduled
        other = self.folder / "outside"
        self._git_fixture(["worktree", "add", "-q", str(other), "old"])
        (self.root / "current").write_text("active")
        (other / "local-only").write_text("private")
        pilot = dict(self.row, id="trial", root=str(other), state="pilot")
        for i, policy in enumerate(({}, {"exclude": []}, {"exclude": ["restricted"]})):
            row = dict(self.row, base="master", **policy)
            state = self.folder / f"state{i}"
            state.mkdir()
            for day, mode in ((None, "once"), (0, "full"), (1, "incremental"), (7, "full")):
                with self.subTest(policy=policy, day=day), patch("git_audit.subprocess.run",
                                                               wraps=subprocess.run) as calls:
                    if day is None:
                        project, = collect([row])["projects"]
                    else:
                        with patch("scheduled.time.time", return_value=1700000000 + 86400 * day):
                            project, skipped = scheduled.run([row, pilot], state)["projects"]
                        self.assertEqual(skipped["schedule"]["mode"], "skipped")
                        self.assertEqual(skipped["files"], 0)
                        self.assertEqual(project["schedule"]["mode"], mode)
                        self.assertTrue(project["schedule"]["complete"])
                    self.assertTrue(calls.call_count)
                    self.assertNotIn(other, [c.kwargs["cwd"] for c in calls.call_args_list])
                    for call in calls.call_args_list:
                        self.assertEqual(call.kwargs["cwd"], self.root / ".git")
                        self.assertIn("--bare", call.args[0])
                        self.assertFalse({"status", "ls-files", "worktree"} & set(call.args[0]))
                    summary = project["git"]["summary"]
                    self.assertEqual((summary["worktrees"], summary["unread"]), (2, 2))
                    self.assertEqual(summary["merged"], 1)
                    self.assertTrue(summary["objects_verified"])
                    self.assertTrue(all(t["dirty"] is None for t in project["git"]["worktrees"]))
                    self.assertIn("工作树内容未读", project["coverage"])

    def test_nested_linked_tree_never_enumerated(self):
        import scheduled
        linked = self.root / "linked"
        self._git_fixture(["worktree", "add", "-q", str(linked), "old"])
        (self.root / "sample").write_bytes(b"data")
        (linked / "private").write_bytes(b"data")
        state = self.folder / "state"
        state.mkdir()
        row = dict(self.row, base="master")
        scan = os.scandir

        def guarded(path):
            if isinstance(path, (str, Path)):
                self.assertFalse(Path(path).is_relative_to(linked))
            return scan(path)

        with patch("inventory.os.scandir", side_effect=guarded), patch("inventory._hash", side_effect=AssertionError):
            for day in (None, 0, 1, 7):
                if day is None:
                    p, = collect([row])["projects"]
                else:
                    with patch("scheduled.time.time", return_value=1700000000 + day * 86400):
                        p, = scheduled.run([row], state)["projects"]
                    self.assertTrue(p["schedule"]["complete"])
                    self.assertEqual(p["schedule"]["mode"], "incremental" if day == 1 else "full")
                self.assertEqual((p["files"], p["stats"]["excluded"]), (1, 1))
                self.assertEqual(p["git"]["summary"]["worktrees"], 2)
                self.assertEqual([x for b in p["batches"] if b["category"] != "Git 资产"
                                  for x in b["samples"]], ["sample"])

    def test_mixed_without_rules(self):
        data = {"one/a.tmp": b"same", "two/a.tmp": b"same", "old/front.dwg": b"source",
                "new/front.dwg": b"source", "final/0030.png": b"end", "qa/back.db": b"sqlite"}
        for k, b in data.items():
            f = self.root/k
            f.parent.mkdir(exist_ok=True)
            f.write_bytes(b)
        before = {k: (self.root/k).stat().st_mtime_ns for k in data}
        p = collect([self.row])["projects"][0]
        self.assertEqual(p["files"], 6)
        self.assertEqual(p["duplicates"], 10)
        self.assertTrue(p["duplicatesChecked"])
        self.assertNotIn("整理候选", {b["status"] for b in p["batches"]})
        self.assertTrue(all(b["status"] == "保护" for b in p["batches"] if b["category"] != "通用文件"))
        self.assertEqual(before, {k: (self.root/k).stat().st_mtime_ns for k in data})
        item = next(b for b in p["batches"] if b["category"] == "通用文件" and b["count"] == 2)
        receipt = dict(stamp=item["stamp"], closed=True, idle=True, dependenciesChecked=True,
                       task="旧任务完成", keep="two/a.tmp")
        def candidates(**diff):
            row = {**self.row, "receipts": {item["id"]: {**receipt, **diff}}}
            return [b for b in collect([row])["projects"][0]["batches"] if b["status"] == "整理候选"]
        self.assertEqual(len(candidates()), 1)
        for diff in (dict(closed=False), dict(stamp="x"), dict(keep="elsewhere"),
                     dict(idle=False), dict(dependenciesChecked=False)):
            self.assertFalse(candidates(**diff))
        (self.root/"two/a.tmp").write_bytes(b"edit")
        self.assertFalse(candidates())

    def test_one_retained_path_cannot_cover_different_digests(self):
        for name in ("left", "right"):
            folder = self.root/name
            folder.mkdir()
            for item in ("a.tmp", "b.tmp"):
                (folder/item).write_text(item)
        p = collect([self.row])["projects"][0]
        b = next(b for b in p["batches"] if b["title"].startswith("同内容副本"))
        self.assertEqual(b["count"], 4)
        note = dict(stamp=b["stamp"], closed=True, idle=True, dependenciesChecked=True,
                    task="任务完成", keep=b["samples"][0])
        row = {**self.row, "receipts": {b["id"]: note}}
        self.assertNotIn("整理候选", {x["status"] for x in collect([row])["projects"][0]["batches"]})

    def test_invalid_receipts_do_not_abort_other_projects(self):
        bad = {**self.row, "receipts": ["broken"]}
        other = dict(id="paused", label="暂停", state="paused")
        a, b = collect([bad, other])["projects"]
        self.assertIn("未覆盖", a["coverage"])
        self.assertEqual(b["state"], "已暂停")

    def test_empty_not_a_clean_bill(self):
        p = collect([self.row])["projects"][0]
        self.assertIn("空扫描", p["coverage"])
        self.assertFalse(p["duplicatesChecked"])

    def test_alias_cannot_replace_project_snapshot(self):
        import scheduled
        sentinel = self.root / "space.json"
        sentinel.write_bytes(b"untouched")
        outside = self.folder / "outside"
        outside.mkdir()
        alias = outside / ".." / self.root.name
        with self.assertRaises(ValueError):
            scheduled.run([{**self.row, "root": str(alias)}], self.root)
        self.assertEqual(list(self.root.iterdir()), [sentinel])
        self.assertEqual(sentinel.read_bytes(), b"untouched")
        with self.assertRaises(ValueError):
            write_new(alias / "out.json", {}, [self.root])

    def test_desktop_contract_before_publication(self):
        import scheduled
        state = self.folder / "state"
        state.mkdir()
        rows = [dict(id="p" + str(i), label="项" * 178 + "🗂", state="paused") for i in range(100)]
        self.assertEqual(len(scheduled.run(rows, state)["projects"]), 100)
        saved = (state / "space.json").read_bytes()
        for bad in (rows + [self.row], [{**self.row, "label": "项"*181}],
                    [{**self.row, "label": rows[0]["label"] + "x"}],
                    [{**self.row, "host": 42}]):
            with self.assertRaises(ValueError):
                scheduled.run(bad, state)
            self.assertEqual((state / "space.json").read_bytes(), saved)
        with patch("scheduled.read_one", return_value=dict(collect([self.row])["projects"][0],
                   padding="x" * (12 * 1024 * 1024))):
            with self.assertRaises(ValueError):
                scheduled.run([rows[0]], state)
        self.assertEqual((state / "space.json").read_bytes(), saved)

    def test_same_title_does_not_merge_batch_kinds(self):
        import scheduled
        for directory, files in [("通用文件 · bin", ["a.bin", "b.bin"]), ("同内容副本", ["c.bin"])]:
            (self.root/directory).mkdir()
            for name in files:
                (self.root/directory/name).write_bytes(b"same" if len(files) == 2 else b"other")
        state = self.folder/"state"
        state.mkdir()
        for result in (collect([self.row]), scheduled.run([self.row], state)):
            rows = result["projects"][0]["batches"]
            matches = [b for b in rows if b["title"] == "同内容副本 · 通用文件 · bin"]
            self.assertEqual(len(matches), 2)
            self.assertEqual(len({b["id"] for b in rows}), len(rows))

    def test_keep_snapshot_on_invalid_publish(self):
        import scheduled
        (self.root/"item").write_bytes(b"x")
        state = self.folder/"state"
        state.mkdir()
        previous = scheduled.run([self.row], state)
        saved = (state/"space.json").read_bytes()
        project = previous["projects"][0]
        with patch("scheduled._project", return_value=dict(project, batches=project["batches"] * 2)):
            with self.assertRaises(ValueError):
                scheduled.run([self.row], state)
        self.assertEqual(saved, (state/"space.json").read_bytes())
        with patch("scheduled.time.time", return_value=0):
            with self.assertRaises(ValueError):
                scheduled.run([self.row], state)
        self.assertEqual(saved, (state/"space.json").read_bytes())
