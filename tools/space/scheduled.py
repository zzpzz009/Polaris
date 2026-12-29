"""Run one read-only inventory. The host scheduler owns the invocation time."""
import argparse
from contextlib import contextmanager, ExitStack
from datetime import datetime
import hashlib
import json
import os
from pathlib import Path
import socket
import stat
import tempfile
import time

from collect import _check_path, _digest, encode_snapshot, read_one, validate
from inventory import _linked


def _regular(path):
    try:
        info = path.lstat()
    except FileNotFoundError:
        return False
    if not stat.S_ISREG(info.st_mode) or info.st_nlink != 1 or _linked(info):
        raise ValueError("状态文件或登记表不是独立普通文件")
    return True


@contextmanager
def _exclusive(state):
    path = state / "scan.lock"
    with path.open("r+b" if _regular(path) else "x+b") as lock:
        if os.name == "nt":
            import msvcrt
            msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
        else:
            import fcntl
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        yield  # Both locks are released on close, even after a worker crash.


@contextmanager
def _stage(path, data):
    _check_path(path.parent)
    _regular(path)
    f = tempfile.NamedTemporaryFile(dir=path.parent, delete=False)
    tmp = Path(f.name)
    try:
        with f:
            f.write(data)
            f.flush()
            os.fsync(f.fileno())
        yield tmp
    finally:
        tmp.unlink(missing_ok=True)


def _encode(obj):
    return json.dumps(obj, separators=(",", ":"), ensure_ascii=False, allow_nan=False).encode("utf-8")


def _previous(snapshot):
    if not _regular(snapshot):
        return {}
    try:
        data = json.loads(snapshot.read_bytes())
        if data["schema"] == 1:
            return {p["id"]: p["schedule"] for p in data["projects"]}
    except (ValueError, KeyError, TypeError, RecursionError):
        pass
    return {}


def _load(cache, previous, scope, now):
    if _regular(cache) and isinstance(previous, dict) and previous.get("scope") == scope:
        try:
            last = previous["lastFull"]
            raw = cache.read_bytes()
            if (type(last) is int and 0 < last <= now and
                    hashlib.sha256(raw).hexdigest() == previous["index"]):
                index = json.loads(raw)
                if isinstance(index, dict) and index and all(isinstance(s, str) for s in index.values()):
                    return index, last
        except (ValueError, KeyError, TypeError, RecursionError):
            pass
    return {}, 0


def _day(t):
    return datetime.fromtimestamp(t).date()


def _modified(old, new):
    # Compare content only when both scans had a same-size peer and hashed it.
    return old[:64] != new[:64] or (len(old) == len(new) == 128 and old[64:] != new[64:])


def _project(row, state, previous, now, deadline, force, staging, pending):
    if row.get("state") != "active" or row.get("host") != socket.gethostname():
        p = read_one(row, deadline, scheduled=True)
        p["schedule"] = dict(mode="skipped", complete=False, lastFull=0,
                             added=0, modified=0, removed=0, reused=0)
        return p
    cache = state / ("index-" + row["id"] + ".json")
    scope = _digest([1, {k: v for k, v in row.items() if k != "receipts"}])
    old, last = _load(cache, previous, scope, now)
    full = force or not last or previous.get("complete") is not True or (_day(now) - _day(last)).days >= 7
    current = {}
    p = read_one(row, deadline, prior=None if full else old, record=current, scheduled=True)
    stats = p.get("stats", {})
    complete = bool(current and len(current) == p["files"] and time.monotonic() < deadline
                    and not any(stats[k] for k in ("changed", "unread", "timed_out")))
    summary = dict(mode="full" if full else "incremental", complete=complete, scope=scope,
                   lastFull=last, added=0, removed=0, modified=0, reused=stats.get("reused", 0))
    p["schedule"] = summary
    mode = "全量" if full else "增量"
    if complete:
        raw = _encode(current)
        index = hashlib.sha256(raw).hexdigest()
        if not old or previous.get("index") != index:
            pending.append((staging.enter_context(_stage(cache, raw)), cache))
        summary.update(index=index, lastFull=now if full else last,
                       added=sum(k not in old for k in current), removed=sum(k not in current for k in old),
                       modified=sum(k in old and _modified(old[k], v) for k, v in current.items()))
        detail = "新增 {added}、修改 {modified}、移除 {removed}，复用摘要 {reused}。".format(**summary)
    else:
        if old:
            summary["index"] = previous["index"]
        detail = "未覆盖完整范围，保留上次有效索引，下一轮补扫。"
        p.update(files=0, bytes=0, duplicates=0, duplicatesChecked=False, batches=[])
    stamp = datetime.fromtimestamp(summary["lastFull"]).strftime("%Y-%m-%d %H:%M") if summary["lastFull"] else "尚无"
    p["coverage"] = f"{mode}盘点。{detail}最近成功全量 {stamp}。 " + p["coverage"]
    return p


def run(rows, state, *, full=False, seconds=2400):
    roots = validate(rows)
    _check_path(state)
    state = state.resolve(strict=True)
    if any(state.is_relative_to(r) or r.is_relative_to(state) for r in roots):
        raise ValueError("状态目录不能与盘点范围重叠")
    if not 0 <= seconds <= 2400:
        raise ValueError("盘点预算须为 0 至 2400 秒")
    # A linked checkout need not be under a registered root. Its .git marker
    # is usually a plain file. Refuse it and its descendants before any write.
    for folder in (state, *state.parents):
        try:
            (folder / ".git").lstat()
        except FileNotFoundError:
            continue
        raise ValueError("状态目录不能位于 Git 工作树内")
    if not _regular(state / "scan.lock") and any(state.iterdir()):
        raise ValueError("首次盘点需要独立的空状态目录")
    snapshot = state / "space.json"
    with _exclusive(state), ExitStack() as staging:
        previous = _previous(snapshot)
        now = int(time.time())
        deadline = time.monotonic() + seconds
        pending = []
        projects = [_project(row, state, previous.get(row["id"], {}), now, deadline,
                             full, staging, pending) for row in rows]
        expected = [p for row, p in zip(rows, projects) if row.get("state") == "active"]
        complete = bool(expected) and all(p["schedule"]["complete"] for p in expected)
        doc = dict(schema=1, generated=int(time.time()), projects=projects, complete=complete)
        # Publish only a finished file. A crash before any index rename causes
        # a checksum mismatch next time, when a full scan repairs that project.
        with _stage(snapshot, encode_snapshot(doc)) as tmp:
            os.replace(tmp, snapshot)
        for temp, path in pending:
            os.replace(temp, path)
        return doc


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("registry", type=Path)
    parser.add_argument("state", type=Path)
    parser.add_argument("--full", action="store_true")
    parser.add_argument("--seconds", type=int, default=2400)
    args = parser.parse_args()
    file = args.registry.absolute()
    _check_path(file.parent)
    state = args.state.absolute()
    _check_path(state)
    if not _regular(file):
        raise ValueError("登记文件不存在")
    file = file.resolve(strict=True)
    if file.parent.samefile(state) and (file.name.lower() in ("space.json", "scan.lock")
                                       or file.name.lower().startswith("index-")):
        raise ValueError("登记文件不能占用状态路径")
    rows = json.loads(file.read_text(encoding="utf-8-sig"))
    doc = run(rows, state, full=args.full, seconds=args.seconds)
    print("projects", len(rows), "files", sum(p["files"] for p in doc["projects"]), "complete", doc["complete"])
    return 0 if doc["complete"] else 2


if __name__ == "__main__":
    raise SystemExit(main())
