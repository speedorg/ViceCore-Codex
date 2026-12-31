"""Exercise the public and staff loopback HTTP contracts with PostgreSQL time boundaries."""
import json
from concurrent.futures import ThreadPoolExecutor
from cluster import GATE, body, cluster, fresh, key, run
from recovery import ban, issue, join
from protocol import protocol


def set_time(c, seconds):
    c.sql(f"create or replace function game_time() returns bigint language sql stable as $$select {seconds}::bigint$$")


def cases(c):
    protocol(c)
    now = c.call("well", get=True)["time"]
    set_time(c, now)
    c.login("007", 400)
    owner = c.login(4001)
    token = owner["token"]
    a, b = [c.city(token, name) for name in ("East", "West")]
    user = c.login(4002)
    u = user["token"]
    pub, secret = key()
    first = issue(c, user, a, pub)
    issue(c, user, b, key()[0])
    for city in (a, b):
        c.call("alive", city["secret"], city=city["city"], port=7777, region="EU", players=5)

    def servers():
        signer = c.call("keys", get=True)["servers"]
        token = c.call("servers", get=True)["servers"]
        data = json.dumps(dict(key=signer, token=token)).encode()
        return json.loads(run("dotnet", GATE, "servers", input=data))

    assert len(servers()) == 2
    assert all(x["address"] == "ip:127.0.0.1:7777" and x["region"] == "EU" for x in servers())
    assert "secret" not in str(servers()) and owner["account"] not in str(servers())
    for invalid in (" ", "X" * 41, "bad\nname"):
        c.call("communities/register", token, 400, requestId=fresh(), name=invalid, cityKey=a["cityKey"])
    c.call("alive", u, 403, city=a["city"], port=9001)
    c.call("alive", a["secret"], 400, city=a["city"], port=65536)
    for after, ask, error in ((-1, "ok", "bad-request"), (0, "!", "bad-request"), (1, "ok", "orders-missing")):
        path = f"news?city={a['city']}&after={after}&ask={ask}"
        assert c.call(path, a["secret"], 400, get=True)["error"] == error
    c.call("me", a["secret"], 401)
    c.call("communities/close", u, 403, city=a["city"], requestId=fresh())
    c.call("me/delete", token, 409, requestId=fresh())
    c.call("pass", u, 400, city=a["city"], playerKey="x")
    c.call("me", u, 403, admin=True)
    short = dict(target=user["account"], actor="mod", reason="grief", requestId=fresh(), until=now+3600)
    for field in ("actor", "reason"):
        c.call("staff/ban", expect=400, **{**short, field: "invalid code"})
    c.call("staff/delete", expect=404, requestId=fresh(), actor="mod", target=fresh())
    c.call("staff/ban", u, 403, **short)
    c.call("staff/ban", c.staff, 403, admin=False, **short)
    assert c.call("me", u)["account"] == user["account"]
    print("PASS role and port isolation, peer address, ownership, malformed public key")

    long_id = ban(c, user, now+7200)
    short_id = c.call("staff/ban", **short)["ban"]
    assert c.login(4002, 403)["detail"] == {"ban": long_id, "until": now+7200}
    c.call("staff/ban", expect=409, **dict(short, target=owner["account"]))
    lift = dict(target=user["account"], actor="mod", ban=long_id, requestId=fresh())
    c.call("staff/unban", **lift)
    assert c.login(4002, 403)["detail"]["ban"] == short_id
    assert body(c.page(a))["items"][-1]["until"] == now+3600
    permanent = ban(c, user)
    assert c.call("staff/unban", **lift)["repeated"]
    assert c.call("staff/ban", **short)["repeated"]
    assert c.login(4002, 403)["detail"] == {"ban": permanent, "until": None}
    for b_id in (permanent, short_id):
        c.call("staff/unban", **dict(lift, ban=b_id, requestId=fresh()))
    assert c.call("staff/ban", **short)["repeated"]
    assert c.call("me", u, 401)["error"] == "session-over"
    assert len(body(c.page(a))["items"]) == 6
    assert body(c.page(b))["items"][-1]["kind"] == "unbanned"
    join(c, a, first, secret)
    expired = ban(c, user, now+30)
    cursor = body(c.page(a))["next"]
    ban(c, owner, now+30)
    assert not servers()
    c.page(a)
    set_time(c, now+30)
    late = dict(lift, ban=expired, requestId=fresh())
    assert c.call("staff/unban", expect=404, **late)["error"] == "no-such-ban"
    assert body(c.page(a))["next"] == cursor
    assert len(servers()) == 2
    set_time(c, now+90)
    assert not servers()
    print("PASS ban precedence, expiry, revocation, late retries, owner hidden with news access, heartbeat cutoff")

    user = c.login(4002)
    u = user["token"]
    request = fresh()
    w = c.call("me/delete", u, requestId=request)
    deletion = w["deletion"]
    assert w["due"] == now+90+7*86400
    assert c.call("me/delete", u, requestId=fresh()) == dict(w, repeated=True)
    assert issue(c, user, a, pub, 403)["error"] == "being-settled"
    assert c.login(4002)["deletion"] == deletion
    locked = [body(c.page(x))["items"][-1] for x in (a,b)]
    assert {m["kind"] for m in locked} == {"locked"}
    assert len({m["deletion"] for m in locked} | {deletion}) == 3
    assert user["account"] not in str(locked)
    cancel = dict(requestId=fresh(), deletion=deletion)
    c.call("me/stay", u, 409, requestId=fresh(), deletion=fresh())
    c.call("me/stay", u, **cancel)
    assert c.call("me/delete", u, requestId=request)["repeated"]
    assert issue(c, user, a, pub)["person"] == first["person"]
    w2 = c.call("me/delete", u, requestId=fresh())
    assert c.call("me/stay", u, **cancel)["repeated"]
    assert issue(c, user, a, pub, 403)["error"] == "being-settled"
    set_time(c, w2["due"]-1)
    late = c.login(4002)
    assert late["deletion"] == w2["deletion"]
    set_time(c, w2["due"])
    c.call("me/stay", late["token"], 401, requestId=fresh(), deletion=w2["deletion"])
    back = c.login(4002)
    assert back["account"] != user["account"]
    assert issue(c, back, a, key()[0])["person"] != first["person"]
    assert [v["kind"] for v in body(c.page(b))["items"]][-4:] == [
        "locked", "deletion-cancelled", "locked", "gone"]
    print("PASS lock, per-city deletion references, cancel, stale retry, expiry at exactly seven days and new identity")

    erase = dict(requestId=fresh(), target=owner["account"], actor="admin")
    c.call("staff/delete", **erase)
    assert c.call("staff/delete", **erase)["repeated"]
    assert c.sql("select count(*) from cities where not closed") == "0"
    assert issue(c, back, a, pub, 404)["error"] == "no-such-community"
    ban(c, user)
    set_time(c, w2["due"]+31*86400)
    c.call("well", get=True)
    assert c.sql("select count(*) from retained") == "1"
    c.login(4002, 403)
    c.call("staff/ban", expect=404, target=owner["account"], actor="staff", reason="test", requestId=fresh())
    print("PASS staff deletion closes cities, 30-day fingerprint expiry, permanent ban extends retention")


