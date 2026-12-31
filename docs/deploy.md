# Private Linux container

The image runs the .NET 10 HTTP service and maintenance commands. PostgreSQL, keys and schema administration stay outside it. Test login accepts any valid decimal identity. Keep this on an isolated development machine with trusted local users.

## Build

Use Docker with BuildKit from the project root.

```sh
docker build -t vice-api:local .
docker run --rm --network none --read-only --tmpfs /tmp:mode=1777 \
  -e VICE_KEYS=/tmp/test-keys vice-api:local keygen
```

That smoke test discards its keys on exit. If NuGet requires your organization's private certificate authority, provide an approved PEM bundle for the restore step only. The example uses the Debian host trust store.

```sh
docker build --secret id=ca,src=/etc/ssl/certs/ca-certificates.crt -t vice-api:local .
```

## Initialize and run

Follow the [operator procedure](setup.md) to install both databases and generate a durable, separately backed-up key directory. Never mount the offline signing root into the running service. For an existing installation follow the [session migration](auth.md) before switching versions.

On a dedicated Linux machine with native host networking, set the following in a private shell.

- `VICE_DB` and `VICE_JOURNAL` hold the Npgsql connection strings for the two databases. Choose addresses reachable from the container. Keep credentials in protected files or your deployment's secret manager. Docker administrators can inspect environment variables.
- `VICE_KEYS` is the absolute host path to the server key directory. The image's unprivileged user must be able to read it through the bind mount. Match ownership to your Docker user namespace. Keep the files private.
- Provision [named operators](auth.md) for the staff listener.

```sh
run_api() {
  docker run --rm --network host --read-only --tmpfs /tmp:mode=1777 \
    --cap-drop ALL --security-opt no-new-privileges \
    --mount "type=bind,src=$VICE_KEYS,dst=/keys,readonly" \
    -e VICE_DB -e VICE_JOURNAL -e VICE_MODE=stand-in -e VICE_STAFF_MODE=named \
    vice-api:local "$@"
}
# Only once, with two freshly installed empty databases
run_api init
# On subsequent starts
run_api check
run_api
```

Host networking shares the host network namespace. The normal service explicitly binds only loopback. Omit the `preview` argument, which changes listener exposure. With rootless or virtualized Docker, loopback can be isolated from the host. Use a client in the same network namespace or run the DLL directly. No port publishing is needed.

In another terminal in the same namespace check the API.

```sh
curl --fail http://127.0.0.1:5100/v1/well
curl --fail http://127.0.0.1:5100/v1/token \
  -H 'Content-Type: application/json' -d '{"steamId":"1001"}'
```

Treat the second response as private. See the [OpenAPI 3.1 contract](openapi.json) for player and city calls on port 5100 and protected staff calls on port 5101. After a Debug build, `python3 -Bu tests/openapi.py` checks the documented operations against a temporary instance. The test uses its own disposable databases. Rehearse [recovery](recovery.md) before retaining data.
