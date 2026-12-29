import json
import os
from pathlib import Path
import subprocess
import tempfile
import time
import unittest
from unittest.mock import patch

from git_audit import audit


class GitAuditTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.folder = Path(tmp.name).resolve()
        self.root = self.folder / "src"
        self.root.mkdir()
        self.git("init", "-q", "-b", "master")
        self.git("config", "user.name", "Sample")
        self.git("config", "user.email", "sample@example.invalid")
        self.commit("first", "base")
        self.git("branch", "old")

    def git(self, *args):
        env = {k: v for k, v in os.environ.items() if not k.startswith("GIT_")}
        env.update(GIT_CONFIG_GLOBAL=os.devnull, GIT_CONFIG_NOSYSTEM="1",
                   GIT_ALLOW_PROTOCOL="", GIT_TERMINAL_PROMPT="0")
        return subprocess.run(["git", *args], cwd=self.root, env=env,
                              capture_output=True, check=True, timeout=15,
                              creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0)).stdout.strip()

    def commit(self, file, text):
        (self.root / file).write_text(text, encoding="utf-8")
        self.git("add", "--", file)
        self.git("commit", "-qm", text)

    def test_histories_and_evidence(self):
        self.git("switch", "-qc", "copy")
        self.commit("change", "second")
        self.git("switch", "-q", "master")
        self.commit("else", "unrelated")
        self.git("cherry-pick", "copy")
        self.git("switch", "-qc", "extra")
        self.git("merge", "-q", "--no-ff", "copy", "-m", "preserve merge")
        self.git("switch", "-qc", "part", "old")
        self.commit("part", "third")
        self.git("switch", "-qc", "full")
        self.commit("full", "fourth")
        self.git("branch", "twin")
        self.git("switch", "-q", "master")
        result = audit(self.root, all_worktrees_authorized=True)
        rows = {b["name"]: b for b in result["branches"]}
        self.assertEqual({name: row["kind"] for name, row in rows.items()}, {
            "old": "merged", "copy": "equivalent", "extra": "independent",
            "part": "covered", "full": "independent", "twin": "covered"
        }, result["coverage"])
        for branch in ("part", "twin"):
            self.assertEqual(rows[branch]["carrier"], "full")
        self.assertTrue(rows["full"]["protected"])
        self.assertTrue(result["summary"]["objects_verified"], result["coverage"])
        self.assertGreater(result["summary"]["objects"], 0)
        self.assertGreater(result["summary"]["object_bytes"], 0)
        self.assertNotIn(str(self.folder).replace("\\", "/"), json.dumps(result))
        for batch in result["batches"]:
            self.assertRegex(batch["stamp"], "^[0-9a-f]{64}$")
            self.assertIn(batch["status"], ["保护", "待核"])
            self.assertEqual(batch["category"], "Git 资产")
            self.assertTrue(batch["count"] > 0)

    def test_ignored_directory_is_one_boundary(self):
        self.commit(".gitignore", "excluded/\n")
        child = self.root / "excluded"
        child.mkdir()
        for i in ("a", "b"):
            (child / i).write_bytes(b"fixture")
        result = audit(self.root, all_worktrees_authorized=True)
        self.assertEqual(result["worktrees"][0]["ignored"], 1)

    def test_restricted_repository_uses_only_git_metadata(self):
        restricted = self.root / "restricted"
        restricted.mkdir()
        self.commit("restricted/tracked", "tracked")
        self.commit(".gitignore", "*.cache\n")
        self.git("switch", "-qc", "unique")
        self.commit("change", "unique")
        self.git("switch", "-q", "master")
        linked = restricted / "linked"
        self.git("worktree", "add", "-q", str(linked), "old")
        self.git("worktree", "lock", str(linked))
        self.git("worktree", "add", "-q", "--detach", str(self.folder / "outside"))
        for path in ("tracked", "new", "ignored.cache", "linked/first", "linked/new"):
            (restricted / path).write_text("private")
        with patch("git_audit.subprocess.run", wraps=subprocess.run) as calls:
            result = audit(self.root, exclude=["restricted"])
        self.assertTrue(calls.call_count)
        for call in calls.call_args_list:
            cmd = call.args[0]
            self.assertEqual(call.kwargs["cwd"], self.root / ".git")
            self.assertIn("--bare", cmd)
            self.assertFalse({"status", "ls-files", "worktree"} & set(cmd))
        self.assertEqual(result["summary"]["merged"], 1, result["coverage"])
        self.assertEqual(result["summary"]["independent"], 1)
        self.assertTrue(result["summary"]["objects_verified"])
        self.assertEqual(result["summary"]["unread"], 3)
        self.assertEqual(result["summary"]["detached"], 1)
        trees = {t["branch"]: t for t in result["worktrees"]}
        self.assertTrue(trees["old"]["locked"])
        self.assertTrue(trees["master"]["primary"])
        for t in trees.values():
            self.assertFalse(t["readable"])
            self.assertIn("工作树内容未读", t["issue"])
            for key in ("dirty", "untracked", "ignored", "modified"):
                self.assertIsNone(t[key])
        self.assertTrue(all(b["status"] == "保护" for b in result["batches"]))
        (restricted / "new").rename(restricted / "moved")
        self.assertEqual(result, audit(self.root, exclude=["restricted"], all_worktrees_authorized=True))

    def test_worktree_config_switch_without_external_config(self):
        self.git("config", "extensions.worktreeConfig", "true")
        self.assertTrue(audit(self.root, exclude=["restricted"])["summary"]["objects_verified"])
        (self.root / ".git" / "config.worktree").write_text("[include]\n path = ../restricted/config\n")
        with patch("git_audit._git", side_effect=AssertionError):
            self.assertIn("配置", audit(self.root, exclude=["restricted"])["coverage"])

    def test_excluded_repo_metadata_does_not_start_git(self):
        with patch("git_audit._git", side_effect=AssertionError):
            for entry in (".", ".GiT", ".git/objects"):
                result = audit(self.root, exclude=[entry])
                self.assertIn("未完整覆盖", result["coverage"])
                self.assertFalse(result["summary"]["objects_verified"])
        self.git("config", "include.path", "../restricted/config")
        with patch("git_audit._git", side_effect=AssertionError):
            self.assertIn("配置", audit(self.root, exclude=["restricted"])["coverage"])

    def test_worktrees(self):
        self.commit(".gitignore", "*.cache\n")
        linked = self.folder / "linked"
        detached = self.folder / "detached"
        self.git("worktree", "add", "-q", str(linked), "old")
        self.git("worktree", "lock", str(linked))
        self.git("worktree", "add", "-q", "--detach", str(detached))
        (linked / "first").write_text("dirty", encoding="utf-8")
        (linked / "new").write_text("local", encoding="utf-8")
        (detached / "ignored.cache").write_text("keep", encoding="utf-8")
        indices = list((self.root / ".git").rglob("index"))
        before = {p: p.stat().st_mtime_ns for p in indices}
        result = audit(self.root, all_worktrees_authorized=True)
        self.assertEqual(result["summary"]["worktrees"], 3, result["coverage"])
        self.assertEqual(result["summary"]["detached"], 1)
        trees = {t["branch"]: t for t in result["worktrees"]}
        self.assertTrue(trees["old"]["locked"])
        self.assertEqual(trees["old"]["untracked"], 1, trees)
        self.assertEqual(trees["old"]["modified"], 1)
        self.assertTrue(trees[""]["dirty"])
        self.assertEqual(trees[""]["ignored"], 1)
        self.assertTrue(result["branches"][0]["protected"])
        self.assertEqual(before, {p: p.stat().st_mtime_ns for p in indices})
        stamps = [r["stamp"] for r in result["batches"]]
        repeated = audit(self.root, all_worktrees_authorized=True)
        self.assertEqual(stamps, [r["stamp"] for r in repeated["batches"]])
        (linked / "new").rename(linked / "changed")
        updated = audit(self.root, all_worktrees_authorized=True)
        self.assertNotEqual(stamps, [r["stamp"] for r in updated["batches"]])

    def test_offline(self):
        linked = self.folder / "linked"
        self.git("worktree", "add", "-q", str(linked), "old")
        linked.rename(self.folder / "gone")
        result = audit(self.root, all_worktrees_authorized=True)
        self.assertEqual(result["summary"]["unread"], 1, result)
        self.assertTrue(all(b["status"] == "保护" for b in result["batches"]))
        self.assertIn("未读", result["coverage"])

    def test_missing_main(self):
        result = audit(self.root, "absent")
        self.assertIn("缺少本地主干", result["coverage"])
        self.assertEqual(result["summary"]["unknown"], 2)
        self.assertTrue(all(b["status"] == "保护" for b in result["batches"]))

    def test_replaced_registration(self):
        linked = self.folder / "linked"
        self.git("worktree", "add", "-q", str(linked), "old")
        (linked / ".git").rename(linked / "saved")
        (linked / ".git").write_text("gitdir: " + self.root.as_posix() + "/.git\n", encoding="utf-8")
        result = audit(self.root, all_worktrees_authorized=True)
        self.assertEqual(result["summary"]["unread"], 1)
        self.assertTrue(result["branches"][0]["protected"])
        self.assertTrue(all(r["status"] == "保护" for r in result["batches"]))

    def test_filter_and_index_flags(self):
        self.git("update-index", "--assume-unchanged", "first")
        result = audit(self.root, all_worktrees_authorized=True)
        self.assertEqual(result["summary"]["unread"], 1)
        self.assertIn("索引", result["worktrees"][0]["issue"])
        self.git("config", "filter.sample.clean", "false")
        result = audit(self.root, all_worktrees_authorized=True)
        self.assertEqual(result["summary"]["unread"], 1)
        self.assertIn("过滤器", result["worktrees"][0]["issue"])
        self.assertTrue(result["branches"][0]["protected"])

    def test_deadline_and_not_a_repository(self):
        self.assertIn("超时", audit(self.root, deadline=time.monotonic() - 1)["coverage"])
        self.assertIn("未完整覆盖", audit(self.folder)["coverage"])

    def test_moving_reference_invalidates_history(self):
        import git_audit
        self.git("switch", "-qc", "unique")
        self.commit("local", "new")
        self.git("switch", "-q", "master")
        stable = audit(self.root)
        self.assertEqual(stable["summary"]["independent"], 1)
        original = git_audit._git
        def move(path, *args, **kwargs):
            if "--topo-order" in args:
                self.git("branch", "-f", "unique", "master")
            return original(path, *args, **kwargs)
        with patch("git_audit._git", side_effect=move):
            changed = audit(self.root)
        self.assertIn("有变化", changed["coverage"])
        self.assertFalse(changed["summary"]["objects_verified"])
        self.assertEqual(changed["summary"]["merged"], 0)
        self.assertTrue(all(b["kind"] == "unknown" and b["protected"] for b in changed["branches"]))


if __name__ == "__main__":
    unittest.main()
