"""Read-only production health probes identified by client port and ETW timestamp."""
import argparse
import collections
import ctypes as c
from ctypes import wintypes as w
import datetime
import json
import os
from pathlib import Path
import socket
import struct
import subprocess
import sys
import time


def now():
    return datetime.datetime.now(datetime.timezone.utc).isoformat()


def tcp_rows():
    ip = c.WinDLL('iphlpapi')
    query = ip.GetExtendedTcpTable
    query.argtypes = [c.c_void_p,c.POINTER(w.DWORD),w.BOOL,w.ULONG,c.c_int,w.ULONG]
    query.restype = w.DWORD
    size = w.DWORD()
    query(None,c.byref(size),False,2,5,0)
    buffer = c.create_string_buffer(size.value)
    result = query(buffer,c.byref(size),False,2,5,0)
    if result:
        raise OSError(result,'GetExtendedTcpTable')
    rows = []
    for offset in range(4,4+24*struct.unpack_from('<I',buffer)[0],24):
        state,local,local_port,remote,remote_port,pid = struct.unpack_from('<6I',buffer,offset)
        rows.append(dict(state=state,local_port=socket.ntohs(local_port & 0xffff),
                         remote_port=socket.ntohs(remote_port & 0xffff),pid=pid))
    return rows


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--root',type=Path,required=True)
    parser.add_argument('--seconds',type=int,default=180)
    args = parser.parse_args()
    assert os.environ.get('BOY_SCOUT_VERIFY_SESSION'), 'Use the shared verification lock'
    root = args.root.resolve()
    assert root.is_dir()
    servers = set()
    sampled = set()
    samples = []
    def emit(event,**values):
        record = dict(time=now(),event=event,**values)
        text = json.dumps(record)
        print(text,flush=True)
        with (root/'probes.jsonl').open('a',encoding='utf-8') as output:
            output.write(text+'\n')
    try:
        deadline = time.monotonic()+args.seconds
        while time.monotonic()<deadline:
            rows = tcp_rows()
            owners = [row['pid'] for row in rows if row['state']==2 and row['local_port']==4096]
            if len(set(owners)) != 1:
                emit('listener_missing',owners=owners)
                time.sleep(1)
                continue
            server = owners[0]
            servers.add(server)
            seq = len(samples)+1
            sample = dict(sequence=seq,start=now(),server_pid=server,
                          server_tcp_states=dict(collections.Counter(row['state'] for row in rows if row['pid']==server)))
            first = b''
            connection = socket.socket()
            connection.settimeout(3)
            start = time.monotonic()
            try:
                connection.bind(('127.0.0.1',0))
                sample['client_port'] = connection.getsockname()[1]
                connection.connect(('127.0.0.1',4096))
                sample['connect_ms'] = round((time.monotonic()-start)*1000,3)
                payload = (f'GET /global/health?trace=oc-9f7c-{seq} HTTP/1.1\r\nHost: 127.0.0.1:4096\r\n'
                           f'X-OpenCode-Diagnostic: 9f7c-{seq}\r\nConnection: close\r\n\r\n').encode()
                sample['sent_bytes'] = len(payload)
                connection.sendall(payload)
                sample['sent_at'] = now()
                first = connection.recv(4096)
                sample['first_byte_ms'] = round((time.monotonic()-start)*1000,3)
            except Exception as error:
                sample.update(error=type(error).__name__,failed_at=now(),deadline_ms=round((time.monotonic()-start)*1000,3))
                emit('health_deadline',**sample)
                # Keep this identifiable socket open while sampling the still-owned listener.
                current = [row for row in tcp_rows() if row['state']==2 and row['local_port']==4096 and row['pid']==server]
                helper = Path(os.environ['TEMP'])/'opencode/opencode-native-stacks-9f7c.py'
                if current and server not in sampled and helper.exists():
                    sampled.add(server)
                    with (root/f'native-{server}.jsonl').open('w',encoding='utf-8') as output:
                        result = subprocess.run([sys.executable,str(helper),str(server)],stdout=output,stderr=subprocess.STDOUT,timeout=20)
                    emit('native_sample',server_pid=server,returncode=result.returncode)
                if sample.get('sent_at'):
                    try:
                        connection.settimeout(3)
                        first = connection.recv(4096)
                        sample['delayed_first_byte_ms'] = round((time.monotonic()-start)*1000,3)
                    except OSError:
                        pass
            finally:
                connection.close()
            if first:
                sample['response_first_line'] = first.split(b'\r\n',1)[0].decode(errors='replace')
                sample['received_bytes'] = len(first)
            sample['end'] = now()
            samples.append(sample)
            emit('health_sample',**sample)
            time.sleep(1)
    finally:
        metadata = dict(probe_pid=os.getpid(),server_pids=sorted(servers),samples=len(samples),
                        deadline_failures=sum('error' in sample for sample in samples))
        (root/'probe-meta.json').write_text(json.dumps(metadata),encoding='utf-8')
        emit('probe_finished',**metadata)


if __name__=='__main__':
    main()
