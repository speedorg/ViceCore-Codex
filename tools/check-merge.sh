#!/usr/bin/env bash
# Use with trusted local commits only. Candidate tests execute as the current user.
set -euo pipefail
if [[ $# != 2 ]]; then echo "usage: bash tools/check-merge.sh BASE CANDIDATE" >&2; exit 2; fi
base=$(git rev-parse --verify --end-of-options "$1^{commit}")
candidate=$(git rev-parse --verify --end-of-options "$2^{commit}")
if ! tree=$(git merge-tree --write-tree "$base" "$candidate"); then
    echo "$tree" >&2
    exit 1
fi
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
git archive "$tree" | tar -x -C "$work"
cd "$work"
echo "Testing tree $tree ($base + $candidate)"
bash tests/run.sh
dotnet build Vice.slnx --no-restore -c Release -warnaserror
