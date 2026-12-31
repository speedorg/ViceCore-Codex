"""Optional loopback load test. No external targets, tokens or accounts."""
import argparse
from concurrent.futures import ThreadPoolExecutor
from time import monotonic

from cluster import cluster


def exercise(c, seconds, rounds):
    c.stop()
    c.env.update(VICE_LOGIN_LIMIT="1000000", VICE_REQUEST_LIMIT="1000000")
    c.start()
    start = monotonic()
    identities = {}
    completed = 0

    def cycle(number):
        session = c.login(number)
        if seconds:
            account = c.call("me", session["token"])["account"]
            new = c.call("refresh", refreshToken=session["refreshToken"])
            assert new["account"] == account == session["account"]
            c.call("logout", new["token"])
        return session["account"]

    with ThreadPoolExecutor(16) as pool:
        while completed < rounds or monotonic() - start < seconds:
            users = [1000 + n % 8 for n in range(32)]
            for user, account in zip(users, pool.map(cycle, users), strict=True):
                assert identities.setdefault(user, account) == account
            completed += 1
    elapsed = monotonic() - start
    assert c.sql("select count(*) from accounts") == "8"
    count = completed * 32
    assert c.sql("select count(*) from sessions") == str(0 if seconds else count)
    c.stop()
    c.cli("check")
    tip = c.sql("select max(seq) from journal", "recovery")
    assert c.sql("select seq from head where sent") == tip
    print(f"PASS {count} cycles in {elapsed:.2f}s, {count/elapsed:.1f} cycles/s, {int(tip)-1} recovery entries")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--seconds", type=int, default=0)
    args = parser.parse_args()
    if not 0 <= args.seconds <= 600:
        parser.error("duration must be 0..600")
    with cluster() as test:
        exercise(test, args.seconds, 1 if args.seconds else 8)
