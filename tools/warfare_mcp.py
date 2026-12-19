#!/usr/bin/env python3
"""Launch a local Warfare-enabled game and expose its registry over MCP stdio."""

import argparse
import json
import os
from pathlib import Path
import shutil
import socket
import subprocess
import sys
import tempfile
import time


ROOT = Path(__file__).resolve().parents[1]
PROJECT = ROOT / "sandbox3d"


def tool(name, description, properties=None, required=()):
    return {
        "name": name,
        "description": description,
        "inputSchema": {
            "type": "object",
            "properties": properties or {},
            "required": list(required),
            "additionalProperties": False,
        },
    }


NETWORK_TOOLS = [
    tool("network_smoke", "Run two local Godot clients against a private loopback directory and compare their final tick and hash."),
]
LAN_TOOLS = [
    tool("network_lan_smoke", "Run a debug LAN host and the configured guest via the game's debug API or SSH. Verify LAN discovery and join, and compare the final tick, hash and journals."),
]


def godot_binary(path):
    candidates = [path] if path else [
        os.environ.get("OPENRTS_GODOT"),
        shutil.which("godot-mono"),
        shutil.which("godot4-mono"),
        ROOT.parent / "Godot_mono.app",
        Path("/Applications/Godot_mono.app"),
        Path.home() / "Applications/Godot_mono.app",
    ]
    for candidate in filter(None, candidates):
        executable = Path(shutil.which(str(candidate)) or candidate).expanduser().resolve()
        if executable.suffix == ".app":
            executable /= "Contents/MacOS/Godot"
        if executable.is_file() and os.access(executable, os.X_OK):
            return executable
    raise SystemExit("Set OPENRTS_GODOT or pass --godot with the Godot .NET executable.")


def connect(channel, endpoint, process, log_path):
    deadline = time.monotonic() + 25
    while time.monotonic() < deadline:
        if process.poll() is not None:
            break
        try:
            channel.connect(str(endpoint))
            channel.settimeout(22)
            return
        except (FileNotFoundError, ConnectionRefusedError):
            time.sleep(0.05)
    raise RuntimeError(f"Godot did not open the Warfare-MCP socket. See {log_path}")


def respond(request_id, result=None, error=None):
    response = {"jsonrpc": "2.0", "id": request_id}
    response.update({"error": error} if error else {"result": result})
    print(json.dumps(response, ensure_ascii=False), flush=True)


def serve(tools, call_tool, resources=(), read_resource=None):
    tool_names = {entry["name"] for entry in tools}
    resource_types = {entry["uri"]: entry["mimeType"] for entry in resources}
    for line in sys.stdin:
        try:
            request = json.loads(line)
        except json.JSONDecodeError:
            respond(None, error={"code": -32700, "message": "Parse error"})
            continue
        if not isinstance(request, dict) or request.get("jsonrpc") != "2.0":
            respond(None, error={"code": -32600, "message": "Invalid JSON-RPC request"})
            continue
        if "id" not in request:
            continue
        request_id = request["id"]
        method = request.get("method")
        params = request.get("params", {})
        if not isinstance(params, dict):
            respond(request_id, error={"code": -32602, "message": "Expected a params object"})
            continue
        name = params.get("name")
        if method == "initialize":
            version = params.get("protocolVersion")
            supported = ("2024-11-05", "2025-03-26", "2025-06-18", "2025-11-25")
            capabilities = {"tools": {}}
            if resources:
                capabilities["resources"] = {}
            respond(request_id, {
                "protocolVersion": version if version in supported else supported[-1],
                "capabilities": capabilities,
                "serverInfo": {"name": "warfare-mcp", "version": "0.1.0"},
            })
        elif method == "ping":
            respond(request_id, {})
        elif method == "tools/list":
            respond(request_id, {"tools": tools})
        elif method == "resources/list" and read_resource is not None:
            respond(request_id, {"resources": resources})
        elif method == "resources/read" and read_resource is not None:
            uri = params.get("uri")
            if not isinstance(uri, str) or uri not in resource_types:
                respond(request_id, error={"code": -32002, "message": "Unknown Warfare-MCP resource"})
                continue
            payload = read_resource(uri)
            if "error" in payload:
                respond(request_id, error={"code": -32603, "message": payload["error"]})
            else:
                respond(request_id, {"contents": [
                    {"uri": uri, "mimeType": resource_types[uri], "text": json.dumps(payload["result"], ensure_ascii=False)},
                ]})
        elif method == "tools/call" and isinstance(name, str) and name in tool_names:
            arguments = params.get("arguments", {})
            if not isinstance(arguments, dict):
                respond(request_id, error={"code": -32602, "message": "Expected an arguments object"})
                continue
            payload = call_tool(name, arguments)
            message = payload.get("error")
            data = payload.get("result")
            result = {"content": [{"type": "text", "text": message or json.dumps(data)}]}
            if message:
                result["isError"] = True
            if isinstance(data, dict):
                result["structuredContent"] = data
            respond(request_id, result)
        else:
            error = {"code": -32602, "message": "Unknown Warfare-MCP tool"} if method == "tools/call" else {
                "code": -32601, "message": "Method not found",
            }
            respond(request_id, error=error)


