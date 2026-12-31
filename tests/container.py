"""Smoke-test a locally built API image without a network or published ports."""
import os
import subprocess

from cluster import cluster

CHECK = r'''
set -eu
test "$(id -u)" != 0
dotnet Api.dll check
dotnet Api.dll &
pid=$!
trap 'kill "$pid" || :' EXIT
for i in {1..80}; do
    if (echo >/dev/tcp/127.0.0.1/5100) 2>/dev/null; then break; fi
    sleep .25
done
exec 3<>/dev/tcp/127.0.0.1/5100
printf 'GET /v1/well HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n' >&3
grep -q '"epoch":1' <&3
exec 4<>/dev/tcp/127.0.0.1/5100
body='{"steamId":"5678"}'
printf 'POST /v1/token HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\nContent-Type: application/json\r\nContent-Length: %s\r\n\r\n%s' "${#body}" "$body" >&4
grep -q '"refreshToken"' <&4
'''

with cluster() as c:
    c.stop()
    subprocess.run([
        "docker", "run", "--rm", "--read-only", "--network", "none",
        "--user", f"{os.getuid()}:{os.getgid()}", "--tmpfs", "/tmp:mode=1777",
        "--cap-drop", "ALL", "--security-opt", "no-new-privileges",
        "--mount", f"type=bind,src={c.keys},dst=/keys,readonly",
        "--mount", f"type=bind,src={c.root}/.s.PGSQL.5432,dst=/pg/.s.PGSQL.5432,readonly",
        "-e", "VICE_MODE=stand-in", "-e", "VICE_DB=Host=/pg;Username=vice;Database=game",
        "-e", "VICE_JOURNAL=Host=/pg;Username=vice;Database=recovery",
        "--entrypoint", "/bin/bash", "vice-api:verify", "-c", CHECK
    ], check=True, timeout=90)
    assert c.sql("select count(*) from sessions") == "1"
    c.cli("check")
    print("PASS network-isolated read-only container health, login, and host journal verification")
