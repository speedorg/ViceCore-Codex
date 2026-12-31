# Sessions and staff

## Install or upgrade

New databases include refresh support through `db/install.sql`. To upgrade an older primary, stop **all** API processes, take a backup, then run the following as the application database owner from the repository root.

```sh
psql -X -1 -v ON_ERROR_STOP=1 -d game -f db/refresh.sql
```

This additive migration can run again. Existing access tokens last until their original deadlines. Older sessions have no refresh authority. Their next login creates a refresh token. The recovery database needs no schema change. For a pre-upgrade dump, apply this migration to the newly loaded primary before starting the restore command. Deploy the same build to all processes so older cleanup code cannot remove sessions early.

## Client flow

Login remains a private Steam stand-in. A successful `POST /v1/token` now returns `refreshToken` and `refreshExpires` alongside `account`, `token`, `expires`, `deletion` and `due`. Store credentials privately. Times are Unix seconds.

Use `token` as the access bearer for 15 minutes. Send `POST /v1/refresh` with a JSON body containing `refreshToken` to obtain both new credentials. No access bearer is required. The refresh credential works once. Success invalidates both old credentials immediately. The original 30-day session deadline never moves. Serialize refresh requests per session and replace both credentials together. If the response is lost and retry returns HTTP 401 `session-over`, sign in again. There is no grace period, retained token history or theft attribution.

Logout invalidates both credentials for that session. Logout-all, bans, final deletion and restore retire the affected sessions. Refresh during a pending deletion preserves its lock and returns the deletion ID and deadline. The primary stores only token hashes. Session changes advance the recovery chain without recording credentials.

## Individual operators

The legacy staff bearer remains available when `VICE_STAFF_MODE` is unset and `$VICE_KEYS/staff.d` is missing. The presence of that directory disables it. Set `VICE_STAFF_MODE=named` on every instance to require the directory and prevent fallback. The original `staff` file still needs to exist in the key directory for startup compatibility.

Each operator gets a separate random bearer, for example 32 random bytes encoded as 64 hex characters. The server file `$VICE_KEYS/staff.d/<actor>` contains the SHA-256 hex digest of the bearer string, excluding any newline. Use 1–64 ASCII letters, digits, underscores or hyphens for the actor. Provision from a private shell with `VICE_KEYS` pointing at the backend key directory. Keep the newly generated operator credential outside the server directory and outside source control.

```sh
set -eu
umask 077
mkdir -p "$VICE_KEYS/staff.d"
actor=moderator1
file=$(mktemp)
openssl rand -hex 32 > "$file"
tr -d '\n' < "$file" | sha256sum | cut -d' ' -f1 > "$VICE_KEYS/staff.d/$actor"
printf 'Operator credential file %s\n' "$file"
```

Deliver that single credential through a private channel and keep it in the operator's password manager. Use the bearer string without the final newline. On the staff listener, all named operators may read metrics. Every staff mutation must supply its own matching `actor` in the JSON body. A different actor returns HTTP 403. All operators have the same permissions. Credentials load at startup. Add, replace or remove a digest and restart **all** API processes for the change to take effect. An empty directory or duplicate digest prevents startup.

Run `python3 -Bu tests/auth.py` after a Debug build to exercise these rules with PostgreSQL and HTTP.
