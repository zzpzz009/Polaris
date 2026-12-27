"""Read a bounded view of one desktop-visible worker attempt, without its transcript."""
import json
import os
import re
import stat
from collections import deque
from contextlib import ExitStack, contextmanager
from datetime import datetime, timezone
from itertools import islice


_CLAUDE_TOOLS = {
    'Bash': '执行命令', 'Read': '读取文件', 'Write': '写入文件', 'Edit': '编辑文件',
    'MultiEdit': '编辑文件', 'Glob': '查找文件', 'Grep': '搜索内容', 'Agent': '调用子任务',
    'Task': '调用子任务', 'TodoWrite': '更新待办', 'WebFetch': '读取网页', 'WebSearch': '搜索网页',
}
_CODEX_TOOLS = {
    'command_execution': '执行命令', 'file_change': '修改文件', 'mcp_tool_call': '调用工具',
    'web_search': '搜索网页', 'collab_tool_call': '协作调用',
}
_STEP_BYTES = 128 * 1024
_REPORT_BYTES = 1024 * 1024


def _step_time(value):
    if not isinstance(value, str):
        return None
    match = re.fullmatch(r'([0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2})'
                         r'(?:\.([0-9]{1,9}))?(Z|[+-][0-9]{2}:[0-5][0-9])', value)
    if not match:
        return None
    # Python 3.10 requires a numeric offset and either 3 or 6 fractional digits.
    clock, fraction, zone = match.groups()
    try:
        stamp = clock + '.' + (fraction or '')[:6].ljust(6, '0') + zone.replace('Z', '+00:00')
        return datetime.fromisoformat(stamp).astimezone(timezone.utc)
    except (ValueError, OverflowError):
        return None


def _step_link(info):
    return stat.S_ISLNK(info.st_mode) or (
        os.name == 'nt' and info.st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT)


@contextmanager
def _step_folder(home, attempt):
    # Pin every component on Linux. On Windows also reject directory junctions.
    with ExitStack() as stack:
        folder = home
        fd = None
        for part in ('worker', 'runs', attempt):
            folder = folder / part
            if os.name == 'nt':
                info = folder.lstat()
                if _step_link(info) or not stat.S_ISDIR(info.st_mode):
                    raise NotADirectoryError
            else:
                fd = os.open(folder if fd is None else part, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW,
                             dir_fd=fd)
                stack.callback(os.close, fd)
        yield folder, fd


def _step_records(folder, fd, name):
    path = folder / name if fd is None else name
    try:
        info = os.stat(path, dir_fd=fd, follow_symlinks=False)
        if _step_link(info) or not stat.S_ISREG(info.st_mode) or info.st_nlink != 1:
            return
        flags = os.O_RDONLY | getattr(os, 'O_BINARY', 0)
        if fd is not None:
            flags |= os.O_NOFOLLOW | os.O_NONBLOCK
        with os.fdopen(os.open(path, flags, dir_fd=fd), 'rb') as stream:
            current = os.fstat(stream.fileno())
            if not os.path.samestat(info, current) or current.st_nlink != 1:
                return
            # A partial report can preserve an obsolete blocker or make a repeated
            # milestone look new. Read the whole report or explicitly skip it.
            if name == 'progress.jsonl':
                if current.st_size > _REPORT_BYTES:
                    yield None
                    return
                offset = 0
                data = stream.read(current.st_size)
            else:
                offset = max(0, current.st_size - _STEP_BYTES)
                stream.seek(offset)
                data = stream.read(_STEP_BYTES)
    except OSError:
        return
    # Neither a partial first line nor the writer's unterminated last line is an event.
    for line in data.split(b'\n')[int(bool(offset)):-1]:
        try:
            record = json.loads(line.decode('utf-8'))
        except (ValueError, RecursionError):
            continue
        if isinstance(record, dict):
            yield record


