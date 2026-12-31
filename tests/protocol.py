"""Check the raw HTTP response, including errors generated before handlers run."""
import json
from http.client import HTTPConnection
from cluster import cluster


def protocol(c):
    def send(status, route="token", body=b'{}', media="application/json", method="POST"):
        conn = HTTPConnection("127.0.0.1", int(c.env["VICE_PORT"]), timeout=5)
        try:
            conn.request(method, "/v1/" + route, body, {"Content-Type": media})
            res = conn.getresponse()
            raw = res.read()
            assert res.status == status, (res.status, raw[:80])
            assert res.getheader("Cache-Control") == "no-store"
            assert res.getheader("Server") is None
            assert res.getheader("Content-Type").startswith("application/json")
            return json.loads(raw)
        finally:
            conn.close()

    for invalid in (b'{', b'{}', b'null', b'{"steamId":null}', b'{"steamId":"1","steamId":"2"}'):
        assert send(400, body=invalid) == {"error": "bad-request"}
    assert send(400, "news", method="GET") == {"error": "bad-request"}
    assert send(404, "missing") == {"error": "not-found"}
    assert send(405, method="GET") == {"error": "method-not-allowed"}
    assert send(415, media="text/plain") == {"error": "unsupported-media-type"}
    assert send(413, body=b' ' * 16385) == {"error": "too-large"}
    assert send(401, "me")["error"] == "session-over"
    assert c.sql("select count(*) from accounts") == "0"
    assert send(200, body=b'{"steamId":"731"}')["token"]
    print("PASS no-store, JSON errors, invalid payloads rejected without a write")
