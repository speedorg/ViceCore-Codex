create function game_time() returns bigint language sql stable as $$
    select floor(extract(epoch from statement_timestamp()))::bigint
$$;

create table accounts (
    id uuid primary key,
    fingerprint text unique not null,
    deletion uuid unique,
    due bigint,
    check ((deletion is null) = (due is null))
);

create table sessions (
    access_hash text primary key,
    account uuid not null references accounts on delete cascade,
    expires bigint not null
);

\ir refresh.sql

create table requests (
    id uuid primary key,
    digest text not null,
    result uuid not null,
    due bigint
);

create table retained (
    account uuid primary key,
    fingerprint text not null,
    keep_until bigint not null
);

create table bans (
    id uuid primary key,
    target uuid not null,
    fingerprint text not null,
    actor text not null,
    reason text not null,
    until_at bigint,
    lifted_by text
);

create view active_bans as
select distinct on (fingerprint) fingerprint, id, until_at
from bans
where lifted_by is null and (until_at is null or until_at > game_time())
order by fingerprint, until_at desc nulls first, id;

create view blocked as
select a.id as account,b.until_at
from accounts a join active_bans b using(fingerprint);

create table news (
    cursor bigint primary key,
    city uuid not null,
    person uuid not null,
    kind text not null,
    until_at bigint,
    deletion uuid
);
create index on news(city,cursor);
