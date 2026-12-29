"""Read-only, local project inventory. No path is a disposal recommendation."""

import hashlib
import os
import re
import stat
import time
from collections import defaultdict
from dataclasses import dataclass
from pathlib import Path, PureWindowsPath


_PRIVATE = {
    ".git", ".svn", ".hg", ".ssh", ".gnupg", ".aws", ".azure", ".kube",
    ".docker", ".config", ".codex", ".npmrc", ".pypirc", ".netrc", ".envrc",
    "auth.json", "service-account.json", "client_secret.json", "known_hosts",
    ".git-credentials", "system volume information", "$recycle.bin", "windows",
    "program files", "program files (x86)", "programdata",
    "pgdata", "pg_wal", "mysql", "datadir", "dbdata", "mongodb", "redis",
    "pagefile.sys", "hiberfil.sys", "swapfile.sys",
}
_SECRET = re.compile(
    r"(^|[._ -])(?:env|secrets?|tokens?|credentials?|passwords?|passwd|keys?|"
    r"api[_-]?key|private[_-]?key|id_(?:rsa|dsa|ecdsa|ed25519)|sensitive|"
    r"prod(?:uction)?|live|shared|(?:real|prod|live|user)[-_ ]?data)(?:[._ -]|$)"
    r"|密钥|私钥|密码|凭据|敏感|生产|真实数据|实库|正式库|共享资料|共享数据"
    r"|\.(?:pem|pfx|p12|jks|keystore|kdbx|ppk|crt|cer)(?:\.|$)"
)
_DATABASE = re.compile(
    r"(^|[._ -])(?:db\d*|sqlite\d*|sql|dump|bak|backup[s]?|mdf|ndf|ldf|"
    r"mdb|accdb|dbf|ibd|rdb|aof|wal|shm|journal|pgdump|duckdb|databases?|"
    r"rollback|snapshots?|dbbackup|pgbackup)(?:[._ -]|$)|数据库|备份|回滚"
)
_ACTIVE = re.compile(
    r"(^|[._ -])(?:active|current|wip|delivery|deliverables?|final|release|"
    r"checkpoint[s]?|originals?|sources?|master|review|approved|print)([._ -]|$)"
    r"|续作|交付|在用|进行中|待审|待选|定稿|终稿|最终|断点|原件|源文件|成品"
)
_SOURCE = set("blend blend1 skp skb dwg dxf rvt rfa rhino 3dm max psd psb ai c4d fbx obj ifc hip ma mb prproj aep".split())
_IMAGE = set("png jpg jpeg tif tiff exr bmp webp dpx tga heic avif".split())
_MEDIA = _SOURCE | _IMAGE | set("mp4 mov avi mkv webm mxf wav flac mp3 glb gltf".split())
_DB, _ART, _OTHER = "数据库及备份", "设计与媒体", "通用文件"


def _selectors(paths):
    if isinstance(paths, (str, Path)):
        paths = (paths,)
    selected = set()
    for path in paths:
        p = PureWindowsPath(path)
        if not str(path) or p.anchor or ".." in p.parts or ":" in str(path):
            raise ValueError("保护与排除范围必须为根内相对路径")
        if "~" in str(path):
            raise ValueError("保护与排除范围须使用完整长名，不接受含波浪号的短名或别名")
        if any(part.endswith((" ", ".")) for part in p.parts):
            raise ValueError("保护与排除路径不能以空格或点结尾")
        selected.add(tuple(part.casefold() for part in p.parts))
    return selected


def _private(name):
    name = name.casefold().rstrip(" .")
    return name in _PRIVATE or _SECRET.search(name)


def _linked(info):
    # Junctions, cloud placeholders and offline files must not be hydrated.
    return stat.S_ISLNK(info.st_mode) or getattr(info, "st_file_attributes", 0) & (
        stat.FILE_ATTRIBUTE_REPARSE_POINT | stat.FILE_ATTRIBUTE_OFFLINE
    )


def _identity(info):
    return (info.st_dev, info.st_ino, info.st_nlink, info.st_size,
            info.st_mtime_ns, info.st_ctime_ns, info.st_mode)


@dataclass(slots=True)
class _File:
    rel: str
    identity: tuple
    category: str
    kind: str
    protected: bool
    digest: str = ""

    @property
    def size(self):
        return self.identity[3]


