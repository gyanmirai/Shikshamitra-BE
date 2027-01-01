"""Check compiler diagnostics for a proposed merge from the repository root."""
import re
import subprocess
import sys
from pathlib import Path


def main(base, *logs):
    if not logs:
        raise SystemExit("Supply the build logs.")
    revision = subprocess.check_output(
        ["git", "rev-parse", "--verify", "--end-of-options", base + "^{commit}"], text=True
    ).strip()
    names = subprocess.check_output(
        ["git", "diff", "--name-only", "-z", "--diff-filter=ACMRT", revision]
    ).decode().split("\0")
    names.extend(subprocess.check_output(
        ["git", "ls-files", "-z", "--others", "--exclude-standard", "--", "*.cs"]
    ).decode().split("\0"))
    changed = {Path(name).resolve() for name in names if name}
    failed = set()
    for log in logs:
        text = Path(log).read_text(encoding="utf-8-sig")
        if not text.strip():
            raise SystemExit("Empty build log.")
        for line in text.splitlines():
            if not re.search(r"\bwarning CA(?:2100|5394):", line):
                continue
            match = re.match(r"^\s*(.+)\((\d+),\d+\): warning (CA2100|CA5394):", line)
            if not match:
                raise SystemExit("Cannot attribute a security diagnostic to a file.")
            source, number, rule = match.groups()
            path = Path(source).resolve()
            if not path.is_file():
                raise SystemExit("Security diagnostic references an unknown source file.")
            if path in changed:
                failed.add((rule, path.relative_to(Path.cwd()), number))
    for rule, path, number in sorted(failed):
        print(f"{rule} in changed source {path} at line {number}")
    return int(bool(failed))


if __name__ == "__main__":
    sys.exit(main(*sys.argv[1:]))
