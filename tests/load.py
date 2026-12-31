"""Compare read throughput against a private stock or deliberately delayed PostgreSQL."""
from concurrent.futures import ThreadPoolExecutor
from time import perf_counter

from cluster import cluster

with cluster() as c:
    user = c.login(771)
    def read(_):
        assert c.call("me", user["token"])["account"] == user["account"]

    with ThreadPoolExecutor(8) as pool:
        list(pool.map(read, range(24)))
        for delay in (0, 10):
            if delay:
                c.sql("""create or replace function game_time() returns bigint language plpgsql stable as $$
                      begin perform pg_sleep(0.010);
                      return floor(extract(epoch from statement_timestamp()))::bigint; end $$""")
            start = perf_counter()
            list(pool.map(read, range(200)))
            seconds = perf_counter() - start
            print(f"8 workers, 200 /me, game_time delay {delay}ms, {200/seconds:.1f} requests/s")
