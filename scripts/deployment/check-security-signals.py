"""One read-only monitoring cycle. Only fixed signal names may reach the scheduler."""

import json
import os
from datetime import datetime, timezone
from pathlib import Path
import subprocess
import sys
from uuid import UUID


SIGNALS = {"audit_silent", "privilege_activity", "export_burst", "unattributed_export"}


def unique_fields(pairs):
    if len(dict(pairs)) != len(pairs):
        raise ValueError("Duplicate fields")
    return dict(pairs)


def positive(name, maximum):
    value = int(os.environ[name])
    if not 1 <= value <= maximum:
        raise ValueError(name)
    return value


def audit_signals():
    scope = os.environ["MONITOR_SCOPE"]
    if scope != "host":
        scope = str(UUID(scope))
    minutes = positive("MONITOR_WINDOW_MINUTES", 1440)
    limit = positive("MONITOR_EXPORT_LIMIT", 1000000)
    if not os.environ.get("PGSERVICE"):
        raise ValueError("PGSERVICE")
    result = subprocess.run(
        ["psql", "-X", "-qAt", "-w", "-v", "ON_ERROR_STOP=1",
         "-v", f"minutes={minutes}", "-v", f"limit={limit}",
         "-f", str(Path(__file__).with_name("security-signals.sql"))],
        stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
        timeout=15, check=True, env={**os.environ, "MONITOR_SCOPE": scope},
    )
    flags = json.loads(result.stdout, object_pairs_hook=unique_fields)
    if not isinstance(flags, dict) or flags.keys() != SIGNALS or any(
        type(value) is not bool for value in flags.values()
    ):
        raise ValueError("Invalid result")
    return {signal for signal, active in flags.items() if active}


def backup_signals(now):
    max_age = positive("MONITOR_BACKUP_MAX_MINUTES", 525600)
    with Path(os.environ["MONITOR_BACKUP_FILE"]).open("rb") as source:
        record = json.loads(source.read(4097), object_pairs_hook=unique_fields)
        if source.tell() > 4096:
            raise ValueError("Oversized record")
    if not isinstance(record, dict) or set(record) != {"status", "completed_utc"}:
        raise ValueError("Invalid backup record")
    if record["status"] not in ("success", "failed"):
        raise ValueError("Invalid status")
    completed = datetime.strptime(record["completed_utc"], "%Y-%m-%dT%H:%M:%SZ").replace(tzinfo=timezone.utc)
    age = (now - completed).total_seconds()
    if age < 0:
        raise ValueError("Future timestamp")
    signals = {"backup_failed"} if record["status"] == "failed" else set()
    if age > max_age * 60:
        signals.add("backup_stale")
    return signals


def main():
    try:
        signals = audit_signals()
    except (OSError, ValueError, KeyError, subprocess.SubprocessError):
        signals = {"audit_check_unavailable"}
    try:
        signals.update(backup_signals(datetime.now(timezone.utc)))
    except (OSError, ValueError, KeyError, TypeError, OverflowError, RecursionError):
        signals.add("backup_check_unavailable")
    print(json.dumps({"signals": sorted(signals)}))
    if signals & {"audit_check_unavailable", "backup_check_unavailable"}:
        return 2
    return int(bool(signals))


if __name__ == "__main__":
    sys.exit(main())