def concurrent(c):
    with c.peer() as other:
        with ThreadPoolExecutor(32) as pool:
            def many(fn):
                return list(pool.map(lambda i: fn((c, other)[i%2], i), range(200)))

            players = many(lambda s, i: s.login(9090))
            assert len({p["account"] for p in players}) == 1
            assert len({p["token"] for p in players}) == 200
            owner = c.login(9091)
            city_key = key()[0]

            def create(s, i):
                result = s.call("communities/register", owner["token"], (200, 400),
                                name=f"Test {i}", cityKey=city_key, requestId=fresh())
                if "error" in result:
                    assert result["error"] == "too-many"
                    return None
                return result

            cities = [t for t in many(create) if t]
            assert len(cities) == 3
            pub = key()[0]
            cards = many(lambda s, i: issue(s, players[i], cities[0], pub))
            assert len({p["person"] for p in cards}) == 1
            assert issue(c, players[0], cities[0], key()[0])["person"] == cards[0]["person"]
            assert issue(c, players[0], cities[1], pub, 400)["error"] == "key-used-elsewhere"
            c.call("logout", players[0]["token"])
            other.call("me", players[0]["token"], 401)
            other.call("logout-all", players[1]["token"])
            c.call("me", players[-1]["token"], 401)
            assert c.sql("select count(*) from sessions") == "1"
            print("PASS two processes, 200 logins / 200 registrations / 200 passes, 1 account, 3 cities,"
                  " 1 person, rotated key isolation and cross-process logout")


if __name__ == "__main__":
    with cluster() as test:
        cases(test)
    with cluster() as test:
        concurrent(test)
