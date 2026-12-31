#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
ulimit -c 0
if ! command -v initdb >/dev/null; then
    PATH="$(pg_config --bindir):$PATH"
    export PATH
fi
dotnet build Vice.slnx -warnaserror
dotnet run --no-build --project tests/Gate
dotnet run --no-build --project tests/Status
python3 -Bu tests/rules.py
python3 -Bu tests/recovery.py
python3 -Bu tests/crash.py
python3 -Bu tests/integrity.py
python3 -Bu tests/parallel.py
python3 -Bu tests/traffic.py
python3 -Bu tests/monitoring.py
python3 -Bu tests/auth.py
python3 -Bu tests/disaster.py
python3 -Bu tests/rotation.py
python3 -Bu tests/openapi.py
python3 -Bu tests/group.py