def _step_actions(event, tool):
    # No raw names, arguments, identifiers, text, paths or tool responses in titles.
    tag = event.get('type')
    if tool == 'codex':
        item = event.get('item')
        if tag not in ('item.started', 'item.completed') or not isinstance(item, dict):
            return
        name = item.get('type')
        if isinstance(name, str) and name in _CODEX_TOOLS:
            state = '开始' if tag == 'item.started' else '结束'
            if item.get('status') in ('failed', 'declined'):
                state = '未成功'
            yield _CODEX_TOOLS[name] + ' · ' + state
    elif tool == 'claude':
        message = event.get('message')
        parts = message.get('content') if isinstance(message, dict) else None
        if not isinstance(parts, list):
            return
        for part in parts:
            if not isinstance(part, dict):
                continue
            if tag == 'assistant' and part.get('type') == 'tool_use':
                name = part.get('name')
                if isinstance(name, str) and name in _CLAUDE_TOOLS:
                    yield _CLAUDE_TOOLS[name] + ' · 开始'
            elif tag == 'user' and part.get('type') == 'tool_result':
                yield '工具返回错误' if part.get('is_error') is True else '工具已返回'


def collect_steps(home, run):
    """The caller filters for desktop visibility. Never look up other attempts."""
    rid, previous = run.get('id'), run.get('attempts')
    if type(rid) is not int or rid <= 0 or type(previous) is not int or previous < 0:
        return []
    if run.get('state') not in ('claimed', 'unknown', 'done', 'cancelled'):
        return []
    start, end = _step_time(run.get('claimed')), _step_time(run.get('ended'))
    if start is None or (run.get('ended') is not None and end is None):
        return []
    now = datetime.now(timezone.utc)
    limit = min(now, end or now)
    declarations = []
    actions = deque(maxlen=8)
    try:
        with _step_folder(home, f'{rid}-{previous+1}') as (folder, fd):
            for entry in _step_records(folder, fd, 'progress.jsonl'):
                if entry is None:
                    return [dict(kind='unavailable', title='步骤记录超过 1 MiB，暂无法判断当前步骤', time=None)]
                kind, title = entry.get('kind'), entry.get('title')
                if kind not in ('start', 'done', 'blocked', 'result'):
                    continue
                if not isinstance(title, str) or not 1 <= len(title) <= 160 or not title.isprintable():
                    continue
                time = _step_time(entry.get('time'))
                if title.strip() and time and start <= time <= limit:
                    declarations.append((time, kind, title.strip()))
            tool = run.get('tool')
            if tool in ('claude', 'codex'):
                turns = []
                with os.scandir(folder if fd is None else fd) as entries:
                    for item in islice(entries, 512):
                        match = re.fullmatch(r'stdout-([1-9][0-9]{0,8})\.log', item.name)
                        if match:
                            turns.append(int(match[1]))
                for turn in sorted(turns)[-3:]:
                    for event in _step_records(folder, fd, f'stdout-{turn}.log'):
                        time = _step_time(event.get('timestamp'))
                        if time and not start <= time <= limit:
                            continue
                        for label in _step_actions(event, tool):
                            actions.append((time, 'activity', label))
    except OSError:
        pass

    ordered = []
    milestones = set()
    for event in sorted(declarations, key=lambda x: x[0]):
        # A retry can legitimately start the same step after a blocker. Repeated
        # reports of the same completed work must never advance its timestamp.
        key = event[1:]
        if event[1] in ('done', 'result'):
            if key in milestones:
                continue
            milestones.add(key)
        elif ordered and ordered[-1][1:] == key:
            continue
        ordered.append(event)
    # Preserve the last progress marker even after many starts and blockers.
    recent = ordered[-20:]
    last = next((e for e in reversed(ordered) if e[1] in ('done', 'result')), None)
    if last and last not in recent:
        recent[0] = last
    # Undated tools remain in stream order. Do not invent a time from the file.
    keyed = [(e[0], e) for e in recent]
    position = start
    for action in actions:
        position = action[0] or position
        keyed.append((position, action))
    keyed.sort(key=lambda x: x[0])
    return [dict(kind=k, title=v, time=t.isoformat() if t else None) for _, (t, k, v) in keyed]
