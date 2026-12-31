"""Probe the private metrics listener while real HTTP work stalls or fails."""
import json
import time
from concurrent.futures import ThreadPoolExecutor
from contextlib import closing
from http.client import HTTPConnection

from cluster import cluster
from crash import held, waiting


def monitoring(c):
    c.stop()
    c.env.update(VICE_LOGIN_LIMIT="1", VICE_WINDOW_SECONDS="60")
    c.start()
    route = "staff/metrics"

    def until(ready):
        for _ in range(200):
            data = c.call(route, get=True)
            assert sum(data["byStatus"].values()) == data["completed"]
            if ready(data):
                return data
            time.sleep(.01)
        raise AssertionError(data)

    c.call(route, c.staff, 403, get=True, admin=False)
    c.call(route, "", 403, get=True)
    c.call(route, "wrong", 403, get=True)
    with ThreadPoolExecutor(8) as pool:
        with held(c, "game", "sessions"):
            job = pool.submit(c.login, 367812345)
            waiting(c, "game", "insert into sessions")
            queued = pool.submit(c.call, "logout", "expired", 401)
            reading = pool.submit(c.call, "well", get=True)
            stats = until(lambda d: d["database"]["writer"]["waiting"] == 1
                          and d["database"]["shared"]["active"] == 1)
            assert stats["inFlight"] == 3 and stats["database"]["writer"]["active"] == 1
            with closing(HTTPConnection("127.0.0.1", int(c.env["VICE_PORT"]), timeout=5)) as client:
                client.request("POST", "/v1/logout")
                until(lambda d: d["database"]["writer"]["waiting"] == 2)
            after = until(lambda d: d["byStatus"].get("499") == 1)
            assert after["database"]["writer"]["waiting"] == 1
            assert not any(x.done() for x in (job, queued, reading))
        player = job.result(timeout=5)
        assert queued.result(5)["error"] == "session-over"
        assert reading.result(5)["epoch"] == 1
        c.call(route, player["token"], 403, get=True)
        assert c.login(367812345, 429)["error"] == "slow-down"
        list(pool.map(lambda _: c.call("keys", get=True), range(32)))

    c.sql("alter database recovery allow_connections false")
    try:
        assert c.call("well", get=True, expect=503)["error"] == "try-again"
        stats = until(lambda d: not d["inFlight"])
        assert stats["inFlight"] == 0 and stats["uptimeSeconds"] > 0
        assert stats["totalMilliseconds"] >= stats["maxMilliseconds"] > 0
        assert stats["byStatus"] == {"200": 35, "401": 1, "429": 1, "499": 1, "503": 1}
        assert stats["database"]["writer"]["waitMilliseconds"] > 0
        for mode in ("writer", "shared"):
            assert stats["database"][mode]["active"] == stats["database"][mode]["waiting"] == 0
        for value in (player["account"], player["token"], c.staff, "367812345"):
            assert value not in json.dumps(stats)
        print("PASS staff-only metrics during blocked login and outage, queued cancellation, 429, 499 and 503")
    finally:
        c.sql("alter database recovery allow_connections true")


if __name__ == "__main__":
    with cluster() as test:
        monitoring(test)
