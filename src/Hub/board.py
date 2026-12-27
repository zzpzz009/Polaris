"""Run over SSH on the hub. Read a single snapshot, never lease or acknowledge a card."""
import http.client
import json
import sqlite3
from datetime import datetime
from pathlib import Path
from urllib.parse import urlsplit


def project(db):
    db.row_factory = sqlite3.Row
    db.execute('PRAGMA query_only=ON')
    db.execute('BEGIN')
    versions = {}

    def config(version):
        if version not in versions:
            record = db.execute("SELECT data FROM projections WHERE collection='config' AND key=?", (str(version),)).fetchone()
            rules = json.loads(record[0])['value'] if record else {}
            versions[version] = ({r['name']: r for r in rules.get('rules', [])},
                                 rules.get('agents', {}), rules.get('defaultChannels'))
        return versions[version]

    def allowed(rule, version='rules'):
        rules, _, default = config(version)
        if rule and rule not in rules:
            return False
        reach = rules.get(rule, {}).get('channels', default)
        return reach is None or 'desktop' in reach

    def identity(key, version):
        a = config(version)[1].get(key, {})
        return dict(agent=a.get('name') or key or '未分配', agentId=key or '',
                    tool=a.get('use') or '', worker=a.get('worker') or '')

    cards = []
    # The existing desktop channel is the sole consumer. Include already delivered
    # cards on restart, including those answered in Feishu while we were away.
    for c in db.execute("""SELECT c.*,d.ref FROM cards c JOIN deliveries d ON c.id=d.card_id
          WHERE d.channel='desktop' AND d.ref IS NOT NULL AND c.quiet=0
          ORDER BY c.id DESC"""):
        if not c['ref'] or not allowed(c['rule']):
            continue
        cards.append(c)
    # Keep open questions even outside the recent history window.
    cards = [c for i,c in enumerate(cards) if i<50 or c['state'] in ('open','decided')]
    linked = {c['run_id'] for c in cards if c['run_id']}
    continuations = {}
    for c in cards:
        if c['answer_event']:
            ids = [row[0] for row in db.execute('SELECT run_id FROM run_events WHERE event_id=?', (c['answer_event'],))]
            continuations[c['id']] = ids
            linked.update(ids)
    seen = {name: stamp for name,stamp in db.execute("SELECT name,seen_at FROM seen WHERE kind='worker'")}
    runs = {}
    idle = finished = 0
    query = """SELECT data FROM projections WHERE collection='runs'
               ORDER BY json_extract(data,'$.id') DESC"""
    for rec in db.execute(query):
        r = json.loads(rec[0])
        rid, rule, version = r['id'], r['rule'], r['rules_version']
        if not allowed(rule) or not allowed(rule, version):
            continue
        state = r['state']
        if state=='nothing':
            idle += 1
            if idle>30 and rid not in linked:
                continue
        elif state in ('done','cancelled'):
            finished += 1
            if finished>60 and rid not in linked:
                continue
        events = db.execute("""SELECT e.summary,e.type,e.received_at FROM events e
                JOIN run_events re ON e.id=re.event_id WHERE re.run_id=? ORDER BY e.id""", (rid,))
        source = [dict(title=e[0] or e[1], time=e[2]) for e in events]
        agent = identity(r['agent'], version)
        runs[rid] = dict(id=rid, rule=rule, state=state, attempts=r['attempts'], events=source,
                         title=next((x['title'] for x in source if x['title']),rule),
                         created=r['created_at'], claimed=r['claimed_at'], ended=r['finished_at'],
                         retry=r['not_before'], stopping=bool(r['cancel_at']),
                         summary=r['summary'] or '', error=r['error'] or '',
                         heartbeat=r.get('seen_at') if r['claimed_at'] else None,
                         progress=r['finished_at'] if state=='done' and r['summary'] else None,
                         steps=[],
                         seen=seen.get(agent['worker']) if state in ('queued','claimed','unknown') else None,
                         **agent)
    items = []
    for c in cards:
        run = runs.get(c['run_id'])
        if c['run_id'] and not run:
            continue
        items.append(dict(id=c['id'], run=c['run_id'] or 0, version=c['version'], kind=c['kind'],
                          title=c['title'], body=c['text'] or '', options=json.loads(c['options'] or '[]'),
                          recommend=c['recommend'], choice=c['choice'], answer=c['answer'] or '',
                          state=c['state'], rule=c['rule'] or '', result=c['result'] or '',
                          created=c['created_at'], decided=c['decided_at'], closed=c['closed_at'],
                          follow=[i for i in continuations.get(c['id'],[]) if i in runs],
                          **identity(c['agent'],'rules')))
    return dict(cards=items, runs=list(runs.values()))


