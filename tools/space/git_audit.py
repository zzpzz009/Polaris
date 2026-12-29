"""Read-only inventory of a local repository. No cleanup operations."""
import hashlib
import json
import os
from pathlib import Path
import re
import stat
import subprocess
import sys
import time

from inventory import _selectors


KINDS = {
    "merged": ("已合并", "主干已包含分支尖端提交"),
    "equivalent": ("补丁等价", "主干外提交均由 git cherry 确认为等价补丁，无额外合并提交"),
    "covered": ("历史另有承接", "另一条本地非主分支包含完整历史"),
    "independent": ("独有历史", "其他本地分支未覆盖完整历史，未证明补丁全部等价"),
    "unknown": ("历史未核实", "主干或提交证据不足"),
}


def _digest(data):
    return hashlib.sha256(json.dumps(data, sort_keys=True).encode()).hexdigest()


class Missing(Exception):
    pass


def _git(path, *args, deadline):
    remaining = None if deadline is None else deadline - time.monotonic()
    if remaining is not None and remaining <= 0:
        raise Missing("核对超时")
    env = {k: v for k, v in os.environ.items() if not k.startswith("GIT_")}
    env.update(GIT_CONFIG_NOSYSTEM="1", GIT_CONFIG_GLOBAL=os.devnull,
               GIT_TERMINAL_PROMPT="0", GIT_ALLOW_PROTOCOL="", GIT_NO_LAZY_FETCH="1",
               GIT_NO_REPLACE_OBJECTS="1", LC_ALL="C")
    try:
        result = subprocess.run(
            ["git", "--no-optional-locks", "-c", "core.fsmonitor=false",
             "-c", "core.untrackedCache=false", "-c", "core.hooksPath=" + os.devnull,
             "-c", "diff.external=", "-c", "gc.auto=0", *args],
            cwd=path, env=env, stdin=subprocess.DEVNULL, capture_output=True,
            creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0), timeout=remaining)
    except subprocess.TimeoutExpired:
        raise Missing("核对超时") from None
    except OSError:
        raise Missing("Git 或工作目录不可用") from None
    if result.returncode or result.stderr.strip():
        raise Missing(f"Git {args[0]} 失败或警告")
    return result.stdout


def _local(path):
    if not path.is_absolute() or str(path).startswith(("//", "\\\\")) or ".." in path.parts:
        raise Missing("非本机绝对路径")
    if os.name == "nt":
        import ctypes
        if ctypes.windll.kernel32.GetDriveTypeW(str(path.anchor)) != 3:
            raise Missing("外机或非本机固定盘")
    elif sys.platform.startswith("linux"):
        # Reject network mounts before touching the directory itself.
        with open("/proc/self/mountinfo", encoding="utf-8", errors="replace") as mounts:
            for entry in mounts:
                details, backend = entry.split(" - ", 1)
                fs = backend.split()[0]
                if fs in {"nfs", "nfs4", "cifs", "smb3", "9p", "ceph", "autofs", "vboxsf"} or fs.startswith("fuse."):
                    mount = re.sub(r"\\([0-7]{3})", lambda m: chr(int(m[1], 8)), details.split(" ")[4])
                    if path.is_relative_to(mount):
                        raise Missing("外机共享目录未读")
    for item in [*reversed(path.parents), path]:
        info = item.lstat()
        if stat.S_ISLNK(info.st_mode) or getattr(info, "st_file_attributes", 0) & 0x400:
            raise Missing("目录含链接")


def _registered(root, path):
    """Only enter a linked tree if both registration files point at each other."""
    if path == root:
        return
    marker = path / ".git"
    _local(marker)
    if not marker.is_file() or marker.stat().st_size > 8192:
        raise Missing("登记文件异常")
    key, _, dest = marker.read_text(encoding="utf-8").rstrip("\r\n").partition(": ")
    admin = Path(dest)
    if key != "gitdir" or admin.parent != root / ".git" / "worktrees":
        raise Missing("工作树归属不明")
    pointer = admin / "gitdir"
    _local(pointer)
    if not pointer.is_file() or pointer.stat().st_size > 8192 or Path(
            pointer.read_text(encoding="utf-8").rstrip("\r\n")) != marker:
        raise Missing("工作树登记不一致")
    common = admin / "commondir"
    _local(common)
    if not common.is_file() or common.stat().st_size > 8192 or Path(os.path.abspath(
            admin / common.read_text(encoding="utf-8").rstrip("\r\n"))) != root / ".git":
        raise Missing("工作树公共目录不一致")


