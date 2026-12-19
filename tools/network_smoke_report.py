"""Verify the common gameplay stages of the Godot network smoke scenarios."""

import json


ROLES = ("host", "join")
REQUIRED = {
    "host": ("lobby_created", "playing", "command_applied", "finished"),
    "join": ("listed", "join_requested", "joined", "playing", "command_applied", "finished"),
}


def smoke_stages(log):
    prefix = "OPENRTS_NETWORK_SMOKE:"
    return [json.loads(line[len(prefix):]) for line in log.splitlines() if line.startswith(prefix)]


def check_match(peers):
    finished = {}
    for role, player in zip(ROLES, (1, 2)):
        stages = peers[role]
        if tuple(stage["stage"] for stage in stages) != REQUIRED[role]:
            raise RuntimeError(f"{role}: unexpected smoke stages {stages}")
        details = {stage["stage"]: stage["details"] for stage in stages}
        applied, playing = details["command_applied"], details["playing"]
        end = finished[role] = details["finished"]
        if applied["player"] != player or end["player"] != player or not (
                playing["tick"] <= applied["tick"] <= end["tick"]):
            raise RuntimeError(f"{role}: match ended without observing the local player command")
        entered = details["lobby_created" if role == "host" else "joined"]
        if entered["match"] != end["match"] or playing["match"] != end["match"]:
            raise RuntimeError(f"{role}: played a different lobby")
    host, guest = (finished[role] for role in ROLES)
    if any(host[field] != guest[field] for field in ("match", "map", "tick", "hash")):
        raise RuntimeError(f"Host and guest disagree: {host}, {guest}")
    return {field: host[field] for field in ("match", "map", "tick", "hash")}
