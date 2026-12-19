#!/usr/bin/env python3
"""Run the Warfare debug LAN smoke with a local host and a debug API or SSH guest."""

import argparse
import base64
from concurrent.futures import ThreadPoolExecutor, as_completed
import hashlib
import ipaddress
import json
import os
from pathlib import Path
import platform
import re
import secrets
import socket
import ssl
import struct
import subprocess
import sys
import tempfile
import uuid

from network_smoke_report import ROLES, check_match, smoke_stages
from warfare_mcp import ROOT, godot_binary


WORKER = [sys.executable, str(Path(__file__).resolve()), "--worker"]
CLIENT_TIMEOUT = 55
JOURNAL_LIMIT = 4 * 1024 * 1024
LOG_LIMIT = 256 * 1024
API_RESPONSE_LIMIT = 8 * 1024 * 1024


def lan_address(value):
    address = ipaddress.IPv4Address(value)
    if address.is_loopback or address.is_unspecified or address.is_multicast:
        raise ValueError("host_address must be the host's LAN interface IPv4 address.")
    return str(address)


def run_worker(godot):
    job = json.load(sys.stdin)
    role, run_id, port, password = (job[key] for key in ("role", "run_id", "port", "password"))
    if (role not in ROLES or uuid.UUID(hex=run_id).hex != run_id or type(port) is not int
            or not 1 <= port <= 65535 or not re.fullmatch(r"[A-Za-z0-9_-]{32}", password)):
        raise ValueError("Invalid smoke job.")
    binary = godot_binary(godot)
    if not (ROOT / "sandbox/.godot/mono/temp/bin/Debug/OpenWarfareRTS.Sandbox.dll").is_file():
        raise RuntimeError("Build the Godot sandbox on this worker before running the smoke.")
    with tempfile.TemporaryDirectory(prefix="warfare-lan-") as workdir:
        output = Path(workdir)
        command = [
            str(binary), "--headless", "--path", str(ROOT / "sandbox"), "--log-file", str(output / "engine.log"),
            "--", f"--verify-network={role}", f"--debug-network-smoke={output}", f"--debug-lan-run={run_id}",
            f"--network-port={port}", "--lan-test=auto",
        ]
        if role == "host":
            command.append(f"--debug-lan-bind={lan_address(job['host_address'])}")
        error = None
        log_path = output / "client.log"
        with log_path.open("wb") as log:
            try:
                status = subprocess.run(
                    command, cwd=ROOT, stdin=subprocess.DEVNULL, stdout=log, stderr=subprocess.STDOUT,
                    env={**os.environ, "OPENRTS_NETWORK_SMOKE_PASSWORD": password}, timeout=CLIENT_TIMEOUT,
                ).returncode
            except subprocess.TimeoutExpired:
                status, error = None, f"Godot exceeded {CLIENT_TIMEOUT} seconds."
        with log_path.open("rb") as log:
            log.seek(max(0, log_path.stat().st_size - LOG_LIMIT))
            log_text = log.read().decode("utf-8", errors="replace").replace(password, "[redacted]")
        journal = output / f"{role}.journal"
        journal_data = None
        if journal.is_file():
            if journal.stat().st_size <= JOURNAL_LIMIT:
                journal_data = base64.b64encode(journal.read_bytes()).decode("ascii")
            else:
                error = "Match journal exceeds the artifact size limit."
        print(json.dumps({
            "hostname": socket.gethostname(), "os": platform.platform(), "status": status,
            "log": log_text, "journal": journal_data, "error": error,
        }))


def ssh_worker(inventory):
    guest = inventory["guest"]
    target, command = guest["ssh"], guest["command"]
    if not re.fullmatch(r"[A-Za-z0-9_][A-Za-z0-9_.@:-]*", target) or not command.strip():
        raise ValueError("Set guest.ssh to an SSH alias or user@host and guest.command to the smoke worker command.")
    return ["ssh", "-T", "-o", "BatchMode=yes", "-o", "ConnectTimeout=8", "--", target, command]