def _trees(run):
    try:
        return run("worktree", "list", "--porcelain", "-z")
    except Missing:
        # Git before 2.35 only provides line-oriented porcelain.
        raw = run("worktree", "list", "--porcelain")
        if b'worktree "' in raw:
            raise Missing("旧版 Git 无法可靠解析登记路径")
        return raw.replace(b"\n", b"\0")


def _registrations(gitdir, tips):
    # Even "worktree list" can probe linked checkouts to report prunable entries.
    # Read registration records in the main admin directory without following them.
    def read(path):
        _local(path)
        if not path.is_file() or path.stat().st_size > 8192:
            raise Missing("工作树登记异常")
        return path.read_bytes().strip()

    folders = [gitdir]
    linked = gitdir / "worktrees"
    try:
        _local(linked)
    except FileNotFoundError:
        pass
    else:
        folders.extend(sorted(linked.iterdir()))
    rows = []
    for folder in folders:
        primary = folder == gitdir
        ref = read(folder / "HEAD").decode("utf-8")
        branch = ref.removeprefix("ref: refs/heads/") if ref.startswith("ref: refs/heads/") else ""
        head = tips.get(branch, "") if branch else ref
        if not re.fullmatch(r"[a-f0-9]{40}|[a-f0-9]{64}", head):
            raise Missing("工作树提交登记未核实")
        marker = "" if primary else hashlib.sha256(read(folder / "gitdir")).hexdigest()
        rows.append(dict(branch=branch, head=head, detached=not branch, primary=primary,
                         locked=not primary and os.path.lexists(folder / "locked"),
                         registration=_digest([folder.name, marker]), readable=False,
                         modified=None, untracked=None, ignored=None, dirty=None,
                         issue="仅查登记，工作树内容未读"))
    return rows


def _inspect(root, raw, deadline):
    rows = []
    for block in raw.rstrip(b"\0").split(b"\0\0"):
        fields = {}
        for line in block.split(b"\0"):
            key, _, value = line.partition(b" ")
            fields[key] = value.decode("utf-8", "replace")
        if not fields.get(b"worktree"):
            raise Missing("工作树登记为空或不完整")
        path = Path(fields[b"worktree"])
        row = dict(branch=fields.get(b"branch", "").removeprefix("refs/heads/"),
                   head=fields.get(b"HEAD", ""), detached=b"detached" in fields,
                   locked=b"locked" in fields, primary=path == root,
                   readable=False, modified=None, untracked=None, ignored=None, dirty=None,
                   registration=hashlib.sha256(block).hexdigest(), issue="")
        rows.append(row)
        try:
            if b"prunable" in fields or not row["head"] or not int(row["head"], 16):
                raise Missing("工作树离线、登记失效或缺少提交")
            _registered(root, path)
            run = lambda *a: _git(path, *a, deadline=deadline)
            config = run("config", "--name-only", "--list").lower().splitlines()
            if any(k.startswith((b"filter.", b"core.worktree")) for k in config):
                raise Missing("外部过滤器或工作目录重定向未核")
            status = run("status", "--porcelain=v1", "--no-renames", "-z",
                         "--untracked-files=all", "--ignore-submodules=none")
            # Treat an ignored directory as a single stop signal. Descending into
            # it to count children could enumerate a protected runtime store.
            ignored = run("ls-files", "-oz", "--ignored", "--exclude-standard", "--directory")
            tracked = run("ls-files", "-vz")
            if any(f and (f[:1].islower() or f.startswith(b"S ")) for f in tracked.split(b"\0")):
                raise Missing("存在跳过检查的索引项")
            entries = [f for f in status.split(b"\0") if f]
            new = sum(f.startswith(b"?? ") for f in entries)
            row.update(readable=True, modified=len(entries) - new, untracked=new,
                       ignored=ignored.count(b"\0"), dirty=bool(status or ignored),
                       evidence=hashlib.sha256(status + b"\0" + ignored).hexdigest())
        except Missing as error:
            row["issue"] = str(error)
        except (OSError, ValueError):
            row["issue"] = "外机、离线或不可读"
    if sum(t["primary"] for t in rows) != 1:
        raise Missing("主工作树未核对")
    return rows


