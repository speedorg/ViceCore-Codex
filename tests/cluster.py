"""Temporary real PostgreSQL, HTTP processes and test client. Requires a Linux user other than root."""
import base64
import contextlib
import copy
import json
import os
import socket
import subprocess
import tempfile
import time
import urllib.error
import urllib.request
import uuid
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
API = ROOT / "src/Api/bin/Debug/net10.0/Api.dll"
GATE = ROOT / "tests/Gate/bin/Debug/net10.0/Gate.dll"
http = urllib.request.build_opener(urllib.request.ProxyHandler({}))


def run(*args, **kwargs):
    return subprocess.check_output(args, **kwargs).decode().strip()


def fresh():
    return str(uuid.uuid4())


def key():
    private = subprocess.check_output(["openssl", "genpkey", "-algorithm", "EC", "-pkeyopt", "ec_paramgen_curve:P-256"])
    public = subprocess.check_output(["openssl", "pkey", "-pubout", "-outform", "DER"], input=private)
    secret = subprocess.check_output(["openssl", "pkcs8", "-topk8", "-nocrypt", "-outform", "DER"], input=private)
    return base64.b64encode(public).decode(), base64.b64encode(secret).decode()


def body(jws):
    return json.loads(base64.urlsafe_b64decode(jws.split('.')[1] + '=='))


def port():
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


def listeners(preview=None):
    player, staff = preview or port(), port()
    while staff == player:
        staff = port()
    return {"VICE_PORT": str(player), "VICE_STAFF_PORT": str(staff)}


class Cluster:
    def __init__(self, folder, preview=None):
        self.preview = preview
        self.root = Path(folder)
        self.pg = self.root / "pg"
        self.keys = self.root / "keys"
        self.service = None
        self.env = {k: v for k, v in os.environ.items() if not k.startswith(("PG", "VICE_"))}
        self.env.update(PGHOST=folder, PGUSER="tester", PGPORT="5432",
                        VICE_MODE="stand-in", VICE_KEYS=str(self.keys),
                        **listeners(preview))
        self.db("game")
        self.env["VICE_JOURNAL"] = self.connection("recovery")

    def connection(self, name):
        return f"Host={self.root};Username=vice;Database={name};Application Name=vice;Command Timeout=15"

    def db(self, name):
        self.database = name
        self.env["VICE_DB"] = self.connection(name)

    def sql(self, statement, name=None):
        return run("psql", "-XAtq", "-vON_ERROR_STOP=1", "-d", name or self.database, "-c", statement, env=self.env)

    def cli(self, *args):
        return run("dotnet", API, *args, env=self.env)

    def restore_sql(self, name, backup):
        self.db(name)
        run("createdb", name, env=self.env)
        run("psql", "-Xq", "-d", name, "-vON_ERROR_STOP=1", "-f", backup, env=self.env)

    def install(self, initialize):
        self.sql("create role vice login", "postgres")
        for name, file in (("game", "install.sql"), ("recovery", "journal.sql")):
            role = "vice" if name == "game" else "tester"
            run("createdb", "-O", role, name, env=self.env)
            run("psql", "-Xq", "-U", role, "-vON_ERROR_STOP=1", "-d", name,
                "-f", ROOT / "db" / file, env=self.env)
        self.sql("grant select,insert on journal to vice", "recovery")
        self.cli("keygen")
        self.staff = (self.keys / "staff").read_text()
        if initialize:
            self.cli("init")
            self.start()

    @contextlib.contextmanager
    def peer(self):
        other = copy.copy(self)
        other.env = dict(self.env, **listeners())
        other.service = None
        try:
            other.start()
            yield other
        finally:
            other.stop()

    def start(self):
        self.service = subprocess.Popen(["dotnet", API] + (["preview"] if self.preview else []), env=self.env)
        for _ in range(150):
            if self.service.poll() is not None:
                raise RuntimeError("API exited")
            try:
                return self.call("well", get=True)
            except urllib.error.URLError:
                time.sleep(.05)
        raise TimeoutError("API startup")

    def stop(self, kill=False):
        if self.service is not None and self.service.poll() is None:
            if kill:
                self.service.kill()
            else:
                self.service.terminate()
            self.service.wait(10)

    def call(self, route, token=None, expect=200, *, get=False, admin=None, **data):
        if admin is None:
            admin = route.startswith("staff/")
        dest = self.env["VICE_STAFF_PORT" if admin else "VICE_PORT"]
        headers = {"Content-Type": "application/json"}
        if token is None and admin:
            token = self.staff
        if token:
            headers["Authorization"] = "Bearer " + token
        req = urllib.request.Request(f"http://127.0.0.1:{dest}/v1/{route}",
                                     None if get else json.dumps(data).encode(), headers)
        try:
            res = http.open(req, timeout=20)
        except urllib.error.HTTPError as exc:
            res = exc
        with res:
            content = res.read()
            valid = (expect,) if isinstance(expect, int) else expect
            assert res.status in valid, (route, res.status, content[:160])
            return json.loads(content or b'{}')

    def login(self, steam, expect=200):
        return self.call("token", steamId=str(steam), expect=expect)

    def city(self, owner, name):
        info = {"name": name, "cityKey": key()[0], "requestId": fresh()}
        result = self.call("communities/register", owner, **info)
        assert self.call("communities/register", owner, **info) == dict(result, repeated=True, secret=None)
        return result | info

    def page(self, city, after=0, ask="nonce"):
        url = f"news?city={city['city']}&after={after}&ask={ask}"
        return self.call(url, city["secret"], get=True)["news"]


@contextlib.contextmanager
def postgres(preview=None):
    if not __debug__:
        raise RuntimeError("Run without -O to enable assertions")
    with tempfile.TemporaryDirectory(prefix="vice-") as path:
        c = Cluster(path, preview)
        run("initdb", "-D", c.pg, "-U", "tester", "--no-locale", "-E", "UTF8",
            "--auth-local=trust", "--auth-host=reject", env=c.env)
        run("pg_ctl", "-D", c.pg, "-o", f"-k '{path}' -h '' -c jit=off", "-l", c.root / "db.log",
            "-w", "start", env=c.env)
        try:
            yield c
        finally:
            c.stop()
            if (c.pg / "postmaster.pid").exists():
                run("pg_ctl", "-D", c.pg, "-m", "fast", "-w", "stop", env=c.env)


@contextlib.contextmanager
def cluster(preview=None, *, initialize=True):
    with postgres(preview) as c:
        c.install(initialize)
        yield c


if __name__ == "__main__":
    with cluster() as c:
        print("Private disposable demo. Press Enter to stop and discard its data.")
        print("HTTP http://127.0.0.1:" + c.env["VICE_PORT"] + "/v1/")
        print("Staff http://127.0.0.1:" + c.env["VICE_STAFF_PORT"] + "/v1/staff/")
        print("Staff credential file", c.keys / "staff")
        input()
