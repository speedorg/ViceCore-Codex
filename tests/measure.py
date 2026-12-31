"""Loopback timing sample, no external accounts or running service needed."""
from statistics import median
from time import perf_counter

from cluster import cluster

with cluster() as c:
    user = c.login(23452)
    for label, operation in [
        ("well", lambda: c.call("well", get=True)),
        ("me", lambda: c.call("me", user["token"])),
        ("login", lambda: c.login(23452)),
    ]:
        for _ in range(12):
            operation()
        elapsed = []
        for _ in range(150):
            start = perf_counter()
            operation()
            elapsed.append((perf_counter() - start) * 1000)
        print(f"{label} n=150 median={median(elapsed):.2f}ms p95={sorted(elapsed)[142]:.2f}ms")
