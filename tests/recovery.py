"""Black-box recovery and a city process using keys and responses from HTTP."""
import json
import subprocess

from cluster import API, GATE, body, cluster, fresh, key, run


def join(c, city, ticket, secret, blocked=None, renew=False):
    keys = c.call("keys", get=True)
    with subprocess.Popen(["dotnet", GATE, "verify"], text=True, stdin=subprocess.PIPE,
                          stdout=subprocess.PIPE) as proc:
        message = {"city": city["city"], "cityKey": city["cityKey"], "person": ticket["person"],
                   "passKey": keys["pass"], "newsKey": keys["news"], "player": secret}
        message["pass"] = ticket["pass"]
        print(json.dumps(message), file=proc.stdin, flush=True)
        ask = proc.stdout.readline().strip()
        assert ask, "offline pass rejected"
        page = c.page(city, ask=ask)
        print(json.dumps({"news": page, "blocked": blocked, "renew": renew}), file=proc.stdin, flush=True)
        assert proc.wait(8) == 0
        verified = proc.stdout.read().strip()
        if blocked or renew:
            assert not verified
            return None
        assert verified == ticket["person"].replace("-", "")
        return verified


def issue(c, player, city, public, expect=200):
    return c.call("pass", player["token"], expect, city=city["city"], playerKey=public)


def ban(c, user, until=None):
    return c.call("staff/ban", requestId=fresh(), target=user["account"],
                  actor="staff-1", reason="abuse", until=until)["ban"]


def refused(c, command):
    result = subprocess.run(["dotnet", API, command], env=c.env, check=False, capture_output=True)
    assert result.returncode and b"Database and journal do not match" in result.stderr, result


def restore(c):
    owner = c.login(7101)
    a, b = [c.city(owner["token"], name) for name in ("West", "East")]
    backup = c.root / "old.sql"
    run("pg_dump", "-d", "game", "-f", backup, env=c.env)
    assert c.sql("select count(*) from accounts") == "1"
    assert c.sql("select count(*) from members") == "0"
    steam = 99999999999999999
    player = c.login(steam)
    pub, secret = key()
    second, _ = key()
    first = issue(c, player, a, pub)
    retired = key()[0]
    old_person = issue(c, player, b, retired)["person"]
    other = issue(c, player, b, second)
    assert other["person"] == old_person
    assert first["person"] != other["person"]
    assert body(first["pass"])["epoch"] == 1
    assert str(steam) not in c.sql("select body from journal", "recovery")
    assert player["account"] not in json.dumps(body(first["pass"]))
    house = c.root / "west-save.json"
    house.write_text(json.dumps({first["person"]: "house-917"}))
    person = join(c, a, first, secret)

    # External fixture. Only a trusted enrollment binds the existing city account.
    save = c.root / "city-save.json"
    account = {"lastPlayed": "913", "inCommunity": "legacy"}
    state = {"accounts": {"37": account}, "characters": {"913": {"position": [44, 9, -18]}}}
    account["inCommunity"] = person
    save.write_text(json.dumps(state))

    banned, erased = c.login(7103), c.login(7104)
    old_ban = issue(c, banned, a, key()[0])
    deleted_key, deleted_secret = key()
    old_card = issue(c, erased, a, deleted_key)
    ban(c, banned)
    c.call("staff/delete", requestId=fresh(), target=erased["account"], actor="staff-1")
    join(c, a, old_card, deleted_secret, "gone")
    before = body(c.page(a))
    assert [i["kind"] for i in before["items"]] == ["banned", "gone"]
    assert before["items"][0]["person"] == old_ban["person"]
    late = c.city(owner["token"], "South")
    rotation = {"city": late["city"], "cityKey": key()[0], "requestId": fresh()}
    new_secret = c.call("communities/new-key", owner["token"], **rotation)["secret"]
    pending = c.login(7105)
    wish = c.call("me/delete", pending["token"], requestId=fresh())
    c.stop()
    print("PASS dump before first login, distinct city IDs, house, ban, deletion, pending wish and rotation")

    latest_key = pub
    for n, epoch in ((1, 2), (2, 3)):
        c.restore_sql(f"copy{n}", backup)
        refused(c, "check")
        assert json.loads(c.cli("restore"))["Epoch"] == epoch
        assert c.sql("select count(*) from sessions") == "0"
        assert c.sql(f"select count(*) from accounts where id='{erased['account']}'") == "0"
        assert c.sql(f"select count(*) from members where person='{old_card['person']}'") == "0"
        assert c.sql(f"select count(*) from members where player_key='{latest_key}'") == "1"
        assert c.start()["epoch"] == epoch
        for stale in (owner, player, banned, erased, pending):
            assert c.call("me", stale["token"], 401)["error"] == "session-over"
        again = c.login(steam)
        assert again["account"] == player["account"]
        assert issue(c, again, a, retired, 400)["error"] == "key-used-elsewhere"
        assert issue(c, again, b, pub, 400)["error"] == "key-used-elsewhere"
        assert issue(c, again, a, pub)["person"] == first["person"]
        assert issue(c, again, b, second)["person"] == other["person"]
        assert json.loads(house.read_text())[issue(c, again, a, pub)["person"]] == "house-917"
        assert c.login(7103, 403)["error"] == "banned"
        assert c.login(7105)["deletion"] == wish["deletion"]
        assert body(c.page(a))["items"] == before["items"]
        assert not body(c.page(a, before["next"]))["items"]
        owner_again = c.login(7101)
        assert owner_again["account"] == owner["account"]
        reply = c.call("communities/new-key", owner_again["token"], **rotation)
        assert reply == {"city": late["city"], "repeated": True, "secret": None}
        c.call("alive", late["secret"], 403, city=late["city"], port=6001)
        c.call("alive", new_secret, city=late["city"], port=6001)
        join(c, a, first, secret, renew=True)
        fresh_public, fresh_secret = key()
        card = issue(c, again, a, fresh_public)
        latest_key = fresh_public
        reopened = join(c, a, card, fresh_secret)
        assert reopened == person
        data = json.loads(save.read_text())
        accounts, characters = data["accounts"], data["characters"]
        matches = [k for k, row in accounts.items() if row["inCommunity"] == reopened]
        assert matches == ["37"] and len(accounts) == len(characters) == 1
        character = accounts[matches[0]]["lastPlayed"]
        assert character == "913" and characters[character]["position"] == [44, 9, -18]
        assert join(c, a, card, fresh_secret) == person
        print("PASS verified new key resolves original local account, character and position in external fixture")
        print(f"PASS restore fresh database epoch {epoch}, original account + both person IDs + house-917,"
              " stale sessions rejected, pass-renew, no resurrection")
        c.stop()

    assert json.loads(c.cli("restore"))["Epoch"] == 4
    c.start()
    returned = c.login(7104)
    assert returned["account"] != erased["account"]
    assert issue(c, returned, a, deleted_key)["person"] != old_card["person"]
    ban(c, erased)
    assert c.login(7104, 403)["error"] == "banned"
    assert c.call("me", returned["token"], 401)["error"] == "session-over"
    after = body(c.page(a, before["next"]))
    assert after["next"] > before["next"] and len(after["items"]) == 1
    assert after["items"][0]["kind"] == "banned"
    assert c.sql("select count(*)=count(distinct cursor) from news") == "t"
    print(f"PASS repeat restore epoch 4, fresh IDs on return, ban via old ID, cursor {before['next']} -> {after['next']}")


if __name__ == "__main__":
    with cluster() as test:
        restore(test)
