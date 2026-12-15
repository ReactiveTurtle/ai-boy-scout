"""Controlled real-provider replay; all writes/processes belong to a temp fixture."""
import argparse
import datetime
import http.client
import json
import os
from pathlib import Path
import shutil
import socket
import sqlite3
import subprocess
import threading
import time
import urllib.error
import urllib.request
import uuid

SESSION = 'ses_e3a1a95f2ffe0higxExffXrm1A'
PROMPT = 'msg_7e93bbe97f8b41a0a7aea4fd6bcb6d63_resume_62_result'
SOURCE = Path.home() / '.local/share/opencode/opencode.db'
AUTH = Path.home() / '.local/share/opencode/auth.json'
EXECUTABLE = Path.home() / '.opencode/bin/opencode.exe'
OPENER = urllib.request.build_opener(urllib.request.ProxyHandler({}))


def now():
    return datetime.datetime.now(datetime.timezone.utc).isoformat()


def connect_readonly(path):
    return sqlite3.connect(path.as_uri() + '?mode=ro', uri=True, timeout=1)


def emit(root, event, **values):
    record = {'time': now(), 'event': event, **values}
    text = json.dumps(record, ensure_ascii=True)
    print(text, flush=True)
    with (root / 'observations.jsonl').open('a', encoding='utf-8') as output:
        output.write(text + '\n')


def prepare(root):
    root.mkdir(parents=True, exist_ok=False)
    source = connect_readonly(SOURCE)
    target = sqlite3.connect(root / 'seed.db')
    try:
        source.execute('BEGIN')
        schema = source.execute("SELECT type,name,sql FROM sqlite_master WHERE sql IS NOT NULL AND name NOT LIKE 'sqlite_%' ORDER BY type='table' DESC").fetchall()
        for kind, name, sql in schema:
            if kind == 'table':
                target.execute(sql)
        project_id, directory = source.execute('SELECT project_id,directory FROM session WHERE id=?', (SESSION,)).fetchone()
        prompt_data, cutoff = source.execute('SELECT data,time_created FROM message WHERE id=? AND session_id=?', (PROMPT, SESSION)).fetchone()
        info = json.loads(prompt_data)
        parts = [json.loads(row[0]) for row in source.execute('SELECT data FROM part WHERE message_id=? ORDER BY time_created,id', (PROMPT,))]
        assert parts and all(part['type'] == 'text' for part in parts), 'Expected text-only formatting request'
        payload = dict(messageID=PROMPT, model={key: info['model'][key] for key in ['providerID', 'modelID']},
                       agent=info['agent'], system=info['system'], parts=[dict(type='text', text=part['text']) for part in parts])
        if info['model'].get('variant'):
            payload['variant'] = info['model']['variant']
        assert payload['model']['providerID'] == 'openai'
        counts = {}
        for kind, name, _ in schema:
            if kind != 'table':
                continue
            columns = [row[1] for row in source.execute(f'PRAGMA table_info("{name}")')]
            clause, arguments = None, ()
            if name in ['__drizzle_migrations', 'migration', 'data_migration']:
                clause = '1=1'
            elif name == 'project':
                clause, arguments = 'id=?', (project_id,)
            elif name == 'session':
                clause, arguments = 'id=?', (SESSION,)
            elif name == 'project_directory':
                clause, arguments = 'project_id=?', (project_id,)
            elif name in ['message', 'part', 'todo', 'session_message', 'session_input', 'session_context_epoch', 'session_share'] and 'session_id' in columns:
                clause, arguments = 'session_id=?', (SESSION,)
            if clause is None:
                continue
            rows = source.execute(f'SELECT * FROM "{name}" WHERE {clause}', arguments).fetchall()
            if rows:
                target.executemany(f'INSERT INTO "{name}" VALUES ({",".join("?" for _ in columns)})', rows)
            counts[name] = len(rows)
        # Recreate the history immediately before the selected original user prompt.
        target.execute('DELETE FROM part WHERE session_id=? AND message_id IN (SELECT id FROM message WHERE session_id=? AND time_created>=?)', (SESSION, SESSION, cutoff))
        target.execute('DELETE FROM message WHERE session_id=? AND time_created>=?', (SESSION, cutoff))
        # No queued native inputs should spontaneously run in a copied fixture.
        target.execute('DELETE FROM session_input')
        for kind, _, sql in schema:
            if kind != 'table':
                target.execute(sql)
        target.commit()
        assert target.execute('PRAGMA integrity_check').fetchone()[0] == 'ok'
        source.rollback()
        (root / 'request.json').write_text(json.dumps(dict(directory=directory, payload=payload)), encoding='utf-8')
        emit(root, 'prepared', session=SESSION, original_prompt=PROMPT, directory=directory, copied_rows=counts,
             seed_bytes=(root / 'seed.db').stat().st_size, system_chars=len(payload['system']),
             text_chars=sum(len(part['text']) for part in payload['parts']), model=payload['model'], variant=payload.get('variant'))
    finally:
        source.close()
        target.close()


