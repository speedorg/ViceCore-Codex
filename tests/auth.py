"""Exercise single-use refresh, the schema upgrade and per-operator staff identity."""
import copy
import hashlib
import secrets
from concurrent.futures import ThreadPoolExecutor
from cluster import ROOT, cluster, fresh, port, run
from rules import set_time


def refresh(c, player, expect=200):
    return c.call("refresh", refreshToken=player["refreshToken"], expect=expect)


def upgrade(c):
    player = c.login(457)
    c.stop()
    c.sql("alter table sessions drop column refresh_hash, drop column refresh_expires")
    for _ in range(2):
        run("psql", "-Xq1", "-U", "vice", "-d", "game", "-vON_ERROR_STOP=1", "-f",
            ROOT / "db/refresh.sql", env=c.env)
    c.start()
    assert c.call("me", player["token"])["account"] == player["account"]
    refresh(c, player, 401)
    print("PASS repeatable schema upgrade preserves access without granting legacy refresh")


def sessions(c):
    now = c.call("well", get=True)["time"]
    set_time(c, now)
    first = c.login(123)
    assert first["expires"] == now + 900 and first["refreshExpires"] == now + 30 * 86400
    db = c.sql("select access_hash,refresh_hash from sessions")
    history = c.sql("select body from journal", "recovery")
    for token in (first["token"], first["refreshToken"]):
        assert token not in db and token not in history
        assert hashlib.sha256(token.encode()).hexdigest().upper() in db
    other = copy.copy(c)
    other.env = dict(c.env, VICE_PORT=str(port()), VICE_STAFF_PORT=str(port()))
    other.service = None
    try:
        other.start()
        with ThreadPoolExecutor(8) as pool:
            results = list(pool.map(lambda i: refresh((c, other)[i % 2], first, (200, 401)), range(8)))
        current, = [r for r in results if "token" in r]
        assert results.count({"error": "session-over", "detail": None}) == 7
    finally:
        other.stop()
    assert current["account"] == first["account"]
    assert current["token"] != first["token"] and current["refreshToken"] != first["refreshToken"]
    c.call("me", first["token"], 401)
    assert c.call("me", current["token"])["account"] == first["account"]
    set_time(c, current["expires"])
    c.call("me", current["token"], 401)
    renewed = refresh(c, current)
    assert renewed["expires"] == current["expires"] + 900
    set_time(c, first["refreshExpires"] - 1)
    final = refresh(c, renewed)
    assert final["expires"] == final["refreshExpires"] == first["refreshExpires"]
    set_time(c, final["expires"])
    c.call("me", final["token"], 401)
    refresh(c, final, 401)
    print("PASS eight refreshes across two processes produce one winner, exact access and session deadlines")

    one, two, three = [c.login(123) for _ in range(3)]
    c.call("logout", one["token"])
    refresh(c, one, 401)
    two = refresh(c, two)
    c.call("logout-all", two["token"])
    refresh(c, two, 401)
    refresh(c, three, 401)
    player = c.login(123)
    c.stop()
    c.cli("restore")
    c.start()
    refresh(c, player, 401)
    print("PASS logout, logout-all and restore retire refresh credentials")


def named_staff(c):
    c.stop()
    directory = c.keys / "staff.d"
    directory.mkdir()
    alice, bob = secrets.token_hex(32), secrets.token_hex(32)
    for actor, token in (("alice", alice), ("bob", bob)):
        (directory / actor).write_text(hashlib.sha256(token.encode()).hexdigest())
    c.env["VICE_STAFF_MODE"] = "named"
    c.start()
    player = c.login(789)
    target = player["account"]
    c.call("staff/metrics", c.staff, 403, get=True)
    c.call("staff/metrics", alice, get=True)
    command = dict(target=target, actor="alice", requestId=fresh(), reason="spam")
    c.call("staff/ban", bob, 403, **command)
    c.call("staff/ban", alice, 403, admin=False, **command)
    ban = c.call("staff/ban", alice, **command)["ban"]
    assert c.sql("select actor from bans") == "alice"
    lift = dict(target=target, actor="bob", requestId=fresh(), ban=ban)
    c.call("staff/unban", alice, 403, **lift)
    c.call("staff/unban", bob, **lift)
    refresh(c, player, 401)
    player = c.login(789)
    wish = c.call("me/delete", player["token"], requestId=fresh())
    player = refresh(c, player)
    assert player["deletion"] == wish["deletion"] and player["due"] == wish["due"]
    stay = dict(target=target, actor="alice", requestId=fresh(), deletion=wish["deletion"])
    c.call("staff/stay", bob, 403, **stay)
    c.call("staff/stay", alice, **stay)
    erase = dict(target=target, actor="bob", requestId=fresh())
    c.call("staff/delete", alice, 403, **erase)
    c.call("staff/delete", bob, **erase)
    refresh(c, player, 401)
    c.stop()
    (directory / "alice").unlink()
    c.start()
    c.call("staff/metrics", alice, 403, get=True)
    c.call("staff/metrics", bob, get=True)
    print("PASS named operator, revocation, actor binding on four staff actions, ban and deletion revocation")


if __name__ == "__main__":
    with cluster() as test:
        upgrade(test)
        sessions(test)
        named_staff(test)
