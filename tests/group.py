"""Queue a login wave behind a journal stall and verify atomic group acknowledgement."""
import contextlib
import time
from concurrent.futures import ThreadPoolExecutor

from cluster import cluster
from crash import held, waiting


def group(c):
    with ThreadPoolExecutor(12) as pool, contextlib.ExitStack() as barriers:
        with held(c, "recovery", "journal"):
            leader = pool.submit(c.login, 753)
            waiting(c, "recovery", "insert into journal")
            barriers.enter_context(held(c, "game", "sessions"))
            wave = [pool.submit(c.login, 800 + i % 4) for i in range(8)]
            invalid = pool.submit(c.login, "007", 400)
            for _ in range(100):
                if c.call("staff/metrics", get=True)["queuedLogins"] == 9:
                    break
                time.sleep(.02)
            else:
                raise AssertionError("login wave not admitted")
            assert not leader.done()
        leader.result(5)
        waiting(c, "game", "insert into sessions")
        with held(c, "recovery", "journal"):
            barriers.close()
            waiting(c, "recovery", "insert into journal")
            assert not any(x.done() for x in wave)
            assert c.sql("select count(*) from sessions") == "9"
            assert c.sql("select count(*) from accounts") == "5"
            assert c.sql("select seq,sent from head") == "3|f"
            assert c.sql("select max(seq) from journal", "recovery") == "2"
        answers = [x.result(5) for x in wave]
        assert len({a["account"] for a in answers}) == 4
        assert len({a["refreshToken"] for a in answers}) == 8
        assert invalid.result(5)["error"] == "ticket-bad"
        assert c.sql("select seq,sent from head") == "3|t"
        c.cli("check")
        print("PASS eight logins, four identities, one refusal, one confirmed group, no early response")


if __name__ == "__main__":
    with cluster() as test:
        group(test)
