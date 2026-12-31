create table cities (
    id uuid primary key,
    owner uuid references accounts(id),
    name text not null,
    city_key text not null,
    secret text not null,
    closed boolean not null default false,
    check (closed or owner is not null)
);
create index open_cities on cities(owner) where not closed;

create unlogged table heartbeats (
    city uuid primary key references cities(id),
    seen bigint not null,
    address text not null,
    players integer not null,
    region text not null
);

create table members (
    account uuid references accounts(id),
    city uuid references cities(id),
    person uuid not null unique,
    player_key text not null,
    primary key (account, city)
);

create table player_keys (
    player_key text primary key,
    account uuid not null,
    city uuid not null,
    foreign key (account, city) references members(account, city)
);
create index membership_keys on player_keys(account, city);
