#!/usr/bin/env python3
"""Exercise a real optional HTTP directory and native Godot catalogue and host admission."""
import argparse
import json
import os
from pathlib import Path
import secrets
import socket
import subprocess
import tempfile
import time
import urllib.request

from network_smoke_report import ROLES as roles, check_match, smoke_stages

parser = argparse.ArgumentParser()
parser.add_argument('godot')
parser.add_argument('--visible', action='store_true')
parser.add_argument('--debug-network-smoke', action='store_true', help='Run an isolated loopback lobby and report its stages')
parser.add_argument('--output', type=Path)
args = parser.parse_args()
if args.debug_network_smoke and args.visible:
    parser.error('--debug-network-smoke runs headless')
root = Path(__file__).resolve().parent.parent
output = (args.output or Path(tempfile.mkdtemp(prefix='openrts-directory-'))).resolve()
output.mkdir(parents=True, exist_ok=True)
if args.debug_network_smoke and any(output.iterdir()):
    parser.error('--debug-network-smoke requires an empty output directory')

def port():
    with socket.socket() as probe:
        probe.bind(('127.0.0.1', 0))
        return probe.getsockname()[1]

url = f'http://127.0.0.1:{port()}'
match_port = port()
while url.endswith(f':{match_port}'):
    match_port = port()
processes = []
logs = []
result = {'passed': False, 'peers': {}}
smoke_env = {**os.environ, 'OPENRTS_NETWORK_SMOKE_PASSWORD': secrets.token_urlsafe(24)} if args.debug_network_smoke else None


def peer_stages(role):
    log_path = output / f'{role}.log'
    if not log_path.exists():
        return []
    return smoke_stages(log_path.read_text(encoding='utf-8', errors='replace'))


try:
    log = (output / 'directory.log').open('w'); logs.append(log)
    directory_options = ['--urls=' + url]
    if not args.debug_network_smoke: directory_options += ['--signing-key=' + str(output / 'key.pem')]
    processes.append(subprocess.Popen(['dotnet', str(root / 'tools/OpenWarfareRTS.MatchDirectory/bin/Debug/net10.0/OpenWarfareRTS.MatchDirectory.dll'),
                                       *directory_options], cwd=root, stdout=log, stderr=subprocess.STDOUT))
    deadline = time.monotonic() + 10
    while True:
        try:
            with urllib.request.urlopen(url + '/v1/info', timeout=.5) as response:
                if response.status == 200: break
        except OSError:
            if time.monotonic() > deadline: raise TimeoutError('Directory did not start')
            time.sleep(.1)
    for role in roles:
        command = [args.godot]
        if not args.visible: command += ['--headless']
        else: command += ['--resolution', '1280x800']
        if args.debug_network_smoke: command += ['--log-file', str(output / (role + '.engine.log'))]
        command += ['--path', str(root / 'sandbox'), '--', '--verify-network=' + role,
                    '--directory-test=' + url, '--network-port=' + str(match_port)]
        if args.debug_network_smoke: command += ['--debug-network-smoke=' + str(output)]
        if args.visible: command += ['--capture=' + str(output / (role + '.png'))]
        log = (output / (role + '.log')).open('w'); logs.append(log)
        processes.append(subprocess.Popen(command, cwd=root, stdout=log, stderr=subprocess.STDOUT, env=smoke_env))
    if args.debug_network_smoke:
        deadline = time.monotonic() + 50
        while True:
            statuses = [process.poll() for process in processes[1:]]
            for role, status in zip(roles, statuses):
                if status:
                    raise RuntimeError(f'{role} exited with code {status}. See {output / (role + ".log")}')
            if all(status == 0 for status in statuses): break
            if time.monotonic() >= deadline: raise TimeoutError('Network smoke peers did not finish')
            time.sleep(.05)
    else:
        for process in processes[1:]: process.wait(timeout=55)
    hashes = []
    for role, process in zip(roles, processes[1:]):
        text = (output / (role + '.log')).read_text(encoding='utf-8')
        if process.returncode or 'OPENRTS_NETWORK_PASS:' not in text: raise RuntimeError(role + ' failed:\n' + text)
        if role == 'join' and 'OPENRTS_DIRECTORY_UI_JOIN:' not in text: raise RuntimeError('Guest bypassed directory controls')
        if not args.debug_network_smoke and role == 'join' and 'OPENRTS_DIRECTORY_CAPACITY:2 disabled, 8 enabled' not in text:
            raise RuntimeError('Lobby capacities were not checked in the browser')
        hashes += [line.split(':', 1)[1] for line in text.splitlines() if line.startswith('OPENRTS_NETWORK_PASS:')]
    if len(hashes) != 2 or len(set(hashes)) != 1: raise RuntimeError('Directory peers disagree')
    if args.debug_network_smoke:
        peers = {role: peer_stages(role) for role in roles}
        match = check_match(peers)
        joined = {stage['stage']: stage['details'] for stage in peers['join']}
        if joined['listed']['source'] != url or joined['join_requested']['port'] != match_port:
            raise RuntimeError('Guest selected a lobby outside the smoke run')
        result.update(match, passed=True)
        print(f"PASS debug network smoke: listed and joined, both commands applied, tick {result['tick']}, hash {result['hash']}")
    else:
        print('PASS Godot NET5: publish, account session, catalogue UI, host-assigned seat, TLS match, identical hashes and replay')
    print('Artifacts:', output)
except Exception as error:
    result['error'] = str(error).splitlines()[0]
    raise
finally:
    for process in processes:
        if process.poll() is None: process.kill(); process.wait()
    for log in logs: log.close()
    if args.debug_network_smoke:
        result['peers'] = {role: peer_stages(role) for role in roles}
        (output / 'report.json').write_text(json.dumps(result, indent=2) + '\n', encoding='utf-8')
