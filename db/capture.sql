create table head (
    singleton bool primary key check (singleton),
    seq bigint not null, epoch bigint not null,
    previous text not null, body text not null, mac text not null,
    sent bool not null
);

create table changes (
    ord bigint generated always as identity,
    delta jsonb not null
);

create function capture() returns trigger language plpgsql as $$
begin
    insert into changes(delta) values(jsonb_build_object(
        'name',tg_table_name,'before',to_jsonb(old),'after',to_jsonb(new)));
    return null;
end $$;

do $$
declare
    t text;
begin
    foreach t in array array['accounts','requests','retained','bans','news','cities','members','player_keys']
    loop
        execute format('create trigger record_change after insert or update or delete on %I
                        for each row execute function capture()',t);
    end loop;
end $$;

create function replay(changeset jsonb) returns void language plpgsql as $$
declare
    d jsonb;
    t text;
    cols text;
    affected int;
begin
    for d in select value from jsonb_array_elements(changeset) loop
        t := d->>'name';
        if d->'before' = 'null' then
            execute format('insert into %I select * from jsonb_populate_record(null::%I,$1)',t,t)
                using d->'after';
        elsif d->'after' = 'null' then
            execute format('delete from %I a where to_jsonb(a)=$1',t) using d->'before';
        else
            select string_agg(quote_ident(key),',' order by key) into cols
                from jsonb_object_keys(d->'after') key;
            execute format('update %I a set (%s)=(select %s from jsonb_populate_record(null::%I,$1))
                            where to_jsonb(a)=$2',t,cols,cols,t) using d->'after',d->'before';
        end if;
        get diagnostics affected = row_count;
        if affected <> 1 then raise exception 'replay mismatch in %',t; end if;
    end loop;
end $$;