def api_worker(guest, inventory_dir):
    address, separator, port = guest["api"].rpartition(":")
    if not separator or not port.isdecimal() or not 1 <= int(port) <= 65535:
        raise ValueError("Set guest.api to the debug guest's IPv4 address and API port.")
    endpoint = (str(ipaddress.IPv4Address(address)), int(port))
    fingerprint = guest["cert_sha256"]
    if not re.fullmatch(r"[a-fA-F0-9]{64}", fingerprint):
        raise ValueError("Set guest.cert_sha256 to the fingerprint printed by the debug API.")
    token_file = inventory_dir / Path(guest["token_file"]).expanduser()
    token = token_file.read_text(encoding="utf-8").strip()
    if not re.fullmatch(r"[a-fA-F0-9]{64}", token):
        raise ValueError("The debug API token file must contain 64 hex digits.")

    def call(job):
        return call_api_worker(endpoint, fingerprint.lower(), token, job)

    return call


def call_api_worker(endpoint, fingerprint, token, job):
    # Pin the certificate from the guest's local console before sending credentials or job details.
    context = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
    context.minimum_version = ssl.TLSVersion.TLSv1_2
    context.check_hostname = False
    context.verify_mode = ssl.CERT_NONE
    with socket.create_connection(endpoint, timeout=5) as raw, context.wrap_socket(raw) as stream:
        peer = hashlib.sha256(stream.getpeercert(binary_form=True)).hexdigest()
        if not secrets.compare_digest(peer, fingerprint):
            raise RuntimeError("The guest debug API certificate fingerprint does not match the inventory.")
        request = json.dumps({
            "method": "lan_smoke.join.v1", "token": token,
            "run_id": job["run_id"], "port": job["port"], "password": job["password"],
        }).encode("utf-8")
        stream.settimeout(CLIENT_TIMEOUT + 8)
        stream.sendall(struct.pack("!I", len(request)) + request)
        with stream.makefile("rb") as reader:
            header = reader.read(4)
            if len(header) != 4:
                raise RuntimeError("The guest debug API closed without a reply.")
            (size,) = struct.unpack("!I", header)
            if not 1 <= size <= API_RESPONSE_LIMIT:
                raise RuntimeError("Invalid response size from the guest debug API.")
            payload = reader.read(size)
            if len(payload) != size:
                raise RuntimeError("Incomplete response from the guest debug API.")
    reply = json.loads(payload)
    if "status" not in reply:
        raise RuntimeError(reply["error"])
    return reply, ""


def call_worker(command, job):
    process = subprocess.run(
        command, input=json.dumps(job), capture_output=True, text=True, encoding="utf-8", errors="replace",
        timeout=CLIENT_TIMEOUT + 12,
    )
    stderr = process.stderr.replace(job["password"], "[redacted]")
    if process.returncode:
        raise RuntimeError(stderr.strip() or f"Worker exited with code {process.returncode}.")
    try:
        return json.loads(process.stdout), stderr
    except json.JSONDecodeError as error:
        raise RuntimeError("Expected a JSON reply from the smoke worker stdout.") from error


