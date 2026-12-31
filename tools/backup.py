"""Publish one private, verified PostgreSQL custom archive without overwriting an earlier one."""
import argparse
import os
import subprocess
import tempfile
from pathlib import Path


def backup(target):
    if not os.environ.get("PGDATABASE"):
        raise SystemExit("Set PGDATABASE to the primary database name")
    if os.path.lexists(target):
        raise SystemExit("Choose a new output path")

    with tempfile.NamedTemporaryFile(dir=target.parent, prefix=".partial-") as file:
        subprocess.run(["pg_dump", "--no-password", "--format=custom"], stdout=file, check=True)
        os.fsync(file.fileno())
        entries = subprocess.check_output(["pg_restore", "--list", file.name])
        for name in (b"head", b"accounts", b"members", b"bans", b"news"):
            if b" TABLE DATA public " + name + b" " not in entries:
                raise SystemExit("Archive missing required primary tables")
        subprocess.run(["pg_restore", "--file", os.devnull, file.name], check=True)
        os.link(file.name, target)
    directory = os.open(target.parent, os.O_DIRECTORY)
    try:
        os.fsync(directory)
    finally:
        os.close(directory)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    try:
        backup(parser.parse_args().archive)
    except (OSError, subprocess.CalledProcessError) as error:
        raise SystemExit(str(error)) from error