def _classify(path, rel, info, protected, database):
    name = rel.casefold()
    suffix = path.suffix[1:].casefold()
    if database:
        if re.search(r"rollback|回滚", name):
            kind = "回滚"
        elif re.search(r"verify|validation|验证", name):
            kind = "验证"
        elif re.search(r"test|fixture|测试", name):
            kind = "测试"
        else:
            kind = "用途待核"
        # A database, its sidecars and backups have separate retention evidence.
        return _File(rel, _identity(info), _DB, f"{kind} · {path.name}", True)
    if suffix in _SOURCE:
        kind = "设计源文件"
        protected = True
    elif suffix in _IMAGE and (frame := re.search(r"\d{3,}$", path.stem)):
        kind = f"帧序列 {path.stem[:frame.start()]}*.{suffix}"
    elif suffix in _MEDIA:
        kind = f"影像与媒体 · {suffix}"
    else:
        kind = ("大文件" if info.st_size >= 100 * 1024**2 else "通用文件") + f" · {suffix or '无扩展名'}"
    active = any(_ACTIVE.search(part) for part in name.split("/"))
    return _File(rel, _identity(info), _ART if suffix in _MEDIA else _OTHER,
                 kind, protected or active or info.st_nlink != 1)


def _match(path, identity):
    info = path.lstat()
    return not _linked(info) and _identity(info) == identity


def _safe_parents(path, folders):
    # Check from the root down so a swapped parent stops traversal immediately.
    for parent in reversed(path.parents):
        info = parent.lstat()
        if (_linked(info) or not stat.S_ISDIR(info.st_mode)
                or (info.st_dev, info.st_ino) != folders[parent]):
            return False
    return True


def _hash(path, entry, folders, expired):
    if not _safe_parents(path, folders) or not _match(path, entry.identity):
        return ""
    flags = os.O_RDONLY | getattr(os, "O_NOFOLLOW", 0) | getattr(os, "O_BINARY", 0)
    flags |= getattr(os, "O_NONBLOCK", 0)
    digest = hashlib.sha256()
    with os.fdopen(os.open(path, flags), "rb") as stream:
        if _identity(os.fstat(stream.fileno())) != entry.identity:
            return ""
        while not expired():
            chunk = stream.read(1024 * 1024)
            if not chunk:
                if stream.tell() == entry.size and _identity(os.fstat(stream.fileno())) == entry.identity:
                    return digest.hexdigest()
                return ""
            digest.update(chunk)
    return ""


def _batch(key, members, *, duplicate=False, deep=False):
    category, title, status = key
    # Stable identity for the local mark, separate stamp for invalidation.
    stable = hashlib.sha256(repr(key).encode("utf-8", "surrogatepass")).hexdigest()
    stamp = hashlib.sha256((stable + str(deep)).encode())
    members.sort(key=lambda f: (-f.size, f.rel))
    for item in members:
        stamp.update(repr((item.rel, item.identity, item.digest)).encode("utf-8", "surrogatepass"))
    size = sum(item.size for item in members)
    sample = members[:5]
    reason = "按目录和类型汇总逻辑占用，未核验内容" if not deep else "按目录和类型汇总，仅同大小的合格文件参与内容比对"
    missing = "缺任务完成、路径用途和依赖核对记录"
    if duplicate:
        contents = {f.digest: f.size for f in members}
        extra = size - sum(contents.values())
        reason = f"按全文 SHA-256 分为 {len(contents)} 组，组内相同。额外副本共 {extra} 字节，不能据此认定可释放"
        missing = "逐一核对保留本、旧版相对路径和外部引用"
        # Show both sides of one verified match even for thousands of equal-size frames.
        sample = [f for f in members if f.digest == members[0].digest][:5]
    elif category == _DB:
        reason = "仅查看文件元数据，用途依据路径初分，未打开库或备份"
        missing = "需核实所属环境、保留周期、备份授权和恢复验证"
    if status == "保护" and category != _DB:
        if any(f.identity[2] != 1 for f in members):
            reason += "。含硬链接或链接数不明的路径"
        elif any(f.kind == "设计源文件" for f in members):
            reason += "。含设计源文件，外部依赖未排除"
        else:
            reason += "。含指定保护、活动交付或读数异常的文件"
    return {
        "id": ("copy-" if duplicate else "fs-") + stable[:20], "stamp": stamp.hexdigest(), "category": category,
        "title": title, "status": status, "count": len(members), "bytes": size,
        "reason": reason, "keep": "所有原路径均保留", "missing": missing,
        "trace": "过程可查，仅有本次盘点摘要，未验证还原或续作",
        "samples": [f.rel for f in sample],
        **({"digestGroups": len(contents)} if duplicate else {}),
    }


