"""Exercise offline signing-key change, interruption and replay across generations."""
import json
import subprocess
from cluster import API, ROOT, cluster, key, run
from crash import held, waiting
from recovery import issue, refused


def rotate(c):
    root = c.root / "offline.pem"
    pin = run("dotnet", API, "root", root, env=c.env)
    other = run("dotnet", API, "root", c.root / "other.pem", env=c.env)
    c.call("keyset", expect=404, get=True)
    owner = c.login(1001)
    city = c.city(owner["token"], "North")
    archive = c.root / "base.sql"
    run("pg_dump", "-d", "game", "-f", archive, env=c.env)
    user = c.login(1002)
    public = key()[0]
    original = issue(c, user, city, public)

    def documents():
        result = issue(c, user, city, public)
        assert result["person"] == original["person"]
        return [result["pass"], c.page(city), c.call("servers", get=True)["servers"]]

    def prepare(n):
        old = c.env["VICE_KEYS"]
        new = c.root / f"generation{n}"
        run("dotnet", API, "rotate", root, new, env=c.env)
        c.env["VICE_KEYS"] = str(new)
        refused(c, "check")
        return old

    first = prepare(1)
    c.cli("activate")
    assert c.call("well", get=True, expect=503)["error"] == "try-again"
    assert c.call("keys", get=True, expect=503)["error"] == "try-again"
    c.stop()
    c.start()
    previous = c.call("keyset", get=True)["keyset"]
    old = documents()
    c.stop()
    second = prepare(2)
    with held(c, "recovery", "journal"):
        with subprocess.Popen(["dotnet", API, "activate"], env=c.env) as proc:
            try:
                pid = waiting(c, "recovery", "insert into journal")
                assert c.sql("select sent from head") == "f"
            finally:
                proc.kill()
                proc.wait()
            c.sql(f"select pg_cancel_backend({pid})")
    c.cli("check")
    seq = c.sql("select seq from head")
    c.cli("activate")
    assert c.sql("select seq from head") == seq
    latest = c.env["VICE_KEYS"]
    for stale in (first, second):
        c.env["VICE_KEYS"] = stale
        refused(c, "check")
    c.env["VICE_KEYS"] = latest
    c.start()
    active = c.call("keyset", get=True)["keyset"]
    sample = dict(root=pin, previous=previous, active=active, otherRoot=other, old=old, fresh=documents())
    print(run("dotnet", ROOT / "tests/Gate/bin/Debug/net10.0/Gate.dll", "keysets",
              input=json.dumps(sample).encode()))
    c.stop()
    c.db("pre_rotation")
    run("createdb", c.database, env=c.env)
    run("psql", "-Xq", "-d", c.database, "-vON_ERROR_STOP=1", "-f", archive, env=c.env)
    c.cli("restore")
    c.cli("check")
    c.start()
    fresh = c.login(1002)
    assert fresh["account"] == user["account"]
    assert issue(c, fresh, city, public)["person"] == original["person"]
    print("PASS stale process fenced, activation kill recovered, replay across two rotations")


if __name__ == "__main__":
    with cluster() as test:
        rotate(test)
