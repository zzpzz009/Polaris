"""Produce a local, read-only space report. Output is always a new file."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import socket
import stat
import sys
import time

from git_audit import audit
from inventory import scan


def _check_mounts(path):
    # resolve() cannot distinguish a bind mount from a separate directory.
    # Require an unambiguous local volume, including everything below the root.
    with open("/proc/self/mountinfo", encoding="utf-8", errors="surrogateescape") as mounts:
        # Only ASCII spaces delimit mountinfo fields. Unicode whitespace
        # and undecodable file-name bytes belong to the path.
        records = [line.rstrip("\n").split(" ") for line in mounts]
    for fields in records:
        target = Path(re.sub(r"\\([0-7]{3})", lambda m: chr(int(m[1], 8)), fields[4]))
        if path.is_relative_to(target):
            fs = fields[fields.index("-") + 1]
            if (fields[3] != "/" or fs not in {"ext4", "xfs", "btrfs", "tmpfs", "overlay"}
                    or sum(r[2] == fields[2] and r[3] == "/" for r in records) != 1):
                raise ValueError("目录不是独立可核对的本机卷")
        elif target.is_relative_to(path):
            raise ValueError("范围内存在其他挂载点")


def _local(path):
    if not path.is_absolute() or path == path.parent or ".." in path.parts or str(path).startswith(("//", "\\\\")):
        raise ValueError("只接受本机绝对目录")
    if os.name == "nt":
        import ctypes
        if ctypes.windll.kernel32.GetDriveTypeW(str(path.anchor)) != 3:
            raise ValueError("仅允许本地固定卷")
    elif sys.platform.startswith("linux"):
        _check_mounts(path)


def _check_path(path):
    _local(path)
    for item in [*reversed(path.parents), path]:
        info = item.lstat()
        if (not stat.S_ISDIR(info.st_mode) or stat.S_ISLNK(info.st_mode) or
                getattr(info, "st_file_attributes", 0) & 0x400):
            raise ValueError("目录链接或类型异常")


def _digest(obj):
    return hashlib.sha256(json.dumps(obj, sort_keys=True, ensure_ascii=True).encode()).hexdigest()


def _fits(text, limit):
    # The desktop reader counts UTF-16 code units.
    return isinstance(text, str) and len(text.encode("utf-16-le")) <= limit * 2


def encode_snapshot(doc):
    stamp = doc["generated"]
    if type(stamp) is not int or not 0 < stamp <= 253402214399:
        raise ValueError("盘点时间无效")
    for p in doc["projects"]:
        if len({b["id"] for b in p["batches"]}) != len(p["batches"]):
            raise ValueError("同项目内的批次标识重复")
        if (not _fits(p["coverage"], 4096) or not _fits(p["name"], 180) or
                len(p["batches"]) > 500 or not 0 <= p["duplicates"] <= p["bytes"] < 2**63):
            raise ValueError("项目快照超出桌面端限制")
    data = json.dumps(doc, separators=(",", ":"), ensure_ascii=False, allow_nan=False).encode("utf-8")
    if len(doc["projects"]) > 100 or len(data) > 12 * 1024 * 1024:
        raise ValueError("快照超出桌面端限制")
    return data


def validate(rows):
    if not isinstance(rows, list) or not 1 <= len(rows) <= 100:
        raise ValueError("登记项目应为 1 至 100 个")
    ids, roots = set(), []
    for row in rows:
        if not _fits(row.get("label"), 180) or not isinstance(row.get("host", ""), str):
            raise ValueError("无效的项目名或宿主")
        pid = row["id"]
        if not re.fullmatch(r"[a-z0-9][a-z0-9-]{0,62}", pid) or pid in ids or not row["label"].strip():
            raise ValueError("无效或重复的项目登记")
        ids.add(pid)
        if row.get("root") and row.get("host") == socket.gethostname():
            p = Path(row["root"])
            _local(p)
            p = p.resolve()
            if any(p.is_relative_to(r) or r.is_relative_to(p) for r in roots):
                raise ValueError("本机登记范围交叠")
            roots.append(p)
    return roots


def read_one(row, deadline, *, prior=None, record=None, scheduled=False):
    machine = socket.gethostname()
    host = row.get("host") or "未登记宿主"
    state = {"active": "进行中", "pilot": "单次试点", "paused": "已暂停",
             "archived": "已归档", "clue": "未登记线索"}.get(row.get("state"), "状态待核")
    p = dict(id=row["id"], name=row["label"], host=host, state=state,
             files=0, bytes=0, duplicates=0, duplicatesChecked=False, batches=[], coverage="")
    if row.get("state") != "active" and (scheduled or row.get("state") != "pilot"):
        p["coverage"] = "不在本次授权范围，未扫描，占用未知。"
    elif host != machine:
        p["coverage"] = "等待对应宿主机盘点，未覆盖，占用未知。"
    elif time.monotonic() >= deadline:
        p["coverage"] = "本轮超时，尚未覆盖。"
    else:
        try:
            root = Path(row["root"])
            _check_path(root)
            ident = root.stat()
            args = {}
            for k in ("exclude", "protect"):
                rule = row.get(k, [])
                if not isinstance(rule, list) or not all(isinstance(s, str) for s in rule):
                    raise ValueError("范围格式错误")
                args[k] = rule
            deep = row.get("deep", False) is True
            inv = scan(root, deadline=deadline, deep=deep, prior=prior, record=record, **args)
            p.update({k: inv[k] for k in ("coverage", "files", "bytes", "duplicates", "batches")})
            p["stats"] = inv["stats"]
            stats = inv["stats"]
            p["duplicatesChecked"] = (deep and bool(stats["hashed"] or stats["reused"])
                                      and not any(stats[k] for k in ("unread", "changed", "timed_out")))
            if row.get("base"):
                base = row["base"]
                if not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9._/-]*", base):
                    raise ValueError("无效主干")
                # Project registration never authorizes other checkouts' contents.
                g = audit(root, base, deadline=deadline, exclude=args["exclude"],
                          all_worktrees_authorized=False)
                p["batches"] = g.pop("batches") + p["batches"]
                p["coverage"] += " " + g.pop("coverage")
                p["git"] = g
            # Locally persisted decisions must not follow a moved project or revised policy.
            receipts = row.get("receipts", {})
            if not isinstance(receipts, dict):
                raise ValueError("回执格式错误")
            stamp = [host, {k:v for k,v in row.items() if k != "receipts"},
                     ident.st_dev, ident.st_ino]
            uncertain = any(p["stats"][k] for k in ("unread", "changed", "timed_out"))
            if "git" in p:
                summary = p["git"]["summary"]
                uncertain |= bool(summary["unread"] or not summary["objects_verified"])
            for batch in p["batches"]:
                batch["stamp"] = _digest([stamp, batch])
                # Only a new, explicit closeout tied to the exact observed batch
                # can promote verified general-file copies to a review candidate.
                note = receipts.get(batch["id"])
                if not note or batch["status"] != "待核" or batch["category"] != "通用文件":
                    continue
                if not isinstance(note, dict) or note.get("stamp") != batch["stamp"]:
                    batch["missing"] = "回执版本不一致，请重新核对。"
                elif (not uncertain and deep and row["state"] == "active"
                      and batch.get("digestGroups") == 1
                      and all(note.get(k) is True for k in ("closed","dependenciesChecked","idle"))
                      and all(isinstance(note.get(k), str) and note[k].strip() for k in ("task","keep"))
                      and note["keep"] in batch["samples"]):
                    batch.update(status="整理候选", keep=note["keep"],
                                 reason=batch["reason"] + "。收尾回执：" + note["task"][:100],
                                 missing="仅供复核。再次核对任务状态、所有副本和依赖后另行决定。")
                batch["stamp"] = _digest([batch, note])
        except (ValueError, KeyError, OSError):
            p.update(files=0, bytes=0, duplicates=0, duplicatesChecked=False, batches=[],
                     coverage="项目离线、目录不可读或登记不安全。未覆盖，占用未知。")
    return p


def collect(rows, seconds=2400):
    validate(rows)
    deadline = time.monotonic() + seconds
    result = [read_one(row, deadline) for row in rows]
    return dict(schema=1, generated=int(time.time()), projects=result)


def write_new(path, obj, roots):
    _check_path(path.parent)
    if any(path.parent.resolve().is_relative_to(p) for p in roots):
        raise ValueError("结果目录必须在盘点范围外")
    data = encode_snapshot(obj)
    with path.open("xb") as f:
        f.write(data)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("registry", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--seconds", type=int, default=2400)
    args = parser.parse_args()
    rows = json.loads(args.registry.read_text(encoding="utf-8-sig"))
    roots = validate(rows)
    doc = collect(rows, args.seconds)
    write_new(args.output.absolute(), doc, roots)
    print("projects", len(rows), "files", sum(p["files"] for p in doc["projects"]))


if __name__ == "__main__":
    main()
