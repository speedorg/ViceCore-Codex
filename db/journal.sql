create table journal (
    seq bigint primary key,
    epoch bigint not null,
    previous text not null,
    body text not null,
    mac text not null
);

create function immutable_history() returns trigger language plpgsql as $$
begin
    raise exception 'append only';
end $$;
create trigger immutable_history before update or delete or truncate on journal
for each statement execute function immutable_history();
