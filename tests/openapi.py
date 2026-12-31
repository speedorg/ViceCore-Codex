"""Exercise every documented operation against Kestrel and check JSON examples on the wire."""
import json
import re
import uuid
from http.client import HTTPConnection
from urllib.parse import urlencode

from cluster import ROOT, cluster, fresh, key

spec = json.loads((ROOT / "docs/openapi.json").read_text())
operations = {op["operationId"]: (path, verb, op)
              for path, verbs in spec["paths"].items() for verb, op in verbs.items()}


def resolve(schema):
    if "$ref" not in schema:
        return schema
    node = spec
    for part in schema["$ref"].removeprefix("#/").split("/"):
        node = node[part]
    return node


def shape(schema, value, location):
    """Check the schema subset used by these examples. Keep credentials out of failures."""
    schema = resolve(schema)
    if not schema:
        return
    kinds = {dict: "object", int: "integer", str: "string", float: "number", bool: "boolean", type(None): "null"}
    allowed = schema["type"]
    allowed = allowed if isinstance(allowed, list) else [allowed]
    kind = kinds[type(value)]
    assert kind in allowed or (kind == "integer" and "number" in allowed), location
    if kind == "object":
        assert set(schema.get("required", [])) <= value.keys(), location
        for name, child in value.items():
            rule = schema.get("properties", {}).get(name, schema.get("additionalProperties"))
            assert rule is not None, (location, name)
            shape(rule, child, location + "." + name)
    elif kind == "string":
        if schema.get("format") == "uuid":
            uuid.UUID(value)
        assert schema.get("minLength", 0) <= len(value) <= schema.get("maxLength", len(value)), location
        if "pattern" in schema:
            assert re.fullmatch(schema["pattern"], value), location
    elif kind == "integer":
        assert schema.get("minimum", value) <= value <= schema.get("maximum", value), location


def coverage():
    assert len(operations) == sum(map(len, spec["paths"].values()))
    mapped = set()
    for file in (ROOT / "src/Api").glob("*.cs"):
        source = file.read_text()
        constants = dict(re.findall(r'const string (\w+) = "([^"]+)"', source))
        for verb, route in re.findall(r'app\.Map(Get|Post)\(([^,]+),', source):
            mapped.add((constants.get(route, route.strip('"')), verb.lower()))
    assert mapped == {(path, verb) for path, verb, _ in operations.values()}


def exercise(c):
    seen = set()

    def send(name, /, bearer=None, status=200, **data):
        path, verb, op = operations[name]
        seen.add(name)
        auth = next(iter(op.get("security", [{}])[0]), None)
        admin = auth == "staff"
        if admin and bearer is None:
            bearer = c.staff
        assert bool(auth) == bool(bearer), name
        headers, body = {}, None
        if bearer:
            headers["Authorization"] = "Bearer " + bearer
        if "requestBody" in op:
            shape(op["requestBody"]["content"]["application/json"]["schema"], data, name + " request")
            headers["Content-Type"] = "application/json"
            body = json.dumps(data)
        elif data:
            assert data.keys() == {p["name"] for p in op["parameters"]}
            for param in op["parameters"]:
                shape(param["schema"], data[param["name"]], name + " query")
            path += "?" + urlencode(data)
        conn = HTTPConnection("127.0.0.1", int(c.env["VICE_STAFF_PORT" if admin else "VICE_PORT"]), timeout=10)
        try:
            conn.request(verb.upper(), path, body, headers)
            response = conn.getresponse()
            assert response.status == status, (name, response.status)
            assert response.getheader("Content-Type").startswith("application/json"), name
            result = json.loads(response.read())
        finally:
            conn.close()
        rule = resolve(op["responses"].get(str(status), op["responses"]["default"]))
        shape(rule["content"]["application/json"]["schema"], result, name + " response")
        return result

    for name in ("service", "health", "keys", "metrics"):
        send(name)
    assert send("keyset", status=404)["error"] == "not-found"
    owner = send("login", steamId="809")["token"]
    city = send("register", owner, requestId=fresh(), name="Hill", cityKey=key()[0])["city"]
    secret = send("rotate", owner, requestId=fresh(), city=city, cityKey=key()[0])["secret"]
    send("heartbeat", secret, city=city, port=7000, players=1, region="EU")
    send("servers")
    user = send("login", steamId="811")
    token = send("refresh", refreshToken=user["refreshToken"])["token"]
    target = send("account", token)["account"]
    send("pass", token, city=city, playerKey=key()[0])
    wish = send("requestDeletion", token, requestId=fresh())
    send("stay", token, requestId=fresh(), deletion=wish["deletion"])
    wish = send("requestDeletion", token, requestId=fresh())
    staff = {"actor": "operator", "target": target}
    send("staffStay", requestId=fresh(), deletion=wish["deletion"], **staff)
    ban = send("ban", requestId=fresh(), reason="test", **staff)["ban"]
    send("news", secret, city=city, after=0, ask="fixture")
    send("unban", requestId=fresh(), ban=ban, **staff)
    send("erase", requestId=fresh(), **staff)
    send("close", owner, requestId=fresh(), city=city)
    send("logout", owner)
    send("logoutAll", send("login", steamId="809")["token"])
    assert seen == operations.keys(), seen ^ operations.keys()
    print(f"PASS all {len(seen)} OpenAPI operations exercised over HTTP")


if __name__ == "__main__":
    coverage()
    with cluster() as test:
        exercise(test)
