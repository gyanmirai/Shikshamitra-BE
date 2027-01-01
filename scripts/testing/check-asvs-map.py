"""Validate the review inventory offline. This does not certify controls."""

import argparse
import csv
import hashlib
from collections import Counter
from pathlib import Path, PureWindowsPath

BACKEND = Path(__file__).resolve().parents[2]
MAP = BACKEND / "docs/common/security/asvs-level-2.csv"
COLUMNS = "requirement level owner due status review_action backend_evidence frontend_evidence".split()
CATALOG_SHA256 = "225fb7893c248d38ea413230c070e5f79836d46340510a7d8f45e4094a99853d"


def check_link(root, value):
    if not value:
        return
    if PureWindowsPath(value).anchor or "\\" in value or ".." in Path(value).parts:
        raise ValueError(f"invalid evidence path {value}")
    if root:
        path = (root / value).resolve()
        if not path.is_relative_to(root.resolve()) or not path.is_file():
            raise ValueError(f"missing or external evidence {value}")


def validate(source, frontend):
    pairs = {}
    counts = Counter()
    with source.open(encoding="utf-8-sig", newline="") as stream:
        reader = csv.DictReader(stream, strict=True)
        if reader.fieldnames != COLUMNS:
            raise ValueError("unexpected header")
        for row in reader:
            if None in row or None in row.values() or any(not row[k].strip() for k in COLUMNS[:6]):
                raise ValueError(f"incomplete row at line {reader.line_num}")
            key = row["requirement"]
            if key in pairs:
                raise ValueError(f"duplicate {key}")
            pairs[key] = row["level"]
            if row["due"] not in {"Day 75", "Day 80", "Day 85"}:
                raise ValueError(f"invalid review milestone for {key}")
            status = row["status"]
            linked = bool(row["backend_evidence"] or row["frontend_evidence"])
            if status not in {"Open", "Partial", "Scope review"} or linked != (status == "Partial"):
                raise ValueError(f"inconsistent review status for {key}")
            check_link(BACKEND, row["backend_evidence"])
            check_link(frontend, row["frontend_evidence"])
            counts[status] += 1
    canonical = "\n".join(sorted(f"{key}={level}" for key, level in pairs.items()))
    if len(pairs) != 253 or hashlib.sha256(canonical.encode()).hexdigest() != CATALOG_SHA256:
        raise ValueError("expected the ASVS 5.0.0 L1 and L2 ID and level set")
    print(f"{len(pairs)} requirements", dict(counts))
    if not frontend:
        print("Frontend files unchecked. Use --frontend with the companion checkout.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--frontend", type=Path)
    parser.add_argument("--map", type=Path, default=MAP)
    args = parser.parse_args()
    try:
        validate(args.map, args.frontend)
    except (OSError, ValueError, csv.Error) as error:
        parser.error(str(error))
