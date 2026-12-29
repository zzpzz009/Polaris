"""Reversible drills on synthetic samples only. No project paths or commands."""

import hashlib
import json
import os
from pathlib import Path
import stat
import sys
import tempfile

_DAY = 86400
_FILES = ("frame-a.bin", "frame-b.bin")


def due(last_daily: int, last_weekly: int, now: int) -> str:
    """A successful weekly pass includes the daily work. Timestamps are Unix seconds."""
    if not last_weekly or now - last_weekly >= 7 * _DAY:
        return "weekly"
    if now - max(last_daily, last_weekly) >= _DAY:
        return "daily"
    return "none"


class _Blocked(Exception):
    pass


def _check(condition, reason):
    if not condition:
        raise _Blocked(reason)


def _digest(data):
    return hashlib.sha256(data).hexdigest()


def _linked(info):
    return stat.S_ISLNK(info.st_mode) or (
        getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT
    )


class _Lab:
    @property
    def root(self):
        return Path(self.temp.name)

    def __init__(self):
        self.temp = tempfile.TemporaryDirectory(prefix="space-drill-")
        self.selection = [("draft", name) for name in _FILES]
        self.state = "finished"
        self.ticket = None
        self.journal_digest = None
        self.verified = False
        for folder in ("draft", "keep", "vault", "older", "tree"):
            (self.root / folder).mkdir()
        for name in _FILES:
            for folder in ("draft", "keep"):
                (self.root / folder / name).write_bytes(name.encode("ascii"))
        (self.root / "older" / "refs.txt").write_bytes(b"../keep/frame-a.bin")
        (self.root / "tree" / "tracked").write_bytes(b"base")
        self.baseline = self._stamp("tree", "tracked")

    def __enter__(self):
        return self

    def __exit__(self, *_):
        self.temp.cleanup()

    def _folder(self, folder):
        _check(folder in ("draft", "keep", "vault", "older", "tree"), "scope")
        path = self.root / folder
        for directory in (self.root, path):
            info = directory.lstat()
            _check(not _linked(info) and stat.S_ISDIR(info.st_mode), "link")
        return path

    def _stamp(self, folder, name):
        _check(name in (*_FILES, "refs.txt", "tracked"), "scope")
        path = self._folder(folder) / name
        info = path.lstat()
        _check(not _linked(info) and stat.S_ISREG(info.st_mode) and info.st_nlink == 1, "link")
        return [info.st_dev, info.st_ino, info.st_mtime_ns, info.st_size, _digest(path.read_bytes())]

    def _scan(self):
        names = sorted(p.name for p in self._folder("draft").iterdir())
        _check(names, "uncovered")
        _check(names == list(_FILES), "incomplete")
        return names

    def _snapshot(self):
        names = self._scan()
        _check(self.selection == [("draft", name) for name in names], "selection")
        _check(self.state == "finished", "state")
        _check(not any(self._folder("vault").iterdir()), "occupied")
        _check([p.name for p in self._folder("tree").iterdir()] == ["tracked"], "dirty")
        tracked = self._stamp("tree", "tracked")
        _check(tracked == self.baseline, "dirty")
        refs = self._stamp("older", "refs.txt")
        lines = (self.root / "older" / "refs.txt").read_text(encoding="utf-8").splitlines()
        _check(lines, "reference")
        for line in lines:
            # Only the known retained paths are safe. Never follow a reference.
            relative = os.path.normcase(os.path.normpath(line.replace("\\", "/")))
            _check(relative in [os.path.normcase(os.path.join("..", "keep", n)) for n in names],
                   "reference")
        items = {}
        for name in names:
            draft, keep = self._stamp("draft", name), self._stamp("keep", name)
            _check(draft[-1] == keep[-1], "different")
            items[name] = {"draft": draft, "keep": keep}
        return {"items": items, "state": self.state, "refs": refs, "tracked": tracked}

    def approve(self):
        self.ticket = None
        self.ticket = self._snapshot()

    def _move(self, name, *, restoring):
        _check(name in _FILES, "scope")
        src, dst = ("vault", "draft") if restoring else ("draft", "vault")
        source, target = self._folder(src) / name, self._folder(dst) / name
        if os.name == "nt":
            source.rename(target)  # Windows rename fails if the destination exists.
        else:
            os.link(source, target, follow_symlinks=False)
            source.unlink()

    def isolate(self, *, interrupt=False):
        approved, self.ticket = self.ticket, None
        _check(approved is not None, "no-approval")
        _check(self._snapshot() == approved, "changed")
        data = json.dumps(approved, sort_keys=True).encode()
        with (self.root / "journal.json").open("xb") as stream:
            stream.write(data)
            stream.flush()
            os.fsync(stream.fileno())
        self.journal_digest = _digest(data)
        for name in _FILES:
            row = approved["items"][name]
            for side in ("draft", "keep"):
                _check(self._stamp(side, name) == row[side], "changed")
            self._move(name, restoring=False)
            if interrupt:
                raise InterruptedError

    def _read_journal(self):
        self._folder("vault")
        journal = self.root / "journal.json"
        info = journal.lstat()
        _check(not _linked(info) and stat.S_ISREG(info.st_mode) and info.st_nlink == 1, "link")
        data = journal.read_bytes()
        _check(_digest(data) == self.journal_digest, "journal")
        return json.loads(data)

    def restore(self):
        # The journal describes expected content only. Paths never come from the journal.
        self.verified = False
        rows = self._read_journal()["items"]
        result = {}
        for name in _FILES:
            row = rows[name]
            draft, vault = self._folder("draft") / name, self._folder("vault") / name
            if os.path.lexists(vault):
                _check(self._stamp("vault", name) == row["draft"], "damaged")
                try:
                    self._move(name, restoring=True)
                except FileExistsError:
                    result[name] = "conflict"
                    continue
                result[name] = "restored"
            else:
                result[name] = "in-place"
            _check(self._stamp("draft", name) == row["draft"], "damaged")
            _check(self._stamp("keep", name) == row["keep"], "changed")
        self.verified = "conflict" not in result.values()
        return result

    def trace(self):
        """Evidence levels for this fixture only. Retest both copies and dependencies."""
        try:
            current = self._snapshot()
            if self.journal_digest:
                _check(current == self._read_journal(), "stale")
        except (OSError, UnicodeError, _Blocked):
            return "record-only"
        return "resumable" if self.verified else "recoverable"


