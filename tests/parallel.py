"""Observe actual lock waits rather than inferring overlap from request timings."""
import copy
import subprocess
import time
from concurrent.futures import ThreadPoolExecutor

from cluster import body, cluster, fresh, key, port
from crash import held, waiting
from recovery import ban, issue, join
from rules import set_time


def blocked(c, predicate):
    deadline = time.monotonic() + 5
    while time.monotonic() < deadline:
        count = c.sql(f"""
            select count(distinct pid) from pg_locks join pg_stat_activity using(pid)
            where application_name='vice' and not granted and {predicate}
        """)
        if count == "2":
            return
        time.sleep(.03)
    raise AssertionError(f"Expected two blocked backends for {predicate}, found {count}")


def parallel_reads(c, pool, operation, *args):
    head = c.sql("select seq from head")
    with subprocess.Popen(["psql", "-XAtq", "-vON_ERROR_STOP=1", "-d", "game"], env=c.env,
                          text=True, stdin=subprocess.PIPE, stdout=subprocess.PIPE) as p:
        print("begin; lock sessions in access exclusive mode; select 'held';", file=p.stdin, flush=True)
        assert p.stdout.readline().strip() == "held"
        try:
            calls = [pool.submit(operation, *args) for _ in range(2)]
            blocked(c, "relation='sessions'::regclass and mode='AccessShareLock'")
            assert pool.submit(c.call, "well", get=True).result(5)["epoch"] == 1
            assert not any(call.done() for call in calls)
        finally:
            p.stdin.close()
            assert p.wait(5) == 0
    results = [call.result(5) for call in calls]
    assert c.sql("select seq from head") == c.sql("select max(seq) from journal", "recovery") == head
    return results


def renewals(c, pool, player, city):
    public, private = key()
    def retries():
        return c.call("staff/metrics", get=True)["database"]["retriedAsWriter"]
    before = retries()
    first = issue(c, player, city, public)
    for card in parallel_reads(c, pool, issue, c, player, city, public):
        ticket = body(card["pass"])
        assert card["person"] == ticket["person"] == first["person"]
        assert ticket["playerKey"] == public and ticket["cityKey"] == city["cityKey"]
        join(c, city, card, private)
    assert retries() == before + 1
    print("PASS two same-key renewals overlap, both verify, stable person, journal unchanged")


def expiry(c, pool, city):
    player = c.login(791)
    person = issue(c, player, city, key()[0])["person"]
    due = c.call("me/delete", player["token"], requestId=fresh())["due"]
    tip = int(c.sql("select seq from head"))
    set_time(c, due)
    with held(c, "recovery", "journal"):
        readers = [pool.submit(c.page, city) for _ in range(8)]
        waiting(c, "recovery", "insert into journal")
        assert not any(reader.done() for reader in readers)
    for reader in readers:
        items = body(reader.result(5))["items"]
        assert [i["kind"] for i in items if i["person"] == person] == ["locked", "gone"]
    assert c.sql("select seq,sent from head") == f"{tip+1}|t"
    c.cli("check")
    print("PASS eight news reads at deletion expiry, one confirmed removal and one gone per page")


def heartbeats(c, pool, owner, city):
    second = c.city(owner["token"], "South")
    head = c.sql("select seq from head")
    with held(c, "game", "heartbeats"):
        jobs = [pool.submit(c.call, "alive", x["secret"], city=x["city"], port=7777)
                for x in (city, second)]
        blocked(c, "relation='heartbeats'::regclass and mode='RowExclusiveLock'")
        assert c.call("well", get=True)["epoch"] == 1
        assert not any(job.done() for job in jobs)
    assert all(job.result(5)["interval"] == 30 for job in jobs)
    assert c.sql("select count(*) from heartbeats") == "2"
    assert c.sql("select seq from head") == head
    c.call("communities/new-key", owner["token"], city=second["city"], cityKey=key()[0], requestId=fresh())
    c.call("alive", second["secret"], 403, city=second["city"], port=7777)
    assert c.sql("select count(*) from heartbeats") == "1"
    print("PASS concurrent heartbeats, no recovery entries, rotation revokes old heartbeat credential")


def ordered_writes(c, other, pool, player, city):
    tip = int(c.sql("select max(seq) from journal", "recovery"))
    with held(c, "recovery", "journal"):
        first = pool.submit(ban, c, player)
        waiting(c, "recovery", "insert into journal")
        pending = c.sql("select id from bans")
        assert pending
        second = pool.submit(other.call, "staff/unban", target=player["account"], ban=pending,
                             requestId=fresh(), actor="staff-2")
        page = pool.submit(c.page, city)
        blocked(c, "locktype='advisory'")
        assert not any(call.done() for call in (first, second, page))
        assert c.sql("select seq,sent from head") == f"{tip+1}|f"
        assert c.sql("select max(seq) from journal", "recovery") == str(tip)
        assert c.sql("select kind from news") == "banned"
    assert first.result(5) == second.result(5)["ban"] == pending
    expected = ["banned", "unbanned"]
    observed = [i["kind"] for i in body(page.result(5))["items"]]
    assert observed in (expected[:1], expected)
    items = body(c.page(city))["items"]
    assert [i["kind"] for i in items] == expected
    assert items[0]["cursor"] < items[1]["cursor"]
    assert c.sql("select seq,sent from head") == f"{tip+2}|t"
    c.cli("check")
    print("PASS second writer and news wait for journal, ban then lift in cursor order")


if __name__ == "__main__":
    with cluster() as test, ThreadPoolExecutor(8) as workers:
        user = test.login(789)
        results = parallel_reads(test, workers, test.call, "me", user["token"])
        assert all(row["account"] == user["account"] for row in results)
        print("PASS two account reads overlap in PostgreSQL, health completes, journal unchanged")
        owner = test.login(790)
        server = test.city(owner["token"], "North")
        heartbeats(test, workers, owner, server)
        renewals(test, workers, user, server)
        peer = copy.copy(test)
        peer.env = dict(test.env, VICE_PORT=str(port()), VICE_STAFF_PORT=str(port()))
        peer.service = None
        try:
            peer.start()
            ordered_writes(test, peer, workers, user, server)
        finally:
            peer.stop()
        expiry(test, workers, server)