def run_smoke(args):
    output = args.output.resolve() if args.output else Path(tempfile.mkdtemp(prefix="openrts-lan-"))
    output.mkdir(parents=True, exist_ok=True)
    if any(output.iterdir()):
        raise ValueError("The smoke needs an empty output directory.")
    local = args.local_guest is not None or args.local_api
    run_id = uuid.uuid4().hex
    report = {
        "passed": False, "mode": "single-machine" if local else "two-machines",
        "run_id": run_id, "peers": {}, "workers": {},
    }
    try:
        inventory = ({"host_address": args.local_guest} if args.local_guest is not None
                     else json.loads(args.inventory.read_text(encoding="utf-8")))
        address = lan_address(inventory["host_address"])
        match_port = inventory.get("match_port", 0)
        if type(match_port) is not int or not 0 <= match_port <= 65535:
            raise ValueError("match_port must be an integer from 0 to 65535.")
        with socket.socket() as probe:
            probe.bind((address, match_port))
            port = probe.getsockname()[1]
        report["endpoint"] = {"address": address, "port": port}
        password = secrets.token_urlsafe(24)
        job = {"run_id": run_id, "port": port, "password": password}
        host = [*WORKER, "--godot", str(godot_binary(args.godot))]
        if "api" in inventory.get("guest", {}):
            guest = api_worker(inventory["guest"], args.inventory.resolve().parent)
            report["guest_transport"] = "debug-api"
        else:
            if args.local_api:
                raise ValueError("--local-api requires guest.api in the inventory.")
            command = host if local else ssh_worker(inventory)
            report["guest_transport"] = "local" if local else "ssh"

            def guest(job):
                return call_worker(command, job)

        errors = []
        with ThreadPoolExecutor(max_workers=2) as pool:
            calls = {
                pool.submit(call_worker, host, {**job, "role": "host", "host_address": address}): "host",
                pool.submit(guest, {**job, "role": "join"}): "join",
            }
            for future in as_completed(calls):
                role = calls[future]
                try:
                    reply, stderr = future.result()
                    (output / f"{role}.log").write_text(reply["log"], encoding="utf-8")
                    if stderr.strip():
                        (output / f"{role}.worker.log").write_text(stderr, encoding="utf-8")
                    report["workers"][role] = {key: reply[key] for key in ("hostname", "os", "status")}
                    report["peers"][role] = smoke_stages(reply["log"])
                    if reply["journal"]:
                        (output / f"{role}.journal").write_bytes(base64.b64decode(reply["journal"], validate=True))
                    if reply["error"] or reply["status"] != 0:
                        raise RuntimeError(reply["error"] or f"Godot exited with code {reply['status']}. See {role}.log.")
                except (KeyError, OSError, RuntimeError, ValueError, subprocess.TimeoutExpired) as error:
                    errors.append(f"{role}: {error}")
        if errors:
            raise RuntimeError("\n".join(errors))
        match = check_match(report["peers"])
        joins = {stage["stage"]: stage["details"] for stage in report["peers"]["join"]}
        if joins["listed"] != {"source": "lan", "title": f"Warfare smoke {run_id}"} or joins["join_requested"] != report["endpoint"]:
            raise RuntimeError("Guest did not select the expected lobby from LAN discovery.")
        if (output / "host.journal").read_bytes() != (output / "join.journal").read_bytes():
            raise RuntimeError("Host and guest journals differ.")
        report.update(match)
        same_host = report["workers"]["host"]["hostname"].casefold() == report["workers"]["join"]["hostname"].casefold()
        if not local and same_host:
            raise RuntimeError("Both workers reported the same hostname. Use distinct machines for the two-machine run.")
        if args.local_api and not same_host:
            raise RuntimeError("--local-api expects both participants on the same machine.")
        report["passed"] = True
        print(f"PASS debug LAN smoke ({report['mode']}): tick {report['tick']}, hash {report['hash']}")
    except (KeyError, OSError, RuntimeError, ValueError, SystemExit) as error:
        report["error"] = str(error)
        print(report["error"], file=sys.stderr)
    finally:
        (output / "report.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
        print(f"Artifacts: {output}")
    return 0 if report["passed"] else 1


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--inventory", type=Path, help="Local JSON file with host_address and the fixed debug API or SSH guest")
    mode.add_argument("--local-guest", metavar="HOST_IPV4", help="Exercise the real UDP discovery with both workers on this machine")
    mode.add_argument("--worker", action="store_true", help=argparse.SUPPRESS)
    parser.add_argument("--local-api", action="store_true", help="Mark an API run on one machine as single-machine")
    parser.add_argument("--godot", help="Local Godot .NET executable or macOS app bundle")
    parser.add_argument("--output", type=Path, help="Empty directory for smoke artifacts")
    args = parser.parse_args()
    if args.local_api and not args.inventory:
        parser.error("--local-api requires --inventory.")
    if args.worker:
        run_worker(args.godot)
        return 0
    return run_smoke(args)


if __name__ == "__main__":
    sys.exit(main())