def _cache_key(entry):
    # Avoid retaining raw project paths in the incremental index.
    return hashlib.sha256(entry.rel.encode("utf-8", "surrogatepass")).hexdigest()


def _version(entry):
    return hashlib.sha256(repr(entry.identity).encode()).hexdigest()


def scan(root: Path, *, deep=False, protect=(), exclude=(), deadline=None, prior=None, record=None):
    """Scan a local tree, with an absolute monotonic deadline.

    The caller must explicitly exclude any private paths the naming rules cannot
    identify. Protection permits hashing eligible files but never disposition.
    """
    excluded, protected = _selectors(exclude), _selectors(protect)
    root = Path(root).absolute()
    entries, folders = [], {}
    stats = dict.fromkeys(("dirs", "excluded", "sensitive", "links", "volumes",
                           "hardlinks", "unread", "changed", "metadata_only",
                           "special", "hashed", "reused", "timed_out", "total_batches"), 0)

    def expired():
        if deadline is not None and time.monotonic() >= deadline:
            stats["timed_out"] = 1
        return bool(stats["timed_out"])

    def unavailable(info):
        if not _linked(info):
            return False
        # An offline entry can be a reparse point too. It is missing coverage,
        # unlike ordinary links, which are always outside the scan scope.
        offline = getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_OFFLINE
        stats["unread" if offline else "links"] += 1
        return True

    def prepare():
        if () in excluded:
            stats["excluded"] += 1
            return False
        if root == root.parent or ".." in root.parts or root.drive.startswith("\\\\"):
            stats["volumes"] += 1
            return False
        if os.name == "nt":
            import ctypes
            if ctypes.windll.kernel32.GetDriveTypeW(root.anchor) == 4:  # DRIVE_REMOTE
                stats["volumes"] += 1
                return False
        for parent in (*reversed(root.parents), root):
            if expired():
                return False
            if _private(parent.name) or (parent == root and parent.name.casefold() == "appdata"):
                stats["sensitive"] += 1
                return False
            info = parent.lstat()
            if unavailable(info):
                return False
            if not stat.S_ISDIR(info.st_mode):
                stats["unread"] += 1
                return False
            folders[parent] = (info.st_dev, info.st_ino)
        return True

    def walk():
        if not prepare():
            return
        device = folders[root][0]
        active = () in protected or bool(_ACTIVE.search(root.name.casefold()))
        pending = [(root, (), active, bool(_DATABASE.search(root.name.casefold())))]
        while pending and not expired():
            directory, parts, locked, database = pending.pop()
            try:
                if not _safe_parents(directory / "_", folders):
                    stats["changed"] += 1
                    continue
                if parts:
                    # A .git file marks a linked checkout or submodule. Do not
                    # read its pointer or enumerate this separately owned tree.
                    try:
                        marker = (directory / ".git").lstat()
                    except FileNotFoundError:
                        pass
                    else:
                        if not stat.S_ISDIR(marker.st_mode) or _linked(marker):
                            stats["excluded"] += 1
                            continue
                with os.scandir(directory) as children:
                    stats["dirs"] += 1
                    for child in children:
                        if expired():
                            return
                        key = (*parts, child.name.casefold())
                        if key in excluded:
                            stats["excluded"] += 1
                            continue
                        if _private(child.name) or key[-1] == "appdata":
                            stats["sensitive"] += 1
                            continue
                        path = directory / child.name
                        try:
                            info = path.lstat()
                        except OSError:
                            stats["unread"] += 1
                            continue
                        if unavailable(info):
                            continue
                        if info.st_dev != device:
                            stats["volumes"] += 1
                            continue
                        db = database or bool(_DATABASE.search(key[-1]))
                        keep = locked or key in protected
                        if stat.S_ISDIR(info.st_mode):
                            folders[path] = (info.st_dev, info.st_ino)
                            pending.append((path, key, keep, db))
                        elif stat.S_ISREG(info.st_mode):
                            rel = path.relative_to(root).as_posix()
                            entries.append(_classify(path, rel, info, keep, db))
                            stats["hardlinks"] += int(info.st_nlink != 1)
                            stats["metadata_only"] += int(db)
                        else:
                            stats["special"] += 1
            except OSError:
                stats["unread"] += 1

    try:
        walk()
    except OSError:
        stats["unread"] += 1

    def verify():
        sizes = defaultdict(list)
        for f in entries:
            if f.size and f.category != _DB and f.identity[2] == 1:
                sizes[f.size].append(f)
        by_digest = defaultdict(list)
        for size in sorted(sizes, reverse=True):
            if len(sizes[size]) < 2:
                continue
            for f in sizes[size]:
                if expired():
                    return
                try:
                    old = prior.get(_cache_key(f), "") if prior else ""
                    # Same eligibility and post-read identity checks as a fresh hash.
                    if len(old) == 128 and old[:64] == _version(f):
                        f.digest = old[64:]
                        stats["reused"] += 1
                    else:
                        f.digest = _hash(root / f.rel, f, folders, expired)
                        if expired():
                            return
                        if f.digest:
                            stats["hashed"] += 1
                    if f.digest:
                        by_digest[f.digest].append(f)
                    else:
                        f.protected = True
                        stats["changed"] += 1
                except OSError:
                    f.protected = True
                    stats["unread"] += 1
        # Earlier copies may have changed while hashing later files.
        for group in by_digest.values():
            valid = []
            for f in group:
                if expired():
                    return
                path = root / f.rel
                try:
                    if _safe_parents(path, folders) and _match(path, f.identity):
                        valid.append(f)
                        continue
                    stats["changed"] += 1
                except OSError:
                    stats["unread"] += 1
                f.protected = True
                f.digest = ""
            if len(valid) > 1:
                yield valid

    batches = defaultdict(list)
    copies = defaultdict(list)
    duplicate_bytes = 0
    if deep and not expired():
        for same in verify():
            duplicate_bytes += (len(same) - 1) * same[0].size
            dirs = sorted({Path(f.rel).parent.as_posix() for f in same})
            title = "同内容副本 · " + " ↔ ".join(dirs[:3])
            if len(dirs) > 3:
                title += f" 等 {len(dirs)} 处"
            category = _ART if any(f.category == _ART for f in same) else _OTHER
            status = "保护" if any(f.protected for f in same) else "待核"
            copies[category, title, status].extend(same)
    for f in entries:
        if record is not None:
            record[_cache_key(f)] = _version(f) + f.digest
        title = f"{Path(f.rel).parent.as_posix()} · {f.kind}"
        batches[f.category, title, "保护" if f.protected else "待核"].append(f)
    rows = [_batch(k, v, duplicate=True, deep=True) for k, v in copies.items()]
    rows.extend(_batch(k, v, deep=deep) for k, v in batches.items())
    rows.sort(key=lambda row: (-row["bytes"], row["id"]))
    stats["total_batches"] = len(rows)
    s = stats
    mode = f"同大小候选全文核验 {s['hashed']} 个" if deep else "仅元数据，重复未核验"
    coverage = (
        f"本卷目录 {s['dirs']}，文件 {len(entries)}。排除 {s['excluded']} 项，"
        f"敏感或系统 {s['sensitive']}，链接 {s['links']}，跨卷、远程或卷根 {s['volumes']}，"
        f"特殊文件 {s['special']}。硬链接路径 {s['hardlinks']} 计逻辑量，"
        f"库及备份仅元数据 {s['metadata_only']}。离线或错误未读 {s['unread']}，变化 {s['changed']}。"
        f"{mode}。展示 {min(100, len(rows))}/{len(rows)} 批，批次可能重叠。"
    )
    if not entries:
        coverage += "空扫描，未确认占用。"
    if s["timed_out"]:
        coverage += "超时，余项未覆盖。"
    if s["unread"] or s["changed"]:
        coverage += "读数不完整，需复核。"
    return {"files": len(entries), "bytes": sum(f.size for f in entries),
            "duplicates": duplicate_bytes, "coverage": coverage, "batches": rows[:100],
            "stats": stats}
