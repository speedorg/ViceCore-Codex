# Primary database loss

Keep the recovery journal on a different PostgreSQL host and storage volume from the primary. Back up the complete signing and identity key directory separately and update that copy whenever keys change. Fence the original writer before recovery. If both databases roll back together, or the original keys are unavailable, this procedure cannot guarantee the last acknowledged state.

## Scheduled primary snapshot

Run from the project root as a trusted Linux backup user with PostgreSQL client tools matching the server. Set `PGHOST`, `PGPORT`, `PGUSER` and `PGDATABASE` for the primary. Use a private password file or managed database authentication. Choose an existing private directory outside the repository, on a filesystem supporting hard links.

```sh
python3 tools/backup.py "/protected/backups/game-$(date -u +%Y%m%dT%H%M%SZ).dump"
```

Schedule the command with a system timer or cron and alert on failure or missed runs. The tool uses a consistent online snapshot, checks for key tables, decodes the archive with `pg_restore`, and publishes a mode 0600 file without replacing an existing path. Treat dumps as sensitive. They include account mappings and session hashes. Encrypt and retain off-host copies under your retention policy. Archive parsing alone cannot prove a restore will work. Rehearse periodically using an isolated journal copy and protected key copies. Restore advances the journal epoch even during a drill.

## Failover

1. Stop all API processes and prevent the old primary and scheduled jobs from reconnecting. Preserve evidence of the last journal entry. Keep the surviving journal intact.
2. On a clean PostgreSQL server provision an empty database and the application role. Select the replacement host with `PGHOST`. As the new database owner restore a trusted archive. Stop on any failure.

   ```sh
   pg_restore --single-transaction --no-owner --no-acl --dbname=game "$ARCHIVE"
   ```

3. Use the application version and schema compatible with the dump and subsequent journal entries. Set `VICE_DB` to the replacement database and `VICE_JOURNAL` to the surviving journal. Set `VICE_KEYS` to the recovered key directory. Never initialize a new journal during failover.
4. With the API offline, run the following using the built DLL. Investigate any mismatch before reopening. A failed restore can be retried with the same journal.

   ```sh
   dotnet "$API_DLL" restore
   dotnet "$API_DLL" check
   ```

5. Verify the newer epoch and absence of sessions. Start the API, confirm `GET /v1/well` and have cities refresh news before accepting players. Users sign in again. City saves have their own backup requirements.

## Rehearsal

After a Debug build run `python3 -Bu tests/disaster.py` as an ordinary Linux user. The fixture uses three distinct PostgreSQL system identifiers on local Unix sockets. It forces immediate shutdown of its disposable primary, checks that the API fails closed and that the independent journal is intact, then removes the old data directory. A new cluster imports the older dump and replays the journal. The test checks two city identifiers, an external house lookup, ban news and session invalidation. This exercises process and storage separation on one machine. It does not test a physical host outage, remote network partition, or external backup service.