class _Trigger:
    def __init__(self):
        self.daily = self.weekly = 0
        self.uncovered = False

    def tick(self, now, scan):
        mode = due(self.daily, self.weekly, now)
        if mode == "none":
            return mode
        try:
            _check(scan(mode), "uncovered")
        except (OSError, _Blocked):
            self.uncovered = True
            return "uncovered"
        self.uncovered = False
        self.daily = now
        if mode == "weekly":
            self.weekly = now
        return mode


def _reject(case):
    expected = {
        "keep_selected": "selection", "swapped": "changed", "junction": "link",
        "old_reference": "reference", "dirty_tree": "dirty", "empty_scan": "uncovered",
        "changed_state": "state",
    }[case]
    with _Lab() as lab:
        lab.approve()
        draft = lab.root / "draft"
        if case == "keep_selected":
            lab.selection.append(("keep", _FILES[0]))
        elif case == "swapped":
            # Same bytes, same mtime, new file identity.
            target = lab.root / "keep" / _FILES[1]
            replacement = lab.root / "replacement"
            replacement.write_bytes(target.read_bytes())
            ts = target.stat().st_mtime_ns
            os.utime(replacement, ns=(ts, ts))
            replacement.replace(target)
        elif case in ("junction", "empty_scan"):
            other = draft.rename(lab.root / "other")
            if case == "empty_scan":
                draft.mkdir()
            elif os.name == "nt":
                import _winapi
                _winapi.CreateJunction(str(other), str(draft))
            else:
                draft.symlink_to(other, target_is_directory=True)
            draft = other
        elif case == "old_reference":
            (lab.root / "older" / "refs.txt").write_bytes(b"..\\draft\\frame-b.bin")
        elif case == "dirty_tree":
            (lab.root / "tree" / "tracked").write_bytes(b"edited")
        elif case == "changed_state":
            lab.state = "paused"
        try:
            lab.isolate()
        except _Blocked as exc:
            _check(str(exc) == expected, "wrong-reason")
        else:
            raise AssertionError("accepted")
        _check(not any((lab.root / "vault").iterdir()), "unexpected-move")
        for folder in (draft, lab.root / "keep"):
            for name in _FILES:
                _check((folder / name).read_bytes() == name.encode("ascii"), "unexpected-write")
        try:
            lab.isolate()
        except _Blocked as exc:
            _check(str(exc) == "no-approval", "ticket")
        else:
            raise AssertionError("approval-reused")
        return {"blocked": expected, "moved": 0, "approval": "expired"}


