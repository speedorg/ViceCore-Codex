"""Exercise the offline status utility as a process, without a database or API."""
import json
import subprocess
import tempfile
import time
import uuid
from pathlib import Path

status = Path(__file__).resolve().parents[1] / "src/Status/bin/Debug/net10.0/Status.dll"


def cli(*args, expect=0):
    result = subprocess.run(["dotnet", status, *args], check=False, capture_output=True, timeout=15)
    assert result.returncode == expect, result.stderr
    return result.stdout


with tempfile.TemporaryDirectory() as folder:
    secret, pin, draft, signed = (Path(folder) / name for name in ["private", "public", "draft", "policy"])
    subprocess.run(["openssl", "genpkey", "-algorithm", "EC", "-pkeyopt", "ec_paramgen_curve:P-256",
                    "-out", secret], check=True)
    subprocess.run(["openssl", "pkey", "-in", secret, "-pubout", "-out", pin], check=True)
    city, now = str(uuid.uuid4()), int(time.time())
    draft.write_text(json.dumps({
        "issuer": "trial", "serial": 9, "issued": now, "expires": now + 3600, "minBuild": 42,
        "maintenance": True, "message": "Back soon", "blocked": [city],
    }))
    cli("issue", secret, draft, signed)
    original = signed.read_bytes()
    cli("issue", secret, draft, signed, expect=1)
    assert signed.read_bytes() == original
    check = ("check", pin, "trial", signed)
    assert json.loads(cli(*check, "8", "41", city)) == {
        "serial": 9, "expires": now + 3600, "maintenance": True, "message": "Back soon", "update": True, "blocked": True}
    allowed = json.loads(cli(*check, "8", "42"))
    assert not allowed["blocked"] and not allowed["update"]
    cli(*check, "9", "42", expect=1)
    signed.write_bytes(original[:-1])
    cli(*check, "8", "42", expect=1)
    cli(expect=2)
    print("PASS offline status CLI, refusal to overwrite, build threshold, maintenance, city, serial and damage")