def _classify(run, main, rows):
    # First propagate an actual descendant down the DAG, children before parents.
    # For equal tips nominate a single owner, never two reciprocal carriers.
    owner = {}
    for branch in rows:
        owner.setdefault(branch["tip"], branch["name"])
    graph = run("rev-list", "--topo-order", "--parents", *owner, "^" + main)
    outside = set()
    for line in graph.decode("ascii").splitlines():
        commit, *parents = line.split()
        outside.add(commit)
        for parent in parents:
            if parent not in outside and commit in owner:
                owner[parent] = owner[commit]
    for branch in rows:
        tip = branch["tip"]
        if tip not in outside:
            branch["kind"] = "merged"
            continue
        lines = run("cherry", main, tip).decode("ascii").splitlines()
        commits = int(run("rev-list", "--count", tip, "^" + main))
        if commits < 1 or any(not s.startswith(("- ", "+ ")) for s in lines):
            raise Missing("等价补丁检查不完整")
        if lines and len(lines) == commits and all(s.startswith("- ") for s in lines):
            # cherry omits merge commits. Matching the complete count excludes these.
            branch["kind"] = "equivalent"
        elif owner[tip] != branch["name"]:
            branch.update(kind="covered", carrier=owner[tip])
        else:
            branch["kind"] = "independent"


def _batches(base, main, rows, trees, issues):
    groups = {}
    for branch in rows:
        groups.setdefault((branch["kind"], branch["status"]), []).append(branch)
    common = [base, main, trees, issues]
    batches = []
    for (kind, status), members in sorted(groups.items()):
        title, reason = KINDS[kind]
        batches.append(dict(
            id="git-" + kind + ("-hold" if status == "保护" else "-check"),
            stamp=_digest([common, members]), category="Git 资产", title="分支 · " + title,
            status=status, count=len(members), bytes=0,
            reason=reason + "。分支数不代表可释放空间。",
            keep="保留主干、承接分支、独有历史和关联工作树",
            missing="任务收尾、待审和续作依赖未核实" + ("，盘点证据不全" if issues else ""),
            trace="过程可查，仅核对本地引用和提交",
            samples=[r["name"] + (" → " + r["carrier"] if r["carrier"] else "") for r in members]))
    for dirty, title in [(True, "有改动、锁定或未读"), (False, "未发现改动")]:
        members = [t for t in trees if (t["dirty"] is not False or t["locked"]) == dirty]
        if members:
            samples = []
            for t in members:
                name = t["branch"] or "分离检出 " + t["head"][:10]
                counts = t["issue"] or "修改 {modified}，未跟踪 {untracked}，忽略路径 {ignored}".format(**t)
                samples.append(name + ("（锁定）" if t["locked"] else "") + " · " + counts)
            batches.append(dict(
                id="git-trees-" + ("hold" if dirty else "clean"), stamp=_digest([common, members]),
                category="Git 资产", title="工作树 · " + title, status="保护", count=len(members),
                bytes=0, reason="工作树可能仍在使用，提交历史不足以还原本地状态",
                keep="保留原工作树及全部本地文件", missing="需核对用途和依赖",
                trace="状态可查，未演练恢复", samples=samples))
    return batches


