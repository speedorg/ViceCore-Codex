"""Run destructive fixtures only in the private disposable test cluster."""
import base64
import os
import subprocess

from cluster import cluster, run
from recovery import refused


def integrity(c):
    player = c.login(91234)
    session = "select pid from pg_stat_activity where datname='recovery' and application_name='vice'"
    pid = int(c.sql(session))
    for _ in range(3):
        c.call("well", get=True)
        assert c.sql("select pg_try_advisory_lock(482107)", "recovery") == "t"
        assert c.login("007", 400)["error"] == "ticket-bad"
        assert c.sql("select pg_try_advisory_lock(482107)", "recovery") == "t"
        assert int(c.sql(session)) == pid
    print("PASS reused journal session releases lock after success and refusal")
    print("Expect deliberate HTTP 503s while each database is offline")
    c.sql("alter database game allow_connections false", "postgres")
    assert c.login(91235, 503)["error"] == "try-again"
    c.sql("alter database game allow_connections true", "postgres")
    c.sql("alter database recovery allow_connections false")
    assert c.call("well", get=True, expect=503)["error"] == "try-again"
    assert c.login(91235, 503)["error"] == "try-again"
    assert c.sql("select count(*) from accounts") == "1"
    c.sql("alter database recovery allow_connections true")
    assert c.call("me", player["token"])["account"] == player["account"]
    c.stop()
    print("PASS journal outage shuts writes, unchanged database resumes on reconnect")

    assert c.sql("select rolsuper from pg_roles where rolname='vice'") == "f"
    for query in ("delete from journal", "update journal set epoch=epoch+1", "truncate journal",
                  "insert into journal select seq,epoch,previous,'[]',mac from journal where seq=2"):
        r = subprocess.run(["psql", "-U", "vice", "-X", "-d", "recovery", "-vON_ERROR_STOP=1", "-c", query],
                           env=c.env, check=False, capture_output=True)
        assert r.returncode and (b'permission denied' in r.stderr or b'duplicate key' in r.stderr)
    c.cli("check")
    c.sql("update head set sent=false")
    c.cli("check")
    assert c.sql("select sent from head") == "t"
    assert c.sql("select count(*) from journal", "recovery") == "2"
    master = c.keys / "master"
    original = master.read_bytes()
    master.write_bytes(base64.urlsafe_b64encode(os.urandom(32)).rstrip(b"="))
    refused(c, "check")
    master.write_bytes(original)
    c.cli("check")
    print("PASS restricted recovery role, conflicting duplicate and wrong master rejected")

    c.sql("create table journal(dummy int)")
    refused(c, "check")
    c.sql("drop table journal")
    c.sql("insert into changes(delta) values('{}')")
    refused(c, "check")
    c.sql("truncate changes")
    c.cli("check")
    run("createdb", "-T", "recovery", "damaged", env=c.env)
    c.env["VICE_JOURNAL"] = c.connection("damaged")
    c.sql("alter table journal disable trigger immutable_history; update journal set body='[{}]' where seq=1", "damaged")
    refused(c, "check")
    refused(c, "restore")
    c.sql("update journal set body='[]' where seq=1", "damaged")
    c.cli("check")
    c.sql("delete from journal where seq=2", "damaged")
    refused(c, "restore")
    assert c.sql("select seq from head") == "2"
    print("PASS co-located tables, untracked delta, altered history and missing tip refused")


if __name__ == "__main__":
    with cluster() as test:
        integrity(test)
