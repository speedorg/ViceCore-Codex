"""Exercise offline signing-key change, interruption and replay across generations."""
import hashlib
import json

from cluster import GATE, cluster, key, run
from crash import kill_cli
from recovery import issue, refused


def rotate(c):
    root = c.root / "offline.pem"
    pin = c.cli("root", root)
    other = c.cli("root", c.root / "other.pem")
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
        c.cli("rotate", root, new)
        c.env["VICE_KEYS"] = str(new)
        refused(c, "check")
        return old

    operators = c.keys / "staff.d"
    operators.mkdir()
    (operators / "mod").write_text(hashlib.sha256(c.staff.encode()).hexdigest())
    c.env["VICE_STAFF_MODE"] = "named"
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
    with kill_cli(c, "activate", "recovery", "journal", "insert into journal"):
        assert c.sql("select sent from head") == "f"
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
    c.call("staff/metrics", c.staff, get=True)
    active = c.call("keyset", get=True)["keyset"]
    sample = {"root": pin, "previous": previous, "active": active, "otherRoot": other, "old": old, "fresh": documents()}
    print(run("dotnet", GATE, "keysets",
              input=json.dumps(sample).encode()))
    c.stop()
    c.restore_sql("pre_rotation", archive)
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