def request(base, path, payload=None, timeout=3):
    encoded = None if payload is None else json.dumps(payload).encode()
    req = urllib.request.Request(base + path, data=encoded, headers={'Content-Type': 'application/json'})
    start = time.monotonic()
    try:
        with OPENER.open(req, timeout=timeout) as response:
            body = response.read()
            return dict(ok=True, status=response.status, ms=round((time.monotonic()-start)*1000),
                        body=json.loads(body) if body else None)
    except Exception as error:
        return dict(ok=False, ms=round((time.monotonic()-start)*1000), error=type(error).__name__)


def progress(database, session, prompt):
    with connect_readonly(database) as db:
        rows = db.execute("SELECT id,data FROM message WHERE session_id=? AND json_extract(data,'$.role')='assistant' AND json_extract(data,'$.parentID')=? ORDER BY time_created", (session,prompt)).fetchall()
        output = []
        for identifier, raw in rows:
            info = json.loads(raw)
            parts = [json.loads(row[0]) for row in db.execute('SELECT data FROM part WHERE message_id=?', (identifier,))]
            error = info.get('error')
            output.append(dict(id=identifier, completed=info.get('time',{}).get('completed'), finish=info.get('finish'),
                               error=None if not error else {key: error.get(key) for key in ['name','message']},
                               parts=[dict(type=part['type'], chars=len(part.get('text','')), tool=part.get('tool'),
                                           status=part.get('state',{}).get('status')) for part in parts], tokens=info.get('tokens')))
        return output


def poll_todograph(root, case, base, session, prompt, query, lane, stop, samples):
    from urllib.parse import urlsplit
    address = urlsplit(base)
    connection = http.client.HTTPConnection(address.hostname, address.port, timeout=5)
    count = 0

    def get(endpoint, path):
        nonlocal count
        start = time.monotonic()
        body = None
        sample = dict(time=now(), lane=lane, endpoint=endpoint)
        try:
            connection.request('GET', path, headers={'Accept': 'application/json'})
            response = connection.getresponse()
            raw = response.read()
            sample.update(ok=response.status == 200, status=response.status, bytes=len(raw))
            if sample['ok']:
                body = json.loads(raw)
        except Exception as error:
            sample.update(ok=False, error=type(error).__name__)
            connection.close()  # The next request reconnects; no extra prompt is sent.
        sample['ms'] = round((time.monotonic()-start)*1000)
        samples.append(sample)
        count += 1
        if not sample['ok'] or count % 40 == 1:
            emit(root, 'poll_request', case=case, **sample)
        return sample['ok'], body

    try:
        while not stop.is_set():
            ok, messages = get('messages' if lane == 'stage' else 'preview',
                               f'/session/{session}/message' + query + ('&limit=30' if lane == 'preview' else ''))
            if lane == 'stage' and ok and isinstance(messages, list):
                completed = any(item.get('info', {}).get('parentID') == prompt and
                                item.get('info', {}).get('time', {}).get('completed') is not None for item in messages)
                if completed:
                    emit(root, 'poll_observed_completion', case=case, lane=lane, requests=count)
                    break
                for endpoint in ['permission', 'question', 'session/status']:
                    if stop.is_set():
                        break
                    ok, body = get(endpoint, '/' + endpoint + query)
                    if not ok or (endpoint != 'session/status' and body):
                        # A failed probe or a human wait short-circuits the actual Stage probe.
                        break
            stop.wait(1 if lane == 'stage' else 1.8)
    finally:
        connection.close()


