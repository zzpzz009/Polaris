"""Replay only synthetic worker files. No hub, credentials or user runs required."""
import json
import os
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]/'src'/'Hub'))
from run_steps import collect_steps


START = '2024-06-01T10:00:00Z'
END = '2024-06-01T10:05:00Z'
STEP = dict(kind='done', title='检查通过', time='2024-06-01T10:01:00Z')
COMMAND = dict(type='item.started', item=dict(type='command_execution', command='secret', id='secret'))


def lines(*records):
    return b''.join(json.dumps(x).encode() + b'\n' for x in records)


class RunSteps(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.home = Path(temp.name)
        self.folder = self.home/'worker'/'runs'/'42-1'
        self.folder.mkdir(parents=True)
        self.progress = self.folder/'progress.jsonl'
        self.stdout = self.folder/'stdout-1.log'

    def read(self, **overrides):
        run = dict(id=42, attempts=0, state='done', claimed=START, ended=END, tool='codex')
        return collect_steps(self.home, {**run, **overrides})

    def test_codex_only_reports_activity(self):
        self.stdout.write_bytes(lines(
            COMMAND, dict(type='item.completed', item=dict(type='command_execution', status='failed',
                                                           aggregated_output='secret', id='secret')),
            dict(type='item.completed', item=dict(type='file_change', changes=['secret'])),
            dict(type='item.started', item=dict(type='mcp_tool_call', server='secret', tool='secret')),
            dict(type='item.completed', item=dict(type='agent_message', text='secret')),
            dict(type='item.completed', item=dict(type='reasoning', text='secret')),
            dict(type='item.completed', item=dict(type='secret')),
            dict(type='turn.failed', error=dict(message='secret')), STEP))
        data = self.read()
        self.assertEqual([x['title'] for x in data],
                         ['执行命令 · 开始', '执行命令 · 未成功', '修改文件 · 结束', '调用工具 · 开始'])
        self.assertEqual({(x['kind'], x['time']) for x in data}, {('activity', None)})
        self.assertNotIn('secret', json.dumps(data))
        self.assertEqual(self.read(tool='command'), [])
        self.assertEqual(self.read(tool='claude'), [])

    def test_claude_and_explicit_events(self):
        self.stdout.write_bytes(lines(
            dict(type='assistant', session_id='secret', timestamp='2024-06-01T10:00:12.123Z',
                 message=dict(content=[dict(type='thinking', thinking='secret'),
                                       dict(type='tool_use', name='Read', id='secret', input={'file_path':'secret'}),
                                       dict(type='tool_use', name='secret'), dict(type='text', text='secret')])),
            dict(type='user', timestamp='2024-06-01T10:02:12Z',
                 message=dict(content=[dict(type='tool_result', content='secret', tool_use_id='secret')])),
            dict(type='user', message=dict(content=[dict(type='tool_result', is_error=True, content='secret')]))))
        self.progress.write_bytes(lines(dict(STEP, kind='result', time=END), STEP,
                                        dict(STEP, kind='start', time=START),
                                        dict(STEP, kind='blocked', time='2024-06-01T10:03:00Z')))
        data = self.read(tool='claude')
        self.assertEqual([x['kind'] for x in data],
                         ['start', 'activity', 'done', 'activity', 'activity', 'blocked', 'result'])
        self.assertEqual(data[1], dict(title='读取文件 · 开始', kind='activity', time='2024-06-01T10:00:12.123000+00:00'))
        self.assertEqual(data[3]['title'], '工具已返回')
        self.assertEqual(data[4], dict(title='工具返回错误', kind='activity', time=None))
        self.assertNotIn('secret', json.dumps(data))

    def test_explicit_bounds_and_duplicate(self):
        times = ['2024-06-01T09:59:59Z', '2024-06-01T10:05:00.001Z', '2024-06-01T10:00:00',
                 '2024-06-01T10:05:00+00:60', '2024-02-31T10:01:00Z', '9999-12-31T23:59:59-05:00',
                 None, 123, [], {}]
        titles = ['  ', 'a\nb', 'a\x00b', 'a\u202eb', '\ud800', 'a'*161, None, {}, 0, []]
        self.progress.write_bytes(lines(
            *(dict(STEP, time=t, title='invalid') for t in times),
            *(dict(STEP, title=t) for t in titles), dict(STEP, kind='activity'), dict(STEP, kind={}),
            dict(STEP, time='2024-06-01T18:00:17.1000000+08:00'), STEP,
            dict(STEP, time=END, title=' 检查通过 ')))
        self.assertEqual(self.read(tool='command'),
                         [dict(STEP, time='2024-06-01T10:00:17.100000+00:00')])
        self.progress.write_bytes(lines(dict(STEP, time='9999-01-01T10:00:00Z')))
        self.assertEqual(self.read(state='claimed', ended=None), [])

    def test_resuming_the_same_step_clears_a_blocker(self):
        begin = dict(kind='start', title='检查', time='2024-06-01T10:02:00Z')
        wait = dict(kind='blocked', title='等待文件', time='2024-06-01T10:03:00Z')
        self.progress.write_bytes(lines(STEP, begin, wait, dict(begin, time='2024-06-01T10:04:00Z'),
                                        dict(STEP, time=END)))
        self.assertEqual([s['kind'] for s in self.read()], ['done','start','blocked','start'])

    def test_attempt_and_source_isolation(self):
        for name in ['entry.json', 'context.json', 'stdout-1.log', 'stderr-1.log', 'progress.txt']:
            (self.folder/name).write_bytes(lines(STEP))
        self.assertEqual(self.read(), [])
        self.progress.write_bytes(lines(STEP))
        for changes in [dict(attempts=1), dict(attempts=-1), dict(id='../42'), dict(id=True),
                        dict(id=0), dict(state='queued'), dict(claimed=None), dict(ended='bad')]:
            self.assertEqual(self.read(**changes), [])
        retry = self.folder.with_name('42-2')
        retry.mkdir()
        (retry/'progress.jsonl').write_bytes(lines(dict(STEP, title='重试')))
        for state in ('done', 'unknown', 'claimed', 'cancelled'):
            self.assertEqual([e['title'] for e in self.read(attempts=1, state=state)], ['重试'])
        self.assertEqual(self.read()[0]['title'], STEP['title'])

    def test_turn_numbers_and_tail(self):
        for i in [1, 2, 9, 10]:
            name = {1:'command_execution', 2:'web_search', 9:'file_change', 10:'mcp_tool_call'}[i]
            (self.folder/f'stdout-{i}.log').write_bytes(lines(dict(type='item.started', item=dict(type=name))))
        self.assertEqual([x['title'] for x in self.read()], ['搜索网页 · 开始', '修改文件 · 开始', '调用工具 · 开始'])
        (self.folder/'stdout-11.log').write_bytes(lines(COMMAND) + b'x'*300000 + b'\n' + lines(COMMAND))
        self.assertEqual([x['title'] for x in self.read()], ['修改文件 · 开始', '调用工具 · 开始', '执行命令 · 开始'])

    def test_native_time_is_bounded_and_never_uses_mtime(self):
        self.stdout.write_bytes(lines(
            dict(COMMAND, timestamp='2024-06-01T09:59:59Z'), dict(COMMAND, timestamp=START),
            dict(COMMAND, timestamp='2024-06-01T10:05:01Z'), COMMAND))
        data = self.read()
        self.assertEqual([x['time'] for x in data], ['2024-06-01T10:00:00+00:00', None])
        os.utime(self.stdout, (1700000000, 1700000000))
        self.assertEqual(self.read(), data)

    def test_bad_lines_and_partial_write(self):
        invalid = b'\xff\n{bad}\n' + b'['*2000 + b']'*2000 + b'\n' + lines(None, [], 'raw', 12)
        self.progress.write_bytes(invalid + lines(STEP) + lines(dict(STEP, kind='result')).rstrip())
        self.stdout.write_bytes(invalid + lines(dict(type='item.started', item=dict(type={})),
                                                dict(type='item.started', item=[]), COMMAND) + lines(COMMAND).rstrip())
        self.assertEqual([x['kind'] for x in self.read()], ['activity', 'done'])
        self.stdout.write_bytes(lines(dict(type='assistant', message=dict(content=[None, dict(type='tool_use', name={})]))))
        self.assertEqual([x['kind'] for x in self.read(tool='claude')], ['done'])

    def test_activity_limit_and_progress_retention(self):
        self.progress.write_bytes(lines(STEP, *(dict(STEP, title=str(i), kind='start', time=END) for i in range(40))))
        self.stdout.write_bytes(lines(COMMAND)*100)
        steps = self.read()
        self.assertEqual(len(steps), 28)
        self.assertEqual(sum(x['kind']=='activity' for x in steps), 8)
        self.assertEqual([x['title'] for x in steps if x['kind']=='done'], [STEP['title']])
        self.assertEqual(steps[-1]['title'], '39')
        self.progress.write_bytes(lines(STEP) + lines(dict(STEP, time=END))*5000)
        self.assertEqual(self.read(tool='command'), [dict(STEP, time='2024-06-01T10:01:00+00:00')])

    def test_long_report_never_freezes_on_stale_blocker(self):
        wait=lines(dict(STEP, kind='blocked', title='waiting'))
        self.progress.write_bytes(wait*2000+lines(dict(STEP, kind='result', time=END)))
        self.assertGreater(self.progress.stat().st_size,128*1024)
        self.assertEqual(self.read()[-1]['kind'],'result')
        self.progress.write_bytes(wait*16000+lines(dict(STEP, kind='result', time=END)))
        self.assertEqual([x['kind'] for x in self.read()],['unavailable'])

    def test_non_regular_files_and_read_errors(self):
        self.progress.mkdir()
        self.stdout.write_bytes(lines(COMMAND))
        self.assertEqual(len(self.read()), 1)
        with patch('run_steps.os.open', side_effect=PermissionError):
            self.assertEqual(self.read(), [])
        if os.name != 'nt':
            os.mkfifo(self.folder/'stdout-2.log')
            self.assertEqual(len(self.read()), 1)

    def test_no_link_escapes(self):
        outside = self.home/'outside'
        outside.mkdir()
        (outside/'progress.jsonl').write_bytes(lines(STEP))
        os.link(outside/'progress.jsonl', self.progress)
        self.assertEqual(self.read(), [])
        linked = self.folder.with_name('42-2')
        try:
            linked.symlink_to(outside, target_is_directory=True)
        except OSError:
            if os.name != 'nt':
                raise
            # Windows without the symbolic-link privilege still permits junctions.
            import _winapi
            _winapi.CreateJunction(str(outside), str(linked))
        (outside/'stdout-1.log').write_bytes(lines(COMMAND))
        self.assertEqual(self.read(attempts=1), [])
        if os.name != 'nt':
            self.stdout.symlink_to(outside/'stdout-1.log')
            self.assertEqual(self.read(), [])


if __name__ == '__main__':
    unittest.main()
