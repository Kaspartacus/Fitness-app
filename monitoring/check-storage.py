#!/usr/bin/env python3
"""Report logging storage pressure using filesystem metadata only."""

import argparse
import os
import stat
import sys
from pathlib import Path

GIB = 1024**3
DEFAULT_SPOOL = Path(__file__).resolve().parents[1] / "src/FitnessApp.Server/App_Data/logs"


def spool_bytes(directory):
    total = 0
    for index in range(4):
        try:
            slot = (directory / f"fitness-{index}.jsonl").lstat()
        except FileNotFoundError:
            continue
        if not stat.S_ISREG(slot.st_mode):
            raise OSError("Unrecognized spool slot")
        total += slot.st_size
    return total


def check_storage(filesystem, spool):
    try:
        disk = os.statvfs(filesystem)
        capacity = disk.f_blocks * disk.f_frsize
        available = disk.f_bavail * disk.f_frsize
        queued_on_disk = spool_bytes(spool)
    except OSError:
        print("Monitoring storage could not be measured. Check the directory and its permissions.", file=sys.stderr)
        return 2

    # Keep headroom on both small volumes and shared host filesystems.
    required = max(2 * GIB, (capacity + 9) // 10)
    print(f"Log filesystem: {available / GIB:.2f} GiB available. Warning below {required / GIB:.2f} GiB.")
    print(f"Application spool: {queued_on_disk:,} bytes in the known log slots.")
    if available < required:
        print("LOW SPACE: review the monitoring storage before enabling or increasing ingestion.", file=sys.stderr)
        return 1
    return 0


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("filesystem", type=Path, help="directory on the filesystem storing the Loki volume")
    parser.add_argument("--spool", type=Path, default=DEFAULT_SPOOL, help="application spool directory")
    args = parser.parse_args()
    raise SystemExit(check_storage(args.filesystem, args.spool))


if __name__ == "__main__":
    main()
