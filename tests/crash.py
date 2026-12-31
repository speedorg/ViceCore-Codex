"""SIGKILL maintenance commands and Kestrel during PostgreSQL lock waits."""
import concurrent.futures
import contextlib
import http.client
import subprocess
import time
import urllib.error
from cluster import API, body, cluster, fresh, key
from recovery import issue, join, refused


@contextlib.contextmanager
def held(c, database, table, mode="share"):
    with subprocess.Popen(["psql", "-XAtq", "-d", database, "-vON_ERROR_STOP=1"], env=c.env,
                          text=True, stdin=subprocess.PIPE, stdout=subprocess.PIPE) as p:
        print(f"begin; lock table {table} in {mode} mode; select 'held';", file=p.stdin, flush=True)
        assert p.stdout.readline().strip() == "held"
        try:
            yield
        finally:
            print("rollback;", file=p.stdin)
            p.stdin.close()
            assert p.wait(5) == 0


def waiting(c, db, fragment):
    for _ in range(100):
        pid = c.sql(f"""
            select pid from pg_stat_activity where application_name='vice'
            and datname='{db}' and state='active' and wait_event_type='Lock'
            and query ilike '%{fragment}%' and cardinality(pg_blocking_pids(pid))>0
        """)
        if pid:
            return int(pid)
        time.sleep(.03)
    raise AssertionError(f"No blocked {fragment}")


def crash(c, committed):
    owner = c.login(321)
    a, b = [c.city(owner["token"], name) for name in ("Alpha", "Beta")]
    player = c.login(123)
    pub, secret = key()
    card = issue(c, player, a, pub)
    issue(c, player, b, key()[0])
    request = dict(target=player["account"], actor="staff-2", reason="abuse", requestId=fresh())
    tip = int(c.sql("select max(seq) from journal", "recovery"))
    db, table, query = ("recovery", "journal", "insert into journal") if committed else (
        "game", "sessions", "delete from sessions")
    with concurrent.futures.ThreadPoolExecutor() as pool:
        with held(c, db, table):
            job = pool.submit(c.call, "staff/ban", **request)
            pid = waiting(c, db, query)
            assert not job.done()
            assert c.sql("select count(*) from bans") == str(int(committed))
            assert c.sql("select count(*) from news") == ("2" if committed else "0")
            assert c.sql("select sent from head") == ("f" if committed else "t")
            assert c.sql("select max(seq) from journal", "recovery") == str(tip)
            page = pool.submit(c.page, a)
            time.sleep(.15)
            assert not page.done() and not job.done()
            proc = c.service
            c.stop(kill=True)
            assert proc.returncode == -9
            if committed:
                # Ensure a disconnected backend cannot finish the pending insert on release.
                c.sql(f"select pg_cancel_backend({pid})")
        for task in (job, page):
            try:
                task.result(timeout=4)
            except (http.client.RemoteDisconnected, ConnectionError, urllib.error.URLError):
                pass
            else:
                raise AssertionError("Premature HTTP result")

    for _ in range(100):
        if c.sql(f"select count(*) from pg_stat_activity where pid={pid}") == "0":
            break
        time.sleep(.03)
    assert c.sql(f"select count(*) from pg_stat_activity where pid={pid}") == "0"
    assert c.sql("select count(*) from bans") == str(int(committed))
    assert c.sql("select count(*) from news") == ("2" if committed else "0")
    assert c.sql("select count(*) from changes") == "0"
    assert c.sql("select max(seq) from journal", "recovery") == str(tip)
    c.start()
    assert len(body(c.page(a))["items"]) == int(committed)
    if not committed:
        assert c.call("me", player["token"])["account"] == player["account"]
    one = c.call("staff/ban", **request)
    two = c.call("staff/ban", **request)
    assert one["repeated"] == committed and two == dict(one, repeated=True)
    assert c.sql("select count(*) from bans") == "1"
    assert c.sql("select count(*) from news") == "2"
    for city in (a, b):
        events = body(c.page(city))["items"]
        assert len(events) == 1 and events[0]["kind"] == "banned"
    assert c.sql("select max(seq) from journal", "recovery") == str(tip + 1)
    assert c.call("me", player["token"], 401)["error"] == "session-over"
    assert c.login(123, 403)["error"] == "banned"
    join(c, a, card, secret, "banned")
    print(f"PASS SIGKILL pid {proc.pid} blocked on {query}, "
          f"{'pending outbox recovered' if committed else 'transaction rolled back'}, "
          "no early HTTP success, retry twice -> 1 ban, 2 notices, 1 journal entry")


@contextlib.contextmanager
def kill_cli(c, command, db, table, query):
    with held(c, db, table):
        with subprocess.Popen(["dotnet", API, command], env=c.env) as proc:
            try:
                pid = waiting(c, db, query)
                yield
            finally:
                proc.kill()
                assert proc.wait(5) == -9
            c.sql(f"select pg_cancel_backend({pid})")


def interrupted_init(c):
    with kill_cli(c, "init", "recovery", "journal", "insert into journal"):
        assert c.sql("select seq,sent from head") == "1|f"
    assert c.sql("select count(*) from journal", "recovery") == "0"
    c.cli("check")
    c.cli("check")
    assert c.sql("select seq,sent from head") == "1|t"
    assert c.sql("select count(*) from journal", "recovery") == "1"
    c.start()
    c.login(345)
    print("PASS SIGKILL during init, check twice confirms exactly one genesis, login works")


def interrupted_restore(c):
    old = c.login(801)
    c.stop()
    with kill_cli(c, "restore", "game", "sessions", "truncate sessions"):
        assert c.sql("select max(epoch) from journal", "recovery") == "2"
        assert c.sql("select epoch from head") == "1"
    refused(c, "check")
    assert c.sql("select epoch from head") == "1"
    c.cli("restore")
    assert c.start()["epoch"] == 3
    assert c.call("me", old["token"], 401)["error"] == "session-over"
    assert c.call("refresh", refreshToken=old["refreshToken"], expect=401)["error"] == "session-over"
    assert c.login(801)["account"] == old["account"]
    print("PASS SIGKILL after durable restore epoch, startup refuses split state, retry skips epoch and ends sessions")


def lost_connection(c):
    original = set(c.sql("select id from accounts").splitlines())
    before = int(c.sql("select max(seq) from journal", "recovery"))
    with concurrent.futures.ThreadPoolExecutor() as pool:
        with held(c, "recovery", "journal"):
            job = pool.submit(c.login, 678, 503)
            pid = waiting(c, "recovery", "insert into journal")
            assert not job.done()
            account, = set(c.sql("select id from accounts").splitlines()) - original
            assert c.sql("select sent from head") == "f"
            assert c.sql(f"select pg_terminate_backend({pid})") == "t"
            assert job.result(timeout=5)["error"] == "try-again"
    assert int(c.sql("select max(seq) from journal", "recovery")) == before
    c.call("well", get=True)
    assert c.sql("select sent from head") == "t"
    assert int(c.sql("select max(seq) from journal", "recovery")) == before + 1
    assert c.login(678)["account"] == account
    c.cli("check")
    print("PASS lost active journal connection returns 503, next request repairs one pending entry")


if __name__ == "__main__":
    with cluster(initialize=False) as test:
        interrupted_init(test)
        lost_connection(test)
        interrupted_restore(test)
    for post in (False, True):
        with cluster() as test:
            crash(test, post)