def request_game(game, request):
    body = json.dumps(request).encode()
    if len(body) > 8192:
        return {"error": "Tool arguments exceed 8192 bytes."}
    game.write(body + b"\n")
    game.flush()
    reply = game.readline()
    if not reply:
        raise RuntimeError("The Godot match closed.")
    return json.loads(reply)


def call_network_smoke(name, command, arguments):
    if arguments:
        return {"error": f"{name} takes no arguments."}
    runs = ROOT / "artifacts/warfare-mcp"
    runs.mkdir(parents=True, exist_ok=True)
    output = Path(tempfile.mkdtemp(prefix=name.replace("_", "-") + "-", dir=runs))
    with (output.parent / f"{output.name}.log").open("wb") as log:
        process = subprocess.run(
            [sys.executable, *command, "--output", str(output)],
            cwd=ROOT, stdin=subprocess.DEVNULL, stdout=log, stderr=log,
        )
    report_path = output / "report.json"
    report = json.loads(report_path.read_text(encoding="utf-8")) if report_path.exists() else {"passed": False}
    result = {"result": {**report, "artifacts": str(output), "runner_log": str(output.parent / f"{output.name}.log")}}
    if process.returncode or not report["passed"]:
        result["error"] = report.get("error", "The network smoke runner failed. See runner_log.")
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--godot", help="Godot .NET executable or macOS app bundle")
    parser.add_argument("--project", type=Path, help="Godot project directory (default: OpenWarfare sandbox3d)")
    display = parser.add_mutually_exclusive_group()
    display.add_argument("--windowed", action="store_true", help="Show a normal interactive Godot window")
    display.add_argument("--headless", action="store_true", help="Run without a graphics renderer")
    network = parser.add_mutually_exclusive_group()
    network.add_argument("--debug-network-smoke", action="store_true", help="Expose only the isolated local network smoke tool")
    network.add_argument("--debug-lan-inventory", type=Path, help="Expose only the debug LAN smoke tool for this guest inventory")
    parser.add_argument("game_args", nargs=argparse.REMAINDER, help="Game arguments after --")
    args = parser.parse_args()
    binary = godot_binary(args.godot)
    if args.debug_network_smoke or args.debug_lan_inventory:
        if args.windowed or args.headless or args.project or args.game_args:
            parser.error("Network smoke launches its own headless clients and takes no game arguments.")
        if args.debug_lan_inventory:
            inventory = args.debug_lan_inventory.expanduser().resolve()
            if not inventory.is_file():
                parser.error("--debug-lan-inventory must point to a local inventory file.")
            command = [str(ROOT / "tools/verify_lan_smoke.py"), "--inventory", str(inventory), "--godot", str(binary)]
            smoke_tools = LAN_TOOLS
        else:
            command = [str(ROOT / "tools/verify_directory.py"), str(binary), "--debug-network-smoke"]
            smoke_tools = NETWORK_TOOLS
        serve(smoke_tools, lambda name, arguments: call_network_smoke(name, command, arguments))
        return
    if os.name != "posix":
        parser.error("Warfare-MCP currently needs a POSIX local socket.")
    if sys.platform != "darwin" and not (args.windowed or args.headless):
        parser.error("Background graphics currently require macOS. Pass --windowed or --headless.")
    project = (args.project or PROJECT).resolve()
    if not (project / "project.godot").is_file():
        parser.error("--project must identify a Godot project directory.")
    game_args = args.game_args[1:] if args.game_args[:1] == ["--"] else args.game_args
    launch_args = ["--headless"] if args.headless else []
    if sys.platform == "darwin" and not (args.windowed or args.headless):
        # The embedded display keeps the graphics renderer without activating a macOS application.
        launch_args = ["--embedded", "--debug", "--skip-breakpoints", "--ignore-error-breaks"]
    logs = project / "artifacts/warfare-mcp"
    logs.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="wf-", dir="/tmp") as directory:
        endpoint = Path(directory) / "game.sock"
        log_path = logs / f"{Path(directory).name}.log"
        command = [
            str(binary), *launch_args, "--path", str(project), "--log-file", str(Path(directory) / "godot.log"),
            "--", f"--warfare-mcp={endpoint}", *game_args,
        ]
        with log_path.open("wb") as log, socket.socket(socket.AF_UNIX) as channel:
            process = subprocess.Popen(command, cwd=ROOT, stdin=subprocess.DEVNULL, stdout=log, stderr=log)
            try:
                connect(channel, endpoint, process, log_path)
                with channel.makefile("rwb") as game:
                    reply = request_game(game, {"method": "catalogue"})
                    if "error" in reply:
                        raise RuntimeError(reply["error"])
                    catalogue = reply["result"]
                    serve(
                        catalogue["tools"],
                        lambda name, arguments: request_game(game, {"method": "call", "name": name, "arguments": arguments}),
                        catalogue["resources"],
                        (lambda uri: request_game(game, {"method": "read", "uri": uri})) if catalogue["resources"] else None,
                    )
            except (OSError, RuntimeError) as error:
                raise SystemExit(f"{error}\nGodot log: {log_path}") from None
            finally:
                if process.poll() is None:
                    process.terminate()
                    try:
                        process.wait(timeout=3)
                    except subprocess.TimeoutExpired:
                        process.kill()
                        process.wait()


if __name__ == "__main__":
    main()