def audit(root: Path, base: str = "master", *, deadline=None, exclude=(),
          all_worktrees_authorized=False) -> dict:
    """Inspect checkout contents only for a separate, fully authorized audit."""
    root = Path(root).absolute()
    gitdir = root / ".git"
    metadata_only = all_worktrees_authorized is not True or bool(exclude)

    def run(*args):
        if metadata_only:
            return _git(gitdir, "--bare", "-c", "core.bare=true", *args, deadline=deadline)
        return _git(root, *args, deadline=deadline)

    rows, trees, issues = [], [], []
    main = ""
    summary = dict(objects=0, object_bytes=0, objects_verified=False)
    try:
        if any(not parts or parts[0].rstrip(" .") == ".git" for parts in _selectors(exclude)):
            raise Missing("排除范围涉及仓库登记")
        _local(gitdir)
        if not gitdir.is_dir():
            raise Missing("需要原机主工作树")
        if metadata_only:
            # A local include can make even a bare ref query open a worktree file.
            # A commondir file can redirect config, objects and refs together.
            # Do not let Git open it, even if the target is missing or unreadable.
            try:
                (gitdir / "commondir").lstat()
            except FileNotFoundError:
                pass
            else:
                raise Missing("Git 公共目录另有指向")
            for name in ("objects", "refs"):
                _local(gitdir / name)
            config = gitdir / "config"
            _local(config)
            if (not config.is_file() or config.stat().st_size > 1024 * 1024 or
                    re.search(rb"(?i)\[\s*include|\bworktree\s*=", config.read_bytes()) or
                    os.path.lexists(gitdir / "config.worktree") or
                    os.path.lexists(gitdir / "objects" / "info" / "alternates")):
                raise Missing("仓库配置可能越过登记范围")
        refs = ("for-each-ref", "--sort=refname", "--format=%(refname)%09%(objectname)", "refs/heads/")
        raw = run(*refs)
        if not raw:
            issues.append("未读到本地分支")
        tips = dict(line.removeprefix("refs/heads/").split("\t") for line in raw.decode().splitlines())
        rows = [dict(name=name, tip=tip, kind="unknown", carrier="") for name, tip in tips.items()
                if name != base]
        if metadata_only:
            trees = _registrations(gitdir, tips)
            issues.append("仅核对分支历史与工作树登记，工作树内容未读")
        else:
            raw_trees = _trees(run)
            trees = _inspect(root, raw_trees, deadline)
            if any(not t["readable"] for t in trees):
                issues.append("部分工作树未读")
        if base not in tips:
            raise Missing("缺少本地主干")
        main = tips[base]
        if run("rev-parse", "--is-shallow-repository").strip() != b"false":
            raise Missing("浅克隆历史不完整")
        _classify(run, main, rows)
        args = ("--objects", *set(tips.values()), "^" + main)
        size = int(run("rev-list", "--disk-usage", *args))
        objects = int(run("rev-list", "--count", *args))
        changed = _registrations(gitdir, tips) != trees if metadata_only else _trees(run) != raw_trees
        if run(*refs) != raw or changed:
            raise Missing("核对时引用或工作树有变化")
        summary.update(objects=objects, object_bytes=size, objects_verified=True)
    except Missing as error:
        issues.append(str(error))
    except (OSError, ValueError):
        issues.append("目录或 Git 证据不可用")
    if not summary["objects_verified"]:
        # Never publish partial classifications from different reference snapshots.
        for r in rows:
            r.update(kind="unknown", carrier="")
    owners = {r["carrier"] for r in rows} | {t["branch"] for t in trees}
    for r in rows:
        r["protected"] = bool(issues or r["name"] in owners or r["kind"] in ("unknown", "independent"))
        r["status"] = "保护" if r["protected"] else "待核"
    summary.update({kind: sum(r["kind"] == kind for r in rows) for kind in KINDS})
    summary.update(worktrees=len(trees), attached=sum(not t["primary"] for t in trees),
                   detached=sum(t["detached"] for t in trees), unread=sum(not t["readable"] for t in trees))
    amount = (f'{summary["objects"]} 个对象，磁盘表示约 {summary["object_bytes"]} 字节'
              if summary["objects_verified"] else "未核实")
    coverage = (("未完整覆盖，" + "，".join(issues)) if issues else "原机登记工作树已核对")
    coverage += (f"。本地非主分支 {len(rows)} 条，工作树 {len(trees)} 棵，含分离检出 {summary['detached']} 棵。"
                 f"相对主干新增{amount}。未计远端引用、标签和回收条件，可释放量待核。")
    return dict(summary=summary, coverage=coverage, branches=rows, worktrees=trees,
                batches=_batches(base, main, rows, trees, issues))
