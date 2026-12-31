# Running a private test server

Use a non-root Linux account and an isolated network. This build trusts the numeric login supplied by its caller. Anyone who can reach that endpoint can impersonate another player. Keep both listeners private. For an ephemeral trial, follow the [quick start](../README.md).

## Persistent databases

Create an empty primary database named `game` owned by the application role `vice`. On a separate PostgreSQL server create a database named `recovery` with a different owner and a login for the application. Choose private connection settings for each host. Use a direct connection or session pooling for the journal because its advisory lock lasts across transactions.

Run the commands from the repository root. Set `PGHOST` and `PGUSER` for each step and use a protected PostgreSQL password file if needed.

```sh
# On the primary as vice
psql -X -v ON_ERROR_STOP=1 -d game -f db/install.sql

# On the recovery server as its database owner
psql -X -v ON_ERROR_STOP=1 -d recovery -f db/journal.sql
psql -X -v ON_ERROR_STOP=1 -d recovery -c 'grant select, insert on journal to vice'
```

Set `VICE_DB` and `VICE_JOURNAL` to the corresponding Npgsql connection strings using the application role. Set `VICE_KEYS` to a new private directory path outside the repository. Keep credentials out of shell history and source control.

```sh
dotnet build Vice.slnx -c Release -warnaserror
export API_DLL="$PWD/src/Api/bin/Release/net10.0/Api.dll"
umask 077
# Once on a fresh installation
dotnet "$API_DLL" keygen
dotnet "$API_DLL" init
```

Back up the key directory separately. Configure [named operators](auth.md) before starting with named staff mode. Preserve the master key and journal through every [restore](recovery.md). Keep the private [signing root](rotation.md) offline.

```sh
export VICE_MODE=stand-in VICE_STAFF_MODE=named
export VICE_PORT=5100 VICE_STAFF_PORT=5101
dotnet "$API_DLL" check
dotnet "$API_DLL"
```

## Operations and limits

- Probe `GET /v1/well` on the player listener. Read `GET /v1/staff/metrics` with an operator bearer on the staff listener for in-flight and completed requests, response codes, timings and database queues. Counters reset on process restart.
- Per process, the default limits allow 180 login or refresh requests and 600 other requests per peer bucket per 10 seconds, with 128 public requests in flight. Tune `VICE_LOGIN_LIMIT`, `VICE_REQUEST_LIMIT`, `VICE_WINDOW_SECONDS` and `VICE_MAX_INFLIGHT` as needed. Peers can share buckets. Respect HTTP 429 and `Retry-After`.
- Reads and heartbeats can overlap. Durable writes run in order and login requests can share a commit. A primary commit records a pending change. Success waits for confirmation in the independent journal. Interruptions can leave a committed request with no client response. Retry mutations with the same request ID where supported.
- A journal outage can block the API. A rollback of both databases together or loss of the original keys can lose identity mappings. The journal retains historical mappings, including those of deleted accounts. Protect it as sensitive data and define a retention policy before working with real users.
- A restore ends sessions and advances the epoch. A city learns it through signed news. Disconnected cities can accept an earlier pass until expiry. Save files and proof of player key possession belong on the city side.
