"""Isolated channel and history checks. No network, user config or production data."""
import json
import sqlite3
import sys
import unittest
from pathlib import Path
from unittest.mock import patch
from io import BytesIO

sys.path.insert(0, str(Path(__file__).resolve().parents[1]/'src'/'Hub'))
from board import project, answer, enrich


def fixture():
    db = sqlite3.connect(':memory:')
    db.executescript("""
        CREATE TABLE projections(collection, key, data);
        CREATE TABLE deliveries(card_id, channel, ref);
        CREATE TABLE seen(kind, name, seen_at);
        INSERT INTO seen VALUES('worker','node','recent');
        CREATE TABLE run_events(run_id, event_id);
        CREATE TABLE events(id, summary, type, received_at);
        CREATE TABLE cards(id, rule, run_id, answer_event, kind, quiet, title, text, state, agent, version,
            options, recommend, choice, answer, result, created_at, decided_at, closed_at);
        INSERT INTO events VALUES(11,'Check','start','now');
        INSERT INTO run_events VALUES(1,11),(2,12);
        INSERT INTO cards VALUES(8,'A',1,12,'ask',0,'Check','Body','open','a',2,'["go","stop"]',0,NULL,NULL,NULL,'now',NULL,NULL);
        INSERT INTO deliveries VALUES(8,'desktop','shown-8'),(8,'feishu','only-for-feishu');
    """)
    for version,name in [('1','Original'),('rules','Current')]:
        rules = dict(rules=[dict(name='A'),dict(name='B',channels=['feishu'])],
                     agents={'a':dict(name=name,worker='node',use='codex')})
        db.execute("INSERT INTO projections VALUES('config',?,?)",(version,json.dumps(dict(value=rules))))
    for i,rule in enumerate(['A','A','B'],1):
        run = dict(id=i,rule=rule,state='done',rules_version=1 if i==1 else 'rules',agent='a',attempts=1,
                   cancel_at=None,created_at='now',claimed_at=None,finished_at=None,not_before=None,
                   summary='result',error=None)
        db.execute("INSERT INTO projections VALUES('runs',?,?)",(str(i),json.dumps(run)))
    db.commit()
    return db


class Desktop(unittest.TestCase):
    def setUp(self):
        self.db = fixture()
        self.addCleanup(self.db.close)
        self.req = dict(id=8, version=2, choice=0, token='test', host='hub')
        self.url = 'http://hub:1111'

    def test_scope_and_history(self):
        data = project(self.db)
        self.assertEqual([r['agent'] for r in data['runs']], ['Current','Original'])
        self.assertEqual(data['runs'][1]['title'],'Check')
        self.assertEqual(data['cards'][0]['follow'], [2])
        self.assertNotIn('shown-8',json.dumps(data))
        with self.assertRaises(sqlite3.OperationalError):
            self.db.execute("UPDATE cards SET state='closed'")

    def test_hidden(self):
        for sql in ["UPDATE cards SET quiet=1", "UPDATE cards SET rule='B'", "UPDATE cards SET run_id=3",
                    "UPDATE deliveries SET ref=NULL WHERE channel='desktop'"]:
            db=fixture()
            db.execute(sql)
            db.commit()
            self.assertEqual(project(db)['cards'],[])
            db.close()

    def test_worker_seen_is_not_a_result(self):
        self.db.execute("""UPDATE projections SET data=json_set(data,'$.state','claimed','$.finished_at',NULL)
                           WHERE collection='runs' AND key='1'""")
        self.db.commit()
        run = project(self.db)['runs'][1]
        self.assertEqual(run['seen'],'recent')
        self.assertIsNone(run['ended'])
        self.assertIsNone(run['heartbeat'])
        self.assertIsNone(run['progress'])

    def test_only_visible_worker_attempt_can_report(self):
        self.db.execute("""UPDATE projections SET data=json_set(data,'$.state','claimed',
                           '$.claimed_at','2025-01-01T10:00:00Z','$.seen_at','2025-01-01T10:05:00Z',
                           '$.finished_at',NULL) WHERE collection='runs'""")
        self.db.commit()
        runs=project(self.db)['runs']
        self.assertEqual([r['id'] for r in runs],[2,1])
        runs[0]['worker']='other'
        visited=[]
        def collect(home,r):
            visited.append(r['id'])
            return [dict(kind=k,title=k,time='2025-01-01T10:0%d:00Z'%i)
                    for i,k in enumerate(['start','done','result','blocked','activity'])]
        enrich(None,runs,'node',collect)
        self.assertEqual(visited,[1])
        self.assertEqual(runs[0]['steps'],[])
        self.assertEqual(runs[1]['heartbeat'],'2025-01-01T10:05:00Z')
        self.assertEqual(runs[1]['progress'],'2025-01-01T10:02:00Z')
        self.assertEqual(runs[1]['seen'],'recent')

    def test_missing_steps_do_not_break_answers_or_finished_receipt(self):
        runs=project(self.db)['runs']
        for r in runs:
            r.update(claimed='2025-01-01T10:00:00Z',progress='2025-01-01T11:00:00Z')
        def collect(home,r):
            if r['id']==2:
                raise PermissionError()
            return [dict(kind='result',title='ok',time='2025-01-01T10:10:00Z')]
        enrich(None,runs,'node',collect)
        self.assertEqual(runs[0]['steps'],[])
        self.assertEqual(runs[1]['steps'][0]['title'],'ok')
        self.assertEqual(runs[1]['progress'],'2025-01-01T11:00:00Z')

    @patch('board.http.client.HTTPConnection')
    def test_stale(self,http):
        for key,value in [('version',1),('id',9)]:
            data=project(self.db)
            self.assertEqual(answer(self.db,data,{**self.req,key:value},self.url),'stale')
            self.db.rollback()
        http.assert_not_called()

    @patch('board.http.client.HTTPConnection')
    def test_once(self,http):
        for changed in [True,False]:
            resp=BytesIO(json.dumps(dict(changed=changed)).encode())
            resp.status=200
            http.return_value.getresponse.return_value=resp
            result=answer(self.db,project(self.db),self.req,self.url)
            self.assertEqual(result,'accepted' if changed else 'stale')
            method,path,body,headers=http.return_value.request.call_args.args
            self.assertEqual((method,path),('POST','/v1/cards/8/answer'))
            self.assertEqual(json.loads(body),dict(by='Polaris Desktop',choice=0,ref='shown-8'))
            self.assertEqual(headers['Authorization'],'Bearer test')

    @patch('board.http.client.HTTPConnection')
    def test_free_text_timeout(self,http):
        self.req.pop('choice')
        self.req['text']='review first'
        http.return_value.getresponse.side_effect=TimeoutError
        with self.assertRaises(TimeoutError):
            answer(self.db,project(self.db),self.req,self.url)
        request=http.return_value.request
        self.assertEqual(request.call_count,1)
        self.assertEqual(json.loads(request.call_args.args[2])['text'],'review first')

    @patch('board.http.client.HTTPConnection')
    def test_notice(self,http):
        self.db.execute("UPDATE cards SET kind='notice'")
        self.db.commit()
        self.req.pop('choice')
        http.return_value.getresponse.return_value.status=403
        self.assertEqual(answer(self.db,project(self.db),self.req,self.url),'rejected')
        self.assertEqual(json.loads(http.return_value.request.call_args.args[2]),
                         dict(by='Polaris Desktop',ref='shown-8'))


if __name__=='__main__':
    unittest.main()
