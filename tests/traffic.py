"""Exercise public traffic budgets through real Kestrel listeners."""
import json
import time
from concurrent.futures import ThreadPoolExecutor
from http.client import HTTPConnection

from cluster import cluster, fresh
from crash import held, waiting


def refused(c, path, data=None):
    conn = HTTPConnection("127.0.0.1", int(c.env["VICE_PORT"]), timeout=5)
    try:
        conn.request("POST" if data else "GET", path, json.dumps(data) if data else None,
                     {"Content-Type": "application/json", "X-Forwarded-For": "192.0.2.99"})
        res = conn.getresponse()
        assert res.status == 429, (res.status, res.read())
        assert json.loads(res.read()) == {"error": "slow-down"}
        assert res.getheader("Cache-Control") == "no-store"
        retry = int(res.getheader("Retry-After"))
        assert 1 <= retry <= 3
        return retry
    finally:
        conn.close()


def traffic(c):
    c.stop()
    c.env.update(VICE_LOGIN_LIMIT="2", VICE_REQUEST_LIMIT="2", VICE_WINDOW_SECONDS="3")
    c.start()  # consumes one general request
    player = c.login(456)
    c.login("007", 400)
    refused(c, "/V1/TOKEN/", {"steamId": "999"})
    assert c.call("me", player["token"])["account"] == player["account"]
    refused(c, "/v1/keys")
    assert c.sql("select count(*) from accounts") == "1"
    assert c.call("staff/ban", target=player["account"], requestId=fresh(),
                  actor="admin", reason="test")["ban"]
    time.sleep(3.3)
    c.call("well", get=True)
    with ThreadPoolExecutor(8) as pool:
        results = list(pool.map(lambda n: c.login(n, (200, 429)), range(1000, 1016)))
    assert sum("token" in result for result in results) == 2
    assert sum(result.get("error") == "slow-down" for result in results) == 14
    assert c.sql("select count(*) from accounts") == "3"
    print("PASS 429 retry, staff isolation, refill, two of 16 concurrent logins accepted")


def capacity(c):
    c.stop()
    c.env.update(VICE_MAX_INFLIGHT="1", VICE_LOGIN_LIMIT="20", VICE_REQUEST_LIMIT="20")
    c.start()
    with ThreadPoolExecutor(1) as pool:
        with held(c, "game", "sessions"):
            job = pool.submit(c.login, 1849)
            waiting(c, "game", "insert into sessions")
            assert c.call("staff/metrics", get=True)["inFlight"] == 1
            assert refused(c, "/v1/keys") == 1
            assert not job.done()
        player = job.result(timeout=5)
    assert c.call("me", player["token"])["account"] == player["account"]
    print("PASS public concurrency ceiling, staff metrics during saturation, release after commit")


if __name__ == "__main__":
    with cluster() as test:
        traffic(test)
        capacity(test)
