"""Destroy a disposable primary PostgreSQL cluster and recover onto a third cluster."""
from contextlib import contextmanager
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
from cluster import Cluster, ROOT, body, cluster, key, run
from recovery import ban, issue, refused


@contextmanager
def primary(journal):
    with tempfile.TemporaryDirectory(prefix="primary-") as path:
        c = Cluster(path)
        c.env["VICE_JOURNAL"] = journal.connection("recovery")
        run("initdb", "-D", c.pg, "-U", "tester", "--no-locale", "-E", "UTF8",
            "--auth-local=trust", "--auth-host=reject", env=c.env)
        run("pg_ctl", "-D", c.pg, "-o", f"-k '{path}' -h '' -c jit=off", "-l", c.root / "db.log",
            "-w", "start", env=c.env)
        try:
            c.sql("create role vice login", "postgres")
            run("createdb", "-O", "vice", "game", env=c.env)
            yield c
        finally:
            c.stop()
            if (c.pg / "postmaster.pid").exists():
                run("pg_ctl", "-D", c.pg, "-m", "fast", "-w", "stop", env=c.env)


def snapshot(c, archive):
    cmd = [sys.executable, ROOT / "tools/backup.py", archive]
    env = dict(c.env, PGUSER="vice", PGDATABASE="game")
    run(*cmd, env=env)
    assert archive.stat().st_mode & 0o777 == 0o600
    retry = subprocess.run(cmd, env=env, capture_output=True)
    assert retry.returncode != 0 and b"new output path" in retry.stderr
    wrong = archive.with_suffix(".wrong")
    result = subprocess.run([*cmd[:-1], wrong], env=dict(env, PGDATABASE="postgres"), capture_output=True)
    assert result.returncode != 0 and not wrong.exists()
    assert not list(archive.parent.glob(".partial-*"))
    print("PASS private backup, existing file preserved, wrong database refused")


def disaster(journal, external):
    archive, keys, save = external / "game.dump", external / "keys", external / "save.json"
    identity = "select system_identifier from pg_control_system()"
    journal_id = journal.sql(identity, "recovery")
    with primary(journal) as old:
        old_id = old.sql(identity)
        run("psql", "-Xq", "-U", "vice", "-d", "game", "-f", ROOT / "db/install.sql", env=old.env)
        old.cli("keygen")
        old.staff = (old.keys / "staff").read_text()
        shutil.copytree(old.keys, keys)
        old.cli("init")
        old.start()
        owner = old.login(6101)
        cities = [old.city(owner["token"], name) for name in ("Delta", "Echo")]
        snapshot(old, archive)
        player = old.login(6102)
        public = [key()[0], key()[0]]
        persons = [issue(old, player, city, pk)["person"] for city, pk in zip(cities, public)]
        assert len(set(persons)) == 2
        save.write_text(json.dumps({persons[0]: "house-99"}))
        banned = old.login(6103)
        banned_person = issue(old, banned, cities[0], key()[0])["person"]
        ban(old, banned)
        tip = old.sql("select seq from head where sent")
        assert tip
        run("pg_ctl", "-D", old.pg, "-m", "immediate", "-w", "stop", env=old.env)
        assert old.call("well", get=True, expect=503)["error"] == "try-again"
        assert journal.sql("select max(seq) from journal", "recovery") == tip

    assert not old.root.exists()
    with primary(journal) as new:
        assert len({new.sql(identity), old_id, journal_id}) == 3
        shutil.copytree(keys, new.keys)
        run("pg_restore", "-U", "vice", "-d", "game", "--single-transaction", "--no-owner",
            "--no-acl", archive, env=new.env)
        assert new.sql("select count(*) from accounts") == "1"
        assert new.sql("select count(*) from members") == "0"
        refused(new, "check")
        assert json.loads(new.cli("restore"))["Epoch"] == 2
        new.cli("check")
        assert new.start()["epoch"] == 2
        for prior in (owner, player, banned):
            assert new.call("me", prior["token"], 401)["error"] == "session-over"
        again = new.login(6102)
        assert again["account"] == player["account"]
        restored = [issue(new, again, city, pk)["person"] for city, pk in zip(cities, public)]
        assert restored == persons and json.loads(save.read_text())[restored[0]] == "house-99"
        assert new.login(6103, 403)["error"] == "banned"
        news = body(new.page(cities[0]))["items"]
        assert [(x["kind"], x["person"]) for x in news] == [("banned", banned_person)]
        print("PASS immediate primary shutdown, loss of data directory, distinct journal and replacement "
              "clusters, original IDs, house, ban, news, stale sessions refused")


if __name__ == "__main__":
    with cluster(initialize=False) as sink, tempfile.TemporaryDirectory() as folder:
        disaster(sink, Path(folder))