def enrich(home, runs, worker, collect_steps):
    # Only the worker that owns a visible attempt can describe it. Never use a
    # node's liveness, a file timestamp or tool traffic as a milestone.
    if not worker:
        return
    history = 0
    for r in runs:
        if r['worker'] != worker or not r['claimed']:
            continue
        if r['state'] in ('done', 'cancelled'):
            history += 1
            if history > 60:
                continue
        elif r['state'] not in ('claimed', 'unknown'):
            continue
        try:
            steps = collect_steps(home, r)
            times = [s['time'] for s in steps if s['kind'] in ('done', 'result') and s['time']]
            if times and not r.get('progress'):
                r['progress'] = max(times, key=lambda x: datetime.fromisoformat(x.replace('Z','+00:00')))
            r['steps'] = steps
        except (OSError, ValueError, TypeError, KeyError, OverflowError, RecursionError):
            continue


def on_worker(home, runs, host):
    try:
        config = json.loads((home/'config.json').read_text(encoding='utf-8-sig'))
        if host and urlsplit(config['url']).hostname != host:
            return
        worker = config.get('worker', {}).get('name')
    except (OSError, ValueError, TypeError, KeyError, AttributeError):
        return
    enrich(home, runs, worker, collect_steps)


def local_steps(data):
    runs = data['runs']
    on_worker(Path.home()/'.agent-autoloop', runs, data['host'])
    print(json.dumps({r['id']: dict(steps=r['steps'], progress=r.get('progress'))
                      for r in runs if r.get('steps')}))


def answer(db, data, request, url):
    card = next((c for c in data['cards'] if c['id']==request['id']), None)
    if not card or card['state']!='open' or card['version']!=request['version']:
        return 'stale'
    ref = db.execute("SELECT ref FROM deliveries WHERE card_id=? AND channel='desktop'", (card['id'],)).fetchone()[0]
    db.rollback()
    endpoint = urlsplit(url)
    if endpoint.scheme!='http' or endpoint.hostname!=request['host'] or endpoint.path not in ('','/'):
        raise ValueError('host mismatch')
    body = dict(ref=ref, by='Polaris Desktop')
    if 'choice' in request:
        body['choice'] = request['choice']
    elif request.get('text'):
        body['text'] = request['text']
    elif card['kind']=='ask':
        return 'invalid'
    # Only the desktop token is accepted here. No redirects, retries or owner commands.
    client = http.client.HTTPConnection(endpoint.hostname, endpoint.port, timeout=6)
    try:
        client.request('POST', '/v1/cards/%d/answer' % card['id'], json.dumps(body),
                       {'Content-Type':'application/json','Authorization':'Bearer '+request['token']})
        response = client.getresponse()
        if response.status in (400,401,403,404):
            return 'rejected'
        if response.status!=200:
            return 'uncertain'
        return 'accepted' if json.load(response)['changed'] else 'stale'
    finally:
        client.close()


def main(request):
    home = Path.home()/'.agent-autoloop'
    db = sqlite3.connect((home/'hub.db').as_uri()+'?mode=ro', uri=True)
    data = project(db)
    if request:
        url = json.loads((home/'config.json').read_text())['url']
        print(json.dumps(answer(db,data,request,url)))
    else:
        db.close()
        on_worker(home, data['runs'], None)
        print(json.dumps(data))