def _recover(case):
    with _Lab() as lab:
        lab.approve()
        try:
            lab.isolate(interrupt=case == "interrupted")
        except InterruptedError:
            _check(case == "interrupted", "unexpected-stop")
        moved = sorted(p.name for p in (lab.root / "vault").iterdir())
        _check(moved == (list(_FILES[:1]) if case == "interrupted" else list(_FILES)), "moved")
        for name in moved:
            _check(not os.path.lexists(lab.root / "draft" / name), "not-moved")
        if case == "collision":
            (lab.root / "draft" / _FILES[0]).write_bytes(b"new")
        result = lab.restore()
        expected = ["restored", "restored"]
        if case == "collision":
            expected[0] = "conflict"
            _check((lab.root / "draft" / _FILES[0]).read_bytes() == b"new", "overwritten")
            _check((lab.root / "vault" / _FILES[0]).read_bytes() == _FILES[0].encode(), "lost")
        elif case == "interrupted":
            expected[1] = "in-place"
        _check(list(result.values()) == expected, "reconciliation")
        return {"moved": len(moved), "items": result}


def _trace():
    with _Lab() as lab:
        grades = [lab.trace()]
        lab.approve()
        lab.isolate()
        lab.restore()
        grades.append(lab.trace())
        (lab.root / "keep" / _FILES[0]).write_bytes(b"stale")
        grades.append(lab.trace())
        _check(grades == ["recoverable", "resumable", "record-only"], "trace")
        return {"grades": grades}


def _schedule():
    with _Lab() as lab:
        clock = _Trigger()
        calls = []
        seen = {}
        checked = []

        def scan(mode):
            calls.append(mode)
            if len(calls) == 3:
                raise TimeoutError
            names = lab._scan()
            mtimes = {name: (lab.root / "draft" / name).stat().st_mtime_ns for name in names}
            changed = [n for n in names if mode == "weekly" or mtimes[n] != seen.get(n)]
            for name in changed:
                lab._stamp("draft", name)
            seen.update(mtimes)
            checked.append(changed)
            return names

        runs = [clock.tick(_DAY, scan), clock.tick(_DAY, scan)]
        changed = lab.root / "draft" / _FILES[0]
        ts = seen[_FILES[0]] + 2_000_000_000
        os.utime(changed, ns=(ts, ts))
        runs.extend(clock.tick(day * _DAY, scan) for day in (2, 2, 8))
        _check(clock.uncovered and clock.weekly == _DAY and clock.daily == 2 * _DAY, "coverage")
        runs.append(clock.tick(8 * _DAY, scan))
        _check(runs == ["weekly", "none", "daily", "none", "uncovered", "weekly"], "runs")
        _check(calls == ["weekly", "daily", "weekly", "weekly"] and not clock.uncovered, "calls")
        _check(checked == [list(_FILES), [_FILES[0]], list(_FILES)], "scope")
        return {"attempts": calls, "results": runs, "checked": checked}


def main():
    if len(sys.argv) != 1:
        print(json.dumps({"error": "no arguments allowed"}))
        return 2
    results = {}
    for case in ("normal", "keep_selected", "swapped", "junction", "old_reference",
                 "interrupted", "collision", "dirty_tree", "empty_scan", "changed_state",
                 "trace", "schedule"):
        try:
            if case in ("normal", "interrupted", "collision"):
                detail = _recover(case)
            elif case == "schedule":
                detail = _schedule()
            elif case == "trace":
                detail = _trace()
            else:
                detail = _reject(case)
            results[case] = {"ok": True, **detail}
        except Exception as exc:
            results[case] = {"ok": False, "error": str(exc) if isinstance(exc, _Blocked)
                             else type(exc).__name__}
    print(json.dumps(results))
    return int(any(not item["ok"] for item in results.values()))


if __name__ == "__main__":
    sys.exit(main())