def run_case(root, case, seconds):
    fixture = root / case
    fixture.mkdir(exist_ok=False)
    home = fixture / 'home'
    home.mkdir()
    data = home / 'data/opencode'
    data.mkdir(parents=True)
    database = fixture / 'case.db'
    shutil.copyfile(root / 'seed.db', database)
    auth_data = json.loads(AUTH.read_text(encoding='utf-8'))
    assert 'openai' in auth_data, 'No OpenAI authentication entry'
    auth_path = data / 'auth.json'
    auth_path.write_text(json.dumps({'openai': auth_data['openai']}), encoding='utf-8')
    replay = json.loads((root / 'request.json').read_text(encoding='utf-8'))
    # Isolated directory avoids real workspace scanners, skill discovery and MCP.
    directory = str(fixture.resolve())
    if case != 'short':
        # Keep every old message, but relocate only the copied session's filesystem context.
        with sqlite3.connect(database) as db:
            db.execute('UPDATE session SET directory=? WHERE id=?', (directory,SESSION))
    config = dict(model='openai/gpt-6.1-sol', small_model='openai/gpt-6.1-sol', enabled_providers=['openai'],
                  permission='deny', snapshot=False, lsp=False, formatter=False, autoupdate=False, plugin=[], mcp={})
    config['$schema'] = 'https://opencode.ai/config.json'
    config_path = home / 'opencode.json'
    config_path.write_text(json.dumps(config), encoding='utf-8')
    with socket.socket() as reservation:
        reservation.bind(('127.0.0.1',0))
        port = reservation.getsockname()[1]
    assert port != 4096
    base = f'http://127.0.0.1:{port}'
    env = dict(os.environ, HOME=str(home), USERPROFILE=str(home), XDG_CONFIG_HOME=str(home/'config'),
               XDG_DATA_HOME=str(home/'data'), XDG_CACHE_HOME=str(home/'cache'), XDG_STATE_HOME=str(home/'state'),
               OPENCODE_DB=str(database), OPENCODE_CONFIG=str(config_path), OPENCODE_CONFIG_CONTENT=json.dumps(config),
               OPENCODE_DISABLE_PROJECT_CONFIG='1', OPENCODE_PURE='1', OPENCODE_DISABLE_EXTERNAL_SKILLS='1')
    env.pop('OPENCODE_DISABLE_DEFAULT_PLUGINS',None)
    env.pop('OPENCODE_SERVER_PASSWORD',None)
    child = None
    stop = threading.Event()
    health_samples = []
    poll_samples = []
    threads = []
    try:
        with (fixture/'stdout.log').open('w',encoding='utf-8') as stdout, (fixture/'stderr.log').open('w',encoding='utf-8') as stderr:
            child = subprocess.Popen([str(EXECUTABLE),'serve','--hostname','127.0.0.1','--port',str(port)],
                                     cwd=fixture,env=env,stdout=stdout,stderr=stderr,creationflags=subprocess.CREATE_NO_WINDOW)
            emit(root,'server_started',case=case,pid=child.pid,port=port)
            deadline = time.monotonic()+60
            while True:
                health = request(base,'/global/health')
                if health['ok']:
                    emit(root,'ready',case=case,**health)
                    break
                if child.poll() is not None or time.monotonic()>deadline:
                    raise RuntimeError(f'{case}: isolated server did not become ready')
                time.sleep(1)
            from urllib.parse import quote
            query = '?directory='+quote(directory,safe='')
            if case == 'short':
                created = request(base,'/session'+query,dict(title='Isolated short OpenCode health comparison'),timeout=15)
                assert created['ok'], created
                session = created['body']['id']
                payload = dict(model=replay['payload']['model'], variant=replay['payload'].get('variant'),
                               messageID='msg_probe_'+uuid.uuid4().hex,
                               parts=[dict(type='text',text='Diagnostic control: do not use tools. Reply with exactly PROBE_COMPLETE.')])
            else:
                session = SESSION
                payload = replay['payload']
            # Tools are denied by the isolated configuration; neither case performs business work.
            prompt = payload['messageID']
            def monitor():
                while not stop.is_set():
                    sample = dict(time=now(),**request(base,'/global/health'))
                    health_samples.append(sample)
                    if not sample['ok'] or len(health_samples)%10 == 1:
                        emit(root,'health',case=case,**sample)
                    stop.wait(1)
            monitor_thread = threading.Thread(target=monitor,daemon=True)
            monitor_thread.start()
            threads.append(monitor_thread)
            if case == 'history-polling':
                for lane in ['stage', 'preview']:
                    thread = threading.Thread(target=poll_todograph,
                                              args=(root,case,base,session,prompt,query,lane,stop,poll_samples),daemon=True)
                    thread.start()
                    threads.append(thread)
            emit(root,'submitting',case=case,session=session,prompt=prompt)
            submitted = request(base,f'/session/{session}/prompt_async'+query,payload,timeout=10)
            emit(root,'submitted',case=case,**submitted)
            start = time.monotonic()
            last = None
            outcome = 'observation_deadline'
            completed_at = None
            while time.monotonic()-start < seconds:
                state = progress(database,session,prompt)
                if state != last:
                    emit(root,'model_progress',case=case,elapsed=round(time.monotonic()-start,1),messages=state)
                    last = state
                if any(item['completed'] for item in state):
                    completed_at = completed_at or time.monotonic()
                    if time.monotonic()-completed_at >= 10:
                        outcome = 'completed'
                        break
                if len(health_samples)>=5 and all(not item['ok'] for item in health_samples[-5:]):
                    outcome = 'five_consecutive_health_failures'
                    break
                if child.poll() is not None:
                    outcome = 'server_exited'
                    break
                time.sleep(1)
            stop.set()
            for thread in threads:
                thread.join(timeout=7)
            poll_summary = {}
            for endpoint in sorted({sample['endpoint'] for sample in poll_samples}):
                endpoint_samples = [sample for sample in poll_samples if sample['endpoint'] == endpoint]
                poll_summary[endpoint] = dict(ok=sum(sample['ok'] for sample in endpoint_samples),
                                             failed=sum(not sample['ok'] for sample in endpoint_samples),
                                             bytes=sum(sample.get('bytes',0) for sample in endpoint_samples),
                                             max_ms=max(sample['ms'] for sample in endpoint_samples))
            summary = dict(case=case,pid=child.pid,outcome=outcome,elapsed=round(time.monotonic()-start,1),
                           health_ok=sum(item['ok'] for item in health_samples),health_failed=sum(not item['ok'] for item in health_samples),
                           max_health_ms=max((item['ms'] for item in health_samples),default=None),final_progress=last,
                           polling=poll_summary,monitor_threads_stopped=all(not thread.is_alive() for thread in threads))
            if outcome == 'completed' and last and not last[-1]['error']:
                with connect_readonly(database) as db:
                    text = ''.join(json.loads(row[0]).get('text','') for row in db.execute(
                        "SELECT data FROM part WHERE message_id=? AND json_extract(data,'$.type')='text' ORDER BY time_created,id", (last[-1]['id'],)))
                summary['response_verified'] = text == 'PROBE_COMPLETE' if case == 'short' else isinstance(json.loads(text),dict)
                summary['tool_calls'] = sum(part['type'] == 'tool' for item in last for part in item['parts'])
            (fixture/'summary.json').write_text(json.dumps(summary,indent=2),encoding='utf-8')
            (fixture/'health.json').write_text(json.dumps(health_samples,indent=2),encoding='utf-8')
            (fixture/'polling.json').write_text(json.dumps(poll_samples,indent=2),encoding='utf-8')
            emit(root,'case_finished',**summary)
    finally:
        stop.set()
        for thread in threads:
            thread.join(timeout=7)
        if child is not None and child.poll() is None:
            # Only this exact Popen-owned fixture server is killed. No production PID lookup.
            child.kill()
            child.wait(timeout=15)
        auth_path.unlink(missing_ok=True)
        emit(root,'cleaned_up',case=case,pid=child.pid if child else None,child_exited=child is None or child.poll() is not None,auth_removed=not auth_path.exists())


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--root',type=Path,required=True)
    parser.add_argument('--prepare',action='store_true')
    parser.add_argument('--case',choices=['short','history','history-polling'])
    parser.add_argument('--seconds',type=int,default=180)
    args = parser.parse_args()
    assert os.environ.get('BOY_SCOUT_VERIFY_SESSION'), 'Run through scripts/invoke-verify.ps1'
    root = args.root.resolve()
    assert root.parent == Path(os.environ['TEMP'],'opencode').resolve(), 'Fixture must use the pre-approved temp root'
    if args.prepare:
        prepare(root)
    if args.case:
        run_case(root,args.case,args.seconds)


if __name__ == '__main__':
    main()
