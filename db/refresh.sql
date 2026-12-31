alter table sessions
    add column if not exists refresh_hash text,
    add column if not exists refresh_expires bigint;
create unique index if not exists refresh_lookup on sessions(refresh_hash);
create index if not exists session_deadline on sessions(coalesce(refresh_expires,expires));
