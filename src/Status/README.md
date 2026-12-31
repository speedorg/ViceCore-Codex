# Offline status

Use a dedicated P-256 key, held offline. Pin its public half and the issuer in the client.
Build from the repository root. The example uses a new temporary directory and OpenSSL.

```sh
set -eu
dotnet build src/Status
status() { dotnet src/Status/bin/Debug/net10.0/Status.dll "$@"; }
d=$(mktemp -d)
openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256 -out "$d/private.pem"
openssl pkey -in "$d/private.pem" -pubout -out "$d/public.pem"
city=65a09690-2dea-4a13-890c-4b6d55308138
now=$(date +%s)
cat > "$d/draft.json" <<JSON
{"issuer":"trial","serial":1,"issued":$now,"expires":$((now+3600)),
 "minBuild":42,"maintenance":true,"message":"Back soon","blocked":["$city"]}
JSON
status issue "$d/private.pem" "$d/draft.json" "$d/status.jws"
status check "$d/public.pem" trial "$d/status.jws" 0 41 "$city"
```

Publish only the JWS. The last three arguments to `check` are the highest accepted
serial (initially zero), installed build and optional city UUID. A valid file
returns exit code 0 with JSON policy flags, even when play is blocked. An invalid
file returns nonzero. Times are Unix seconds, expiry exclusive.

Call `Vice.StatusFile.Read(pin, issuer, lastSerial, token, now)` on receipt.
Persist the accepted bulletin and its serial together locally. Keep the watermark
after expiry, increment the issuer's serial on every release and never reuse one.
Enforcing policy on the game, providing a trusted clock and handling an expired
cache while offline are the client's jobs. No HTTP service or database is needed.

Run `dotnet test --project tests/Checks/Checks.csproj -- --filter-class Vice.Checks.StatusTests` for the policy tests.
