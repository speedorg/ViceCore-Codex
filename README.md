# ViceCore backend

.NET 10 backend for accounts, city discovery, key-bound admission, moderation and identity recovery. This repo also contains a standalone signed status utility. **Keep the numeric test login private.** It accepts claimed IDs without Steam verification.

## Local trial

From a Linux user account with the .NET 10 SDK, PostgreSQL server and client binaries on PATH, Python 3.10+, OpenSSL and Bash, run the following.

```sh
bash tests/run.sh
python3 -B tests/cluster.py
```

The second command prints the disposable API and staff addresses. Press Enter to stop and discard the data. No user account, external database or API key is needed. The first build restores Npgsql and the test dependencies from NuGet. For the quick C# checks alone, use `dotnet test`.

## Reference

- [Server setup, monitoring and limits](docs/setup.md)
- [HTTP operations and payloads (OpenAPI 3.1)](docs/openapi.json)
- [Session upgrade and individual staff credentials](docs/auth.md)
- [Offline signing-key rotation](docs/rotation.md)
- [Backups and disaster recovery](docs/recovery.md)
- [Private container deployment](docs/deploy.md)
- [GitHub Actions, merge queue, mutation tests and recovery model](docs/ci.md)
- [Status CLI](src/Status/README.md)
